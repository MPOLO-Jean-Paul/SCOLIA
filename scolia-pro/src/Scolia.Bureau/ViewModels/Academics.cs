using System.Collections.ObjectModel;
using System.Net.Http;
using Avalonia.Media;
using Material.Icons;
using Scolia.Bureau.Api;
using Scolia.Bureau.Infrastructure;
using Scolia.Bureau.Ribbon;

namespace Scolia.Bureau.ViewModels;

/// <summary>Cours d'une promotion, avec son numéro, son coefficient, son volume et son enseignant.</summary>
public sealed record CourseRowVm(Guid Id, string Number, string Name, string Coefficient, string Hours, string MaxScore, string Teacher, int Assessments, CourseDto Source);

/// <summary>Évaluation d'un cours : devoir, interrogation, examen.</summary>
public sealed record AssessmentRowVm(Guid Id, string Title, string Kind, string Term, string Date, string MaxScore, string Weight, string Graded, AssessmentDto Source);

/// <summary>Ligne de saisie des notes : la note et le commentaire se modifient directement dans le tableau.</summary>
public sealed class GradeEditRowVm(Guid enrollmentId, string matricule, string fullName, string score, string? comment) : Observable
{
    private string scoreText = score;
    private string commentText = comment ?? string.Empty;

    public Guid EnrollmentId { get; } = enrollmentId;
    public string Matricule { get; } = matricule;
    public string FullName { get; } = fullName;
    public string Score { get => scoreText; set => Set(ref scoreText, value); }
    public string Comment { get => commentText; set => Set(ref commentText, value); }
}

/// <summary>Cours et notes : cours d'une promotion, évaluations du cours et saisie des notes.</summary>
public sealed class GradesPage : PageViewModel
{
    private ChoiceItem? promotion;
    private CourseRowVm? course;
    private AssessmentRowVm? assessment;
    private string subtitle = string.Empty;
    private string sheetTitle = "3. Notes";
    private int assessmentsRequest;
    private int sheetRequest;
    private Guid? loadedAssessment;
    private bool ready;

    public GradesPage(ShellViewModel shell) : base(shell)
    {
        if (Shell.Can(Perm.AcademicsWrite))
        {
            Action("Nouveau cours", MaterialIconKind.FileDocumentPlus, () => NewCourseAsync(Shell, Promotion is { } p ? Guid.Parse(p.Value) : (Guid?)null));
            Action("Attributions et charges", MaterialIconKind.AccountSchool, () => Shell.Open(() => new TeachingPage(Shell)));
            Action("Nouvelle évaluation", MaterialIconKind.ClipboardPlus, () => NewAssessmentAsync(Shell, Course?.Id));
            Action("Enregistrer les notes", MaterialIconKind.ContentSave, SaveGradesAsync, primary: true);
        }
        Action("Résultats", MaterialIconKind.Certificate, () => Shell.Open(() => new ResultsPage(Shell)));
        Action("Cartes d'accès", MaterialIconKind.CardAccountDetails, () => Shell.Open(() => new CardsPage(Shell)));
        ActionRefresh();
    }

    public override string Title => "Cours et notes";
    public override string Subtitle => subtitle;
    public override MaterialIconKind Glyph => MaterialIconKind.BookOpenVariantOutline;

    public ObservableCollection<CourseRowVm> Courses { get; } = [];
    public ObservableCollection<AssessmentRowVm> Assessments { get; } = [];
    public ObservableCollection<GradeEditRowVm> Grades { get; } = [];
    public IReadOnlyList<ChoiceItem> Promotions { get; private set; } = [];
    public string SheetTitle { get => sheetTitle; private set => Set(ref sheetTitle, value); }

    public ChoiceItem? Promotion
    {
        get => promotion;
        set
        {
            if (!Set(ref promotion, value) || !ready) return;
            ResetCourses();
            _ = Shell.Run(RefreshAsync);
        }
    }

    public CourseRowVm? Course
    {
        get => course;
        set
        {
            if (Set(ref course, value))
            {
                Raise(nameof(NoCourse));
                _ = Shell.Run(LoadAssessmentsAsync);
            }
        }
    }

    /// <summary>Aucun cours choisi : les évaluations disent par où commencer.</summary>
    public bool NoCourse => course is null;

    /// <summary>Aucune évaluation choisie : la liste des notes dit quoi faire.</summary>
    public bool NoAssessment => assessment is null;

    public AssessmentRowVm? Assessment
    {
        get => assessment;
        set
        {
            if (Set(ref assessment, value))
            {
                Raise(nameof(NoAssessment));
                _ = Shell.Run(LoadSheetAsync);
            }
        }
    }

    public override async Task LoadAsync()
    {
        if (!ready)
        {
            Promotions = await PromotionChoicesAsync(withAll: false);
            promotion = Promotions.Count > 0 ? Promotions[0] : null;
            Raise(nameof(Promotions));
            Raise(nameof(Promotion));
            ready = true;
        }
        var chosen = Promotion;
        ResetCourses();
        if (chosen is null) return;
        var courses = await Shell.Api.GetAsync<List<CourseDto>>("api/scolarite/cours" + ScoliaClient.Query(("promotionId", Guid.Parse(chosen.Value))));
        if (Promotion?.Value != chosen.Value) return;
        foreach (var c in courses)
            Courses.Add(new CourseRowVm(c.Id, c.Number.ToString(System.Globalization.CultureInfo.InvariantCulture), c.DisplayName, c.Coefficient.ToString("0.##"), $"{c.Hours:0.##} h",
                c.MaxScore.ToString("0.##"), c.TeacherName ?? "—", c.AssessmentCount, c));
        subtitle = $"{Format.Count(courses.Count, "cours", "cours")} · {chosen.Label}";
        Raise(nameof(Subtitle));
    }

    private void ResetSheet()
    {
        sheetRequest++;
        loadedAssessment = null;
        Grades.Clear();
        SheetTitle = "3. Notes";
    }

    private void ResetAssessments()
    {
        assessmentsRequest++;
        Assessments.Clear();
        assessment = null;
        Raise(nameof(Assessment));
        Raise(nameof(NoAssessment));
        ResetSheet();
    }

    private void ResetCourses()
    {
        Courses.Clear();
        course = null;
        Raise(nameof(Course));
        Raise(nameof(NoCourse));
        ResetAssessments();
    }

    private async Task LoadAssessmentsAsync()
    {
        ResetAssessments();
        var request = assessmentsRequest;
        var chosen = Course;
        if (chosen is null) return;
        var list = await Shell.Api.GetAsync<List<AssessmentDto>>($"api/scolarite/cours/{chosen.Id}/evaluations");
        if (request != assessmentsRequest || Course?.Id != chosen.Id) return;
        foreach (var a in list)
            Assessments.Add(new AssessmentRowVm(a.Id, a.Title, Labels.Kind(a.Kind), $"Période {a.Term}", Format.Date(a.Date),
                a.MaxScore.ToString("0.##"), a.Weight.ToString("0.##"), $"{a.GradedCount}", a));
    }

    private async Task LoadSheetAsync()
    {
        ResetSheet();
        var request = sheetRequest;
        var chosen = Assessment;
        if (chosen is null) return;
        var sheet = await Shell.Api.GetAsync<GradeSheetDto>($"api/scolarite/evaluations/{chosen.Id}/notes");
        if (request != sheetRequest || Assessment?.Id != chosen.Id) return;
        SheetTitle = $"{sheet.Assessment.Title} · sur {sheet.Assessment.MaxScore:0.##}";
        foreach (var r in sheet.Rows)
            Grades.Add(new GradeEditRowVm(r.EnrollmentId, r.Matricule, r.FullName, r.Score?.ToString("0.##") ?? string.Empty, r.Comment));
        loadedAssessment = chosen.Id;
    }

    public async Task SaveGradesAsync()
    {
        if (Assessment is null)
        {
            Shell.Notify("Sélectionnez une évaluation avant d'enregistrer.");
            return;
        }
        var chosen = Assessment;
        if (loadedAssessment != chosen.Id)
        {
            Shell.Notify("Attendez le chargement de la feuille avant d'enregistrer.");
            return;
        }
        var request = sheetRequest;
        var snapshot = Grades.Select(g => (g.EnrollmentId, g.Score, g.Comment)).ToArray();
        var rows = new List<object>();
        foreach (var g in Grades)
        {
            if (!string.IsNullOrWhiteSpace(g.Score) && !Format.TryAmount(g.Score, out _))
            {
                Shell.Notify($"Note invalide pour {g.FullName} : utilisez un nombre.");
                return;
            }
            var score = Format.TryAmount(g.Score, out var value) ? (decimal?)value : null;
            if (score is { } number && (number < 0 || number > chosen.Source.MaxScore))
            {
                Shell.Notify($"Note hors limites pour {g.FullName} : maximum {chosen.Source.MaxScore:0.##}.");
                return;
            }
            rows.Add(new { enrollmentId = g.EnrollmentId, score, comment = string.IsNullOrWhiteSpace(g.Comment) ? null : g.Comment.Trim() });
        }
        try
        {
            await Shell.Api.SendAsync(HttpMethod.Put, $"api/scolarite/evaluations/{chosen.Id}/notes", rows);
            Shell.Notify("Notes enregistrées.");
        }
        catch (OfflineQueuedException)
        {
            Shell.Notify("Notes enregistrées localement ; synchronisation automatique au retour du serveur.");
        }
        // Une saisie plus récente ou une autre évaluation ne doit jamais être effacée par la fin de l'envoi.
        if (request == sheetRequest && Assessment?.Id == chosen.Id &&
            snapshot.SequenceEqual(Grades.Select(g => (g.EnrollmentId, g.Score, g.Comment))))
            await LoadSheetAsync();
    }

    /// <summary>Crée un cours dans la promotion choisie. Le numéro proposé est le premier libre de la promotion.</summary>
    public static async Task NewCourseAsync(ShellViewModel shell, Guid? promotionId = null)
    {
        var promotions = (await shell.Api.GetAsync<List<PromotionDto>>("api/etablissement/promotions")).Select(Choices.Promotion).ToList();
        var next = promotionId is { } pid
            ? (await shell.Api.GetAsync<NextNumberDto>($"api/scolarite/cours/numero-suivant?promotionId={pid}")).Numero
            : 1;
        var form = new FormViewModel("Nouveau cours", "Le cours est rattaché à une promotion. Son numéro reste réservé même après archivage.", async f =>
        {
            await shell.Api.SendAsync(HttpMethod.Post, "api/scolarite/cours", new
            {
                promotionId = Guid.Parse(f.ChoiceValue("promotion")!),
                number = (int)f.Amount("numero"),
                name = f.Text("intitule"),
                coefficient = f.Amount("coefficient"),
                hours = f.Amount("heures"),
                maxScore = Labels.MaxScore(f),
                semester = f.ChoiceValue("semestre"),
            });
            shell.Notify("Cours créé. Attribuez-le à un enseignant depuis Attributions et charges.");
            return true;
        });
        form.AddChoice("promotion", "Promotion", promotions, promotionId?.ToString(), required: true);
        form.Add("numero", "Numéro du cours", FieldKind.Amount, next.ToString(System.Globalization.CultureInfo.InvariantCulture), required: true, hint: "De 1 à 9999, unique dans la promotion.");
        form.Add("intitule", "Intitulé", required: true);
        form.Add("coefficient", Labels.WeightLabel, FieldKind.Amount, "1", required: true, hint: Labels.WeightHint);
        form.Add("heures", "Volume horaire annuel", FieldKind.Amount, "30", required: true, hint: "Peut comporter une décimale, par exemple 30,5. Épreuve du jury : 1.");
        form.Add("cotation", Labels.MaxScoreLabel, FieldKind.Amount, null, hint: Labels.MaxScoreHint);
        var isLmd = shell.Session?.InstitutionType == "SuperieurLmd";
        IReadOnlyList<ChoiceItem> periods = isLmd
            ? Labels.Semesters.Where(p => p.Value is "S1" or "S2").ToList()
            : Labels.Semesters;
        form.AddChoice("semestre", "Organisation pédagogique", periods, isLmd ? "S1" : "Annuel", required: true);
        if (await shell.Ask(form) && shell.Current is GradesPage page) await page.RefreshAsync();
    }

    /// <summary>Ajoute une évaluation à un cours. Sans cours choisi, la boîte propose tous les cours.</summary>
    public static async Task NewAssessmentAsync(ShellViewModel shell, Guid? courseId = null)
    {
        var promotions = await shell.Api.GetAsync<List<PromotionDto>>("api/etablissement/promotions");
        var courses = new List<ChoiceItem>();
        foreach (var p in promotions)
        {
            var list = await shell.Api.GetAsync<List<CourseDto>>("api/scolarite/cours" + ScoliaClient.Query(("promotionId", p.Id)));
            courses.AddRange(list.Select(c => new ChoiceItem(c.Id.ToString(), $"{p.Code} · {p.Name} · {c.Number} · {c.DisplayName}")));
        }
        var form = new FormViewModel("Nouvelle évaluation", $"Une évaluation reçoit ensuite les notes de chaque {shell.StudentTerms.Singular}.", async f =>
        {
            await shell.Api.SendAsync(HttpMethod.Post, "api/scolarite/evaluations", new
            {
                courseId = Guid.Parse(f.ChoiceValue("cours")!),
                title = f.Text("intitule"),
                kind = f.ChoiceValue("nature"),
                term = (int)f.Amount("periode"),
                date = f.Day("date"),
                maxScore = f.Amount("maximum"),
                weight = f.Amount("poids"),
            });
            shell.Notify("Évaluation créée.");
            return true;
        });
        form.AddChoice("cours", "Cours", courses, courseId?.ToString(), required: true);
        form.Add("intitule", "Intitulé", required: true);
        form.AddChoice("nature", "Type", Labels.AssessmentKinds, "Devoir", required: true);
        form.Add("periode", "Période", FieldKind.Amount, "1", required: true);
        form.AddDay("date", "Date", DateOnly.FromDateTime(DateTime.Today), required: true);
        form.Add("maximum", "Note maximale", FieldKind.Amount, "20", required: true);
        form.Add("poids", "Poids dans la moyenne", FieldKind.Amount, "1", required: true);
        if (await shell.Ask(form) && shell.Current is GradesPage page) await page.RefreshAsync();
    }
}

/// <summary>Ligne des résultats : rang, moyenne générale, décision et moyennes par cours.</summary>
/// <summary>Couleur d'une mention : vert pour toute réussite, rouge pour un ajournement, gris sans évaluation.</summary>
public sealed record ResultRowVm(Guid EnrollmentId, string Rank, string Matricule, string Name, string Average, string Decision, IBrush DecisionBrush, string Courses);

/// <summary>Résultats et bulletins : moyennes, rangs, décisions, bulletins PDF.</summary>
public sealed class ResultsPage : PageViewModel
{
    /// <summary>Couleur d'une mention : vert pour toute réussite, rouge pour un ajournement, gris sans évaluation.</summary>
    private static string DecisionTone(string decision) => decision switch
    {
        "Ajourné" => "ToneRed",
        "Non évalué" => "ToneNeutral",
        _ => "ToneGreen",
    };

    private ChoiceItem? promotion;
    private ChoiceItem? term;
    private ResultRowVm? selected;
    private string subtitle = string.Empty;
    private bool ready;

    public ResultsPage(ShellViewModel shell) : base(shell)
    {
        Action("Bulletin PDF", MaterialIconKind.FilePdfBox, BulletinAsync, primary: true, open: true);
        ActionRefresh();
    }

    public override string Title => "Résultats et bulletins";
    public override string Subtitle => subtitle;
    public override MaterialIconKind Glyph => MaterialIconKind.CertificateOutline;

    public ObservableCollection<ResultRowVm> Items { get; } = [];
    public IReadOnlyList<ChoiceItem> Promotions { get; private set; } = [];
    public IReadOnlyList<ChoiceItem> Terms { get; } =
    [
        new(string.Empty, "Année entière"), new("1", "Période 1"), new("2", "Période 2"), new("3", "Période 3"),
    ];

    public ChoiceItem? Promotion { get => promotion; set { if (Set(ref promotion, value) && ready) _ = Shell.Run(RefreshAsync); } }
    public ChoiceItem? Term { get => term; set { if (Set(ref term, value) && ready) _ = Shell.Run(RefreshAsync); } }
    public ResultRowVm? Selected { get => selected; set => Set(ref selected, value); }

    public override async Task LoadAsync()
    {
        if (!ready)
        {
            Promotions = await PromotionChoicesAsync(withAll: false);
            promotion = Promotions.Count > 0 ? Promotions[0] : null;
            term = Terms[0];
            Raise(nameof(Promotions));
            Raise(nameof(Promotion));
            Raise(nameof(Term));
            ready = true;
        }
        if (Promotion is null) return;

        var results = await Shell.Api.GetAsync<ResultsDto>("api/scolarite/resultats" + ScoliaClient.Query(
            ("promotionId", Guid.Parse(Promotion.Value)), ("periode", Term?.Value is { Length: > 0 } t ? int.Parse(t) : (int?)null)));

        Items.Clear();
        foreach (var r in results.Rows)
        {
            // Seuls les cours déjà notés : une suite de tirets ne dit rien. Sur le téléphone, un cours par ligne.
            var graded = results.Courses.Select((name, i) => (name, value: r.CourseAverages.ElementAtOrDefault(i)))
                .Where(c => c.value is not null).Select(c => $"{c.name} : {Fmt(c.value)}").ToList();
            var courses = graded.Count == 0 ? "Aucune note" : string.Join(Preferences.MobileLayout ? "\n" : " · ", graded);
            Items.Add(new ResultRowVm(r.EnrollmentId, r.Rank is int rank ? $"{rank}" : "—", r.Matricule, r.FullName, Fmt(r.Average),
                r.Decision, ThemeBrush.Get(DecisionTone(r.Decision)), courses));
        }
        subtitle = $"{results.Promotion} · moyenne de classe {Fmt(results.ClassAverage)} · {results.Passed} admis";
        Raise(nameof(Subtitle));
    }

    private static string Fmt(decimal? value) => value is { } v ? v.ToString("0.00", System.Globalization.CultureInfo.GetCultureInfo("fr-FR")) : "—";

    private async Task BulletinAsync()
    {
        if (Selected is null || Promotion is null)
        {
            Shell.Notify($"Sélectionnez un {Shell.StudentTerms.Singular} pour produire son bulletin.");
            return;
        }
        var query = ScoliaClient.Query(("promotionId", Guid.Parse(Promotion.Value)), ("inscriptionId", Selected.EnrollmentId),
            ("periode", Term?.Value is { Length: > 0 } t ? int.Parse(t) : (int?)null));
        await Shell.Download($"api/scolarite/bulletin.pdf{query}", $"bulletin-{Selected.Matricule}.pdf");
    }
}

/// <summary>Ligne de présence : statut modifiable et remarque.</summary>
public sealed class AttendanceEditRowVm(Guid enrollmentId, string matricule, string fullName, ChoiceItem initialStatus, string? note, bool isExcluded = false, bool explicitOnly = false) : Observable
{
    private ChoiceItem statusChoice = initialStatus;
    private string noteText = note ?? string.Empty;
    private string originalStatus = initialStatus.Value;
    private string originalNote = note ?? string.Empty;

    internal bool HasChanges => Status.Value != originalStatus || Note != originalNote;
    internal void Accept(string status, string savedNote)
    {
        originalStatus = status;
        originalNote = savedNote;
    }
    public Guid EnrollmentId { get; } = enrollmentId;
    public string Matricule { get; } = matricule;
    public string FullName { get; } = fullName;
    public bool IsExcluded => isExcluded;
    public IReadOnlyList<ChoiceItem> Choices => IsExcluded ? Labels.Attendance.Where(choice => choice.Value != Labels.Attendance[0].Value && choice.Value != "Retard").ToList() :
        explicitOnly && originalStatus == "Non pointé" ? [new ChoiceItem("Non pointé", "Non pointé"), .. Labels.Attendance] : Labels.Attendance;
    public ChoiceItem Status { get => statusChoice; set => Set(ref statusChoice, value); }
    public string Note { get => noteText; set => Set(ref noteText, value); }
}

/// <summary>Bilan d'assiduité d'un apprenant sur la période.</summary>
public sealed record AttendanceSummaryRowVm(string Matricule, string Name, string Present, string Late, string Absent, string Justified, string Rate, IBrush RateBrush);

/// <summary>Présences : appel quotidien par promotion, et bilan d'assiduité sur 30 jours.</summary>
public sealed class AttendancePage : PageViewModel
{
    private ChoiceItem? promotion;
    private DateTime? day = DateTime.Now;
    private bool ready;
    private bool showSummary;
    private string subtitle = string.Empty;
    private (string PromotionId, DateOnly Date)? loadedCall;
    private SessionDto? loadedSession;
    private Guid? registerDayId;
    private long registerRevision;
    private bool teacherRegister;
    private readonly Dictionary<(string PromotionId, DateOnly Date), Dictionary<Guid, (string Status, string Note)>> drafts = [];

    public AttendancePage(ShellViewModel shell) : base(shell)
    {
        if (Shell.Can(Perm.AcademicsWrite))
        {
            Action("Tous présents", MaterialIconKind.AccountCheck, MarkAllPresentAsync);
            Action("Enregistrer l'appel", MaterialIconKind.ContentSave, SaveAsync, primary: true);
            Action("Confirmer le jour de cours", MaterialIconKind.CalendarCheck, () => ConfirmDayAsync(true));
            Action("Retirer la confirmation", MaterialIconKind.CalendarRemove, () => ConfirmDayAsync(false));
        }
        Action($"{Shell.StudentTerms.PluralTitle} à traiter", MaterialIconKind.AlertCircle, ShowAlertsAsync);
        ActionRefresh();
    }

    public override string Title => "Présences";
    public override string Subtitle => subtitle;
    public override MaterialIconKind Glyph => MaterialIconKind.ClipboardCheckOutline;

    public ObservableCollection<AttendanceEditRowVm> Rows { get; } = [];
    public ObservableCollection<AttendanceSummaryRowVm> Summary { get; } = [];
    public IReadOnlyList<ChoiceItem> Promotions { get; private set; } = [];
    public IReadOnlyList<ChoiceItem> Statuses { get; } = Labels.Attendance;

    public ChoiceItem? Promotion { get => promotion; set { if (Equals(promotion, value)) return; RememberDraft(); if (Set(ref promotion, value) && ready) SelectionChanged(); } }
    public DateTime? Day { get => day; set { if (day == value) return; RememberDraft(); if (Set(ref day, value) && ready) SelectionChanged(); } }

    public bool CanEditCall => !ShowSummary && Promotion is { } p && loadedCall == (p.Value, ToDay(Day))
        && ReferenceEquals(loadedSession, Shell.Session) && Shell.Can(Perm.AcademicsWrite);

    private void RememberDraft()
    {
        if (loadedCall is not { } key || !ReferenceEquals(loadedSession, Shell.Session)) return;
        var edited = Rows.Where(row => row.HasChanges).ToDictionary(row => row.EnrollmentId, row => (row.Status.Value, row.Note));
        if (edited.Count == 0) drafts.Remove(key);
        else drafts[key] = edited;
    }

    private void SelectionChanged()
    {
        loadedCall = null;
        Rows.Clear();
        Summary.Clear();
        CallPending = false;
        subtitle = "Chargement de la sélection…";
        Raise(nameof(Subtitle));
        Raise(nameof(CanEditCall));
        _ = Shell.Run(RefreshAsync);
    }

    /// <summary>Vrai pour afficher le bilan, faux pour la feuille d'appel.</summary>
    public bool ShowSummary
    {
        get => showSummary;
        set { if (showSummary == value) return; RememberDraft(); if (Set(ref showSummary, value) && ready) SelectionChanged(); }
    }

    public override async Task LoadAsync()
    {
        var session = Shell.Session;
        if (loadedSession is not null && !ReferenceEquals(session, loadedSession))
        {
            drafts.Clear();
            loadedCall = null;
            Rows.Clear();
            ready = false;
        }
        if (!ready)
        {
            Promotions = await PromotionChoicesAsync(withAll: false);
            if (!ReferenceEquals(session, Shell.Session)) return;
            promotion = Promotions.Count > 0 ? Promotions[0] : null;
            Raise(nameof(Promotions));
            Raise(nameof(Promotion));
            ready = true;
        }
        if (Promotion is not { } selectedPromotion) return;

        var date = ToDay(Day);
        var promotionId = Guid.Parse(selectedPromotion.Value);
        var summary = ShowSummary;
        bool Current() => ReferenceEquals(session, Shell.Session) && Promotion?.Value == selectedPromotion.Value
            && ToDay(Day) == date && ShowSummary == summary;
        if (summary)
        {
            var bilan = await Shell.Api.GetAsync<List<AttendanceSummaryDto>>("api/scolarite/presences/bilan" + ScoliaClient.Query(
                ("promotionId", promotionId), ("du", date.AddDays(-30)), ("au", date)));
            if (!Current()) return;
            Summary.Clear();
            foreach (var b in bilan)
                Summary.Add(new AttendanceSummaryRowVm(b.Matricule, b.FullName, $"{b.Present}", $"{b.Late}", $"{b.Absent}", $"{b.Justified}",
                    $"{b.Rate:0.0} %", ThemeBrush.Get(b.Rate >= 90 ? "ToneGreen" : b.Rate >= 75 ? "ToneOrange" : "ToneRed")));
            subtitle = $"Bilan du {Format.Date(date.AddDays(-30))} au {Format.Date(date)} · {selectedPromotion.Label}";
        }
        else
        {
            var sheet = await Shell.Api.GetAsync<AttendanceSheetDto>("api/scolarite/presences" + ScoliaClient.Query(("promotionId", promotionId), ("date", date)));
            if (!Current()) return;
            // Conserver les modifications non enregistrées, même si une notification de synchronisation arrive pendant la saisie.
            RememberDraft();
            var key = (selectedPromotion.Value, date);
            drafts.TryGetValue(key, out var draft);
            Rows.Clear();
            teacherRegister = sheet.TeacherRegister;
            registerDayId = sheet.DayId;
            registerRevision = sheet.Revision;
            Raise(nameof(TeacherRegister));
            foreach (var r in sheet.Rows)
            {
                // Une absence non signée ou une exclusion se saisit comme absence : l'enregistrement fixe le statut.
                var status = r.Status switch
                {
                    "Absence non signée" or "Exclu (discipline)" => Statuses.First(s => s.Value == "Absent"),
                    _ => Statuses.FirstOrDefault(s => s.Value == r.Status) ?? (teacherRegister ? new ChoiceItem("Non pointé", "Non pointé") : Statuses[0]),
                };
                var note = r.Status == "Exclu (discipline)" ? "Exclu par une décision disciplinaire" : r.Note;
                var row = new AttendanceEditRowVm(r.EnrollmentId, r.Matricule, r.FullName, status, note, r.Status == "Exclu (discipline)", teacherRegister);
                if (draft?.TryGetValue(r.EnrollmentId, out var edited) == true)
                {
                    row.Status = row.Choices.FirstOrDefault(choice => choice.Value == edited.Status) ?? status;
                    row.Note = edited.Note;
                }
                Rows.Add(row);
            }
            loadedCall = key;
            loadedSession = session;
            Raise(nameof(CanEditCall));
            var absent = Rows.Count(r => r.Status.Value == "Absent");
            // Tant qu'aucune ligne n'a de statut enregistré, l'appel n'est pas fait : « 0 absent » serait faux.
            var taken = sheet.Rows.Any(r => !string.IsNullOrEmpty(r.Status));
            var dayState = sheet.CourseDay ? "jour de cours" : "jour non confirmé";
            // Le code de la promotion suffit : le sous-titre tient aussi sur l'écran du téléphone.
            var code = selectedPromotion.Label.Split(" · ")[0];
            // La date est déjà dans le champ Date : le sous-titre dit l'essentiel, sans être coupé.
            subtitle = taken
                ? $"{code} · {Format.Count(absent, "absent", "absents")} · {dayState}"
                : $"{code} · appel pas encore fait";
            CallPending = !taken && Rows.Count > 0;
        }
        Raise(nameof(Subtitle));
    }

    /// <summary>L'appel du jour n'est pas encore enregistré : la page dit comment le faire.</summary>
    public bool TeacherRegister => teacherRegister;
    public bool CallPending { get => callPending; private set => Set(ref callPending, value); }
    private bool callPending;

    private Task MarkAllPresentAsync()
    {
        if (!CanEditCall) { Shell.Notify("Attendez le chargement de la feuille d’appel."); return Task.CompletedTask; }
        foreach (var r in Rows.Where(row => !row.IsExcluded)) r.Status = Statuses[0];
        Shell.Notify($"Les {Shell.StudentTerms.Plural} autorisés à assister au cours sont marqués présents. Enregistrez l'appel.");
        return Task.CompletedTask;
    }

    /// <summary>Confirme ou retire le jour de cours : seul un jour confirmé et passé sans appel produit une absence non signée.</summary>
    private async Task ConfirmDayAsync(bool confirm)
    {
        if (Promotion is null) return;
        var date = ToDay(Day);
        await Shell.Api.SendAsync(HttpMethod.Post, "api/scolarite/jours-de-cours" + (confirm ? string.Empty : "/retrait") + ScoliaClient.Query(("promotionId", Guid.Parse(Promotion.Value))), new[] { date });
        Shell.Notify(confirm ? "Jour de cours confirmé." : "Confirmation retirée.");
        await RefreshAsync();
    }

    /// <summary>Apprenants dont les absences non justifiées atteignent le seuil, sur les 30 derniers jours.</summary>
    private async Task ShowAlertsAsync()
    {
        if (Promotion is null) return;
        var date = ToDay(Day);
        var alerts = await Shell.Api.GetAsync<List<AttendanceAlertDto>>("api/scolarite/presences/alertes" + ScoliaClient.Query(
            ("promotionId", Guid.Parse(Promotion.Value)), ("du", date.AddDays(-30)), ("au", date)));
        var form = new FormViewModel($"{Shell.StudentTerms.PluralTitle} à traiter", "Seuils : 3 absences non justifiées, ou 3 jours de cours consécutifs absents. Période : 30 jours.", _ => Task.FromResult(true))
        {
            Message = alerts.Count == 0
                ? $"Aucun {Shell.StudentTerms.Singular} ne dépasse les seuils."
                : string.Join(Environment.NewLine, alerts.Select(a => $"{Infrastructure.Format.CodeAndName(a.Matricule, a.FullName)} : {a.UnjustifiedAbsences} absence(s) non justifiée(s), {a.LongestRun} jour(s) consécutif(s)")),
            SubmitText = "Fermer",
            ShowCancel = false,
        };
        await Shell.Ask(form);
    }

    internal async Task LoadForFlutterAsync(string? promotionId, DateTime date, bool summary)
    {
        if (!ready) await LoadAsync();
        RememberDraft();
        loadedCall = null;
        promotion = string.IsNullOrEmpty(promotionId) ? (Promotions.Count > 0 ? Promotions[0] : null) :
            Promotions.FirstOrDefault(p => p.Value == promotionId) ?? throw new ArgumentException("Promotion invalide.");
        day = date;
        showSummary = summary;
        await LoadAsync();
    }

    internal Task ConfirmForFlutterAsync(bool confirm) => ConfirmDayAsync(confirm);

    public async Task SaveAsync() => _ = await SaveForFlutterAsync();

    internal async Task<string> SaveForFlutterAsync()
    {
        if (!CanEditCall || loadedCall is not { } key || Rows.Count == 0)
            throw new InvalidOperationException("Attendez le chargement de la feuille d’appel de la promotion et de la date sélectionnées.");
        var session = Shell.Session;
        var rows = Rows.Where(r => !teacherRegister || (r.HasChanges && r.Status.Value != "Non pointé"))
            .Select(r => new { enrollmentId = r.EnrollmentId, status = r.Status.Value, note = string.IsNullOrWhiteSpace(r.Note) ? null : r.Note.Trim() }).ToList();
        if (rows.Count == 0) { Shell.Notify("Aucun statut explicite modifié."); return "Aucun statut modifié."; }
        void AcceptSaved()
        {
            if (!ReferenceEquals(session, Shell.Session)) return;
            drafts.Remove(key);
            if (loadedCall != key) return;
            var saved = rows.ToDictionary(row => row.enrollmentId);
            foreach (var row in Rows)
                if (saved.TryGetValue(row.EnrollmentId, out var value))
                    row.Accept(value.status, value.note ?? string.Empty);
            CallPending = false;
            RememberDraft();
        }
        try
        {
            var path = "api/scolarite/presences" + ScoliaClient.Query(("promotionId", Guid.Parse(key.PromotionId)), ("date", key.Date));
            if (teacherRegister && registerDayId is { } id)
                path += $"&dayId={id:D}&revision={registerRevision}";
            await Shell.Api.SendAsync(HttpMethod.Put, path, rows);
            AcceptSaved();
            Shell.Notify("Appel enregistré.");
            if (teacherRegister && Shell.Api.IsOnline) await RefreshAsync();
            return "Appel enregistré.";
        }
        catch (OfflineQueuedException)
        {
            AcceptSaved();
            const string notice = "Appel enregistré sur cet appareil ; transmission automatique dès que le serveur revient.";
            Shell.Notify(notice);
            return notice;
        }
    }
}

/// <summary>Ligne d'incident de discipline.</summary>
/// <summary>Ligne du registre disciplinaire, prête à afficher.</summary>
public sealed record DisciplineRowVm(Guid Id, Guid EnrollmentId, string Date, string Matricule, string Name, string Measure, string Reason,
    string Period, string Duration, string ReturnFrom, string Reception, string State, string Status, string Origin,
    bool IsConvocation, bool CanReceive, bool CanCancel);

/// <summary>Registre disciplinaire : renvois temporaires et définitifs, convocations et réception des parents (V79 : Scolarité > Discipline).</summary>
public sealed class DisciplinePage : PageViewModel
{
    private static readonly IReadOnlyList<ChoiceItem> MeasureChoices =
    [
        new("", "Toutes les mesures"), new("RenvoiTemporaire", "Renvoi temporaire"), new("RenvoiDefinitif", "Renvoi définitif"), new("Convocation", "Convocation"),
    ];

    private static readonly IReadOnlyList<ChoiceItem> ReceptionChoices =
    [
        new("Recu", "Parent reçu"), new("Absent", "Parent absent"),
    ];

    private ChoiceItem? promotion;
    private ChoiceItem? measure;
    private DisciplineRowVm? selected;
    private bool ready;
    private string subtitle = string.Empty;

    public DisciplinePage(ShellViewModel shell) : base(shell)
    {
        measure = MeasureChoices[0];
        if (Shell.Can(Perm.AcademicsWrite))
        {
            Action("Nouvelle décision", MaterialIconKind.Gavel, () => NewDecisionAsync(Shell), primary: true);
            Action("Parent reçu ou absent", MaterialIconKind.AccountCheck, ReceptionAsync, row: true);
        }
        Action("Convocation à imprimer", MaterialIconKind.Printer, PrintConvocationAsync, row: true);
        Action($"Historique de {Shell.StudentTerms.Elided}", MaterialIconKind.History, ShowHistoryAsync, row: true);
        if (Shell.Can(Perm.DisciplineCancel)) Action("Annuler la décision", MaterialIconKind.CloseCircle, CancelAsync, row: true);
        Action("Exporter en CSV", MaterialIconKind.FileExport, ExportAsync);
        ActionRefresh();
    }

    public override string Title => "Discipline";
    public override string Subtitle => subtitle;
    public override MaterialIconKind Glyph => MaterialIconKind.AlertOctagonOutline;

    public ObservableCollection<DisciplineRowVm> Items { get; } = [];
    public IReadOnlyList<ChoiceItem> Promotions { get; private set; } = [];
    public IReadOnlyList<ChoiceItem> Measures => MeasureChoices;

    public ChoiceItem? Promotion { get => promotion; set { if (Set(ref promotion, value) && ready) _ = Shell.Run(RefreshAsync); } }
    public ChoiceItem? Measure { get => measure; set { if (Set(ref measure, value) && ready) _ = Shell.Run(RefreshAsync); } }
    public DisciplineRowVm? Selected { get => selected; set => Set(ref selected, value); }

    public override async Task LoadAsync()
    {
        if (!ready)
        {
            Promotions = await PromotionChoicesAsync(withAll: true);
            promotion = Promotions[0];
            Raise(nameof(Promotions));
            Raise(nameof(Promotion));
            ready = true;
        }

        var rows = await Shell.Api.GetAsync<List<DisciplineRowDto>>("api/scolarite/discipline/registre" + ScoliaClient.Query(
            ("promotionId", Promotion?.Value is { Length: > 0 } v ? Guid.Parse(v) : (Guid?)null),
            ("mesure", Measure?.Value is { Length: > 0 } m ? m : null)));
        Items.Clear();
        foreach (var r in rows)
            Items.Add(new DisciplineRowVm(r.Id, r.EnrollmentId, Day(r.DecisionDate), r.Matricule, r.FullName, r.Measure, r.Reason,
                r.FirstDay is { } first && r.LastDay is { } last ? $"{Day(first)} au {Day(last)}" : r.AppointmentAt is { } at ? $"RDV {at:dd/MM/yyyy HH:mm}" : "—",
                r.Days is { } days ? $"{days} j" : "—", Day(r.ReturnFrom), r.Reception, r.State, r.EffectiveStatus,
                r.IsAutomatic ? "Automatique" : "Décidé", r.Measure == "Convocation", r.CanReceive, r.CanCancel));
        var definitive = rows.Count(r => r.Measure == "Renvoi définitif" && r.State == "Validée");
        subtitle = $"{Format.Count(rows.Count, "décision", "décisions")} · {definitive} renvoi(s) définitif(s)";
        Raise(nameof(Subtitle));
    }

    internal async Task LoadForFlutterAsync(string? promotionId, string? measureId)
    {
        if (!ready) await LoadAsync();
        promotion = Promotions.FirstOrDefault(p => p.Value == (promotionId ?? "")) ?? throw new ArgumentException("Promotion invalide.");
        measure = Measures.FirstOrDefault(m => m.Value == (measureId ?? "")) ?? throw new ArgumentException("Mesure invalide.");
        await LoadAsync();
    }

    internal Task ExportForFlutterAsync() => ExportAsync();

    private static string Day(DateOnly? day) => day is { } d ? Format.Date(d) : "—";

    /// <summary>Nouvelle décision : renvoi temporaire, renvoi définitif ou convocation. Le serveur applique les règles.</summary>
    public static async Task NewDecisionAsync(ShellViewModel shell)
    {
        var students = await shell.Api.GetAsync<PagedResult<StudentListItem>>("api/apprenants" + ScoliaClient.Query(("statut", "Actif"), ("taille", 500)));
        var choices = students.Items.Where(s => s.EnrollmentId is not null).Select(Choices.Student).ToList();
        // Clé de répétition : un double clic sur Enregistrer ne crée pas une seconde sanction.
        var requestKey = Guid.NewGuid().ToString();
        var form = new FormViewModel("Nouvelle décision", "Le registre garde chaque décision. Pour corriger, annulez-la puis enregistrez-la à nouveau.", async f =>
        {
            var measureValue = f.ChoiceValue("mesure")!;
            var isConvocation = measureValue == "Convocation";
            var isRenvoi = !isConvocation;
            DateOnly? OptionalDay(string key) => f.Day(key);
            DateTime? appointment = null;
            if (isConvocation)
            {
                var time = TimeSpan.TryParse(f.Text("heure"), System.Globalization.CultureInfo.InvariantCulture, out var parsed) ? parsed : TimeSpan.FromHours(9);
                appointment = (f.Day("rdv") ?? DateOnly.FromDateTime(DateTime.Today)).ToDateTime(TimeOnly.MinValue) + time;
            }
            await shell.Api.SendAsync(HttpMethod.Post, "api/scolarite/discipline/registre", new
            {
                enrollmentId = Guid.Parse(f.ChoiceValue("apprenant")!),
                measure = measureValue,
                reason = f.Text("motif"),
                decisionDate = OptionalDay("date") ?? DateOnly.FromDateTime(DateTime.Today),
                firstDay = isRenvoi && measureValue == "RenvoiTemporaire" ? OptionalDay("premier") : null,
                lastDay = isRenvoi && measureValue == "RenvoiTemporaire" ? OptionalDay("dernier") : null,
                appointmentAt = appointment,
                confirmDefinitive = f.Flag("confirme"),
                requestKey,
            });
            shell.Notify("Décision enregistrée dans le registre.");
            return true;
        });
        form.AddChoice("apprenant", shell.StudentTerms.SingularTitle, choices, null, required: true);
        form.AddChoice("mesure", "Mesure", MeasureChoices.Skip(1).ToList(), "RenvoiTemporaire", required: true);
        form.Add("motif", "Motif", FieldKind.Multiline, required: true, hint: "Entre 5 et 2000 caractères.");
        form.AddDay("date", "Date de la décision", DateOnly.FromDateTime(DateTime.Today), required: true);
        form.AddDay("premier", "Premier jour du renvoi", DateOnly.FromDateTime(DateTime.Today));
        form.AddDay("dernier", "Dernier jour du renvoi", DateOnly.FromDateTime(DateTime.Today));
        form.AddDay("rdv", "Date du rendez-vous", DateOnly.FromDateTime(DateTime.Today.AddDays(3)));
        form.Add("heure", "Heure du rendez-vous", value: "09:00");
        form.AddFlag("confirme", "Je confirme le renvoi définitif ou le renvoi automatique", false);
        if (await shell.Ask(form) && shell.Current is DisciplinePage page) await page.RefreshAsync();
    }

    private async Task ReceptionAsync()
    {
        if (Selected is not { IsConvocation: true, CanReceive: true } row)
        {
            Shell.Notify("Sélectionnez une convocation en attente de réponse.");
            return;
        }
        var form = new FormViewModel("Parent reçu ou absent", $"Convocation de {row.Name} · {row.Period}", async f =>
        {
            await Shell.Api.SendAsync(HttpMethod.Put, $"api/scolarite/discipline/registre/{row.Id}/reception", new { reception = f.ChoiceValue("issue"), note = f.Text("note") });
            Shell.Notify("Suite de la convocation enregistrée.");
            return true;
        });
        form.AddChoice("issue", "Issue", ReceptionChoices, "Recu", required: true);
        form.Add("note", "Compte rendu", FieldKind.Multiline, required: true, hint: "Obligatoire pour toute réception ou absence.");
        if (await Shell.Ask(form)) await RefreshAsync();
    }

    private async Task PrintConvocationAsync()
    {
        if (Selected is not { IsConvocation: true } row)
        {
            Shell.Notify("Sélectionnez une convocation.");
            return;
        }
        var bytes = await Shell.Api.DownloadAsync($"api/scolarite/discipline/registre/{row.Id}/convocation");
        Files.Open(Files.Save(bytes, $"convocation-{row.Matricule}.html"));
    }

    private async Task ShowHistoryAsync()
    {
        if (Selected is not { } row)
        {
            Shell.Notify($"Sélectionnez une ligne pour voir l'historique de {Shell.StudentTerms.Elided}.");
            return;
        }
        var history = await Shell.Api.GetAsync<List<DisciplineRowDto>>($"api/scolarite/discipline/inscriptions/{row.EnrollmentId}/historique");
        var lines = history.Select(h => $"{Day(h.DecisionDate)} · {h.Measure} · {h.State}" + (h.CancelReason is null ? string.Empty : $" (motif d'annulation : {h.CancelReason})"));
        var form = new FormViewModel($"Historique : {row.Name}", $"{history.Count} décision(s), toutes années confondues.", _ => Task.FromResult(true))
        {
            Message = string.Join(Environment.NewLine, lines), SubmitText = "Fermer", ShowCancel = false,
        };
        await Shell.Ask(form);
    }

    private async Task CancelAsync()
    {
        if (Selected is not { CanCancel: true } row)
        {
            Shell.Notify("Sélectionnez une décision validée à annuler.");
            return;
        }
        var form = new FormViewModel("Annuler la décision", "Réservé au secrétariat. La décision reste dans l'historique avec son motif.", async f =>
        {
            await Shell.Api.SendAsync(HttpMethod.Post, $"api/scolarite/discipline/registre/{row.Id}/annulation", new { reason = f.Text("motif") });
            Shell.Notify("Décision annulée. Elle reste consultable dans l'historique.");
            return true;
        }) { Danger = true, SubmitText = "Annuler la décision" };
        form.Add("motif", "Motif de l'annulation", FieldKind.Multiline, required: true);
        if (await Shell.Ask(form)) await RefreshAsync();
    }

    private async Task ExportAsync()
    {
        var bytes = await Shell.Api.DownloadAsync("api/scolarite/discipline/registre/export.csv" + ScoliaClient.Query(
            ("promotionId", Promotion?.Value is { Length: > 0 } v ? Guid.Parse(v) : (Guid?)null),
            ("mesure", Measure?.Value is { Length: > 0 } m ? m : null)));
        Files.Save(bytes, "discipline.csv");
        Shell.Notify("Export enregistré dans Téléchargements.");
    }
}
