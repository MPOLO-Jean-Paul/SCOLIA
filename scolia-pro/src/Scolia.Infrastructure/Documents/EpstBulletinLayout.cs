using System.Globalization;
using System.Text.RegularExpressions;
using Scolia.Application.Dtos;
using Scolia.Application.Abstractions;
using Scolia.Domain.Common;

namespace Scolia.Infrastructure.Documents;

/// <summary>Case d'en-tête du tableau des branches, placée sur une grille de trois lignes.</summary>
public sealed record BulletinHeadCell(string Text, int Row, int Column, int RowSpan = 1, int ColumnSpan = 1, bool Black = false);

/// <summary>
/// Aspect d'une case : <c>Blocked</c> est la case noircie du modèle officiel (sans objet),
/// <c>Total</c> une colonne de totaux, <c>Alert</c> une branche en échec.
/// </summary>
public enum BulletinTone { Normal, Total, Blocked, Alert, Diagonal }

public sealed record BulletinCell(string Text, BulletinTone Tone = BulletinTone.Normal, bool Bold = false);

public enum BulletinRowKind { Maxima, Subject, Summary }

public sealed record BulletinRow(BulletinRowKind Kind, string Label, IReadOnlyList<BulletinCell> Cells, string? MergedValue = null);

/// <summary>Mention de décision ; les mentions écartées par la délibération sont biffées.</summary>
public sealed record BulletinMention(string Text, bool Struck);

/// <summary>
/// Mise en page du bulletin EPST sur le modèle des bulletins officiels de la RDC, commune
/// à l'ordinateur (QuestPDF) et au téléphone serveur (SkiaSharp) : identification de l'école
/// et de l'élève, branches regroupées par maxima, travaux journaliers, examens et totaux par
/// trimestre (primaire) ou semestre (secondaire), total général, examen de repêchage,
/// lignes de synthèse et mentions de décision à biffer.
/// </summary>
public sealed class EpstBulletinLayout
{
    private static readonly CultureInfo Fr = CultureInfo.GetCultureInfo("fr-FR");
    public const string DefaultMinistry = "Ministère de l'Éducation nationale et de la Nouvelle citoyenneté";
    public const int CodeBoxes = 10; // Code établissement EPST : ne pas modifier.
    public const int ItmCodeBoxes = 6;
    public const string ItmMinistry = "MINISTERE DE LA SANTE PUBLIQUE";
    public const string ItmEducation = "ENSEIGNEMENT DE SCIENCE DE SANTE";
    public string? ItmProvinceLine { get; init; }
    public string StudentCode { get; init; } = string.Empty;
    public const int PermanentBoxes = 14;
    public const int IdentifierBoxes = 32;
    public string SchoolIdentifier { get; init; } = string.Empty;
    public bool IsItm { get; init; }
    public string? ContextNote { get; init; }
    public string? VerificationUrl { get; init; }
    public string? AdditionalNote { get; init; }
    public bool HasRepechage => Head.Any(h => h.Text == "EXAMEN DE REPÊCHAGE");

    public required string Ministry { get; init; }
    public string? Division { get; init; }
    public required IReadOnlyList<(string Label, string Value)> SchoolFields { get; init; }
    public required string SchoolCode { get; init; }
    public required IReadOnlyList<(string Label, string Value)> PupilFields { get; init; }
    public required string PermanentNumber { get; init; }
    public required string Title { get; init; }
    public required string Subtitle { get; init; }

    /// <summary>Largeurs relatives des colonnes ; la première est celle des branches.</summary>
    public required IReadOnlyList<float> Columns { get; init; }
    public required IReadOnlyList<BulletinHeadCell> Head { get; init; }
    public required IReadOnlyList<BulletinRow> Rows { get; init; }

    public required IReadOnlyList<BulletinMention> Mentions { get; init; }
    public string? Decision { get; init; }
    public required string PlaceAndDate { get; init; }
    public string? Warning { get; init; }
    public required string SystemNote { get; init; }

    public const string Footnote = "(1) Biffer la mention inutile.";
    public const string Notice = "Note importante : le bulletin est sans valeur s'il est raturé ou surchargé.";

    private static string N(decimal? value) => value is { } v ? v.ToString("0.##", Fr) : "";
    private static string Pct(decimal? points, decimal max) =>
        points is { } p && max > 0 ? (p / max * 100).ToString("0.0", Fr) : "";

    /// <summary>« P1 » devient « 1re P », « P4 » devient « 4e P » ; un autre code reste tel quel.</summary>
    public static string PeriodLabel(string code)
    {
        var m = Regex.Match(code, "^P(\\d+)$", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(50));
        if (!m.Success) return code;
        var n = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
        return n == 1 ? "1re P" : $"{n}e P";
    }

    public static string TermLabel(int index, int count) => count switch
    {
        2 => index == 0 ? "PREMIER SEMESTRE" : "SECOND SEMESTRE",
        3 => index == 0 ? "1er TRIMESTRE" : $"{index + 1}e TRIMESTRE",
        _ => index == 0 ? "1re PARTIE" : $"{index + 1}e PARTIE",
    };

    private enum ColumnKind { Work, Exam, TermTotal, Grand, Black, RepechagePercent, RepechageSign }
    private sealed record Column(ColumnKind Kind, int Index);

    public static EpstBulletinLayout For(EpstBulletinPrintDto d, EpstPupilResultDto pupil)
    {
        ArgumentNullException.ThrowIfNull(d);
        ArgumentNullException.ThrowIfNull(pupil);
        var c = d.Class;
        var info = d.Details?.FirstOrDefault(x => x.EnrollmentId == pupil.EnrollmentId);
        // Le repêchage figure sur le bulletin du secondaire, comme sur le modèle officiel.
        var withRepechage = !string.Equals(c.Scope, "Primaire", StringComparison.OrdinalIgnoreCase);

        // ---------------------------------------------------------------- colonnes
        var periodIndex = c.Periods.Select((p, i) => (p, i)).ToDictionary(x => x.p.Code, x => x.i);
        var columns = new List<Column>();
        var head = new List<BulletinHeadCell> { new("BRANCHES", 0, 0, RowSpan: 3) };
        var weights = new List<float> { 4.2f };
        for (var t = 0; t < c.Terms.Count; t++)
        {
            var codes = c.Terms[t].PeriodCodes;
            var work = codes.Where(code => !c.Periods[periodIndex[code]].IsExam).ToList();
            var exams = codes.Where(code => c.Periods[periodIndex[code]].IsExam).ToList();
            var first = columns.Count + 1;
            head.Add(new(TermLabel(t, c.Terms.Count), 0, first, ColumnSpan: work.Count + exams.Count + 1));
            if (work.Count > 0)
                head.Add(new("TRAV. JOURNAL.", 1, first, ColumnSpan: work.Count));
            foreach (var code in work)
            {
                head.Add(new(PeriodLabel(code), 2, columns.Count + 1));
                columns.Add(new(ColumnKind.Work, periodIndex[code]));
                weights.Add(1f);
            }
            foreach (var code in exams)
            {
                head.Add(new(exams.Count == 1 ? "EXAM." : code, 1, columns.Count + 1, RowSpan: 2));
                columns.Add(new(ColumnKind.Exam, periodIndex[code]));
                weights.Add(1.05f);
            }
            head.Add(new("TOT.", 1, columns.Count + 1, RowSpan: 2));
            columns.Add(new(ColumnKind.TermTotal, t));
            weights.Add(1.1f);
        }
        head.Add(new("T.G.", 0, columns.Count + 1, RowSpan: 3));
        columns.Add(new(ColumnKind.Grand, 0));
        weights.Add(1.2f);
        if (withRepechage)
        {
            head.Add(new("", 0, columns.Count + 1, RowSpan: 3, Black: true));
            columns.Add(new(ColumnKind.Black, 0));
            weights.Add(0.35f);
            head.Add(new("EXAMEN DE REPÊCHAGE", 0, columns.Count + 1, RowSpan: 2, ColumnSpan: 2));
            head.Add(new("%", 2, columns.Count + 1));
            columns.Add(new(ColumnKind.RepechagePercent, 0));
            weights.Add(0.95f);
            head.Add(new("SIGN. PROF.", 2, columns.Count + 1));
            columns.Add(new(ColumnKind.RepechageSign, 0));
            weights.Add(1.15f);
        }

        // Les proportions du formulaire fourni : branches 28 %, cotes 50 %,
        // bande de séparation 3 %, repêchage 19 %. Nombre de périodes dynamique.
        var numericCount = weights.Count - 1 - (withRepechage ? 3 : 0);
        var numericWeight = weights.Skip(1).Take(numericCount).Sum();
        weights[0] = 28f;
        for (var i = 1; i <= numericCount; i++) weights[i] *= (withRepechage ? 50f : 72f) / numericWeight;
        if (withRepechage)
        {
            weights[^3] = 3f;
            weights[^2] = 5f;
            weights[^1] = 14f;
        }

        // ---------------------------------------------------------------- lignes
        static BulletinCell Blocked() => new("", BulletinTone.Blocked);
        BulletinRow Row(BulletinRowKind kind, string label, Func<Column, BulletinCell> cell) =>
            new(kind, label, columns.Select(col => col.Kind == ColumnKind.Black ? Blocked() : cell(col)).ToList());

        var rows = new List<BulletinRow>();
        var maxOf = c.Subjects.ToDictionary(s => s.Id, s => s.PeriodMax);
        var groups = pupil.Subjects
            .Select((line, order) => (line, order))
            .GroupBy(x => new
            {
                PeriodMax = maxOf.GetValueOrDefault(x.line.SubjectId),
                Pattern = string.Join("|", x.line.Periods.Select(period => period.Max.ToString(CultureInfo.InvariantCulture))
                    .Concat(x.line.Terms.Select(term => term.Max.ToString(CultureInfo.InvariantCulture)))
                    .Append(x.line.Max.ToString(CultureInfo.InvariantCulture)))
            })
            .OrderBy(g => g.Key.PeriodMax).ThenBy(g => g.Key.Pattern, StringComparer.Ordinal);
        var repechage = info?.RepechageScores.ToDictionary(x => x.SubjectId, x => x.Percent) ?? [];
        static BulletinCell MaxCell(EpstCellDto cell) => cell.Max == 0 ? Blocked() : new(N(cell.Max), BulletinTone.Total, true);
        static BulletinCell ScoreCell(EpstCellDto cell, bool total = false) => cell.Max == 0 ? Blocked() :
            new(N(cell.Points), total ? BulletinTone.Total : BulletinTone.Normal, total);
        foreach (var group in groups)
        {
            var model = group.First().line;
            rows.Add(Row(BulletinRowKind.Maxima, "MAXIMA", col => col.Kind switch
            {
                ColumnKind.Work or ColumnKind.Exam => MaxCell(model.Periods[col.Index]),
                ColumnKind.TermTotal => MaxCell(model.Terms[col.Index]),
                ColumnKind.Grand => new(N(model.Max), BulletinTone.Total, true),
                _ => Blocked(),
            }));
            foreach (var (line, _) in group.OrderBy(x => x.order))
                rows.Add(Row(BulletinRowKind.Subject, line.Name.ToUpper(Fr), col => col.Kind switch
                {
                    ColumnKind.Work or ColumnKind.Exam => ScoreCell(line.Periods[col.Index]),
                    ColumnKind.TermTotal => ScoreCell(line.Terms[col.Index], total: true),
                    ColumnKind.Grand => new(N(line.Total), line.Failed ? BulletinTone.Alert : BulletinTone.Total, true),
                    ColumnKind.RepechagePercent => new(repechage.TryGetValue(line.SubjectId, out var r) ? N(r) : ""),
                    _ => new(""),
                }));
        }

        rows.Add(Row(BulletinRowKind.Summary, "MAXIMA GÉNÉRAUX", col => col.Kind switch
        {
            ColumnKind.Work or ColumnKind.Exam => new(N(pupil.PeriodTotals[col.Index].Max), BulletinTone.Normal, true),
            ColumnKind.TermTotal => new(N(pupil.TermTotals[col.Index].Max), BulletinTone.Total, true),
            ColumnKind.Grand => new(N(pupil.Max), BulletinTone.Total, true),
            _ => Blocked(),
        }));
        rows.Add(Row(BulletinRowKind.Summary, "TOTAUX", col => col.Kind switch
        {
            ColumnKind.Work or ColumnKind.Exam => new(N(pupil.PeriodTotals[col.Index].Points), BulletinTone.Normal, true),
            ColumnKind.TermTotal => new(N(pupil.TermTotals[col.Index].Points), BulletinTone.Total, true),
            ColumnKind.Grand => new(N(pupil.Total), BulletinTone.Total, true),
            _ => Blocked(),
        }));
        rows.Add(Row(BulletinRowKind.Summary, "POURCENTAGE", col => col.Kind switch
        {
            ColumnKind.Work or ColumnKind.Exam => new(Pct(pupil.PeriodTotals[col.Index].Points, pupil.PeriodTotals[col.Index].Max)),
            ColumnKind.TermTotal => new(Pct(pupil.TermTotals[col.Index].Points, pupil.TermTotals[col.Index].Max), BulletinTone.Total, true),
            ColumnKind.Grand => new(pupil.Percent is { } p ? p.ToString("0.0", Fr) : "", BulletinTone.Total, true),
            _ => Blocked(),
        }));
        if (c.ShowRank)
            rows.Add(Row(BulletinRowKind.Summary, "PLACE / NOMBRE D'ÉLÈVES", col => col.Kind switch
            {
                ColumnKind.Work or ColumnKind.Exam => new("", BulletinTone.Diagonal),
                ColumnKind.TermTotal => new(pupil.TermRanks[col.Index] is { } r ? $"{r}/{c.Headcount}" : "", BulletinTone.Total, true),
                ColumnKind.Grand => new(pupil.Rank is { } rank ? $"{rank}/{c.Headcount}" : "", BulletinTone.Total, true),
                _ => Blocked(),
            }));
        var conduct = pupil.Conduct.ToDictionary(x => x.PeriodCode);
        BulletinCell Mark(Column col, Func<EpstConductCellDto, string?> pick) =>
            col.Kind == ColumnKind.Work
                ? new(conduct.TryGetValue(c.Periods[col.Index].Code, out var m) ? pick(m) ?? "" : "")
                : Blocked();
        rows.Add(Row(BulletinRowKind.Summary, "APPLICATION", col => Mark(col, m => m.Application)));
        rows.Add(Row(BulletinRowKind.Summary, "CONDUITE", col => Mark(col, m => m.Conduct)));
        rows.Add(Row(BulletinRowKind.Summary, "SIGNATURE DU RESPONSABLE", col => col.Kind switch
        {
            ColumnKind.Work or ColumnKind.TermTotal => new(""),
            _ => Blocked(),
        }));

        // ---------------------------------------------------------------- identification
        var dots = "…………………";
        string Or(string? value) => string.IsNullOrWhiteSpace(value) ? dots : value.Trim();
        var schoolFields = new List<(string, string)>
        {
            ("PROVINCE", Or(d.Province)),
            ("VILLE", Or(d.SchoolCity)),
            ("COMM./TERRITOIRE", Or(d.Commune)),
            ("ECOLE", d.SchoolName),
        };
        var pupilFields = new List<(string, string)>
        {
            ("ÉLÈVE", pupil.FullName),
            ("SEXE", Or(info?.Sex)),
            ("NÉ(E) À", Or(info?.BirthPlace)),
            ("LE", info?.BirthDate is { } born ? born.ToString("dd/MM/yyyy", Fr) : dots),
            ("CLASSE", c.ClassName),
        };

        // ---------------------------------------------------------------- décision
        var outcome = info?.Outcome;
        var known = outcome is not null and not "Incomplet";
        var subjects = info?.RepechageSubjects is { Count: > 0 } list ? string.Join(", ", list) : "………………………………";
        var mentions = new List<BulletinMention>
        {
            new("L'élève passe dans la classe supérieure (1)",
                known && outcome is not ("Passe" or "PasseApresRepechage")),
            new("L'élève double la classe (1)", known && outcome != "Redouble"),
            new("L'élève a échoué et est orienté(e) vers ………………………… (1)", known && outcome != "Reoriente"),
        };
        if (withRepechage || outcome is "Repechage" or "PasseApresRepechage")
            mentions.Add(new($"L'élève ne pourra passer dans la classe supérieure s'il n'a subi avec succès un examen de repêchage en : {subjects} (1)",
                known && outcome != "Repechage"));
        var decision = outcome switch
        {
            "Passe" => "PASSE",
            "PasseApresRepechage" => "PASSE APRÈS REPÊCHAGE",
            "Redouble" => "DOUBLE",
            "Reoriente" => "A ÉCHOUÉ — RÉORIENTÉ(E)",
            "Repechage" => "REPÊCHAGE",
            _ => null,
        };

        var rule = c.RegulationValidatedAtUtc is { } at
            ? $"règlement pédagogique {c.YearLabel} validé par {c.RegulationValidatedBy} le {at.ToLocalTime():dd/MM/yyyy}"
            : $"règlement pédagogique {c.YearLabel} validé";
        return new EpstBulletinLayout
        {
            Ministry = string.IsNullOrWhiteSpace(d.Ministry) ? DefaultMinistry : d.Ministry.Trim(),
            Division = string.IsNullOrWhiteSpace(d.Division) ? null : d.Division.Trim(),
            SchoolFields = schoolFields,
            SchoolCode = (d.SchoolCode ?? string.Empty).Trim(),
            PupilFields = pupilFields,
            PermanentNumber = (info?.PermanentNumber ?? string.Empty).Trim(),
            SchoolIdentifier = (info?.SchoolIdentifier ?? string.Empty).Trim(),
            Title = $"BULLETIN DE LA {c.ClassName.ToUpper(Fr)}",
            Subtitle = $"ANNÉE SCOLAIRE {c.YearLabel}",
            Columns = weights,
            Head = head,
            Rows = rows,
            Mentions = mentions,
            Decision = decision,
            PlaceAndDate = $"Fait à {Or(d.SchoolCity)}, le {(d.IssuedOn is { } on ? on.ToString("dd/MM/yyyy", Fr) : dots)}",
            Warning = pupil.MissingCells > 0
                ? $"Résultats incomplets : {pupil.MissingCells} évaluation(s) non saisie(s)."
                : null,
            SystemNote = $"Établi avec SCOLIA selon le {rule}. Case vide : aucune évaluation saisie. " +
                         "N° ID interne : référence du registre scolaire, distincte du N° permanent. Application et conduite : E, TB, B, AB, M, MA.",
        };
    }

    /// <summary>Adaptation du formulaire aux bulletins ITM : les colonnes,
    /// points retenus, appuis, coefficients et décisions restent ceux du calcul ITM.
    /// On ne crée pas de travaux journaliers ou d'examens EPST fictifs.</summary>
    public static EpstBulletinLayout ForItm(ReportDocument d)
    {
        var id = d.Bulletin ?? throw new ArgumentException("Identité du bulletin requise.", nameof(d));
        var section = d.Sections.Single();
        var isJury = section.Columns.Count == 7 && section.Columns[0] == "N°";
        var labelColumn = isJury ? 1 : 0;
        var indices = Enumerable.Range(0, section.Columns.Count).Where(i => i != labelColumn).ToArray();
        var columns = new List<float> { 37f };
        var head = new List<BulletinHeadCell> { new("COURS", 0, 0, RowSpan: 3) };
        for (var i = 0; i < indices.Length; i++)
        {
            columns.Add(63f / indices.Length);
            head.Add(new(section.Columns[indices[i]].ToUpper(Fr), 0, i + 1, RowSpan: 3));
        }
        var rows = new List<BulletinRow>();
        var maxIndex = section.Columns.ToList().FindIndex(x => x == "Maxima");
        if (maxIndex < 0) maxIndex = section.Columns.Count - 1;
        foreach (var group in section.Rows.GroupBy(row => row[maxIndex]))
        {
            // L'intitulé et le vrai maximum du groupe restent visibles ; aucune note
            // n'est remplacée par le maximum d'un autre cours.
            rows.Add(new(BulletinRowKind.Maxima, "MAXIMA", indices.Select(i =>
                new BulletinCell(i == maxIndex ? group.Key : "", BulletinTone.Total, true)).ToList()));
            foreach (var row in group)
                rows.Add(new(BulletinRowKind.Subject, row[labelColumn].ToUpper(Fr),
                    indices.Select(i => new BulletinCell(row[i])).ToList()));
        }
        if (section.Totals is { } totals)
            rows.Add(new(BulletinRowKind.Summary, "TOTAUX", indices.Select(i => new BulletinCell(totals[i], BulletinTone.Total, true)).ToList()));
        foreach (var (label, value) in d.Figures)
            rows.Add(new(BulletinRowKind.Summary, label.ToUpper(Fr), indices.Select(_ => new BulletinCell("")).ToList(), value));
        if (rows.Count == 0)
            rows.Add(new(BulletinRowKind.Summary, "AUCUN COURS", indices.Select(_ => new BulletinCell("")).ToList()));
        string Or(string? value) => string.IsNullOrWhiteSpace(value) ? "………………" : value.Trim();
        // Lubumbashi appartient au Haut-Katanga : si la province n'a pas encore été
        // renseignée, on peut restituer l'en-tête fourni sans supposer la commune.
        var province = string.IsNullOrWhiteSpace(id.Province)
            ? (string.Equals(id.City?.Trim(), "Lubumbashi", StringComparison.OrdinalIgnoreCase) ? "Haut-Katanga" : null)
            : id.Province.Trim();
        var katanga = string.Equals(province, "Haut-Katanga", StringComparison.OrdinalIgnoreCase);
        var division = katanga ? "KATANGA" : string.IsNullOrWhiteSpace(id.Division) ? province : id.Division.Trim();
        string Clean(string? value) => value?.Trim() ?? string.Empty;
        var code = Clean(id.AnonymousCode);
        if (code == "À ATTRIBUER") code = "";
        var permanent = Clean(id.PermanentNumber);
        // Refuser un identifiant hérité incompatible avant la génération, jamais le tronquer.
        _ = ItmIdentityBoxes(code, ItmCodeBoxes, "Code anonyme");
        _ = ItmIdentityBoxes(permanent, PermanentBoxes, "Numéro permanent");
        var birth = Clean(id.BirthPlace);
        if (id.BirthDate is { } born)
            birth = $"{birth}  LE : {born.ToString("dd/MM/yyyy", Fr)}".Trim();
        return new EpstBulletinLayout
        {
            IsItm = true,
            Ministry = ItmMinistry,
            ItmProvinceLine = katanga ? "PROVINCE DU HAUT-KATANGA" : $"PROVINCE : {Clean(province).ToUpper(Fr)}",
            Division = id.Division,
            SchoolFields = [("DPS", Clean(division)),
                ("COMM./TERRITOIRE", Clean(id.Commune)), ("ITM/IEM", Clean(d.School.Name)),
                ("SECTION", Clean(id.Section)), ("CODE ÉCOLE", Clean(id.SchoolCode))],
            SchoolCode = Clean(id.SchoolCode),
            SchoolIdentifier = Clean(id.SchoolIdentifier),
            StudentCode = code,
            PupilFields = [("ÉLÈVE", Clean(id.StudentName)), ("SEXE", Clean(id.Sex)), ("MATRICULE", Clean(id.SchoolIdentifier)),
                ("NÉ(E) À", birth),
                ("ANNÉE SCOLAIRE", Clean(id.AcademicYear)), ("N° PERMANENT", permanent)],
            PermanentNumber = permanent,
            Title = d.Title.ToUpper(Fr),
            Subtitle = id.Promotion,
            ContextNote = $"{id.Period ?? "Année entière"}{(id.Provisional ? " · PROVISOIRE" : "")}",
            Columns = columns,
            Head = head,
            Rows = rows,
            Mentions = [],
            Decision = d.Figures.FirstOrDefault(x => x.Label == "Décision").Value,
            PlaceAndDate = $"Fait à {Or(id.City)}, le ……/……/………",
            AdditionalNote = d.Note,
            VerificationUrl = d.VerificationUrl,
            SystemNote = "MATRICULE : référence interne ; CODE : code anonyme de l’année. Cotes et décisions issues du règlement de l’établissement."
        };
    }

    public static EpstBulletinLayout ForItm(ReportCardDocument d)
    {
        var id = d.Bulletin ?? throw new ArgumentException("Identité du bulletin requise.", nameof(d));
        var rows = d.Lines.Select(line => (IReadOnlyList<string>)[line.Course, line.Coefficient.ToString("0.##", Fr),
            line.Average?.ToString("0.00", Fr) ?? "", line.Average is { } a ? (a * line.Coefficient).ToString("0.00", Fr) : "",
            (line.Max * line.Coefficient).ToString("0.##", Fr)]).ToList();
        return ForItm(new ReportDocument(d.School, "BULLETIN DE NOTES", null,
            [("Moyenne générale", d.Average is { } average ? $"{average:0.00} / 20" : ""),
             ("Rang", d.Rank is { } rank ? $"{rank} / {d.ClassSize}" : ""), ("Décision", d.Decision)],
            [new ReportSection("Cours", ["Cours", "Coefficient", "Moyenne / 20", "Points pondérés", "Maxima"], rows)],
            Bulletin: id));
    }

    /// <summary>Le modèle normal tient sur une page ; les classes exceptionnellement
    /// longues continuent sur une page de même structure, sans masquer des branches.
    /// Les maxima sont répétés si un groupe est coupé et la synthèse reste entière.</summary>
    public IReadOnlyList<IReadOnlyList<BulletinRow>> PageRows()
    {
        var capacity = IsItm ? 34 : 38;
        if (Rows.Count <= capacity) return [Rows];
        var pages = new List<IReadOnlyList<BulletinRow>>();
        var page = new List<BulletinRow>();
        BulletinRow? maxima = null;
        var summary = Rows.Where(r => r.Kind == BulletinRowKind.Summary).ToList();
        foreach (var row in Rows.Where(r => r.Kind != BulletinRowKind.Summary))
        {
            // Ne jamais finir une page avec une ligne maxima isolée.
            if (page.Count >= capacity || (row.Kind == BulletinRowKind.Maxima && page.Count >= capacity - 1))
            {
                pages.Add(page);
                page = [];
                if (row.Kind == BulletinRowKind.Subject && maxima is not null) page.Add(maxima);
            }
            if (row.Kind == BulletinRowKind.Maxima) maxima = row;
            page.Add(row);
        }
        if (page.Count + summary.Count > capacity)
        {
            pages.Add(page);
            page = [];
        }
        page.AddRange(summary);
        if (page.Count > 0) pages.Add(page);
        return pages;
    }

    /// <summary>ITM : nombre de cases exact, caractères enregistrés conservés et cases non renseignées vides.</summary>
    public static IReadOnlyList<string> ItmIdentityBoxes(string value, int count, string label)
    {
        var clean = value.Trim();
        if (clean.Length > count || clean.Any(char.IsWhiteSpace) || clean.Any(char.IsControl))
            throw new DomainException("bulletin_identifiant_invalide",
                $"{label} : corrigez la valeur dans le dossier (au plus {count} caractères, sans espace interne). Le bulletin ne tronque aucun identifiant.");
        return Enumerable.Range(0, count).Select(i => i < clean.Length ? clean[i].ToString() : "").ToList();
    }

    /// <summary>Découpe une valeur en cases (code de l'école, N° permanent) ; cases vides à remplir à la main.</summary>
    public static IReadOnlyList<string> Boxes(string value, int minimum)
    {
        var chars = value.Where(ch => !char.IsWhiteSpace(ch)).Select(ch => ch.ToString()).ToList();
        while (chars.Count < minimum) chars.Add("");
        return chars;
    }
}
