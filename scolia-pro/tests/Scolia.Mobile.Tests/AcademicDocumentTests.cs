using System.Text;
using Scolia.Application.Dtos;
using Scolia.Application.Abstractions;
using Scolia.Domain.Common;
using Scolia.Infrastructure.Documents;
using Scolia.Mobile.Server;

namespace Scolia.Mobile.Tests;

/// <summary>
/// Bulletins EPST, procès-verbaux et relevés LMD du téléphone serveur : PDF valides, une page par élève ou étudiant.
/// Avec SCOLIA_PDF_DIR, chaque document est écrit par le téléphone et par l'ordinateur pour les comparer.
/// </summary>
public sealed class AcademicDocumentTests
{
    private readonly SkiaAcademicDocuments phone = new();
    private readonly AcademicDocumentService desktop = new();

    private static int Pages(byte[] pdf) =>
        System.Text.RegularExpressions.Regex.Count(Encoding.Latin1.GetString(pdf), @"/Type\s*/Page[^s]");

    private static void Check(string name, byte[] pdf, int pages, Func<byte[]> desktop)
    {
        Assert.StartsWith("%PDF", Encoding.ASCII.GetString(pdf, 0, 4));
        Assert.Equal(pages, Pages(pdf));
        if (Environment.GetEnvironmentVariable("SCOLIA_PDF_DIR") is not { Length: > 0 } dir) return;
        Directory.CreateDirectory(dir);
        File.WriteAllBytes(Path.Combine(dir, $"{name}-telephone.pdf"), pdf);
        File.WriteAllBytes(Path.Combine(dir, $"{name}-ordinateur.pdf"), desktop());
    }

    /// <summary>Classe du primaire (trois trimestres) ou du secondaire (deux semestres, repêchage).</summary>
    private static EpstBulletinPrintDto Bulletins(bool secondary = false, int? subjectCount = null)
    {
        var periods = new List<EpstPeriodColumnDto>();
        var terms = new List<EpstTermColumnDto>();
        var termCount = secondary ? 2 : 3;
        for (var t = 1; t <= termCount; t++)
        {
            var codes = new[] { $"P{2 * t - 1}", $"P{2 * t}", $"EX{t}" };
            terms.Add(new($"{(secondary ? "S" : "T")}{t}", codes));
            periods.AddRange(codes.Select(c => new EpstPeriodColumnDto(Guid.NewGuid(), c, $"T{t}", c.StartsWith("EX"))));
        }
        var subjects = secondary
            ? new[]
            {
                new EpstSubjectColumnDto(Guid.NewGuid(), "REL", "Religion", 10), new EpstSubjectColumnDto(Guid.NewGuid(), "ECM", "Éducation civique et morale", 10),
                new EpstSubjectColumnDto(Guid.NewGuid(), "ANG", "Anglais", 20), new EpstSubjectColumnDto(Guid.NewGuid(), "HIS", "Histoire", 20),
                new EpstSubjectColumnDto(Guid.NewGuid(), "FR", "Français", 40), new EpstSubjectColumnDto(Guid.NewGuid(), "MATH", "Mathématiques", 50),
            }
            : new[] { new EpstSubjectColumnDto(Guid.NewGuid(), "FR", "Français", 20), new EpstSubjectColumnDto(Guid.NewGuid(), "CALC", "Calcul", 10) };
        if (subjectCount is { } size)
            subjects = Enumerable.Range(1, size).Select(i => new EpstSubjectColumnDto(Guid.NewGuid(), $"B{i:00}",
                $"Branche {i:00} — intitulé pédagogique de démonstration", new decimal[] { 10, 20, 40, 50, 100 }[(i - 1) % 5])).ToArray();
        EpstPupilResultDto Pupil(string name, decimal fraction, int rank)
        {
            var lines = subjects.Select(s =>
            {
                var cells = periods.Select(p => new EpstCellDto(s.PeriodMax * (p.IsExam ? 2 : 1) * fraction, s.PeriodMax * (p.IsExam ? 2 : 1))).ToList();
                var termCells = terms.Select((_, i) => new EpstCellDto(cells.Skip(i * 3).Take(3).Sum(c => c.Points), cells.Skip(i * 3).Take(3).Sum(c => c.Max))).ToList();
                return new EpstSubjectLineDto(s.Id, s.Code, s.Name, cells, termCells, cells.Sum(c => c.Points), cells.Sum(c => c.Max), fraction * 100, fraction < 0.5m);
            }).ToList();
            var periodTotals = periods.Select((_, i) => new EpstCellDto(lines.Sum(l => l.Periods[i].Points), lines.Sum(l => l.Periods[i].Max))).ToList();
            var termTotals = terms.Select((_, i) => new EpstCellDto(lines.Sum(l => l.Terms[i].Points), lines.Sum(l => l.Terms[i].Max))).ToList();
            return new EpstPupilResultDto(Guid.NewGuid(), Guid.NewGuid(), "EP0" + rank, name, lines, periodTotals, termTotals,
                lines.Sum(l => l.Total), lines.Sum(l => l.Max), fraction * 100, 0, lines.Count(l => l.Failed), rank,
                terms.Select(_ => (int?)rank).ToList(),
                periods.Where(p => !p.IsExam).Select(p => new EpstConductCellDto(p.Id, p.Code, "TB", "E")).ToList(), rank == 1 ? "Passe" : "Double");
        }
        var pupils = new[] { Pupil("MUKENDI KABEYA Grâce", 0.8m, 1), Pupil("ILUNGA MWEMA Daniel", 0.4m, 2) };
        var results = new EpstClassResultsDto(Guid.NewGuid(), secondary ? "3e humanités scientifiques" : "5e primaire A",
            secondary ? "Secondaire" : "Primaire", secondary ? "Secondaire" : "Primaire", "2026-2027", true, 50, 50, 2,
            terms, periods, subjects, pupils, "Secrétariat", DateTime.UtcNow, "Cloturee");
        var details = new[]
        {
            new EpstBulletinPupilInfoDto(pupils[0].EnrollmentId, "F", "Kinshasa", new DateOnly(2014, 3, 12), "0123456789", "Passe", [], [], "INF001"),
            secondary
                ? new EpstBulletinPupilInfoDto(pupils[1].EnrollmentId, "M", "Matadi", new DateOnly(2009, 7, 2), null, "Repechage",
                    ["Mathématiques"], [new EpstRepechageScoreDto(subjects[^1].Id, 62.5m)], "INF002")
                : new EpstBulletinPupilInfoDto(pupils[1].EnrollmentId, "M", "Matadi", new DateOnly(2014, 7, 2), null, "Redouble", [], []),
        };
        return new EpstBulletinPrintDto(secondary ? "Institut Les Flamboyants" : "EP Les Flamboyants", "Avenue de la Paix 12", "Kinshasa",
            null, "Kinshasa-Lukunga", null, results, pupils, "Kinshasa", "Lingwala", "1012345", details, new DateOnly(2027, 7, 2));
    }

    [Fact]
    public void Bulletin_layout_follows_the_official_model()
    {
        var d = Bulletins(secondary: true);
        var passed = EpstBulletinLayout.For(d, d.Pupils[0]);
        var repechage = EpstBulletinLayout.For(d, d.Pupils[1]);

        // Branches regroupées par maxima croissants, chaque groupe précédé de sa ligne MAXIMA.
        var labels = passed.Rows.Select(r => r.Label).ToList();
        Assert.Equal(["MAXIMA", "RELIGION", "ÉDUCATION CIVIQUE ET MORALE", "MAXIMA", "ANGLAIS", "HISTOIRE",
            "MAXIMA", "FRANÇAIS", "MAXIMA", "MATHÉMATIQUES", "MAXIMA GÉNÉRAUX", "TOTAUX", "POURCENTAGE",
            "PLACE / NOMBRE D'ÉLÈVES", "APPLICATION", "CONDUITE", "SIGNATURE DU RESPONSABLE"], labels);
        Assert.Contains(passed.Head, h => h.Text == "PREMIER SEMESTRE");
        Assert.Contains(passed.Head, h => h.Text == "SECOND SEMESTRE");
        Assert.Contains(passed.Head, h => h.Text == "EXAMEN DE REPÊCHAGE");
        Assert.Contains(passed.Head, h => h.Text == "1re P");
        Assert.Contains(passed.Head, h => h.Text == "T.G.");
        Assert.Equal(["10", "10", "20", "40", "10", "10", "20", "40", "80"],
            passed.Rows[0].Cells.Take(9).Select(c => c.Text));

        // Mentions : seule la décision retenue reste lisible, les autres sont biffées.
        Assert.False(passed.Mentions[0].Struck);
        Assert.All(passed.Mentions.Skip(1), m => Assert.True(m.Struck));
        Assert.Equal("PASSE", passed.Decision);
        Assert.Contains(repechage.Mentions, m => !m.Struck && m.Text.Contains("repêchage en : Mathématiques"));
        Assert.Equal("62,5", repechage.Rows.First(r => r.Label == "MATHÉMATIQUES").Cells[^2].Text);
        Assert.Equal("1012345", passed.SchoolCode);
        Assert.Equal(10, EpstBulletinLayout.Boxes(passed.SchoolCode, EpstBulletinLayout.CodeBoxes).Count);
        Assert.Equal(14, EpstBulletinLayout.Boxes(passed.PermanentNumber, EpstBulletinLayout.PermanentBoxes).Count);
        Assert.Equal("INF001", passed.SchoolIdentifier);
        Assert.Equal("", repechage.PermanentNumber);
        Assert.Equal("INF002", repechage.SchoolIdentifier);
        Assert.Equal(100f, passed.Columns.Sum(), 2);
        Assert.Contains(passed.Rows.Single(row => row.Label == "PLACE / NOMBRE D'ÉLÈVES").Cells, cell => cell.Tone == BulletinTone.Diagonal);
        Assert.Contains(("N° PERM.", "0123456789"), passed.PupilFields.Select(f => (f.Label, f.Value)).Append(("N° PERM.", passed.PermanentNumber)));

        // Primaire : trois trimestres, pas de colonne de repêchage.
        var primary = Bulletins();
        var layout = EpstBulletinLayout.For(primary, primary.Pupils[1]);
        Assert.Contains(layout.Head, h => h.Text == "3e TRIMESTRE");
        Assert.DoesNotContain(layout.Head, h => h.Text == "EXAMEN DE REPÊCHAGE");
        Assert.Equal("DOUBLE", layout.Decision);
        Assert.False(layout.Mentions.Single(m => m.Text.StartsWith("L'élève double", StringComparison.Ordinal)).Struck);
    }

    private static LmdTranscriptPrintDto Transcript(string stage)
    {
        LmdStudentLineDto Student(string name, decimal mark, int rank, string? decision)
        {
            var ec = new[] { new LmdEcLineDto(Guid.NewGuid(), "A1", "Analyse", 30, mark, 1, "D"), new LmdEcLineDto(Guid.NewGuid(), "A2", "Algèbre", 30, mark - 1, 1, "E") };
            var units = new List<LmdUeLineDto>
            {
                new(Guid.NewGuid(), "MAT101", "Mathématiques", "S1", 30, mark - 0.5m, mark >= 10.5m, false, ec),
                new(Guid.NewGuid(), "INF102", "Programmation", "S2", 30, mark, mark >= 10, false,
                    [new LmdEcLineDto(Guid.NewGuid(), "P1", "Programmation", 30, mark, 2, "D")]),
            };
            var s1 = new LmdSemesterLineDto("S1", mark - 0.5m, mark >= 10.5m ? 30 : 0, 30, true);
            var s2 = new LmdSemesterLineDto("S2", mark, mark >= 10 ? 30 : 0, 30, true);
            return new LmdStudentLineDto(Guid.NewGuid(), Guid.NewGuid(), "GL00" + rank, name, s1, s2, mark - 0.25m,
                s1.CreditsAcquired + s2.CreditsAcquired, 60, true, rank, "Admis", null, null, decision, units);
        }
        var students = new[] { Student("MUKENDI KABEYA Grâce", 14, 1, "Admis"), Student("ILUNGA MWEMA Daniel", 10.2m, 2, "Admis avec dettes") };
        var promotion = new LmdPromotionResultsDto(Guid.NewGuid(), "Génie logiciel L1", "L1", "Génie logiciel", "2026-2027", stage, "Cloturee",
            20, 10, 15, "Secrétariat", DateTime.UtcNow, "Secrétariat", DateTime.UtcNow, "Secrétariat", DateTime.UtcNow, students);
        return new LmdTranscriptPrintDto("Université Lumière", "Route Kasapa", "Lubumbashi", null, "$", promotion, students);
    }

    [Fact]
    public void Primary_bulletins_print_one_page_per_pupil()
    {
        var d = Bulletins();
        Check("epst-bulletins", phone.EpstBulletins(d), 2, () => desktop.EpstBulletins(d));
    }

    [Fact]
    public void Secondary_bulletins_print_one_page_per_pupil()
    {
        var d = Bulletins(secondary: true);
        Check("epst-bulletins-secondaire", phone.EpstBulletins(d), 2, () => desktop.EpstBulletins(d));
    }

    [Theory]
    [InlineData(23)]
    [InlineData(60)]
    public void Modele_rdc_branches_nombreuses_sans_perte_sur_les_deux_moteurs(int count)
    {
        var d = Bulletins(secondary: true, subjectCount: count);
        var layout = EpstBulletinLayout.For(d, d.Pupils[0]);
        var sheets = layout.PageRows();
        Assert.Equal(count, sheets.SelectMany(sheet => sheet).Count(row => row.Kind == BulletinRowKind.Subject));
        Assert.Single(sheets, sheet => sheet.Any(row => row.Kind == BulletinRowKind.Summary));
        Assert.All(sheets, sheet => Assert.InRange(sheet.Count, 1, 38));
        if (count == 23) Assert.Single(sheets);
        else Assert.True(sheets.Count >= 2);
        var computerPdf = desktop.EpstBulletins(d);
        var phonePdf = phone.EpstBulletins(d);
        Assert.Equal(sheets.Count * d.Pupils.Count, Pages(computerPdf));
        Check($"bulletin-rdc-{count}-branches", phonePdf, sheets.Count * d.Pupils.Count, () => computerPdf);
        Assert.True(RdcBulletinEmblems.Flag.Length > 1000);
        Assert.True(RdcBulletinEmblems.Arms.Length > 1000);
    }

    [Fact]
    public void Bulletins_itm_gardent_les_cotes_et_verification_un_eleve_par_page()
    {
        var school = new SchoolHeader("Institut démonstration", null, null, null, null, null, "FC", null);
        var identity = new BulletinIdentification("MINISTÈRE CONFIGURÉ", null, "Haut-Katanga", "Lubumbashi", "Kampemba",
            "TEST-001", "INF001", "ÉLÈVE DE DÉMONSTRATION", "F", "Lubumbashi", new DateOnly(2008, 1, 1),
            null, "A12B3C", "INF1", "2026-2027", "Semestre 1", false, "INFIRMIÈRE");
        var report = new ReportDocument(school, "Bulletin de délibération", null, [("Pourcentage", "75 %"), ("Décision", "Passe")],
            [new ReportSection("Cours", ["N°", "Cours", "Maxima", "Cote", "Appui", "Points retenus", "Observation"],
                [["1", "Anatomie", "100", "70", "+5", "75", "Réussi"]], ["", "Total", "100", "", "", "75", ""])],
            "Total 75/100. Code de vérification : TEST-DEMO", OnePage: true,
            VerificationUrl: "https://demonstration.example/verifier/TEST-DEMO", Bulletin: identity);
        var layout = EpstBulletinLayout.ForItm(report);
        Assert.True(layout.IsItm);
        Assert.False(layout.HasRepechage);
        Assert.Equal("A12B3C", layout.StudentCode);
        Assert.Equal("TEST-001", layout.SchoolCode);
        Assert.Equal("INF001", layout.SchoolIdentifier);
        Assert.Equal("MINISTERE DE LA SANTE PUBLIQUE", layout.Ministry);
        Assert.Equal("PROVINCE DU HAUT-KATANGA", layout.ItmProvinceLine);
        Assert.Equal("PROVINCE DU HAUT-KATANGA", EpstBulletinLayout.ForItm(report with { Bulletin = identity with { Province = null } }).ItmProvinceLine);
        Assert.Equal("PROVINCE : LUALABA", EpstBulletinLayout.ForItm(report with { Bulletin = identity with { Province = "Lualaba" } }).ItmProvinceLine);
        Assert.Contains(("SECTION", "INFIRMIÈRE"), layout.SchoolFields);
        Assert.Contains(("MATRICULE", "INF001"), layout.PupilFields);
        Assert.Equal("", layout.PermanentNumber);
        Assert.Equal("", EpstBulletinLayout.ForItm(report with
        {
            Bulletin = identity with { AnonymousCode = "À ATTRIBUER" }
        }).StudentCode);
        Assert.Equal(new[] { "A", "1", "2", "B", "3", "C" },
            EpstBulletinLayout.ItmIdentityBoxes(layout.StudentCode, EpstBulletinLayout.ItmCodeBoxes, "Code anonyme"));
        var emptyPermanent = EpstBulletinLayout.ItmIdentityBoxes(layout.PermanentNumber, EpstBulletinLayout.PermanentBoxes, "Numéro permanent");
        Assert.Equal(14, emptyPermanent.Count);
        Assert.All(emptyPermanent, value => Assert.Empty(value));
        Assert.Contains(layout.Rows.Single(r => r.Kind == BulletinRowKind.Subject).Cells, cell => cell.Text == "+5");
        Assert.Contains(layout.Rows.Single(r => r.Kind == BulletinRowKind.Subject).Cells, cell => cell.Text == "75");
        Assert.Equal(report.VerificationUrl, layout.VerificationUrl);
        const string permanent = "00123456789012";
        var other = report with { Bulletin = identity with { SchoolIdentifier = "INF002",
            StudentName = "ÉLÈVE SYNTHÉTIQUE AU NOM LONG TRÈS ACCENTUÉ", AnonymousCode = "H4J5K6", PermanentNumber = permanent } };
        var otherLayout = EpstBulletinLayout.ForItm(other);
        var permanentCells = EpstBulletinLayout.ItmIdentityBoxes(otherLayout.PermanentNumber, EpstBulletinLayout.PermanentBoxes, "Numéro permanent");
        Assert.Equal(14, permanentCells.Count);
        Assert.Equal(permanent, string.Concat(permanentCells));
        Assert.Equal("0", permanentCells[0]);
        Assert.Equal(new[] { "1", "2", "", "", "", "" },
            EpstBulletinLayout.ItmIdentityBoxes("12", EpstBulletinLayout.ItmCodeBoxes, "Code anonyme"));

        var blank = report with { Bulletin = identity with { City = null, Province = null, Division = null,
            Commune = null, Section = null, SchoolCode = null, SchoolIdentifier = null, Sex = null,
            BirthPlace = null, BirthDate = null, StudentName = "ÉLÈVE SYNTHÉTIQUE SANS IDENTIFIANTS",
            AnonymousCode = "À ATTRIBUER", PermanentNumber = null } };
        var blankLayout = EpstBulletinLayout.ForItm(blank);
        Assert.Contains(("DPS", ""), blankLayout.SchoolFields);
        Assert.Contains(("COMM./TERRITOIRE", ""), blankLayout.SchoolFields);
        Assert.Contains(("SECTION", ""), blankLayout.SchoolFields);
        Assert.Contains(("CODE ÉCOLE", ""), blankLayout.SchoolFields);
        Assert.Contains(("SEXE", ""), blankLayout.PupilFields);
        Assert.Contains(("MATRICULE", ""), blankLayout.PupilFields);
        Assert.Contains(("NÉ(E) À", ""), blankLayout.PupilFields);
        Assert.Contains(("N° PERMANENT", ""), blankLayout.PupilFields);
        var emptyCode = EpstBulletinLayout.ItmIdentityBoxes(blankLayout.StudentCode, EpstBulletinLayout.ItmCodeBoxes, "Code anonyme");
        Assert.Equal(6, emptyCode.Count);
        Assert.All(emptyCode, value => Assert.Empty(value));

        foreach (var invalid in new[] { identity with { AnonymousCode = "ABCDEFG" },
            identity with { PermanentNumber = "001234567890123" }, identity with { AnonymousCode = "AB CD" } })
        {
            var invalidReport = report with { Bulletin = invalid };
            Assert.Equal("bulletin_identifiant_invalide",
                Assert.Throws<DomainException>(() => EpstBulletinLayout.ForItm(invalidReport)).Code);
            Assert.Throws<DomainException>(() => new DocumentService().Report(invalidReport));
            Assert.Throws<DomainException>(() => new SkiaDocumentService().Report(invalidReport));
        }

        var reports = new[] { report, other, blank };
        var computer = new DocumentService().Reports(reports);
        var mobile = new SkiaDocumentService().Reports(reports);
        Assert.Equal(3, Pages(computer));
        Check("bulletins-itm-deliberation", mobile, 3, () => computer);
        var card = new ReportCardDocument(school, identity.StudentName, identity.AnonymousCode, identity.Promotion,
            identity.AcademicYear, [("Anatomie", 2m, 14m, 20m)], 14m, 1, 2, "Passe", identity with { Provisional = true });
        var plain = EpstBulletinLayout.ForItm(card);
        Assert.Contains(plain.Rows.Single(row => row.Kind == BulletinRowKind.Subject).Cells, cell => cell.Text == "28,00");
        Assert.Contains("PROVISOIRE", plain.ContextNote);
        var cardPdf = new DocumentService().ReportCard(card);
        Assert.Equal(1, Pages(cardPdf));
        Check("bulletin-itm-notes", new SkiaDocumentService().ReportCard(card), 1, () => cardPdf);
    }

    [Fact]
    public void Primary_minutes_and_palmares_print_on_the_phone()
    {
        var pupils = new[]
        {
            new EpstDecisionDto(Guid.NewGuid(), "EP01", "MUKENDI KABEYA Grâce", 80, 1, 0, 0, "Passe", null, null, "Passe", "Passe", "Passe", []),
            new EpstDecisionDto(Guid.NewGuid(), "EP02", "ILUNGA MWEMA Daniel", 40, 2, 2, 0, "Redouble", "Redouble", "Absent à l'examen", "Redouble", "Redouble", "Double", []),
        };
        var deliberation = new EpstDeliberationDto(Guid.NewGuid(), "5e primaire A", "2026-2027", "Cloturee", "Secrétariat", DateTime.UtcNow,
            "Secrétariat", DateTime.UtcNow, 50, 50, 2, pupils);
        var d = new EpstPalmaresPrintDto("EP Les Flamboyants", "Avenue de la Paix 12", "Kinshasa", null, null, null, "Primaire", deliberation);
        Check("epst-palmares", phone.EpstPalmares(d), 1, () => desktop.EpstPalmares(d));
    }

    [Theory]
    [InlineData("S1")]
    [InlineData("Definitif")]
    public void University_transcripts_and_minutes_print_on_the_phone(string stage)
    {
        var d = Transcript(stage);
        Check($"lmd-releves-{stage}", phone.LmdTranscripts(d), 2, () => desktop.LmdTranscripts(d));
        Check($"lmd-pv-{stage}", phone.LmdMinutes(d), 1, () => desktop.LmdMinutes(d));
    }
}
