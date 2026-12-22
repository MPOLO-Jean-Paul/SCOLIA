using System.IO.Compression;
using System.Security;
using System.Text;
using Scolia.Application.Abstractions;
using Scolia.Domain.Students;

namespace Scolia.Infrastructure.Documents;

/// <summary>
/// Cartes d'accès au format Word (.docx) : huit inserts ID-1 (85,60 × 53,98 mm) par A4, sur le dessin commun
/// <see cref="CardDesign"/> : en-tête de l'établissement et son logo, « Session AAAA » souligné, identité,
/// second logo en bas à droite, bande de couleur de la filière et QR de contrôle. Le cachet est apposé à la main.
/// Le PDF reste conseillé pour une découpe à dimensions exactes.
/// </summary>
public static class CardWordWriter
{
    // Source unique partagée avec StudentCardPdf et le manifeste du serveur.
    internal static readonly string LayoutId = CardGeneratorManifest.Id;
    private const int CardTwip = 4853;       // 85,60 mm
    private const int GapTwip = 340;         // 6 mm
    private const int RowGapTwip = 397;      // 7 mm
    private const int CardHeightTwip = 3060; // 53,98 mm
    private const int Emu = 36000;           // 1 mm en EMU
    private const string SansFont = "<w:rFonts w:ascii=\"Montserrat\" w:hAnsi=\"Montserrat\" w:cs=\"Montserrat\"/>";
    private const string SerifFont = "<w:rFonts w:ascii=\"Times New Roman\" w:hAnsi=\"Times New Roman\" w:cs=\"Times New Roman\"/>";
    private const string SmallFont = "<w:rFonts w:ascii=\"Roboto\" w:hAnsi=\"Roboto\" w:cs=\"Roboto\"/>";
    private const string TinyParagraph = "<w:p><w:pPr><w:spacing w:before=\"0\" w:after=\"0\" w:line=\"20\" w:lineRule=\"exact\"/></w:pPr></w:p>";

    private static int Twip(float mm) => (int)Math.Round(mm * 1440 / 25.4f);
    private static string Hex(string color) => color.TrimStart('#');

    private sealed class Images
    {
        public readonly Dictionary<string, (string Rid, byte[] Bytes, string Extension)> ByKey = new();

        public string Add(string key, Func<byte[]> bytes)
        {
            if (!ByKey.TryGetValue(key, out var image))
            {
                var content = bytes();
                image = ($"rImg{ByKey.Count + 1}", content,
                    content.Length >= 4 && content[0] == 0x89 && content[1] == 'P' ? "png" : "jpg");
                ByKey[key] = image;
            }
            return image.Rid;
        }
    }

    public static byte[] Write(CardDocument d)
    {
        var images = new Images();
        var schoolLogo = d.Header.Logo is { Length: > 0 } logo ? logo :
            throw new InvalidOperationException("Le logo de l'établissement est nécessaire pour créer ses cartes d'accès.");
        if (!IsSupportedImage(schoolLogo))
            throw new InvalidOperationException("Le logo des cartes doit être au format PNG ou JPEG.");
        var logoRid = images.Add("school-logo", () => schoolLogo);
        var body = new StringBuilder();
        var rowsPerPage = StudentCardRules.CardsPerPage / 2;
        var cardRows = (d.Cards.Count + 1) / 2;
        var drawing = 0;
        body.Append(Grid());
        for (var row = 0; row < cardRows; row++)
        {
            if (row > 0 && row % rowsPerPage == 0) body.Append("</w:tbl><w:p><w:pPr><w:spacing w:before=\"0\" w:after=\"0\" w:line=\"20\" w:lineRule=\"exact\"/></w:pPr><w:r><w:br w:type=\"page\"/></w:r></w:p>").Append(Grid());
            else if (row > 0) body.Append(GapRow());
            var left = row * 2;
            var right = left + 1;
            var first = left < d.Cards.Count ? d.Cards[left] : null;
            var second = right < d.Cards.Count ? d.Cards[right] : null;

            // Chaque ligne de la grille porte deux cartes ID-1 complètes.
            body.Append($"<w:tr><w:trPr><w:trHeight w:val=\"{CardHeightTwip}\" w:hRule=\"atLeast\"/><w:cantSplit/></w:trPr>");
            ContentCell(body, d, first, logoRid, images, ref drawing);
            body.Append(GapCell());
            ContentCell(body, d, second, logoRid, images, ref drawing);
            body.Append("</w:tr>");
        }
        body.Append("</w:tbl>");

        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, true))
        {
            Entry(zip, "[Content_Types].xml", ContentTypes());
            Entry(zip, "_rels/.rels", RootRels);
            Entry(zip, "word/_rels/document.xml.rels", DocumentRels(images));
            Entry(zip, "word/document.xml", Document(body.ToString()));
            Entry(zip, "word/fontTable.xml", FontTable);
            foreach (var (rid, bytes, ext) in images.ByKey.Values)
            {
                using var target = zip.CreateEntry($"word/media/{rid}.{ext}").Open();
                target.Write(bytes, 0, bytes.Length);
            }
        }
        return stream.ToArray();
    }

    private static void AppendCard(StringBuilder body, CardDocument d, CardItem card, string logoRid, Images images, ref int drawing)
    {
        var qrRid = images.Add("qr:" + card.QrText, () => DocumentService.QrPng(card.QrText));
        var header = d.Header;

        // Ancrages : QR, second logo et bande de filière sont posés à leur place exacte dans la carte.
        var color = card.Color.TrimStart('#').ToUpperInvariant();
        var bandRid = images.Add("band:" + color, () => SolidPng(color));
        body.Append("<w:p><w:pPr><w:spacing w:before=\"0\" w:after=\"0\" w:line=\"20\" w:lineRule=\"exact\"/></w:pPr>")
            .Append(Floating(qrRid, CardDesign.QrLeftMm, CardDesign.QrMarginMm, CardDesign.QrMm, CardDesign.QrMm, ++drawing, "QR de contrôle"))
            .Append(Floating(logoRid, CardDesign.BottomLogoLeftMm, CardDesign.BottomLogoTopMm, CardDesign.BottomLogoMm, CardDesign.BottomLogoMm, ++drawing, "Logo inférieur"))
            .Append(Floating(bandRid, 0, CardDesign.BandTopMm, StudentCardRules.CardWidthMm, CardDesign.BandMm, ++drawing, "Bande de filière"))
            .Append("</w:p>");
        body.Append(Spacer(CardDesign.HeaderTopMm - 0.35f));

        // Le texte de l'en-tête reste entre le logo et le QR de contrôle.
        var textTwip = Twip(CardDesign.HeaderTextMm);
        var logoTwip = Twip(CardDesign.LogoMm + CardDesign.HeaderGapMm);
        body.Append(TableStart([logoTwip, textTwip], Twip(CardDesign.HeaderLeftMm)));
        body.Append($"<w:tr><w:trPr><w:trHeight w:val=\"{Twip(CardDesign.HeaderHeightMm)}\" w:hRule=\"exact\"/></w:trPr>");
        body.Append($"<w:tc><w:tcPr><w:tcW w:w=\"{logoTwip}\" w:type=\"dxa\"/><w:vAlign w:val=\"center\"/></w:tcPr>")
            .Append(Picture(logoRid, CardDesign.LogoMm, CardDesign.LogoMm, ++drawing, "Logo de l'établissement", "left")).Append("</w:tc>");
        body.Append($"<w:tc><w:tcPr><w:tcW w:w=\"{textTwip}\" w:type=\"dxa\"/><w:vAlign w:val=\"center\"/></w:tcPr>");
        var name = CardDesign.SchoolName(header);
        var adminLines = CardDesign.AdministrativeLines(header);
        var contacts = CardDesign.Contacts(header);
        var headerScale = FitHeaderScale(name, adminLines, contacts);
        var nameHp = HeaderHalfPoints(CardDesign.SchoolNamePt(name) * headerScale);
        var adminHp = HeaderHalfPoints(CardDesign.AdministrationPt * headerScale);
        var contactHp = HeaderHalfPoints(CardDesign.ContactPt * headerScale);
        var nameAfter = headerScale >= 0.999f ? 10 : Math.Max(4, (int)Math.Round(10 * headerScale));
        var contactBefore = headerScale >= 0.999f ? 30 : Math.Max(10, (int)Math.Round(30 * headerScale));

        body.Append(Paragraph(name, SerifFont, nameHp, false, false, "left", CardDesign.HeaderInk,
            lineTwip: HeaderLineTwip(nameHp, headerScale), after: nameAfter));
        foreach (var line in adminLines)
            body.Append(Paragraph(line, SerifFont, adminHp, false, false, "left", CardDesign.HeaderInk,
                lineTwip: HeaderLineTwip(adminHp, headerScale)));
        for (var i = 0; i < contacts.Count; i++)
            body.Append(Paragraph(contacts[i], SmallFont, contactHp, false, false, "left", CardDesign.HeaderMuted,
                lineTwip: HeaderLineTwip(contactHp, headerScale), before: i == 0 ? contactBefore : 0, rule: i == 0));
        body.Append("</w:tc></w:tr></w:tbl>");

        // « Session 2026 » : grand, gras, souligné, centré.
        body.Append(Spacer(CardDesign.SessionTopMm - CardDesign.HeaderTopMm - CardDesign.HeaderHeightMm));
        const float sessionLineMm = 7.4f;
        body.Append(Paragraph(CardDesign.SessionTitle(d.Session), SansFont, HalfPoints(CardDesign.SessionPt), true, true, "center",
            CardDesign.SessionInk, lineTwip: Twip(sessionLineMm)));
        body.Append(Spacer(CardDesign.IdentityTopMm - CardDesign.SessionTopMm - sessionLineMm));

        // Identité : trois lignes de même corps, capitales espacées.
        var size = HalfPoints(CardDesign.IdentityPt(card));
        var tracking = (int)Math.Round(CardDesign.IdentityTracking * size * 10);
        foreach (var (label, value) in CardDesign.Identity(card))
            body.Append(Paragraph(label + " : " + value, SansFont, size, false, false, "left", CardDesign.IdentityInk,
                tracking: tracking, lineTwip: Twip(CardDesign.IdentityStepMm), indentTwip: Twip(CardDesign.IdentityLeftMm),
                rightIndentTwip: Twip(StudentCardRules.CardWidthMm - CardDesign.IdentityLeftMm - CardDesign.IdentityWidthMm)));
    }

    private static int HalfPoints(float points) => Math.Max(6, (int)Math.Round(points * 2));
    private static int HeaderHalfPoints(float points) => Math.Max(4, (int)Math.Round(points * 2));

    private static int HeaderLineTwip(int halfPoints, float scale) =>
        scale >= 0.999f ? Math.Max(halfPoints * 11, 90) : Math.Max(44, (int)Math.Round(halfPoints * 11.5f));

    private static float WordWidthMm(string text, float fontPt) =>
        CardDesign.Ems(text) * 1.05f * fontPt * CardDesign.PtToMm;

    private static int EstimateLineCount(string text, float fontPt, float maxWidthMm)
    {
        var words = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0) return 0;
        var lines = 1;
        var current = 0f;
        var space = WordWidthMm(" ", fontPt);
        foreach (var word in words)
        {
            var wordWidth = WordWidthMm(word, fontPt);
            if (current == 0f)
            {
                if (wordWidth > maxWidthMm)
                {
                    var wrapped = (int)Math.Ceiling(wordWidth / maxWidthMm);
                    lines += wrapped - 1;
                    current = wordWidth - (wrapped - 1) * maxWidthMm;
                }
                else current = wordWidth;
            }
            else if (current + space + wordWidth <= maxWidthMm)
            {
                current += space + wordWidth;
            }
            else
            {
                lines++;
                if (wordWidth > maxWidthMm)
                {
                    var wrapped = (int)Math.Ceiling(wordWidth / maxWidthMm);
                    lines += wrapped - 1;
                    current = wordWidth - (wrapped - 1) * maxWidthMm;
                }
                else current = wordWidth;
            }
        }
        return lines;
    }

    private static int EstimateHeaderHeightTwip(string name, IReadOnlyList<string> adminLines, IReadOnlyList<string> contacts, float scale)
    {
        var maxWidthMm = CardDesign.HeaderTextMm;
        var nameHp = HeaderHalfPoints(CardDesign.SchoolNamePt(name) * scale);
        var adminHp = HeaderHalfPoints(CardDesign.AdministrationPt * scale);
        var contactHp = HeaderHalfPoints(CardDesign.ContactPt * scale);
        var nameAfter = scale >= 0.999f ? 10 : Math.Max(4, (int)Math.Round(10 * scale));
        var contactBefore = scale >= 0.999f ? 30 : Math.Max(10, (int)Math.Round(30 * scale));
        var ruleOverhead = contacts.Count > 0 ? 15 : 0;

        var total = EstimateLineCount(name, nameHp / 2f, maxWidthMm) * HeaderLineTwip(nameHp, scale) + nameAfter;
        foreach (var line in adminLines)
            total += EstimateLineCount(line, adminHp / 2f, maxWidthMm) * HeaderLineTwip(adminHp, scale);
        if (contacts.Count > 0)
        {
            total += contactBefore + ruleOverhead;
            foreach (var line in contacts)
                total += EstimateLineCount(line, contactHp / 2f, maxWidthMm) * HeaderLineTwip(contactHp, scale);
        }
        return total;
    }

    private static float MaxUnbreakableWordMm(string name, IReadOnlyList<string> adminLines, IReadOnlyList<string> contacts, float scale)
    {
        var max = 0f;
        var sections = new (IEnumerable<string> Lines, float BasePt)[]
        {
            ([name], CardDesign.SchoolNamePt(name)),
            (adminLines, CardDesign.AdministrationPt),
            (contacts, CardDesign.ContactPt),
        };
        foreach (var (lines, basePt) in sections)
        {
            var pt = HeaderHalfPoints(basePt * scale) / 2f;
            foreach (var line in lines)
                foreach (var word in line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
                    max = Math.Max(max, WordWidthMm(word, pt));
        }
        return max;
    }

    private static bool HeaderFits(string name, IReadOnlyList<string> adminLines, IReadOnlyList<string> contacts, float scale) =>
        EstimateHeaderHeightTwip(name, adminLines, contacts, scale) <= Twip(CardDesign.HeaderHeightMm) &&
        MaxUnbreakableWordMm(name, adminLines, contacts, scale) <= CardDesign.HeaderTextMm;

    private static float FitHeaderScale(string name, IReadOnlyList<string> adminLines, IReadOnlyList<string> contacts)
    {
        if (HeaderFits(name, adminLines, contacts, 1f)) return 1f;
        const float minScale = 0.45f;
        if (!HeaderFits(name, adminLines, contacts, minScale)) return minScale;
        var low = minScale;
        var high = 1f;
        for (var i = 0; i < 12; i++)
        {
            var mid = (low + high) / 2f;
            if (HeaderFits(name, adminLines, contacts, mid)) low = mid;
            else high = mid;
        }
        return low;
    }

    private static string Spacer(float mm) =>
        $"<w:p><w:pPr><w:spacing w:before=\"0\" w:after=\"0\" w:line=\"{Math.Max(20, Twip(mm))}\" w:lineRule=\"exact\"/></w:pPr></w:p>";

    private static void ContentCell(StringBuilder body, CardDocument d, CardItem? card, string logoRid, Images images, ref int drawing)
    {
        body.Append($"<w:tc><w:tcPr><w:tcW w:w=\"{CardTwip}\" w:type=\"dxa\"/>{Sides(card is not null, top: true, bottom: true)}</w:tcPr>");
        if (card is null) body.Append(TinyParagraph);
        else AppendCard(body, d, card, logoRid, images, ref drawing);
        body.Append("</w:tc>");
    }

    private static string GapCell() => $"<w:tc><w:tcPr><w:tcW w:w=\"{GapTwip}\" w:type=\"dxa\"/></w:tcPr>{TinyParagraph}</w:tc>";

    private static string Grid() =>
        $"<w:tbl><w:tblPr><w:tblW w:w=\"{2 * CardTwip + GapTwip}\" w:type=\"dxa\"/><w:tblInd w:w=\"0\" w:type=\"dxa\"/><w:tblLayout w:type=\"fixed\"/>" +
        "<w:tblBorders><w:top w:val=\"nil\"/><w:left w:val=\"nil\"/><w:bottom w:val=\"nil\"/><w:right w:val=\"nil\"/><w:insideH w:val=\"nil\"/><w:insideV w:val=\"nil\"/></w:tblBorders>" +
        "<w:tblCellMar><w:left w:w=\"0\" w:type=\"dxa\"/><w:right w:w=\"0\" w:type=\"dxa\"/></w:tblCellMar></w:tblPr>" +
        $"<w:tblGrid><w:gridCol w:w=\"{CardTwip}\"/><w:gridCol w:w=\"{GapTwip}\"/><w:gridCol w:w=\"{CardTwip}\"/></w:tblGrid>";

    private static string GapRow() =>
        $"<w:tr><w:trPr><w:trHeight w:val=\"{RowGapTwip}\" w:hRule=\"exact\"/></w:trPr>" +
        $"<w:tc><w:tcPr><w:tcW w:w=\"{CardTwip}\" w:type=\"dxa\"/></w:tcPr><w:p/></w:tc>" +
        $"<w:tc><w:tcPr><w:tcW w:w=\"{GapTwip}\" w:type=\"dxa\"/></w:tcPr><w:p/></w:tc>" +
        $"<w:tc><w:tcPr><w:tcW w:w=\"{CardTwip}\" w:type=\"dxa\"/></w:tcPr><w:p/></w:tc></w:tr>";

    private static string TableStart(int[] widths, int indentTwip = 0)
    {
        var grid = string.Concat(widths.Select(w => $"<w:gridCol w:w=\"{w}\"/>"));
        return $"<w:tbl><w:tblPr><w:tblW w:w=\"{widths.Sum()}\" w:type=\"dxa\"/><w:tblInd w:w=\"{indentTwip}\" w:type=\"dxa\"/><w:tblLayout w:type=\"fixed\"/>" +
            "<w:tblBorders><w:top w:val=\"nil\"/><w:left w:val=\"nil\"/><w:bottom w:val=\"nil\"/><w:right w:val=\"nil\"/><w:insideH w:val=\"nil\"/><w:insideV w:val=\"nil\"/></w:tblBorders>" +
            "<w:tblCellMar><w:left w:w=\"0\" w:type=\"dxa\"/><w:right w:w=\"0\" w:type=\"dxa\"/></w:tblCellMar></w:tblPr>" +
            $"<w:tblGrid>{grid}</w:tblGrid>";
    }

    /// <summary>Cadre fin et gris sur les côtés et sur les bords indiqués. Une case vide n'a pas de cadre.</summary>
    private static string Sides(bool framed, bool top, bool bottom) =>
        $"<w:tcBorders>{Side("top", framed && top)}{Side("left", framed)}{Side("bottom", framed && bottom)}{Side("right", framed)}</w:tcBorders>";

    private static string Side(string side, bool on) =>
        on ? $"<w:{side} w:val=\"single\" w:sz=\"4\" w:color=\"AEB8C5\"/>" : $"<w:{side} w:val=\"nil\"/>";

    private static string Paragraph(string text, string font, int halfPoints, bool bold, bool underline, string align, string color,
        int tracking = 0, int lineTwip = 0, int indentTwip = 0, int after = 0, bool rule = false, int rightIndentTwip = 0, int before = -1)
    {
        var props = $"<w:rPr>{font}{(bold ? "<w:b/>" : string.Empty)}{(underline ? $"<w:u w:val=\"single\" w:color=\"{Hex(color)}\"/>" : string.Empty)}" +
            $"<w:color w:val=\"{Hex(color)}\"/>{(tracking > 0 ? $"<w:spacing w:val=\"{tracking}\"/>" : string.Empty)}<w:sz w:val=\"{halfPoints}\"/><w:szCs w:val=\"{halfPoints}\"/></w:rPr>";
        var line = lineTwip > 0 ? $"w:line=\"{lineTwip}\" w:lineRule=\"exact\"" : $"w:line=\"{Math.Max(halfPoints * 11, 90)}\" w:lineRule=\"exact\"";
        var border = rule ? $"<w:pBdr><w:top w:val=\"single\" w:sz=\"3\" w:space=\"1\" w:color=\"{Hex(CardDesign.HeaderMuted)}\"/></w:pBdr>" : string.Empty;
        var indent = indentTwip > 0 || rightIndentTwip > 0 ? $"<w:ind w:left=\"{indentTwip}\" w:right=\"{rightIndentTwip}\"/>" : string.Empty;
        var beforeTwip = before >= 0 ? before : rule ? 30 : 0;
        return $"<w:p><w:pPr>{border}<w:spacing w:before=\"{beforeTwip}\" w:after=\"{after}\" {line}/>{indent}<w:jc w:val=\"{align}\"/>{props}</w:pPr>" +
            $"<w:r>{props}<w:t xml:space=\"preserve\">{Esc(text)}</w:t></w:r></w:p>";
    }

    /// <summary>Image flottante posée à une position exacte de la carte (en millimètres depuis son coin supérieur gauche).</summary>
    private static string Floating(string rid, float xMm, float yMm, float widthMm, float heightMm, int id, string name)
    {
        var cx = (long)(widthMm * Emu);
        var cy = (long)(heightMm * Emu);
        return "<w:r><w:drawing>" +
            $"<wp:anchor distT=\"0\" distB=\"0\" distL=\"0\" distR=\"0\" simplePos=\"0\" relativeHeight=\"{251658240 + id}\" behindDoc=\"0\" locked=\"1\" layoutInCell=\"1\" allowOverlap=\"1\">" +
            "<wp:simplePos x=\"0\" y=\"0\"/>" +
            $"<wp:positionH relativeFrom=\"column\"><wp:posOffset>{(long)(xMm * Emu)}</wp:posOffset></wp:positionH>" +
            $"<wp:positionV relativeFrom=\"paragraph\"><wp:posOffset>{(long)(yMm * Emu)}</wp:posOffset></wp:positionV>" +
            $"<wp:extent cx=\"{cx}\" cy=\"{cy}\"/><wp:effectExtent l=\"0\" t=\"0\" r=\"0\" b=\"0\"/><wp:wrapNone/>" +
            $"<wp:docPr id=\"{id}\" name=\"{name}\"/><wp:cNvGraphicFramePr/>" +
            "<a:graphic><a:graphicData uri=\"http://schemas.openxmlformats.org/drawingml/2006/picture\">" +
            $"<pic:pic><pic:nvPicPr><pic:cNvPr id=\"{id}\" name=\"{name}.png\"/><pic:cNvPicPr/></pic:nvPicPr>" +
            $"<pic:blipFill><a:blip r:embed=\"{rid}\"/><a:stretch><a:fillRect/></a:stretch></pic:blipFill>" +
            $"<pic:spPr><a:xfrm><a:off x=\"0\" y=\"0\"/><a:ext cx=\"{cx}\" cy=\"{cy}\"/></a:xfrm><a:prstGeom prst=\"rect\"><a:avLst/></a:prstGeom></pic:spPr>" +
            "</pic:pic></a:graphicData></a:graphic></wp:anchor></w:drawing></w:r>";
    }

    /// <summary>Polices : Montserrat, remplacée par Century Gothic sur un poste qui ne l'a pas.</summary>
    private const string FontTable =
        "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
        "<w:fonts xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\">" +
        "<w:font w:name=\"Montserrat\"><w:altName w:val=\"Century Gothic\"/><w:family w:val=\"swiss\"/><w:pitch w:val=\"variable\"/></w:font>" +
        "<w:font w:name=\"Times New Roman\"><w:family w:val=\"roman\"/><w:pitch w:val=\"variable\"/></w:font>" +
        "<w:font w:name=\"Roboto\"><w:altName w:val=\"Arial\"/><w:family w:val=\"swiss\"/><w:pitch w:val=\"variable\"/></w:font>" +
        "</w:fonts>";

    /// <summary>Image en ligne de taille fixe, en millimètres.</summary>
    private static string Picture(string rid, double widthMm, double heightMm, int id, string name, string alignment = "center")
    {
        var cx = (long)(widthMm * Emu);
        var cy = (long)(heightMm * Emu);
        return $"<w:p><w:pPr><w:spacing w:before=\"0\" w:after=\"0\"/><w:jc w:val=\"{alignment}\"/></w:pPr><w:r><w:drawing>" +
            $"<wp:inline distT=\"0\" distB=\"0\" distL=\"0\" distR=\"0\"><wp:extent cx=\"{cx}\" cy=\"{cy}\"/>" +
            $"<wp:docPr id=\"{id}\" name=\"{name}\"/><a:graphic><a:graphicData uri=\"http://schemas.openxmlformats.org/drawingml/2006/picture\">" +
            $"<pic:pic><pic:nvPicPr><pic:cNvPr id=\"{id}\" name=\"{name}.png\"/><pic:cNvPicPr/></pic:nvPicPr>" +
            $"<pic:blipFill><a:blip r:embed=\"{rid}\"/><a:stretch><a:fillRect/></a:stretch></pic:blipFill>" +
            $"<pic:spPr><a:xfrm><a:off x=\"0\" y=\"0\"/><a:ext cx=\"{cx}\" cy=\"{cy}\"/></a:xfrm><a:prstGeom prst=\"rect\"><a:avLst/></a:prstGeom></pic:spPr>" +
            "</pic:pic></a:graphicData></a:graphic></wp:inline></w:drawing></w:r></w:p>";
    }

    private static bool IsSupportedImage(byte[] bytes) =>
        bytes.Length > 8 && ((bytes[0] == 0x89 && bytes[1] == 'P' && bytes[2] == 'N' && bytes[3] == 'G') || (bytes[0] == 0xFF && bytes[1] == 0xD8));

    /// <summary>Image PNG d'un pixel de la couleur donnée (RRGGBB), étirée pour dessiner la bande de filière.</summary>
    public static byte[] SolidPng(string rrggbb)
    {
        var rgb = Convert.FromHexString(rrggbb.Length == 6 ? rrggbb : "1D4ED8");
        using var png = new MemoryStream();
        png.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
        Chunk(png, "IHDR", [0, 0, 0, 1, 0, 0, 0, 1, 8, 2, 0, 0, 0]);
        using (var raw = new MemoryStream())
        {
            using (var z = new ZLibStream(raw, CompressionLevel.Optimal, leaveOpen: true))
                z.Write([0, rgb[0], rgb[1], rgb[2]]);
            Chunk(png, "IDAT", raw.ToArray());
        }
        Chunk(png, "IEND", []);
        return png.ToArray();
    }

    private static void Chunk(Stream png, string type, byte[] data)
    {
        var typeBytes = Encoding.ASCII.GetBytes(type);
        png.Write([(byte)(data.Length >> 24), (byte)(data.Length >> 16), (byte)(data.Length >> 8), (byte)data.Length]);
        png.Write(typeBytes);
        png.Write(data);
        var crc = Crc32([.. typeBytes, .. data]);
        png.Write([(byte)(crc >> 24), (byte)(crc >> 16), (byte)(crc >> 8), (byte)crc]);
    }

    private static uint Crc32(byte[] bytes)
    {
        var crc = 0xFFFFFFFFu;
        foreach (var b in bytes)
        {
            crc ^= b;
            for (var k = 0; k < 8; k++) crc = (crc & 1) != 0 ? 0xEDB88320u ^ (crc >> 1) : crc >> 1;
        }
        return ~crc;
    }

    private static string Document(string body) =>
        "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
        "<w:document xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\" " +
        "xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\" " +
        "xmlns:wp=\"http://schemas.openxmlformats.org/drawingml/2006/wordprocessingDrawing\" " +
        "xmlns:a=\"http://schemas.openxmlformats.org/drawingml/2006/main\" " +
        "xmlns:pic=\"http://schemas.openxmlformats.org/drawingml/2006/picture\"><w:body>" + body +
        "<w:sectPr><w:pgSz w:w=\"11906\" w:h=\"16838\"/><w:pgMar w:top=\"907\" w:right=\"907\" w:bottom=\"907\" w:left=\"907\" w:header=\"0\" w:footer=\"0\" w:gutter=\"0\"/></w:sectPr>" +
        "</w:body></w:document>";

    private static string ContentTypes() =>
        "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
        "<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\">" +
        "<Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/>" +
        "<Default Extension=\"xml\" ContentType=\"application/xml\"/>" +
        "<Default Extension=\"png\" ContentType=\"image/png\"/>" +
        "<Default Extension=\"jpg\" ContentType=\"image/jpeg\"/>" +
        "<Override PartName=\"/word/document.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml\"/>" +
        "<Override PartName=\"/word/fontTable.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.wordprocessingml.fontTable+xml\"/>" +
        "</Types>";

    private const string RootRels =
        "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
        "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">" +
        "<Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument\" Target=\"word/document.xml\"/>" +
        "</Relationships>";

    private static string DocumentRels(Images images)
    {
        var sb = new StringBuilder("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
            "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">" +
            "<Relationship Id=\"rFonts\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/fontTable\" Target=\"fontTable.xml\"/>");
        foreach (var (rid, _, ext) in images.ByKey.Values)
            sb.Append($"<Relationship Id=\"{rid}\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/image\" Target=\"media/{rid}.{ext}\"/>");
        return sb.Append("</Relationships>").ToString();
    }

    private static void Entry(ZipArchive zip, string name, string content)
    {
        var entry = zip.CreateEntry(name, CompressionLevel.Optimal);
        using var writer = new StreamWriter(entry.Open(), new UTF8Encoding(false));
        writer.Write(content);
    }

    private static string Esc(string? value)
    {
        if (string.IsNullOrEmpty(value)) return string.Empty;
        var sb = new StringBuilder(value.Length);
        for (var i = 0; i < value.Length; i++)
        {
            var ch = value[i];
            if (ch == '\r')
            {
                if (i + 1 < value.Length && value[i + 1] == '\n') i++;
                sb.Append(' ');
            }
            else if (ch is '\n' or '\t') sb.Append(' ');
            else if (ch >= 0x20 && ch != 0xFFFE && ch != 0xFFFF) sb.Append(ch);
        }
        return SecurityElement.Escape(sb.ToString()) ?? string.Empty;
    }
}
