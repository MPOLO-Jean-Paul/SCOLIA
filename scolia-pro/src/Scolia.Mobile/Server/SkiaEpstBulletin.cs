using System.Globalization;
using Scolia.Application.Dtos;
using Scolia.Infrastructure.Documents;

namespace Scolia.Mobile.Server;

/// <summary>Même formulaire et même découpage en feuillets que sur Windows.</summary>
public sealed partial class SkiaAcademicDocuments
{
    private const string BRule = "#111111";
    private const string BShade = "#D9D9D9";
    private const string BInk = "#000000";
    private const float BRow = 11.5f;

    public byte[] EpstBulletins(EpstBulletinPrintDto d) =>
        BuildBulletins(d.Pupils.Select(pupil => EpstBulletinLayout.For(d, pupil)));

    public static byte[] BuildBulletins(IEnumerable<EpstBulletinLayout> layouts) =>
        PdfFlow.Create(PdfFlow.A4Width, PdfFlow.A4Height, 28, f =>
        {
            var first = true;
            foreach (var layout in layouts)
            {
                var sheets = layout.PageRows();
                for (var i = 0; i < sheets.Count; i++)
                {
                    if (!first) NewPage(f);
                    first = false;
                    Bulletin(f, layout, sheets[i], i == sheets.Count - 1, i + 1, sheets.Count);
                }
            }
        });

    private static PdfStyle B(float size, bool bold = false, string color = BInk) => new(size, bold, false, color);

    /// <summary>Réduire uniquement lorsque la largeur ou la hauteur de la case l'exige.</summary>
    private static void CellText(PdfFlow f, string text, PdfStyle style, float x, float y, float w, float h, PdfAlign align = PdfAlign.Center)
    {
        if (text.Length == 0) return;
        var size = style.Size;
        var available = Math.Max(1, w - 2);
        while (size > 2.75f && PdfFlow.TextHeight(text, style with { Size = size }, available) > h - 1)
            size -= 0.25f;
        var s = style with { Size = size };
        var height = PdfFlow.TextHeight(text, s, available);
        f.DrawText(text, s, x + 1, y + Math.Max(0, (h - height) / 2), available, align);
    }

    private static void BoxRow(PdfFlow f, string label, string value, int minimum, float x, float y, float w, float labelW)
    {
        CellText(f, label, B(7, true), x, y, labelW, 12, PdfAlign.Left);
        var chars = EpstBulletinLayout.Boxes(value, minimum);
        var cw = (w - labelW) / chars.Count;
        for (var i = 0; i < chars.Count; i++)
        {
            var bx = x + labelW + i * cw;
            f.Stroke(bx, y, cw, 12, BRule, 0.55f);
            CellText(f, chars[i], B(7.5f, true), bx, y, cw, 12);
        }
    }

    private static void ItmBoxRow(PdfFlow f, string label, string value, int count, string field,
        float x, float y, float w, float labelW)
    {
        CellText(f, label, B(6.9f), x, y, labelW, 12, PdfAlign.Left);
        var chars = EpstBulletinLayout.ItmIdentityBoxes(value, count, field);
        var cw = (w - labelW) / chars.Count;
        for (var i = 0; i < chars.Count; i++)
        {
            var bx = x + labelW + i * cw;
            f.Stroke(bx, y, cw, 12, BRule, 0.55f);
            CellText(f, chars[i], B(7.5f), bx, y, cw, 12);
        }
    }

    private static void Bulletin(PdfFlow f, EpstBulletinLayout l, IReadOnlyList<BulletinRow> rows,
        bool last, int number, int count)
    {
        var x = f.Left;
        var w = f.ContentWidth;
        var y = f.Y;
        var startY = y;
        var fr = CultureInfo.GetCultureInfo("fr-FR");

        const float header = 64;
        f.Image(RdcBulletinEmblems.Flag, x + 5, y + 5, 83, 54);
        f.Image(RdcBulletinEmblems.Arms, x + w - 80, y + 5, 75, 54);
        if (l.IsItm)
        {
            CellText(f, "REPUBLIQUE DEMOCRATIQUE DU CONGO", B(10, true), x + 90, y + 6, w - 175, 13);
            CellText(f, l.Ministry, B(9, true), x + 90, y + 19, w - 175, 13);
            CellText(f, EpstBulletinLayout.ItmEducation, B(9, true), x + 90, y + 32, w - 175, 13);
            CellText(f, l.ItmProvinceLine ?? "", B(9, true), x + 90, y + 45, w - 175, 13);
            f.Stroke(x, y, w, header, BRule, 0.9f);
            y += header;
            const float identification = 82;
            var half = w / 2;
            f.Stroke(x, y, w, identification, BRule, 0.8f);
            f.Line(x + half, y, x + half, y + identification, BRule, 0.6f);
            void ItmFields(IReadOnlyList<(string Label, string Value)> fields, float fx)
            {
                var fy = y + 4;
                foreach (var (label, value) in fields)
                {
                    if (label == "N° PERMANENT")
                    {
                        ItmBoxRow(f, "N° PERMANENT :", value, EpstBulletinLayout.PermanentBoxes, "Numéro permanent",
                            fx + 4, fy, half - 12, 83);
                        fy += 12;
                        continue;
                    }
                    CellText(f, label, B(6.9f), fx + 4, fy, 76, 11.5f, PdfAlign.Left);
                    CellText(f, ":", B(7), fx + 80, fy, 7, 11.5f);
                    CellText(f, value, B(7.5f, label == "ÉLÈVE"), fx + 87, fy, half - 95, 11.5f, PdfAlign.Left);
                    fy += 11.5f;
                }
            }
            ItmFields(l.SchoolFields, x);
            ItmFields(l.PupilFields, x + half);
            ItmBoxRow(f, "CODE :", l.StudentCode, EpstBulletinLayout.ItmCodeBoxes, "Code anonyme", x + 4,
                y + 6 + l.SchoolFields.Count * 11.5f, half - 12, 42);
            y += identification;
        }
        else
        {
            CellText(f, "REPUBLIQUE DEMOCRATIQUE DU CONGO", B(10, true), x + 90, y + 7, w - 175, 16);
            CellText(f, l.Ministry.ToUpper(fr), B(8.3f), x + 90, y + 24, w - 175, 23);
            if (l.Division is { } division)
                CellText(f, division, B(7), x + 90, y + 47, w - 175, 12);
            f.Stroke(x, y, w, header, BRule, 0.9f);
            y += header;
            f.Stroke(x, y, w, 12, BRule, 0.8f);
            BoxRow(f, "N° ID interne", l.SchoolIdentifier, EpstBulletinLayout.IdentifierBoxes, x + 1, y, w - 2, 55);
            y += 12;

            var half = w / 2;
            const float identification = 70;
            f.Stroke(x, y, w, identification, BRule, 0.8f);
            var fy = y + 4;
            foreach (var (label, value) in l.SchoolFields)
            {
                CellText(f, label, B(6.9f), x + 4, fy, 76, 11.5f, PdfAlign.Left);
                CellText(f, ":", B(7), x + 80, fy, 7, 11.5f);
                f.Line(x + 87, fy + 11, x + half - 8, fy + 11, BRule, 0.35f);
                CellText(f, value, B(7.5f), x + 87, fy, half - 95, 11.5f, PdfAlign.Left);
                fy += 11.5f;
            }
            BoxRow(f, "CODE :", l.SchoolCode, EpstBulletinLayout.CodeBoxes, x + 4, fy + 2, half - 12, 42);
            var fields = l.PupilFields.ToDictionary(v => v.Label, v => v.Value);
            var px = x + half + 6;
            var pw = half - 12;
            CellText(f, "ELEVE : " + fields["ÉLÈVE"], B(7.5f), px, y + 4, pw * 2 / 3, 11.5f, PdfAlign.Left);
            CellText(f, "SEXE : " + fields["SEXE"], B(7.5f), px + pw * 2 / 3, y + 4, pw / 3, 11.5f, PdfAlign.Left);
            CellText(f, "NE(E) A : " + fields["NÉ(E) À"], B(7.5f), px, y + 15.5f, pw * 2 / 3, 11.5f, PdfAlign.Left);
            CellText(f, "LE : " + fields["LE"], B(7.5f), px + pw * 2 / 3, y + 15.5f, pw / 3, 11.5f, PdfAlign.Left);
            CellText(f, "CLASSE : " + fields["CLASSE"], B(7.5f), px, y + 27, pw, 11.5f, PdfAlign.Left);
            BoxRow(f, "N° PERM. :", l.PermanentNumber, EpstBulletinLayout.PermanentBoxes, px, y + 40, pw, 48);
            y += identification;
        }

        if (l.ContextNote is { } context)
        {
            f.Stroke(x, y, w, 13, BRule, 0.8f);
            CellText(f, context, B(7.5f), x, y, w, 13);
            y += 13;
        }
        const float titleHeight = 15;
        f.Stroke(x, y, w, titleHeight, BRule, 0.8f);
        CellText(f, l.Title, B(9, true), x, y, w * 1.3f / 2.3f, titleHeight);
        CellText(f, l.Subtitle, B(9, true), x + w * 1.3f / 2.3f, y, w / 2.3f, titleHeight);
        y += titleHeight;

        var total = l.Columns.Sum();
        var widths = l.Columns.Select(c => c / total * w).ToArray();
        var xs = new float[widths.Length + 1];
        xs[0] = x;
        for (var i = 0; i < widths.Length; i++) xs[i + 1] = xs[i] + widths[i];
        foreach (var h in l.Head)
        {
            var cx = xs[h.Column];
            var cw = xs[h.Column + h.ColumnSpan] - cx;
            var cy = y + h.Row * 12;
            var ch = h.RowSpan * 12;
            if (h.Black) f.Fill(cx, cy, cw, ch, BShade);
            f.Stroke(cx, cy, cw, ch, BRule, 0.6f);
            CellText(f, h.Text, B(h.Column == 0 ? 9f : 7f, true), cx, cy, cw, ch);
        }
        y += 36;
        var summaryCount = rows.Count(r => r.Kind == BulletinRowKind.Summary);
        var panelDrawn = false;
        foreach (var row in rows)
        {
            f.Stroke(xs[0], y, widths[0], BRow, BRule, 0.5f);
            CellText(f, row.Label, B(row.Kind == BulletinRowKind.Subject ? 7.5f : 7.4f, row.Kind != BulletinRowKind.Subject),
                xs[0] + 2, y, widths[0] - 4, BRow, PdfAlign.Left);
            if (row.MergedValue is { } merged)
            {
                f.Stroke(xs[1], y, w - widths[0], BRow, BRule, 0.5f);
                CellText(f, merged, B(7.5f, true), xs[1] + 2, y, w - widths[0] - 4, BRow, PdfAlign.Left);
                y += BRow;
                continue;
            }
            for (var i = 0; i < row.Cells.Count; i++)
            {
                if (l.HasRepechage && row.Kind == BulletinRowKind.Summary && i >= row.Cells.Count - 2)
                {
                    if (!panelDrawn)
                    {
                        panelDrawn = true;
                        var panelX = xs[i + 1];
                        var panelW = widths[i + 1] + widths[i + 2];
                        var panelH = BRow * summaryCount;
                        f.Stroke(panelX, y, panelW, panelH, BRule, 0.5f);
                        var dy = y + 1;
                        foreach (var (label, selected) in new[]
                        {
                            ("Passe (1)", l.Decision is "PASSE" or "PASSE APRÈS REPÊCHAGE"),
                            ("Double (1)", l.Decision == "DOUBLE"),
                            ("A échoué (1)", l.Decision?.StartsWith("A ÉCHOUÉ", StringComparison.Ordinal) == true),
                        })
                        {
                            var style = B(7.5f, selected);
                            CellText(f, label, style, panelX + 2, dy, panelW - 4, 10, PdfAlign.Left);
                            if (l.Decision is not null and not "REPÊCHAGE" && !selected)
                                f.Line(panelX + 3, dy + 5, panelX + 3 + PdfFlow.Measure(label, style), dy + 5, BRule, 0.6f);
                            dy += 10;
                        }
                        CellText(f, "Le ……/……/………", B(6.5f), panelX, dy, panelW, 10);
                        CellText(f, "Le Chef d'Établissement", B(7, true), panelX, dy + 13, panelW, 11);
                        CellText(f, "Sceau de l'école", B(6), panelX, y + panelH - 11, panelW, 10);
                    }
                    continue;
                }
                var cell = row.Cells[i];
                var cx = xs[i + 1];
                var cw = widths[i + 1];
                if (cell.Tone == BulletinTone.Blocked) f.Fill(cx, y, cw, BRow, BShade);
                f.Stroke(cx, y, cw, BRow, BRule, 0.5f);
                if (cell.Tone == BulletinTone.Diagonal)
                    f.Line(cx, y + BRow, cx + cw, y, BRule, 0.6f);
                else CellText(f, cell.Text, B(7.3f, cell.Bold), cx, y, cw, BRow);
            }
            y += BRow;
        }
        if (count > 1)
        {
            CellText(f, $"Feuillet {number} / {count}", B(7), x, y, w, 10, PdfAlign.Right);
            y += 10;
        }

        var footerTop = Math.Max(y + 4, f.Height - 28 - 136);
        var footerBottom = f.Height - 28;
        f.Stroke(x, y, w, footerBottom - y, BRule, 0.8f);
        if (last)
        {
            var ordered = l.HasRepechage ? l.Mentions.Skip(3).Concat(l.Mentions.Take(3)).ToList() : l.Mentions.ToList();
            var ly = footerTop;
            if (l.IsItm && l.AdditionalNote is { } note)
            {
                CellText(f, note, B(7.3f), x + 5, ly, w - 10, 30, PdfAlign.Left);
                ly += 30;
            }
            if (l.IsItm && l.VerificationUrl is { } url)
            {
                f.Image(DocumentService.QrPng(url), x + 5, ly, 40, 40, sharp: true);
                CellText(f, "Vérifier ce bulletin : " + url, B(7), x + 50, ly, w - 55, 40, PdfAlign.Left);
                ly += 40;
            }
            for (var i = 0; i < ordered.Count; i++)
            {
                var m = ordered[i];
                var caption = $"({i + 1}) {m.Text}";
                var st = B(7.3f);
                var lines = PdfFlow.Wrap(caption, st, w - 10);
                f.DrawText(caption, st, x + 5, ly, w - 10);
                if (m.Struck)
                {
                    var lh = PdfFlow.LineHeight(st);
                    for (var j = 0; j < lines.Count; j++)
                        f.Line(x + 5, ly + (j + 0.55f) * lh, x + 5 + PdfFlow.Measure(lines[j], st), ly + (j + 0.55f) * lh, BRule, 0.6f);
                }
                ly += lines.Count * PdfFlow.LineHeight(st);
            }
            if (l.Warning is { } warning)
                ly += f.DrawText(warning, B(7, true), x + 5, ly + 1, w - 10) + 1;
            var signatures = Math.Max(ly + 2, footerBottom - 64);
            CellText(f, "Signature de l'élève", B(7.2f, true), x + 4, signatures + 12, w / 3, 13);
            CellText(f, "Sceau de l'école", B(7), x + w / 3, signatures + 12, w / 3, 13);
            CellText(f, l.PlaceAndDate, B(7), x + w * 2 / 3, signatures, w / 3, 11);
            CellText(f, "Le Chef d'Établissement", B(9, true), x + w * 2 / 3, signatures + 12, w / 3, 12);
            CellText(f, "Noms et Signature", B(7), x + w * 2 / 3, signatures + 24, w / 3, 10);
            CellText(f, EpstBulletinLayout.Footnote, B(7), x + 5, footerBottom - 29, w - 10, 10, PdfAlign.Left);
            CellText(f, EpstBulletinLayout.Notice, B(7, true), x + 5, footerBottom - 19, w - 10, 10, PdfAlign.Left);
        }
        else CellText(f, "Suite des branches et synthèse sur le feuillet suivant.", B(7), x + 5, footerTop, w - 10, 15, PdfAlign.Left);
        CellText(f, l.SystemNote, B(6), x + 5, footerBottom - 9, w - 10, 9, PdfAlign.Left);
        f.Stroke(x, startY, w, footerBottom - startY, BRule, 0.9f);
        f.Y = footerBottom;
    }
}
