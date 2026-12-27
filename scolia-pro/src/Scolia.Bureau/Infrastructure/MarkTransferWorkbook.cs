using System.Globalization;
using System.IO.Compression;
using System.Xml;
using System.Xml.Linq;
using Scolia.Bureau.Api;
using Scolia.Domain.Deliberation;

namespace Scolia.Bureau.Infrastructure;

/// <summary>OOXML généré localement sur Windows/Android, sans serveur ni macro.
/// Le lecteur n'accepte que le contrat de transfert, jamais des formules/identités ajoutées.</summary>
internal static class MarkTransferWorkbook
{
    public const int MaxRows = 30000;
    private const int MaxBytes = 20 * 1024 * 1024;
    private const long MaxXml = 64L * 1024 * 1024;
    private static readonly XNamespace Ns = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private static readonly XNamespace Rel = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    private static readonly string[] Headers = ["Promotion", "Cours", "Code anonyme", "Nature", "Cote", "Maximum",
        "Année scolaire", "Promotion ID", "Cours ID", "Inscription ID", "Enseignant ID", "Version"];

    public static byte[] Write(MarkTransferRequest transfer)
    {
        EnsureMetadata(transfer);
        if (transfer.Rows.Select(r => (r.CourseId, r.EnrollmentId, r.Kind)).Distinct().Count() != transfer.Rows.Count)
            throw new InvalidDataException("Le transfert contient des cotes en double.");
        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            Put(zip, "[Content_Types].xml", """
                <Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types">
                  <Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/>
                  <Default Extension="xml" ContentType="application/xml"/>
                  <Override PartName="/xl/workbook.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml"/>
                  <Override PartName="/xl/worksheets/sheet1.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml"/>
                </Types>
                """);
            Put(zip, "_rels/.rels", """
                <Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">
                  <Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument" Target="xl/workbook.xml"/>
                </Relationships>
                """);
            Put(zip, "xl/workbook.xml", """
                <workbook xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main" xmlns:r="http://schemas.openxmlformats.org/officeDocument/2006/relationships">
                  <bookViews><workbookView/></bookViews>
                  <sheets><sheet name="Cotes" sheetId="1" r:id="rId1"/></sheets>
                </workbook>
                """);
            Put(zip, "xl/_rels/workbook.xml.rels", """
                <Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">
                  <Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet" Target="worksheets/sheet1.xml"/>
                </Relationships>
                """);
            using var entry = zip.CreateEntry("xl/worksheets/sheet1.xml").Open();
            using var xml = XmlWriter.Create(entry, new XmlWriterSettings { Encoding = new System.Text.UTF8Encoding(false) });
            xml.WriteStartDocument();
            xml.WriteStartElement("worksheet", Ns.NamespaceName);
            new XElement(Ns + "sheetViews", new XElement(Ns + "sheetView",
                new XAttribute("workbookViewId", 0), new XElement(Ns + "pane", new XAttribute("ySplit", 1),
                    new XAttribute("topLeftCell", "A2"), new XAttribute("activePane", "bottomLeft"), new XAttribute("state", "frozen")))).WriteTo(xml);
            var widths = new[] { 24, 34, 20, 13, 12, 12, 18, 38, 38, 38, 38, 10 };
            new XElement(Ns + "cols", widths.Select((width, index) => new XElement(Ns + "col",
                new XAttribute("min", index + 1), new XAttribute("max", index + 1), new XAttribute("width", width),
                new XAttribute("customWidth", 1)))).WriteTo(xml);
            xml.WriteStartElement("sheetData", Ns.NamespaceName);
            WriteRow(xml, 1, Headers, false);
            var rowNumber = 1;
            foreach (var row in transfer.Rows)
            {
                ValidateRow(row);
                WriteRow(xml, ++rowNumber, [row.Promotion, row.Course, row.Code, row.Kind,
                    row.Value.ToString(Inv), row.MaxScore.ToString(Inv), transfer.AcademicYear,
                    row.PromotionId.ToString("D"), row.CourseId.ToString("D"), row.EnrollmentId.ToString("D"),
                    transfer.TeacherId.ToString("D"), transfer.SchemaVersion.ToString(Inv)], true);
            }
            xml.WriteEndElement();
            new XElement(Ns + "autoFilter", new XAttribute("ref", $"A1:L{rowNumber}")).WriteTo(xml);
            xml.WriteEndElement();
            xml.WriteEndDocument();
        }
        return stream.ToArray();
    }

    private static void WriteRow(XmlWriter xml, int row, IReadOnlyList<string> values, bool numeric)
    {
        xml.WriteStartElement("row", Ns.NamespaceName);
        xml.WriteAttributeString("r", row.ToString(Inv));
        for (var i = 0; i < values.Count; i++)
        {
            var reference = ((char)('A' + i)).ToString() + row.ToString(Inv);
            var cell = new XElement(Ns + "c", new XAttribute("r", reference));
            if (numeric && i is 4 or 5 or 11)
                cell.Add(new XElement(Ns + "v", values[i]));
            else
            {
                cell.Add(new XAttribute("t", "inlineStr"));
                cell.Add(new XElement(Ns + "is", new XElement(Ns + "t", new XAttribute(XNamespace.Xml + "space", "preserve"), values[i])));
            }
            cell.WriteTo(xml);
        }
        xml.WriteEndElement();
    }

    public static MarkTransferRequest Read(byte[] data)
    {
        if (data.Length is 0 or > MaxBytes) throw new InvalidDataException("Le classeur est vide ou trop volumineux.");
        using var stream = new MemoryStream(data, writable: false);
        using var zip = new ZipArchive(stream, ZipArchiveMode.Read);
        if (zip.Entries.Count > 256 || zip.Entries.Any(e => e.FullName.Contains("externalLink", StringComparison.OrdinalIgnoreCase)
            || e.FullName.EndsWith("vbaProject.bin", StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException("Les macros et liens externes ne sont pas acceptés.");
        var workbook = Load(zip, "xl/workbook.xml", 256 * 1024);
        var sheets = workbook.Descendants(Ns + "sheet").ToArray();
        if (sheets.Length != 1 || (string?)sheets[0].Attribute("name") != "Cotes")
            throw new InvalidDataException("Le fichier doit contenir l'unique feuille Cotes du transfert SCOLIA.");
        var rels = Load(zip, "xl/_rels/workbook.xml.rels", 256 * 1024);
        var sheetRel = rels.Root?.Elements().SingleOrDefault(e => (string?)e.Attribute("Id") == (string?)sheets[0].Attribute(Rel + "id"));
        var target = (string?)sheetRel?.Attribute("Target");
        if (target is not ("worksheets/sheet1.xml" or "/xl/worksheets/sheet1.xml"))
            throw new InvalidDataException("La feuille de cotes ne correspond pas au classeur SCOLIA.");
        var strings = zip.GetEntry("xl/sharedStrings.xml") is null ? Array.Empty<string>() :
            Load(zip, "xl/sharedStrings.xml", MaxXml).Descendants(Ns + "si")
                .Select(item => string.Concat(item.Descendants(Ns + "t").Select(t => t.Value))).ToArray();
        var document = Load(zip, "xl/worksheets/sheet1.xml", MaxXml);
        if (document.Descendants(Ns + "f").Any())
            throw new InvalidDataException("Le transfert ne peut contenir de formule. Conservez les valeurs d'origine.");
        var rows = document.Root?.Element(Ns + "sheetData")?.Elements(Ns + "row").ToArray() ?? [];
        if (rows.Length < 2 || rows.Length > MaxRows + 1)
            throw new InvalidDataException("Le classeur ne contient aucune cote ou dépasse la limite de 30 000 cotes.");
        if (!Cells(rows[0], 1, strings).SequenceEqual(Headers, StringComparer.Ordinal))
            throw new InvalidDataException("Les colonnes du transfert ont été modifiées.");
        var parsed = new List<MarkTransferRow>(rows.Length - 1);
        string? year = null;
        Guid teacher = Guid.Empty;
        var keys = new HashSet<(Guid Course, Guid Enrollment, string Kind)>();
        for (var i = 1; i < rows.Length; i++)
        {
            var c = Cells(rows[i], i + 1, strings);
            if (c[11] != "1" || string.IsNullOrWhiteSpace(c[6]) || !Guid.TryParseExact(c[10], "D", out var owner) || owner == Guid.Empty)
                throw new InvalidDataException($"Ligne {i + 1} : métadonnées du transfert incorrectes.");
            year ??= c[6];
            if (teacher == Guid.Empty) teacher = owner;
            if (year != c[6] || teacher != owner)
                throw new InvalidDataException($"Ligne {i + 1} : année ou enseignant différent.");
            if (!Guid.TryParseExact(c[7], "D", out var promotion) || !Guid.TryParseExact(c[8], "D", out var course)
                || !Guid.TryParseExact(c[9], "D", out var enrollment)
                || !decimal.TryParse(c[4], NumberStyles.Float, Inv, out var value)
                || !decimal.TryParse(c[5], NumberStyles.Float, Inv, out var max))
                throw new InvalidDataException($"Ligne {i + 1} : code technique ou cote invalide.");
            var row = new MarkTransferRow(promotion, course, enrollment, c[2], c[3], value, max, c[0], c[1]);
            ValidateRow(row);
            if (!keys.Add((course, enrollment, row.Kind)))
                throw new InvalidDataException($"Ligne {i + 1} : doublon dans le classeur.");
            parsed.Add(row);
        }
        var request = new MarkTransferRequest(1, year!, teacher, parsed);
        EnsureMetadata(request);
        return request;
    }

    private static string[] Cells(XElement row, int number, string[] strings)
    {
        if ((string?)row.Attribute("r") != number.ToString(Inv))
            throw new InvalidDataException($"Ligne {number} : numérotation modifiée.");
        var cells = row.Elements(Ns + "c").ToArray();
        if (cells.Length != Headers.Length)
            throw new InvalidDataException($"Ligne {number} : colonnes manquantes ou supplémentaires.");
        var values = new string[Headers.Length];
        foreach (var cell in cells)
        {
            var reference = (string?)cell.Attribute("r");
            if (reference is null || reference.Length < 2 || reference[0] < 'A' || reference[0] > 'L'
                || reference[1..] != number.ToString(Inv))
                throw new InvalidDataException($"Ligne {number} : adresse de cellule incorrecte.");
            var i = reference[0] - 'A';
            if (values[i] is not null) throw new InvalidDataException($"Ligne {number} : cellule répétée.");
            var type = (string?)cell.Attribute("t");
            var numeric = number > 1 && i is 4 or 5 or 11;
            if (numeric && type is not (null or "n") || !numeric && type is not ("s" or "inlineStr"))
                throw new InvalidDataException($"Ligne {number} : type Excel incorrect (code anonyme doit rester du texte).");
            var value = cell.Element(Ns + "v")?.Value;
            values[i] = type switch
            {
                "inlineStr" => string.Concat(cell.Element(Ns + "is")?.Descendants(Ns + "t").Select(t => t.Value) ?? []),
                "s" when int.TryParse(value, NumberStyles.None, Inv, out var index) && index >= 0 && index < strings.Length => strings[index],
                null or "n" => value ?? string.Empty,
                _ => throw new InvalidDataException($"Ligne {number} : valeur Excel incorrecte.")
            };
        }
        if (values.Any(string.IsNullOrEmpty)) throw new InvalidDataException($"Ligne {number} : valeur vide.");
        return values;
    }

    internal static void ValidateRow(MarkTransferRow row)
    {
        if (row.PromotionId == Guid.Empty || row.CourseId == Guid.Empty || row.EnrollmentId == Guid.Empty
            || !AnonymousCodeRules.IsValid(row.Code) || AnonymousCodeRules.Normalize(row.Code) != row.Code
            || row.Kind is not ("S1" or "S2" or "Appui" or "Jury") || row.MaxScore <= 0 || row.Value < 0 || row.Value > row.MaxScore || decimal.Round(row.Value, 2) != row.Value
            || string.IsNullOrWhiteSpace(row.Promotion) || string.IsNullOrWhiteSpace(row.Course))
            throw new InvalidDataException("Une cote ne possède pas tous les identifiants, le code officiel ou un barème valide.");
    }

    private static void EnsureMetadata(MarkTransferRequest r)
    {
        if (r.SchemaVersion != 1 || r.TeacherId == Guid.Empty || string.IsNullOrWhiteSpace(r.AcademicYear)
            || r.AcademicYear.Length > 50 || r.Rows.Count is 0 or > MaxRows)
            throw new InvalidDataException("Le transfert doit contenir une année, un enseignant et entre 1 et 30 000 cotes.");
    }

    private static XDocument Load(ZipArchive zip, string name, long max)
    {
        var entry = zip.GetEntry(name) ?? throw new InvalidDataException("Classeur SCOLIA incomplet.");
        if (entry.Length > max) throw new InvalidDataException("Document Excel trop volumineux.");
        using var stream = entry.Open();
        using var xml = XmlReader.Create(stream, new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = max,
        });
        return XDocument.Load(xml);
    }

    private static void Put(ZipArchive zip, string path, string xml)
    {
        using var writer = new StreamWriter(zip.CreateEntry(path).Open(), new System.Text.UTF8Encoding(false));
        writer.Write(xml);
    }
}
