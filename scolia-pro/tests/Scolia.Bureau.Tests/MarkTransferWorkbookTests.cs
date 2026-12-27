using System.IO.Compression;
using System.Net.Http;
using System.Text.Json;
using System.Xml.Linq;
using Scolia.Bureau.Api;
using Scolia.Bureau.Infrastructure;
using Xunit;

namespace Scolia.Bureau.Tests;

public sealed class MarkTransferWorkbookTests
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private static TeacherCourseDto Course(Guid promotion, string name, string semester = "Annuel") =>
        new(promotion, name, new DeliberationCourseDto(Guid.NewGuid(), 1, "Soins infirmiers", semester,
            50m, null, 3, 0, 0, 0, false, false));

    private static MarkSheetDto Sheet(TeacherCourseDto assigned, string kind, params MarkRowDto[] rows) =>
        new(assigned.Course.Id, "1. Soins infirmiers", assigned.Course.Semester, assigned.Course.MaxScore,
            kind, true, false, true, rows);

    private static MarkRowDto Row(string code, decimal? value) =>
        new(Guid.NewGuid(), code, null, null, value, null, null, false);

    [Fact]
    public void Un_classeur_unique_conserve_les_codes_les_promotions_les_cours_et_zero_sans_lignes_vides()
    {
        var a = Course(Guid.NewGuid(), "INF1");
        var b = Course(Guid.NewGuid(), "INF2", "S2");
        var one = Row("000012", 0);
        var two = Row("A11B2C", 17.25m);
        var noGrade = Row("A22B3C", null);
        var rows = TeacherMarkTransfer.Graded(a, "S1", Sheet(a, "S1", one, noGrade))
            .Concat(TeacherMarkTransfer.Graded(b, "S2", Sheet(b, "S2", two))).ToArray();
        var teacher = Guid.NewGuid();
        var transfer = new MarkTransferRequest(1, "2026-2027", teacher, rows);
        var bytes = MarkTransferWorkbook.Write(transfer);
        var actual = MarkTransferWorkbook.Read(bytes);
        Assert.Equal(teacher, actual.TeacherId);
        Assert.Equal(transfer.AcademicYear, actual.AcademicYear);
        Assert.False(actual.Apply);
        Assert.Equal(rows, actual.Rows.ToArray());
        Assert.Equal(0m, actual.Rows[0].Value);
        Assert.Equal("000012", actual.Rows[0].Code);
        Assert.DoesNotContain(actual.Rows, r => r.EnrollmentId == noGrade.EnrollmentId);
        using var file = new ZipArchive(new MemoryStream(bytes));
        using var sheet = file.GetEntry("xl/worksheets/sheet1.xml")!.Open();
        var doc = XDocument.Load(sheet);
        XNamespace ns = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        Assert.Equal(3, doc.Descendants(ns + "row").Count());
        var zero = doc.Descendants(ns + "c").Single(c => (string?)c.Attribute("r") == "E2");
        Assert.Equal("0", zero.Element(ns + "v")!.Value);
        Assert.Equal("inlineStr", (string?)doc.Descendants(ns + "c").Single(c => (string?)c.Attribute("r") == "C2").Attribute("t"));
        // Un vrai lecteur Excel indépendant ouvre puis ré-enregistre le classeur (chaînes partagées).
        using var excel = new ClosedXML.Excel.XLWorkbook(new MemoryStream(bytes));
        Assert.Equal("000012", excel.Worksheet("Cotes").Cell(2, 3).GetString());
        Assert.Equal(0m, excel.Worksheet("Cotes").Cell(2, 5).GetValue<decimal>());
        using var savedAgain = new MemoryStream();
        excel.SaveAs(savedAgain);
        Assert.Equal(rows, MarkTransferWorkbook.Read(savedAgain.ToArray()).Rows.ToArray());
    }

    [Fact]
    public void La_cote_locale_projete_apres_redemarrage_figure_dans_le_classeur()
    {
        var directory = Path.Combine(Path.GetTempPath(), "scolia-transfer-" + Guid.NewGuid().ToString("N"));
        try
        {
            var address = new Uri("https://ecole-test.example:5080/");
            var store = new OfflineStore(address, directory) { User = "prof" };
            var course = Course(Guid.NewGuid(), "ACC2");
            var pupil = Row("P13W5R", null);
            var path = "api/deliberation/feuille" + ScoliaClient.Query(("coursId", course.Course.Id), ("nature", "Appui"), ("anonyme", "true"));
            var json = JsonSerializer.Serialize(Sheet(course, "Appui", pupil), JsonOptions);
            store.SavePage(path, json);
            store.Enqueue(new OutboxItem { User = "prof", Path = "api/deliberation/cotes-par-code", Method = "POST",
                Key = "transfer-test", Body = JsonSerializer.Serialize(new { courseId = course.Course.Id, kind = "Appui", code = pupil.Code, value = 8.75m }) });
            var reopened = new OfflineStore(address, directory) { User = "prof" };
            var restored = JsonSerializer.Deserialize<MarkSheetDto>(OfflineReplica.Project(path, reopened.ReadPage(path)!.Value.Json, reopened)!, JsonOptions)!;
            var rows = TeacherMarkTransfer.Graded(course, "Appui", restored).ToArray();
            TeacherMarkTransfer.RequirePendingIncluded(reopened.Outbox(), rows);
            var imported = MarkTransferWorkbook.Read(MarkTransferWorkbook.Write(new(1, "2026-2027", Guid.NewGuid(), rows)));
            Assert.Equal(8.75m, Assert.Single(imported.Rows).Value);
            Assert.Equal(10m, Assert.Single(imported.Rows).MaxScore);
            Assert.Single(reopened.Outbox()); // l'export ne valide ni n'efface le journal.
            Assert.Throws<InvalidDataException>(() => TeacherMarkTransfer.RequirePendingIncluded(reopened.Outbox(), []));
            Assert.False(ScoliaClient.Queueable(HttpMethod.Post, "api/deliberation/cotes/transfert"));
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }
    }

    [Fact]
    public void Une_feuille_nominative_un_code_absent_ou_un_doublon_ne_peuvent_pas_etre_exportes()
    {
        var a = Course(Guid.NewGuid(), "INF1");
        var r = Row("A11B2C", 12);
        Assert.Throws<InvalidDataException>(() => TeacherMarkTransfer.Graded(a, "S1", Sheet(a, "S1", r with { FullName = "Nom fictif" })).ToArray());
        Assert.Throws<InvalidDataException>(() => TeacherMarkTransfer.Graded(a, "S1", Sheet(a, "S1", r with { Code = null })).ToArray());
        Assert.Throws<InvalidDataException>(() => TeacherMarkTransfer.Graded(a, "S1", Sheet(a, "S1", r, r)).ToArray());
        Assert.Throws<InvalidDataException>(() => TeacherMarkTransfer.Graded(a, "S1", Sheet(a, "S2", r)).ToArray());
        var grade = TeacherMarkTransfer.Graded(a, "S1", Sheet(a, "S1", r)).Single();
        Assert.Throws<InvalidDataException>(() => MarkTransferWorkbook.Write(new(1, "2026-2027", Guid.NewGuid(), [grade, grade])));
    }

    [Fact]
    public void Une_formule_ou_cellule_de_cote_absente_ne_devient_jamais_zero()
    {
        var a = Course(Guid.NewGuid(), "INF1");
        var row = TeacherMarkTransfer.Graded(a, "S1", Sheet(a, "S1", Row("P13W5R", 9))).Single();
        var bytes = MarkTransferWorkbook.Write(new(1, "2026-2027", Guid.NewGuid(), [row]));
        foreach (var formula in new[] { false, true })
        {
            using var stream = new MemoryStream();
            stream.Write(bytes); stream.Position = 0;
            using (var zip = new ZipArchive(stream, ZipArchiveMode.Update, true))
            {
                var entry = zip.GetEntry("xl/worksheets/sheet1.xml")!;
                XDocument xml;
                using (var read = entry.Open()) xml = XDocument.Load(read);
                XNamespace ns = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
                var cell = xml.Descendants(ns + "c").Single(c => (string?)c.Attribute("r") == "E2");
                if (formula) cell.Add(new XElement(ns + "f", "1+8"));
                else cell.Remove();
                entry.Delete();
                using var output = zip.CreateEntry("xl/worksheets/sheet1.xml").Open();
                xml.Save(output);
            }
            Assert.Throws<InvalidDataException>(() => MarkTransferWorkbook.Read(stream.ToArray()));
        }
    }
}
