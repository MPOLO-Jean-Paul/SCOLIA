using System.Collections.ObjectModel;
using System.Globalization;
using System.Net.Http;
using Avalonia.Media;
using Material.Icons;
using Scolia.Bureau.Api;
using Scolia.Bureau.Infrastructure;
using Scolia.Bureau.Ribbon;
using Scolia.Domain.School;

namespace Scolia.Bureau.ViewModels;

/// <summary>Une seule procédure d'attribution annuelle pour la fiche mobile, le registre et le bureau.
/// </summary>
internal static class AnonymousCodeActions
{
    internal const string BulkLabel = "Attribuer les codes anonymes";
    internal const string AllPromotions = "all";

    internal static bool CanAssign(ShellViewModel shell)
    {
        var type = shell.Session?.InstitutionType;
        var schoolCycles = InstitutionProfiles.IsEnabled(type) &&
            type is InstitutionProfiles.Maternelle or InstitutionProfiles.Primaire
                or InstitutionProfiles.Secondaire or InstitutionProfiles.ComplexeScolaire;
        return shell.Can(Perm.DeliberationManage) && !schoolCycles && type != InstitutionProfiles.SuperieurLmd;
    }

    // Une seule requête pour toute l'année (ou une promotion), jamais une boucle
    // sur les cartes visibles. Le serveur conserve les codes attribués et contrôle l'année.
    internal static async Task<bool> AssignBulkAsync(ShellViewModel shell, Guid? defaultPromotionId = null)
    {
        if (!CanAssign(shell) || shell.IsLocked) return false;
        if (!shell.Api.IsOnline)
        {
            shell.Notify("Connectez-vous au serveur scolaire pour attribuer les codes anonymes.");
            return false;
        }
        var owner = shell.Session;
        var server = shell.Api.Server;
        var years = await shell.Api.GetFreshAsync<List<AcademicYearDto>>("api/etablissement/annees");
        var year = years.SingleOrDefault(y => y.IsCurrent);
        if (year is null)
        {
            shell.Notify("Aucune année scolaire courante disponible.");
            return false;
        }
        var promotions = await shell.Api.GetFreshAsync<List<PromotionDto>>("api/etablissement/promotions");
        if (!ReferenceEquals(owner, shell.Session) || server != shell.Api.Server || !CanAssign(shell) || shell.IsLocked)
            return false;
        var choices = new List<ChoiceItem> { new(AllPromotions, "Toutes les promotions") };
        choices.AddRange(promotions.OrderBy(p => p.Code, StringComparer.OrdinalIgnoreCase).Select(Choices.Promotion));
        var initial = defaultPromotionId?.ToString() ?? AllPromotions;
        if (!choices.Any(c => c.Value == initial))
        {
            shell.Notify("La promotion sélectionnée n'est plus disponible. Actualisez la liste.");
            return false;
        }

        var form = new FormViewModel(BulkLabel, $"Année scolaire {year.Label}", async f =>
        {
            if (!ReferenceEquals(owner, shell.Session) || server != shell.Api.Server || !CanAssign(shell) || shell.IsLocked)
            {
                f.Fail("La session ou le serveur a changé. Rouvrez cette action.");
                return false;
            }
            if (!shell.Api.IsOnline)
            {
                f.Fail("Reconnectez-vous au serveur scolaire pour attribuer les codes.");
                return false;
            }
            var scope = f.ChoiceValue("promotion");
            if (scope is null || !choices.Any(c => c.Value == scope))
            {
                f.Fail("Sélectionnez toutes les promotions ou une promotion.");
                return false;
            }
            Guid? promotionId = scope == AllPromotions ? null : Guid.Parse(scope);
            var current = (await shell.Api.GetFreshAsync<List<AcademicYearDto>>("api/etablissement/annees"))
                .SingleOrDefault(y => y.IsCurrent);
            if (current?.Id != year.Id || !ReferenceEquals(owner, shell.Session)
                || server != shell.Api.Server || !CanAssign(shell) || shell.IsLocked)
            {
                f.Fail("L'année, la session ou le serveur a changé. Rouvrez cette action.");
                return false;
            }
            var result = await shell.Api.SendAsync<CodeAssignmentResult>(HttpMethod.Post,
                "api/deliberation/codes/attribution", new { promotionId, expectedAcademicYearId = year.Id });
            if (ReferenceEquals(owner, shell.Session) && server == shell.Api.Server)
                shell.Notify(result.Total == 0 ? "Aucun apprenant éligible dans cette sélection."
                    : $"{result.Assigned} nouveau(x) code(s) · {result.AlreadyCoded} déjà attribué(s) · {result.Total} apprenant(s).");
            return true;
        })
        {
            SubmitText = "Attribuer les codes",
            Message = "Attribue uniquement les codes manquants aux inscriptions actives ou suspendues. Les codes existants restent inchangés. Toutes les pages du registre sont prises en compte, indépendamment de la recherche et des autres filtres."
        };
        form.AddChoice("promotion", "Apprenants concernés", choices, initial, required: true);
        return await shell.Ask(form);
    }

    internal static async Task<bool> ManageAsync(ShellViewModel shell, Guid enrollmentId, Guid? promotionId, bool manual = false)
    {
        if (!CanAssign(shell)) return false;
        if (!shell.Api.IsOnline)
        {
            shell.Notify("Connectez-vous au serveur scolaire pour attribuer ou régénérer un code anonyme.");
            return false;
        }
        var owner = shell.Session;
        var rows = await shell.Api.GetFreshAsync<List<AnonymousCodeRowDto>>("api/deliberation/codes" + ScoliaClient.Query(("promotionId", promotionId)));
        if (!ReferenceEquals(owner, shell.Session) || !shell.Can(Perm.DeliberationManage)) return false;
        var row = rows.SingleOrDefault(r => r.EnrollmentId == enrollmentId);
        if (row is null)
        {
            shell.Notify("Cette inscription n'appartient plus à l'année scolaire courante.");
            return false;
        }
        var hasCode = !string.IsNullOrWhiteSpace(row.Code);
        // Une absence de compteur sur un ancien serveur n'autorise jamais une régénération.
        if (hasCode && row.AssignmentCount == 0)
        {
            shell.Notify("Mettez à jour le serveur scolaire avant toute régénération de code.");
            return false;
        }
        if (row.AssignmentCount >= 2 || (!hasCode && row.AssignmentCount != 0))
        {
            shell.Notify("L'historique annuel ne permet plus de régénérer ce code. Aucun troisième code n'est attribué.");
            return false;
        }
        if (manual && hasCode)
        {
            shell.Notify("Ce code officiel est déjà attribué pour l'année. En cas de fraude, utilisez uniquement la régénération protégée.");
            return false;
        }
        var label = Format.Line(row.FullName, row.PromotionCode);
        var form = new FormViewModel(hasCode ? "Régénérer le code (fraude)" : manual ? "Code officiel annuel" : "Attribuer le code annuel",
            label, async f =>
        {
            if (!ReferenceEquals(owner, shell.Session) || !shell.Can(Perm.DeliberationManage))
                throw new InvalidOperationException("La session a changé. Rouvrez le dossier.");
            if (!shell.Api.IsOnline)
            {
                if (hasCode) f.Find("motdepasse").Text = string.Empty;
                f.Fail("Le serveur scolaire doit être disponible pour cette action.");
                return false;
            }
            if (hasCode && !f.Flag("fraude"))
            {
                f.Fail("Confirmez qu'une fraude justifie la régénération exceptionnelle.");
                return false;
            }
            try
            {
                var result = await shell.Api.SendAsync<AnonymousCodeRowDto>(HttpMethod.Put, $"api/deliberation/codes/{row.EnrollmentId}", new
                {
                    code = manual ? f.Text("code") : null,
                    reason = hasCode ? f.Text("motif") : null,
                    password = hasCode ? f.Find("motdepasse").Text : null,
                    confirmFraud = hasCode,
                    expectedCode = hasCode ? row.Code : null,
                });
                if (ReferenceEquals(owner, shell.Session))
                    shell.Notify($"Code anonyme enregistré : {result.Code}.");
                return true;
            }
            finally
            {
                if (hasCode) f.Find("motdepasse").Text = string.Empty;
            }
        })
        {
            Message = hasCode
                ? $"Code actuel : {row.Code}. En cas de fraude constatée, il peut être remplacé une seule fois cette année. L'ancien code restera invalide. Les cotes restent liées à l'inscription."
                : "Le code attribué est conservé pour l'année scolaire. Une attribution globale ultérieure ne le modifie pas.",
            SubmitText = hasCode ? "Régénérer" : "Attribuer",
            Danger = hasCode,
        };
        if (manual) form.Add("code", "Code officiel", required: true);
        if (hasCode)
        {
            form.AddFlag("fraude", "Fraude constatée : je confirme le remplacement exceptionnel", false);
            form.Add("motif", "Motif de la fraude (5 caractères au moins)", FieldKind.Multiline, required: true);
            form.Add("motdepasse", "Votre mot de passe du secrétariat", FieldKind.Secret, required: true);
        }
        try { return await shell.Ask(form); }
        finally { if (hasCode) form.Find("motdepasse").Text = string.Empty; }
    }
}

/// <summary>Apprenant inscrit et son code anonyme officiel.</summary>
public sealed record AnonymousCodeRowVm(Guid EnrollmentId, string Promotion, string Matricule, string FullName, string Code, string Origin, bool HasCode);

/// <summary>
/// Codes anonymes (fusion d'ITMCD) : les apprenants déjà inscrits dans SCOLIA sont importés dans la délibération
/// et reçoivent un code officiel. La copie d'examen porte ce code : l'encodage se fait sans connaître le nom.
/// </summary>
public sealed class AnonymousCodesPage : PageViewModel
{
    private ChoiceItem? promotion;
    private AnonymousCodeRowVm? selected;
    private string subtitle = string.Empty;
    private bool ready;

    public AnonymousCodesPage(ShellViewModel shell) : base(shell)
    {
        Action("Importer et attribuer les codes", MaterialIconKind.AccountArrowDown, AssignAsync, primary: true);
        Action("Reprendre des codes officiels (fichier)", MaterialIconKind.Upload, ImportFileAsync);
        Action("Reprendre des codes officiels (coller)", MaterialIconKind.FormatListChecks, ImportPasteAsync);
        Action("Saisir un code officiel", MaterialIconKind.Pencil, () => ChangeAsync(manual: true), row: true, open: true);
        Action("Attribuer / régénérer (fraude)", MaterialIconKind.Dice5, () => ChangeAsync(manual: false), row: true);
        Action("Liste des codes (PDF)", MaterialIconKind.FilePdfBox, () => ExportAsync("pdf"));
        Action("Liste des codes (Excel)", MaterialIconKind.FileExcel, () => ExportAsync("xlsx"));
        ActionRefresh();
    }

    public override string Title => "Codes anonymes";
    public override string Subtitle => subtitle;
    public override MaterialIconKind Glyph => MaterialIconKind.Incognito;

    public ObservableCollection<AnonymousCodeRowVm> Items { get; } = [];
    public IReadOnlyList<ChoiceItem> Promotions { get; private set; } = [];
    public ChoiceItem? Promotion { get => promotion; set { if (Set(ref promotion, value) && ready) _ = Shell.Run(RefreshAsync); } }
    public AnonymousCodeRowVm? Selected { get => selected; set => Set(ref selected, value); }

    private Guid? PromotionId => Promotion?.Value is { Length: > 0 } v ? Guid.Parse(v) : null;

    public override async Task LoadAsync()
    {
        if (!ready)
        {
            Promotions = await PromotionChoicesAsync(withAll: true);
            promotion = Promotions.Count > 0 ? Promotions[0] : null;
            Raise(nameof(Promotions));
            Raise(nameof(Promotion));
            ready = true;
        }
        var rows = await Shell.Api.GetAsync<List<AnonymousCodeRowDto>>("api/deliberation/codes" + ScoliaClient.Query(("promotionId", PromotionId)));
        Items.Clear();
        foreach (var r in rows)
            Items.Add(new AnonymousCodeRowVm(r.EnrollmentId, r.PromotionCode, r.Matricule, r.FullName, r.Code ?? "—",
                r.Code is null ? "À attribuer" : r.IsManual ? "Code officiel saisi" : "Tiré par SCOLIA", r.Code is not null));
        var missing = rows.Count(r => r.Code is null);
        subtitle = $"{Format.Count(rows.Count, "apprenant inscrit", "apprenants inscrits")} · {(missing == 0 ? "tous ont un code" : $"{missing} sans code")}";
        Raise(nameof(Subtitle));
        Selected = null;
    }

    internal async Task LoadForFlutterAsync(string? promotionId)
    {
        if (!ready)
        {
            Promotions = await PromotionChoicesAsync(withAll: true);
            ready = true;
            Raise(nameof(Promotions));
        }
        promotion = string.IsNullOrEmpty(promotionId) ? (Promotions.Count > 0 ? Promotions[0] : null)
            : Promotions.FirstOrDefault(p => p.Value == promotionId) ?? throw new ArgumentException("Promotion invalide.");
        Raise(nameof(Promotion));
        await LoadAsync();
    }

    private async Task AssignAsync()
    {
        if (await AnonymousCodeActions.AssignBulkAsync(Shell, PromotionId)) await RefreshAsync();
    }

    private async Task ChangeAsync(bool manual)
    {
        if (Selected is not { } row) return;
        if (await AnonymousCodeActions.ManageAsync(Shell, row.EnrollmentId, PromotionId, manual)) await RefreshAsync();
    }

    /// <summary>Codes déjà portés par les apprenants (export d'ITMCD, CSV) : aperçu, puis attribution des lignes reconnues.</summary>
    private async Task ImportFileAsync()
    {
        if (Shell.PickFileHandler is null) return;
        var picked = await Shell.PickFileHandler([".csv", ".txt"]);
        if (picked is null) return;
        // Excel enregistre souvent le CSV en Windows-1252 : on retombe sur Latin-1 si le texte n'est pas de l'UTF-8 valide.
        var text = System.Text.Encoding.UTF8.GetString(picked.Data);
        if (text.Contains('\uFFFD', StringComparison.Ordinal)) text = System.Text.Encoding.Latin1.GetString(picked.Data);
        await ImportAsync(text);
    }

    private async Task ImportPasteAsync()
    {
        var text = string.Empty;
        var form = new FormViewModel("Reprendre des codes officiels",
            "Une ligne par apprenant : matricule ou nom complet, puis le code (par exemple « MUKENDI KABEYA GRACE ; P13W5R »). Ajoutez la promotion au milieu en cas d'homonymes. Les colonnes copiées depuis Excel conviennent.",
            f => { text = f.Text("liste"); return Task.FromResult(true); });
        form.Add("liste", "Liste des codes", FieldKind.Multiline, required: true);
        if (await Shell.Ask(form)) await ImportAsync(text);
    }

    private async Task ImportAsync(string text)
    {
        var preview = await Shell.Api.SendAsync<CodeImportResult>(HttpMethod.Post, "api/deliberation/codes/import", new { text, promotionId = PromotionId, apply = false });
        var problems = preview.Lines.Where(l => l.Status != "À attribuer" && l.Status != "Déjà attribué")
            .Select(l => $"Ligne {l.Line} · {l.Identifier} · {l.Code} : {l.Status}").Take(12).ToList();
        var message = $"{preview.Ready} code(s) à attribuer · {preview.Unchanged} déjà en place · {preview.Problems} ligne(s) à revoir."
            + (problems.Count == 0 ? string.Empty : Environment.NewLine + Environment.NewLine + string.Join(Environment.NewLine, problems)
                + (preview.Problems > problems.Count ? $"{Environment.NewLine}…" : string.Empty));
        if (preview.Ready == 0)
        {
            await Shell.Confirm("Rien à attribuer", message, "Fermer");
            return;
        }
        if (!await Shell.Confirm("Reprendre les codes officiels", message, "Attribuer")) return;
        var result = await Shell.Api.SendAsync<CodeImportResult>(HttpMethod.Post, "api/deliberation/codes/import", new { text, promotionId = PromotionId, apply = true });
        Shell.Notify($"{Format.Count(result.Assigned, "code officiel repris", "codes officiels repris")}.");
        await RefreshAsync();
    }

    private Task ExportAsync(string format) =>
        Shell.Download("api/deliberation/codes/liste" + ScoliaClient.Query(("promotionId", PromotionId), ("format", format)), $"codes-anonymes.{format}");
}

/// <summary>Cours dans l'encodage : organisation, maxima et avancement par semestre.</summary>
public sealed record DeliberationCourseRowVm(Guid Id, string Number, string Name, string Semester, string Max, string Progress, DeliberationCourseDto Source);

/// <summary>Ligne de la feuille de cotes : la cote se tape directement ; la cote retenue (avec appui) s'affiche à côté.</summary>
public sealed class MarkEditRowVm(Guid enrollmentId, string code, string matricule, string fullName, string value, string retained, bool failed) : Observable
{
    private string text = value;

    public Guid EnrollmentId { get; } = enrollmentId;
    public string Code { get; } = code;
    public bool HasOfficialCode => !string.IsNullOrWhiteSpace(Code) && Code != "—";
    public string DisplayCode => HasOfficialCode ? Code : "Code non attribué";
    public string Matricule { get; } = matricule;
    public string FullName { get; } = fullName;
    public string Retained { get; } = retained;
    public IBrush RetainedBrush { get; } = ThemeBrush.Get(failed ? "ToneRed" : "ToneNeutral");
    public string Original { get; private set; } = value;
    public string Value { get => text; set => Set(ref text, value); }
    internal void AcceptSavedValue(string saved) => Original = saved;
}

/// <summary>
/// Encodage des cotes de délibération (ITMCD) : cote du S1, du S2 et moyenne d'appui par cours,
/// en feuille nominative ou anonyme, et saisie rapide par code anonyme.
/// </summary>
public sealed class MarksPage : PageViewModel
{
    private static readonly IReadOnlyList<ChoiceItem> AllKinds =
        [new("S1", "Cote du S1"), new("S2", "Cote du S2"), new("Appui", "Moyenne d'appui (sur 10)"), new("Jury", "Cote du jury (épreuve)")];

    private ChoiceItem? promotion;
    private DeliberationCourseRowVm? course;
    private ChoiceItem? kind;
    private bool anonymous;
    private bool ready;
    private bool publishingSelections;
    private string subtitle = string.Empty;
    private string sheetTitle = "Choisissez un cours";
    private string sheetHint = string.Empty;

    /// <summary>Ouvre l'encodage, au besoin directement sur un cours (depuis l'espace enseignant ou le suivi).</summary>
    public MarksPage(ShellViewModel shell, Guid? promotionId = null, Guid? courseId = null, string? markKind = null) : base(shell)
    {
        wantedPromotion = promotionId;
        wantedCourse = courseId;
        wantedKind = markKind;
        teacher = Shell.TeacherOnly;
        markListExpanded = !teacher;
        // L'enseignant corrige des copies anonymes : sa feuille montre les codes, jamais les noms.
        anonymous = teacher;
        if (Shell.Can(Perm.AcademicsWrite) || teacher)
        {
            Action("Enregistrer les cotes", MaterialIconKind.ContentSave, SaveAsync, primary: true);
            SaveSheet = Actions[^1].Command;
            if (!teacher) Action("Saisie par code anonyme", MaterialIconKind.Incognito, ByCodeAsync);
            Action("Remettre les cotes", MaterialIconKind.SendOutline, SubmitAsync);
            SubmitSheet = Actions[^1].Command;
            Action("Annuler les modifications", MaterialIconKind.CloseCircle, DiscardEditsAsync);
            DiscardSheetEdits = Actions[^1].Command;
            Action("Reprendre des cotes (fichier)", MaterialIconKind.Upload, ImportMarksFileAsync);
            Action("Reprendre des cotes (coller)", MaterialIconKind.FormatListChecks, ImportMarksPasteAsync);
        }
        if (Shell.Can(Perm.DeliberationManage))
        {
            Action("Renvoyer à l'enseignant", MaterialIconKind.AccountArrowRight, ReturnAsync);
            ReturnSheet = Actions[^1].Command;
            Action("Paramètres de délibération", MaterialIconKind.Tune, () => DeliberationPage.SettingsAsync(Shell));
        }
        Action("Cahier de matières", MaterialIconKind.FileDocumentPlus, async () =>
        {
            if (Course is not { } current) { Shell.Notify("Sélectionnez un cours."); return; }
            if (HasUnsavedEdits) { Shell.Notify("Enregistrez d'abord les cotes en cours de saisie."); return; }
            await LessonLogDialog.OpenAsync(Shell, current.Id, current.Name, teacher);
        });
        Action("Relevé du cours (PDF)", MaterialIconKind.FileChart, () => ExportSheetAsync(failedOnly: false, "pdf"));
        DownloadSheetPdf = Actions[^1].Command;
        Action("Relevé du cours (Excel)", MaterialIconKind.FileExcel, () => ExportSheetAsync(failedOnly: false, "xlsx"));
        DownloadSheetExcel = Actions[^1].Command;
        Action("Liste des échecs (PDF)", MaterialIconKind.AlertCircleOutline, () => ExportSheetAsync(failedOnly: true, "pdf"));
        if (teacher)
        {
            Action("Exporter toutes mes cotes (Excel)", MaterialIconKind.FileExcel, async () =>
            {
                if (HasUnsavedEdits) { Shell.Notify("Enregistrez d'abord les cotes en cours de saisie."); return; }
                await MarkTransferWorkflow.ExportAsync(Shell);
            });
            Action("Mon espace", MaterialIconKind.AccountSchool, () => Shell.Open(() => new TeacherHomePage(Shell)));
        }
        if (!teacher)
        {
            Action("Réception des cotes", MaterialIconKind.ProgressClock, () => Shell.Open(() => new EncodingProgressPage(Shell)));
            Action("Délibération", MaterialIconKind.Gavel, () => Shell.Open(() => new DeliberationPage(Shell)));
        }
        ActionRefresh();
    }

    private bool markListExpanded;
    public bool MarkListExpanded
    {
        get => markListExpanded;
        set { if (Set(ref markListExpanded, value)) Raise(nameof(MarkListToggleLabel)); }
    }
    public string MarkListToggleLabel => MarkListExpanded ? "Masquer la liste des cotes" : "Afficher la liste des cotes";

    private readonly bool teacher;
    private readonly Guid? wantedPromotion;
    private Guid? wantedCourse;
    private string? wantedKind;
    private List<TeacherCourseDto> mine = [];
    private int listRequest;
    private bool pendingMarks;
    private bool sheetFresh;
    private bool teacherUpdates;
    private bool teacherDownloads = true;
    private bool savingCodeInFlight;

    private string notice = string.Empty;

    // Encodage métier enseignant : la promotion et le cours sont choisis avant
    // de rechercher le code. Les suggestions ne contiennent ni nom ni matricule.
    private string codeQuery = string.Empty;
    private string? selectedSuggestion;
    private string validatedCode = string.Empty;
    private string scoreText = string.Empty;
    private string codeFeedback = "Saisissez les premiers caractères du code figurant sur la copie.";
    private MarkSheetDto? currentSheet;
    private int sheetRequest;
    private (Guid Course, string Kind, bool Anonymous)? loadedSheet;
    private (Guid Course, string Kind, bool Anonymous)? SheetContext => Course is { } c && Kind is { } k ? (c.Id, k.Value, Anonymous) : null;

    private AsyncCommand? checkCodeCommand;
    private AsyncCommand? saveCodeCommand;

    public ObservableCollection<string> CodeSuggestions { get; } = [];
    public bool ShowCodeEntry => teacher && Course is not null && CanEditSheet;
    public bool HasCodeSuggestions => CodeSuggestions.Count > 0 && validatedCode.Length == 0;
    public bool ShowScoreInput => teacher && validatedCode.Length > 0 && CanEditSheet;
    public bool HasSheet => currentSheet is not null && loadedSheet == SheetContext;
    public bool CanEditSheet => HasSheet && currentSheet is { EncodingOpen: true, Locked: false } sheet
        && (teacher || Shell.Can(Perm.AcademicsWrite))
        && (!teacher || sheet.SubmittedAtUtc is null);
    public bool CanReturnSheet => Shell.Can(Perm.DeliberationManage) && HasSheet && currentSheet is { Locked: false, SubmittedAtUtc: not null };
    public bool HasDirtyGrid => Rows.Any(r => r.Value.Trim() != r.Original.Trim());
    public bool HasDirtyCode => validatedCode.Length > 0 && Rows.FirstOrDefault(r => r.Code == validatedCode) is { } row
        && ScoreText.Trim() != row.Value.Trim();
    public bool HasUnsavedEdits => HasDirtyGrid || HasDirtyCode;
    public int SavedCount => Rows.Count(r => !string.IsNullOrWhiteSpace(r.Original));
    public int MissingAnonymousCodes => teacher ? Rows.Count(r => r.Code == "—" || string.IsNullOrWhiteSpace(r.Code)) : 0;
    public bool CanSubmitSheet => CanEditSheet && currentSheet is { SubmittedAtUtc: null } sheet && sheetFresh && Shell.Api.IsOnline
        && !pendingMarks && !HasUnsavedEdits && Rows.Count > 0
        && (sheet.Kind == "Appui" || (SavedCount == Rows.Count && MissingAnonymousCodes == 0));
    public bool CanSaveGrid => CanEditSheet && HasDirtyGrid && !HasDirtyCode;
    public bool CanDownloadSheet => HasSheet && (!teacher || teacherDownloads) && Shell.Api.IsOnline;
    public string SheetProgress => HasSheet
        ? $"{SavedCount}/{Rows.Count} cotes {(sheetFresh && !pendingMarks ? "confirmées par le serveur" : "visibles sur cet appareil")}"
        : string.Empty;
    public string ReceiptStatus
    {
        get
        {
            if (!HasSheet) return string.Empty;
            var sheet = currentSheet!;
            if (pendingMarks) return "Synchronisation en attente : ces cotes ne sont pas encore confirmées par le serveur.";
            if (!sheetFresh || !Shell.Api.IsOnline) return "Dernière copie locale. La réception doit être confirmée après reconnexion.";
            if (sheet.Locked) return "Délibération clôturée · feuille figée.";
            if (sheet.SubmittedAtUtc is { } at)
                return SavedCount < Rows.Count && sheet.Kind != "Appui"
                    ? $"Remise du {at.ToLocalTime():dd/MM HH:mm} · feuille incomplète à revoir."
                    : $"Remise reçue par l'administration le {at.ToLocalTime():dd/MM/yyyy à HH:mm}.";
            if (!sheet.EncodingOpen) return "Encodage fermé par l'administration.";
            if (HasUnsavedEdits) return "Modifications non enregistrées.";
            if (MissingAnonymousCodes > 0) return $"{MissingAnonymousCodes} copie(s) sans code anonyme officiel. Demandez au secrétariat de compléter les codes.";
            if (Rows.Count == 0) return "Aucune copie à encoder.";
            return CanSubmitSheet ? "Feuille prête à remettre à l'administration." : "Enregistrez les cotes manquantes avant la remise officielle.";
        }
    }
    public System.Windows.Input.ICommand? SaveSheet { get; }
    public System.Windows.Input.ICommand? SubmitSheet { get; }
    public System.Windows.Input.ICommand? ReturnSheet { get; }
    public System.Windows.Input.ICommand? DiscardSheetEdits { get; }
    public System.Windows.Input.ICommand DownloadSheetPdf { get; }
    public System.Windows.Input.ICommand DownloadSheetExcel { get; }

    private void NotifySheetState()
    {
        foreach (var property in new[] { nameof(HasSheet), nameof(CanEditSheet), nameof(CanReturnSheet), nameof(CanSubmitSheet),
            nameof(HasDirtyGrid), nameof(HasDirtyCode), nameof(HasUnsavedEdits), nameof(CanSaveGrid), nameof(CanDownloadSheet),
            nameof(SavedCount), nameof(MissingAnonymousCodes), nameof(SheetProgress), nameof(ReceiptStatus), nameof(ShowCodeEntry), nameof(ShowScoreInput) })
            Raise(property);
    }

    private void MarkChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MarkEditRowVm.Value)) NotifySheetState();
    }

    private void ClearMarkRows()
    {
        foreach (var row in Rows) row.PropertyChanged -= MarkChanged;
        Rows.Clear();
    }

    private bool PendingFor((Guid Course, string Kind, bool Anonymous) context)
    {
        var queue = Shell.Api.Offline?.Outbox();
        if (queue is null) return false;
        foreach (var operation in queue)
        {
            if (operation.Path != "api/deliberation/cotes-par-code") continue;
            try
            {
                using var body = System.Text.Json.JsonDocument.Parse(operation.Body);
                if (body.RootElement.TryGetProperty("courseId", out var courseId) && courseId.TryGetGuid(out var id) && id == context.Course
                    && body.RootElement.TryGetProperty("kind", out var kindValue) && kindValue.GetString() == context.Kind) return true;
            }
            catch (Exception ex) when (ex is System.Text.Json.JsonException or InvalidOperationException) { return true; } // Une opération non lisible ne confirme jamais une remise.
        }
        return false;
    }

    private bool MayChangeSelection(string property)
    {
        if (!HasUnsavedEdits) return true;
        Raise(property);
        Shell.Notify("Enregistrez les cotes ou annulez les modifications avant de changer de feuille.");
        return false;
    }

    private async Task DiscardEditsAsync()
    {
        if (!HasUnsavedEdits) return;
        if (!await Shell.Confirm("Annuler les modifications", "Seules les modifications non enregistrées seront perdues. Les cotes déjà enregistrées restent.", "Annuler les modifications")) return;
        foreach (var row in Rows) row.Value = row.Original;
        ResetCodeEntry();
        NotifySheetState();
    }
    public decimal ScoreMaximum => Kind?.Value == "Appui" ? 10m : currentSheet?.MaxScore ?? Course?.Source.MaxScore ?? 0m;
    public string ScoreMaximumText => $"Note sur {ScoreMaximum:0.##}";
    public string CodeFeedback { get => codeFeedback; private set => Set(ref codeFeedback, value); }
    public string CodeQuery
    {
        get => codeQuery;
        set
        {
            if (value != codeQuery && HasDirtyCode && !savingCodeInFlight && !MayChangeSelection(nameof(CodeQuery))) return;
            if (!Set(ref codeQuery, value ?? string.Empty)) return;
            validatedCode = string.Empty;
            selectedSuggestion = null;
            Raise(nameof(SelectedSuggestion));
            Raise(nameof(ShowScoreInput));
            CodeFeedback = "Choisissez un code proposé ou cliquez sur « Vérifier ».";
            UpdateSuggestions();
        }
    }
    public string? SelectedSuggestion
    {
        get => selectedSuggestion;
        set
        {
            if (value != selectedSuggestion && HasDirtyCode && !savingCodeInFlight && !MayChangeSelection(nameof(SelectedSuggestion))) return;
            if (!Set(ref selectedSuggestion, value) || string.IsNullOrEmpty(value)) return;
            AcceptCode(value);
        }
    }
    public string ScoreText { get => scoreText; set { if (Set(ref scoreText, value ?? string.Empty)) NotifySheetState(); } }
    public AsyncCommand CheckCode => checkCodeCommand ??= new AsyncCommand(() => Shell.Run(CheckCodeAsync));
    public AsyncCommand SaveCode => saveCodeCommand ??= new AsyncCommand(() => Shell.Run(SaveCodeAsync));

    private void ResetCodeEntry()
    {
        codeQuery = string.Empty;
        selectedSuggestion = null;
        validatedCode = string.Empty;
        scoreText = string.Empty;
        CodeSuggestions.Clear();
        foreach (var name in new[] { nameof(CodeQuery), nameof(SelectedSuggestion), nameof(ScoreText),
            nameof(ShowScoreInput), nameof(HasCodeSuggestions), nameof(ScoreMaximum),
            nameof(ScoreMaximumText), nameof(ShowCodeEntry) }) Raise(name);
        CodeFeedback = "Saisissez les premiers caractères du code figurant sur la copie.";
        NotifySheetState();
    }

    private void UpdateSuggestions()
    {
        CodeSuggestions.Clear();
        var query = (codeQuery ?? string.Empty).Trim();
        if (query.Length > 0 && ShowCodeEntry)
            foreach (var code in Rows.Select(r => r.Code).Where(c => c != "—" &&
                         c.StartsWith(query, StringComparison.OrdinalIgnoreCase))
                         .Distinct(StringComparer.OrdinalIgnoreCase).Take(15))
                CodeSuggestions.Add(code);
        Raise(nameof(HasCodeSuggestions));
    }

    private void AcceptCode(string code)
    {
        // La feuille a déjà été obtenue avec le cours et la promotion autorisés.
        var row = Rows.FirstOrDefault(r => string.Equals(r.Code, code, StringComparison.OrdinalIgnoreCase));
        if (row is null || row.Code == "—" || string.IsNullOrWhiteSpace(row.Code)) { CodeFeedback = "Code anonyme officiel non trouvé dans la promotion sélectionnée."; return; }
        validatedCode = row.Code;
        codeQuery = row.Code;
        selectedSuggestion = row.Code;
        scoreText = row.Value;
        CodeSuggestions.Clear();
        foreach (var name in new[] { nameof(CodeQuery), nameof(SelectedSuggestion), nameof(ScoreText),
            nameof(ShowScoreInput), nameof(HasCodeSuggestions) }) Raise(name);
        CodeFeedback = $"Code {validatedCode} validé · {ScoreMaximumText}. Indiquez maintenant la note obtenue.";
        NotifySheetState();
    }

    private async Task CheckCodeAsync()
    {
        if (!ShowCodeEntry || Course is null) return;
        var context = SheetContext;
        var request = sheetRequest;
        var code = codeQuery.Trim().ToUpperInvariant();
        if (loadedSheet != context || currentSheet is null) { CodeFeedback = "Attendez le chargement de la feuille."; return; }
        if (code.Length == 0 || code == "—") { CodeFeedback = "Saisissez le code anonyme officiel."; return; }
        if (Rows.Any(r => string.Equals(r.Code, code, StringComparison.OrdinalIgnoreCase)))
        {
            AcceptCode(code);
            return;
        }
        if (!Shell.Api.IsOnline)
        {
            CodeFeedback = "Code absent de cette promotion dans la copie locale. Reconnectez-vous pour vérifier le code.";
            return;
        }
        try
        {
            var check = await Shell.Api.GetAsync<CodeInCourseDto>(
                "api/deliberation/codes/verifier-promotion" + ScoliaClient.Query(("coursId", Course.Id), ("code", code)));
            if (request != sheetRequest || context != SheetContext || !string.Equals(codeQuery.Trim(), code, StringComparison.OrdinalIgnoreCase)) return;
            if (!check.InPromotion) { CodeFeedback = "Apprenant hors promotion."; return; }
            var reloading = sheetRequest + 1;
            await LoadSheetAsync();
            if (sheetRequest != reloading || context != SheetContext || codeQuery.Length != 0) return;
            if (Rows.Any(r => string.Equals(r.Code, check.Code, StringComparison.OrdinalIgnoreCase)))
                AcceptCode(check.Code);
            else CodeFeedback = "Code valide, mais la feuille a changé. Actualisez les données du cours.";
        }
        catch (ApiException ex) when (ex.Status == 404)
        {
            if (request != sheetRequest || context != SheetContext || !string.Equals(codeQuery.Trim(), code, StringComparison.OrdinalIgnoreCase)) return;
            CodeFeedback = "Code anonyme introuvable dans l'année scolaire.";
        }
    }

    private async Task SaveCodeAsync()
    {
        if (!ShowScoreInput || Course is null || Kind is null || validatedCode.Length == 0) return;
        if (HasDirtyGrid) { CodeFeedback = "Enregistrez ou annulez d’abord les modifications de la feuille."; return; }
        if (SheetContext is not { } context || loadedSheet != context) { CodeFeedback = "Attendez le chargement de la feuille."; return; }
        if (currentSheet is not { EncodingOpen: true, Locked: false, SubmittedAtUtc: null })
        {
            CodeFeedback = "Encodage fermé, feuille remise ou délibération clôturée. Aucune note enregistrée.";
            return;
        }
        if (!Format.TryAmount(ScoreText, out var value) || value < 0 || value > ScoreMaximum)
        {
            CodeFeedback = $"Note invalide : saisissez une note comprise entre 0 et {ScoreMaximum:0.##}.";
            return;
        }
        var existing = Rows.FirstOrDefault(r => r.Code == validatedCode);
        if (teacher && !teacherUpdates && existing is not null && !string.IsNullOrWhiteSpace(existing.Original)
            && Format.TryAmount(existing.Original, out var previousValue) && previousValue != value)
        {
            CodeFeedback = "Les corrections de cotes enregistrées sont réservées au secrétariat.";
            return;
        }
        var code = validatedCode;
        var entered = codeQuery;
        var score = ScoreText;
        var request = sheetRequest;
        savingCodeInFlight = true;
        try
        {
            var result = await Shell.Api.SendAsync<MarkByCodeResult>(HttpMethod.Post, "api/deliberation/cotes-par-code",
                new { code, courseId = context.Course, kind = context.Kind, value });
            if (result is null || !string.Equals(result.Code, code, StringComparison.OrdinalIgnoreCase) || result.Kind != context.Kind || result.Value != value)
            {
                Shell.Notify("Réponse du serveur non confirmée : actualisez la feuille avant de recommencer.");
                return;
            }
            if (request == sheetRequest && context == SheetContext && existing is not null)
            {
                var wasOriginal = existing.Value.Trim() == existing.Original.Trim();
                existing.AcceptSavedValue(score.Trim());
                if (wasOriginal) existing.Value = score.Trim();
                NotifySheetState();
            }
            if (request != sheetRequest || context != SheetContext || codeQuery != entered || ScoreText != score)
            {
                Shell.Notify($"Note enregistrée pour {result.Code}.");
                return;
            }
            var reloading = sheetRequest + 1;
            await LoadSheetAsync();
            if (sheetRequest != reloading || context != SheetContext || codeQuery.Length != 0) return;
            CodeFeedback = $"Note {result.Value:0.##}/{ScoreMaximum:0.##} enregistrée pour {result.Code} · {result.Remaining} copie(s) restantes.";
        }
        catch (OfflineQueuedException)
        {
            // Le serveur vérifiera à la reprise l'attribution, la période et le maxima.
            // On conserve un accusé explicite : aucune note n'est annoncée comme validée.
            if (request != sheetRequest || context != SheetContext || codeQuery != entered || ScoreText != score) return;
            pendingMarks = true;
            sheetFresh = false;
            // La note est projetée localement ; seule une réponse serveur ultérieure pourra confirmer sa réception.
            if (existing is not null)
            {
                existing.AcceptSavedValue(score.Trim());
                existing.Value = score.Trim();
            }
            ResetCodeEntry();
            CodeFeedback = $"Note {value:0.##}/{ScoreMaximum:0.##} pour {code} en attente de synchronisation avec le serveur.";
            NotifySheetState();
        }
        finally { savingCodeInFlight = false; NotifySheetState(); }
    }

    // Sélection séquentielle pour Flutter : ne pas déclencher les chargements asynchrones des setters UI.
    internal async Task LoadTeacherForFlutterAsync(string? promotionId, string? courseId, string? markKind)
    {
        if (!teacher) throw new UnauthorizedAccessException("Espace enseignant requis.");
        await LoadAsync();
        if (!string.IsNullOrEmpty(promotionId) && Promotion?.Value != promotionId)
        {
            promotion = Promotions.FirstOrDefault(p => p.Value == promotionId)
                ?? throw new ArgumentException("Promotion non attribuée.");
            await LoadAsync();
        }
        if (string.IsNullOrEmpty(courseId)) return;
        course = Courses.FirstOrDefault(c => c.Id.ToString() == courseId)
            ?? throw new ArgumentException("Cours non attribué.");
        Kinds = AllKinds.Where(k => Accepts(course.Source.Semester, k.Value)).ToList();
        kind = string.IsNullOrEmpty(markKind) ? Kinds[0]
            : Kinds.FirstOrDefault(k => k.Value == markKind) ?? throw new ArgumentException("Période invalide.");
        await LoadSheetAsync();
    }

    internal bool FlutterMayEncode => teacher && CanEditSheet;
    internal string FlutterValidatedCode => validatedCode;

    internal async Task CheckForFlutterAsync(string code)
    {
        if (!teacher || !ShowCodeEntry) throw new UnauthorizedAccessException("Cours non sélectionné.");
        ResetCodeEntry();
        CodeQuery = code.Trim().ToUpperInvariant();
        if (CodeQuery == "—") { CodeFeedback = "Code anonyme non attribué."; return; }
        await CheckCodeAsync();
    }

    internal async Task SaveForFlutterAsync(string code, string score)
    {
        if (!FlutterMayEncode || !ShowScoreInput || !string.Equals(validatedCode, code, StringComparison.OrdinalIgnoreCase))
            throw new UnauthorizedAccessException("Code ou feuille non confirmé.");
        ScoreText = score;
        await SaveCodeAsync();
    }

    /// <summary>Espace enseignant : seulement ses cours attribués, en feuille anonyme.</summary>
    public bool IsTeacher => teacher;

    private string rules = string.Empty;

    /// <summary>
    /// Règles de l'encodage en vigueur (« Paramètres profs ») : l'enseignant voit d'un coup d'œil ce qui lui est permis.
    /// </summary>
    public string EncodingRules { get => rules; private set => Set(ref rules, value); }

    /// <summary>Dernières annonces de la délibération (ouverture de l'encodage, remise, renvoi), pour l'enseignant.</summary>
    public string Notice { get => notice; private set { if (Set(ref notice, value)) Raise(nameof(HasNotice)); } }
    public bool HasNotice => notice.Length > 0;
    public bool CanChooseAnonymous => !teacher;

    public override string Title => teacher ? "Mes cours" : "Encodage des cotes";
    public override string Subtitle => subtitle;
    public override MaterialIconKind Glyph => MaterialIconKind.Pen;

    public ObservableCollection<DeliberationCourseRowVm> Courses { get; } = [];
    public ObservableCollection<MarkEditRowVm> Rows { get; } = [];
    public IReadOnlyList<ChoiceItem> Promotions { get; private set; } = [];
    public IReadOnlyList<ChoiceItem> Kinds { get; private set; } = AllKinds;
    public string SheetTitle { get => sheetTitle; private set => Set(ref sheetTitle, value); }
    public string SheetHint { get => sheetHint; private set => Set(ref sheetHint, value); }
    public bool NoCourse => course is null;
    public bool ShowNames => !anonymous;

    public ChoiceItem? Promotion
    {
        get => promotion;
        set
        {
            // Une ComboBox peut émettre null lors du remplacement de sa source.
            // Aucun choix vide n'est proposé : ne pas perdre la promotion réellement sélectionnée.
            if (publishingSelections || value is null && Promotions.Count > 0
                || value is not null && !Promotions.Contains(value)
                || Equals(promotion, value) || !MayChangeSelection(nameof(Promotion))) return;
            if (!Set(ref promotion, value) || !ready) return;
            ++listRequest;
            ++sheetRequest;
            course = null;
            currentSheet = null;
            loadedSheet = null;
            sheetFresh = false;
            pendingMarks = false;
            ClearMarkRows();
            Courses.Clear();
            Raise(nameof(Course)); Raise(nameof(NoCourse));
            ResetCodeEntry();
            SheetTitle = "Choisissez un cours";
            SheetHint = "Chargement de la promotion…";
            _ = Shell.Run(RefreshAsync);
        }
    }

    public DeliberationCourseRowVm? Course
    {
        get => course;
        set
        {
            if (publishingSelections || value is null && Courses.Count > 0
                || value is not null && (!Courses.Contains(value) || teacher && !mine.Any(m =>
                    m.Course.Id == value.Id && m.PromotionId.ToString() == promotion?.Value))
                || Equals(course, value) || !MayChangeSelection(nameof(Course)) || !Set(ref course, value)) return;
            publishingSelections = true;
            try
            {
                Raise(nameof(NoCourse));
                ResetCodeEntry();
                Kinds = value is null ? AllKinds : AllKinds.Where(k => Accepts(value.Source.Semester, k.Value)).ToList();
                Raise(nameof(Kinds));
                if (wantedKind is { } selectedKind && Kinds.FirstOrDefault(k => k.Value == selectedKind) is { } exact)
                { kind = exact; Raise(nameof(Kind)); }
                else if (kind is null || !Kinds.Contains(kind)) { kind = (Kinds.Count > 0 ? Kinds[0] : null); Raise(nameof(Kind)); }
                wantedKind = null;
            }
            finally { publishingSelections = false; }
            _ = Shell.Run(LoadSheetAsync);
        }
    }

    public ChoiceItem? Kind
    {
        get => kind;
        set
        {
            if (publishingSelections || value is null && Kinds.Count > 0 || value is not null && !Kinds.Contains(value)) return;
            if (!Equals(kind, value) && MayChangeSelection(nameof(Kind)) && Set(ref kind, value))
            { ResetCodeEntry(); _ = Shell.Run(LoadSheetAsync); }
        }
    }

    /// <summary>Feuille anonyme : triée par code, sans nom ni matricule, comme pour la correction des copies.</summary>
    public bool Anonymous
    {
        get => anonymous;
        set { if (teacher) value = true; if (value != anonymous && MayChangeSelection(nameof(Anonymous)) && Set(ref anonymous, value)) { Raise(nameof(ShowNames)); _ = Shell.Run(LoadSheetAsync); } }
    }

    private static bool Accepts(string semester, string kind) => kind switch
    {
        "S1" => semester is "S1" or "Annuel",
        "S2" => semester is "S2" or "Annuel",
        "Jury" => semester is "JuryEpreuve" or "JuryBloc",
        _ => semester is not ("JuryEpreuve" or "JuryBloc"),
    };

    public override async Task LoadAsync()
    {
        // Une synchronisation reçue pendant la saisie ne doit pas effacer les cotes non enregistrées.
        if (HasUnsavedEdits)
            throw new ApiException("Enregistrez ou annulez les modifications avant d'actualiser la feuille.");
        var request = ++listRequest;
        var keep = course?.Id ?? wantedCourse;
        var previousKind = wantedKind ?? kind?.Value;
        var priorPromotion = promotion?.Value;
        if (teacher)
        {
            var latest = await Shell.Api.GetAsync<List<TeacherCourseDto>>("api/deliberation/mes-cours");
            if (request != listRequest) return;
            mine = latest;
            var choices = mine.GroupBy(m => m.PromotionId)
                .Select(g => new ChoiceItem(g.Key.ToString(), g.First().Promotion)).ToList();
            PublishPromotions(choices, ready ? priorPromotion : wantedPromotion?.ToString());
        }
        else if (!ready)
        {
            var choices = await PromotionChoicesAsync(withAll: false);
            if (request != listRequest) return;
            PublishPromotions(choices, wantedPromotion?.ToString());
        }
        ready = true;
        var target = promotion;
        ++sheetRequest;
        loadedSheet = null;
        currentSheet = null;
        sheetFresh = false;
        pendingMarks = false;
        ClearMarkRows();
        ResetCodeEntry();
        NotifySheetState();
        SheetTitle = "Choisissez un cours";
        SheetHint = "Chargement des cotes…";
        var settings = await Shell.Api.GetAsync<DeliberationSettingsDto>("api/deliberation/reglages");
        if (request != listRequest || Promotion?.Value != target?.Value) return;
        teacherUpdates = settings.TeacherUpdates;
        teacherDownloads = settings.TeacherDownloads;
        EncodingRules = "S1 : " + (settings.EncodingS1Open ? "ouvert" : "fermé") + " · S2 : " + (settings.EncodingS2Open ? "ouvert" : "fermé")
            + " · appuis " + (settings.SupportEnabled ? "actifs" : "désactivés")
            + " · corrections " + (settings.TeacherUpdates ? "enseignant autorisé" : "secrétariat uniquement")
            + " · relevés " + (settings.TeacherDownloads ? "téléchargeables" : "non autorisés") + $" · seuil {settings.PassPercent:0.##} %.";
        List<DeliberationCourseDto> list = [];
        if (target is not null)
        {
            if (teacher)
            {
                list = mine.Where(m => m.PromotionId.ToString() == target.Value).Select(m => m.Course).ToList();

            }
            else list = await Shell.Api.GetAsync<List<DeliberationCourseDto>>("api/deliberation/cours" + ScoliaClient.Query(("promotionId", Guid.Parse(target.Value))));
        }
        if (request != listRequest || Promotion?.Value != target?.Value) return;
        // Publier atomiquement les cours et la sélection : un DataGrid ou ComboBox
        // peut momentanément désélectionner la ligne lorsque sa collection change.
        publishingSelections = true;
        try
        {
            Courses.Clear();
            foreach (var c in list)
            {
                static string Progress(string label, int graded, int total, bool locked, bool submitted) =>
                    $"{label} {graded}/{total}" + (locked ? " · figé" : submitted ? (graded < total ? " · remis, à revoir" : " · remis") : "");
                var progress = c.Semester switch
                {
                    "JuryEpreuve" or "JuryBloc" => $"Jury {c.GradedJury}/{c.Students}",
                    "S1" => Progress("S1", c.GradedS1, c.Students, c.LockedS1, c.SubmittedS1),
                    "S2" => Progress("S2", c.GradedS2, c.Students, c.LockedS2, c.SubmittedS2),
                    _ => Progress("S1", c.GradedS1, c.Students, c.LockedS1, c.SubmittedS1)
                        + " | " + Progress("S2", c.GradedS2, c.Students, c.LockedS2, c.SubmittedS2),
                };
                Courses.Add(new DeliberationCourseRowVm(c.Id, c.Number.ToString(CultureInfo.InvariantCulture), c.Name, Labels.Semester(c.Semester), c.MaxScore.ToString("0.##"), progress, c));
            }
            subtitle = target is null ? (teacher ? "Aucun cours ne vous est attribué cette année" : "Aucune promotion")
                : $"{Format.Count(list.Count, "cours", "cours")} · {target.Label}";
            Raise(nameof(Subtitle));
            course = keep is { } id ? Courses.FirstOrDefault(c => c.Id == id) : null;
            wantedCourse = null;
            wantedKind = null;
            Kinds = course is null ? AllKinds : AllKinds.Where(k => Accepts(course.Source.Semester, k.Value)).ToList();
            kind = Kinds.FirstOrDefault(k => k.Value == previousKind) ?? (Kinds.Count > 0 ? Kinds[0] : null);
            Raise(nameof(Course)); Raise(nameof(NoCourse)); Raise(nameof(Kinds)); Raise(nameof(Kind));
        }
        finally { publishingSelections = false; }
        await LoadSheetAsync();

        // Les annonces sont auxiliaires : la feuille autorisée est chargée avant leur consultation.
        if (teacher && target is not null && request == listRequest && Promotion?.Value == target.Value)
        {
            try
            {
                var notices = await Shell.Api.GetAsync<List<AnnouncementDto>>("api/deliberation/annonces");
                if (request == listRequest && Promotion?.Value == target.Value)
                    Notice = string.Join(Environment.NewLine, notices.Take(3).Select(n => $"{n.AtUtc.ToLocalTime():dd/MM HH:mm} · {n.Title} : {n.Text}"));
            }
            catch (Exception ex) when (ex is ApiException or OfflineException or HttpRequestException)
            {
                if (request == listRequest && Promotion?.Value == target.Value)
                    Notice = "Annonces indisponibles. Les cours autorisés restent accessibles.";
            }
        }
    }

    private void PublishPromotions(IReadOnlyList<ChoiceItem> choices, string? preferred)
    {
        publishingSelections = true;
        try
        {
            // Une actualisation identique ne réinitialise pas le sélecteur.
            if (!Promotions.SequenceEqual(choices))
            {
                Promotions = choices;
                Raise(nameof(Promotions));
            }
            promotion = Promotions.FirstOrDefault(p => p.Value == preferred) ?? (Promotions.Count > 0 ? Promotions[0] : null);
            Raise(nameof(Promotion));
        }
        finally { publishingSelections = false; }
    }

    private async Task LoadSheetAsync()
    {
        var request = ++sheetRequest;
        var context = SheetContext;
        ClearMarkRows();
        currentSheet = null;
        loadedSheet = null;
        sheetFresh = false;
        pendingMarks = false;
        ResetCodeEntry();
        NotifySheetState();
        if (context is not { } chosen) { SheetTitle = "Choisissez un cours"; SheetHint = string.Empty; return; }
        SheetHint = "Chargement de la feuille…";
        var path = "api/deliberation/feuille" + ScoliaClient.Query(
            ("coursId", chosen.Course), ("nature", chosen.Kind), ("anonyme", chosen.Anonymous ? "true" : "false"));
        MarkSheetDto sheet;
        var fresh = Shell.Api.IsOnline;
        try
        {
            sheet = fresh ? await Shell.Api.GetFreshAsync<MarkSheetDto>(path) : await Shell.Api.GetAsync<MarkSheetDto>(path);
        }
        catch (OfflineException) when (!Shell.Api.IsOnline)
        {
            fresh = false;
            sheet = await Shell.Api.GetAsync<MarkSheetDto>(path);
        }
        if (request != sheetRequest || context != SheetContext) return;
        if (sheet is null || sheet.Rows is null || sheet.CourseId != chosen.Course || sheet.Kind != chosen.Kind
            || (teacher && (!sheet.Anonymous || sheet.Rows.Any(r => !string.IsNullOrWhiteSpace(r.FullName) || !string.IsNullOrWhiteSpace(r.Matricule)))))
        {
            SheetHint = "La réponse ne correspond pas à la feuille autorisée. Actualisez les données.";
            return;
        }
        currentSheet = sheet;
        loadedSheet = context;
        sheetFresh = fresh;
        pendingMarks = PendingFor(chosen);
        Raise(nameof(ScoreMaximum));
        Raise(nameof(ScoreMaximumText));
        var scale = sheet.Kind == "Appui" ? "10" : sheet.MaxScore.ToString("0.##");
        SheetTitle = $"{sheet.Course} · {Kind?.Label ?? chosen.Kind} · sur {scale}";
        var figures = $" · {sheet.Failed} échec(s)" + (sheet.Average is { } avg ? $", moyenne {avg:0.##}" : "");
        SheetHint = (sheet.Locked || !sheet.EncodingOpen ? "Consultation uniquement."
            : sheet.SubmittedAtUtc is not null ? "Les corrections et le renvoi relèvent désormais de l'administration."
            : "Saisissez les cotes, enregistrez-les, puis remettez la feuille.") + figures;
        foreach (var r in sheet.Rows)
        {
            var row = new MarkEditRowVm(r.EnrollmentId, r.Code ?? "—", r.Matricule ?? string.Empty, r.FullName ?? "Anonyme",
                r.Value?.ToString("0.##") ?? string.Empty, r.Retained?.ToString("0.##") ?? "—", r.Failed);
            row.PropertyChanged += MarkChanged;
            Rows.Add(row);
        }
        UpdateSuggestions();
        NotifySheetState();
    }

    private async Task SaveAsync()
    {
        if (Course is null || Kind is null)
        {
            Shell.Notify("Choisissez un cours avant d'enregistrer.");
            return;
        }
        if (SheetContext is not { } context || loadedSheet != context || currentSheet is null)
        {
            Shell.Notify("Attendez le chargement de la feuille avant d'enregistrer.");
            return;
        }
        if (!CanEditSheet) { Shell.Notify("Cette feuille n'autorise pas d'encodage."); return; }
        if (HasDirtyCode) { Shell.Notify("Enregistrez d'abord la note saisie par code anonyme."); return; }
        var request = sheetRequest;
        var snapshot = Rows.Select(r => (r.EnrollmentId, r.Value)).ToArray();
        var changes = new List<object>();
        var sent = new List<(MarkEditRowVm Row, string Value)>();
        foreach (var r in Rows.Where(r => r.Value.Trim() != r.Original))
        {
            if (!string.IsNullOrWhiteSpace(r.Value) && !Format.TryAmount(r.Value, out _))
            {
                Shell.Notify($"Cote invalide pour {(Anonymous ? r.Code : r.FullName)} : tapez un nombre.");
                return;
            }
            if (Format.TryAmount(r.Value, out var checkedValue) && (checkedValue < 0 || checkedValue > ScoreMaximum))
            {
                Shell.Notify($"Note hors limites pour {(Anonymous ? r.Code : r.FullName)} : maximum {ScoreMaximum:0.##}.");
                return;
            }
            if (teacher && r.Code == "—") { Shell.Notify("Un code anonyme officiel est requis pour cette copie."); return; }
            if (teacher && !teacherUpdates && !string.IsNullOrWhiteSpace(r.Original)
                && (!Format.TryAmount(r.Value, out var next) || !Format.TryAmount(r.Original, out var old) || next != old))
            { Shell.Notify("Les corrections de cotes enregistrées sont réservées au secrétariat."); return; }
            changes.Add(new { enrollmentId = r.EnrollmentId, value = Format.TryAmount(r.Value, out var v) ? (decimal?)v : null });
            sent.Add((r, r.Value.Trim()));
        }
        if (changes.Count == 0)
        {
            Shell.Notify("Aucune cote modifiée.");
            return;
        }
        await Shell.Api.SendAsync(HttpMethod.Put, "api/deliberation/feuille" + ScoliaClient.Query(("coursId", context.Course), ("nature", context.Kind)), changes);
        Shell.Notify($"{Format.Count(changes.Count, "cote enregistrée", "cotes enregistrées")}.");
        if (request == sheetRequest && context == SheetContext)
        {
            foreach (var (row, saved) in sent) row.AcceptSavedValue(saved);
            NotifySheetState();
            if (snapshot.SequenceEqual(Rows.Select(r => (r.EnrollmentId, r.Value)))) await LoadSheetAsync();
        }
    }

    /// <summary>Cotes déjà tenues ailleurs (export d'ITMCD, Excel, CSV) : aperçu, puis enregistrement des lignes reconnues.</summary>
    private async Task ImportMarksFileAsync()
    {
        if (Course is null || Kind is null) { Shell.Notify("Choisissez d'abord le cours et la cote à reprendre."); return; }
        if (!CanEditSheet || HasUnsavedEdits) { Shell.Notify("Enregistrez ou annulez les modifications et vérifiez que la feuille est ouverte."); return; }
        if (Shell.PickFileHandler is null) return;
        var context = SheetContext;
        var request = sheetRequest;
        var picked = await Shell.PickFileHandler([".csv", ".txt"]);
        if (picked is null) return;
        if (request != sheetRequest || context != SheetContext)
        {
            Shell.Notify("La feuille a changé : choisissez à nouveau le fichier pour le cours affiché.");
            return;
        }
        var text = System.Text.Encoding.UTF8.GetString(picked.Data);
        if (text.Contains('\uFFFD', StringComparison.Ordinal)) text = System.Text.Encoding.Latin1.GetString(picked.Data);
        await ImportMarksAsync(text);
    }

    private async Task ImportMarksPasteAsync()
    {
        if (Course is null || Kind is null) { Shell.Notify("Choisissez d'abord le cours et la cote à reprendre."); return; }
        var context = SheetContext;
        var request = sheetRequest;
        if (!CanEditSheet || HasUnsavedEdits) { Shell.Notify("Enregistrez ou annulez les modifications et vérifiez que la feuille est ouverte."); return; }
        var text = string.Empty;
        var form = new FormViewModel("Reprendre des cotes", $"{Course.Number}. {Course.Name} · {Kind.Label}. Une ligne par copie : "
            + (teacher ? "code anonyme ; cote." : "code anonyme (ou matricule) ; cote.") + " Les colonnes copiées depuis Excel conviennent.",
            f => { text = f.Text("liste"); return Task.FromResult(true); });
        form.Add("liste", "Liste des cotes", FieldKind.Multiline, required: true);
        if (!await Shell.Ask(form)) return;
        if (request != sheetRequest || context != SheetContext)
        {
            Shell.Notify("La feuille a changé : collez à nouveau les cotes pour le cours affiché.");
            return;
        }
        await ImportMarksAsync(text);
    }

    private async Task ImportMarksAsync(string text)
    {
        if (Course is null || Kind is null) return;
        if (SheetContext is not { } context || loadedSheet != context)
        {
            Shell.Notify("Attendez le chargement de la feuille avant de reprendre les cotes.");
            return;
        }
        var request = sheetRequest;
        var target = $"{Course.Number}. {Course.Name} · {Kind.Label}";
        var body = new { courseId = context.Course, kind = context.Kind, text, apply = false };
        var preview = await Shell.Api.SendAsync<MarkImportResult>(HttpMethod.Post, "api/deliberation/cotes/import", body);
        if (request != sheetRequest || context != SheetContext) return;
        var problems = preview.Lines.Where(l => l.Status is not ("À enregistrer" or "Remplace" or "Inchangée"))
            .Select(l => $"Ligne {l.Line} · {l.Identifier} · {l.Value} : {l.Status}").Take(12).ToList();
        var replaced = preview.Lines.Count(l => l.Status == "Remplace");
        var message = target + Environment.NewLine + Environment.NewLine + $"{preview.Ready} cote(s) à enregistrer{(replaced > 0 ? $" dont {replaced} remplaçant une cote existante" : string.Empty)} · "
            + $"{preview.Unchanged} inchangée(s) · {preview.Problems} ligne(s) à revoir."
            + (problems.Count == 0 ? string.Empty : Environment.NewLine + Environment.NewLine + string.Join(Environment.NewLine, problems)
                + (preview.Problems > problems.Count ? $"{Environment.NewLine}…" : string.Empty));
        if (preview.Ready == 0)
        {
            await Shell.Confirm("Rien à enregistrer", message, "Fermer");
            return;
        }
        if (!await Shell.Confirm("Reprendre les cotes", message, "Enregistrer")) return;
        if (request != sheetRequest || context != SheetContext)
        {
            Shell.Notify("La feuille a changé : relancez l'aperçu avant de reprendre les cotes.");
            return;
        }
        var result = await Shell.Api.SendAsync<MarkImportResult>(HttpMethod.Post, "api/deliberation/cotes/import", body with { apply = true });
        Shell.Notify($"{Format.Count(result.Saved, "cote reprise", "cotes reprises")}.");
        if (request == sheetRequest && context == SheetContext) await RefreshAsync();
    }

    /// <summary>Remise officielle de la feuille : après elle, seul le jury corrige ou renvoie les cotes.</summary>
    private async Task SubmitAsync()
    {
        if (Course is null || Kind is null || SheetContext is not { } context || !HasSheet)
        {
            Shell.Notify("Choisissez le cours et attendez le chargement de la feuille.");
            return;
        }
        if (HasUnsavedEdits) { Shell.Notify("Enregistrez d'abord les cotes modifiées."); return; }
        pendingMarks = PendingFor(context);
        NotifySheetState();
        if (pendingMarks || !Shell.Api.IsOnline || !sheetFresh)
        {
            Shell.Notify("Attendez la synchronisation et actualisez la feuille en ligne. Aucune remise n'est encore confirmée.");
            return;
        }
        if (!CanSubmitSheet)
        {
            Shell.Notify(currentSheet?.SubmittedAtUtc is not null ? "Cette feuille a déjà été remise."
                : !CanEditSheet ? "Cette feuille est fermée ou figée."
                : "Complétez les cotes manquantes avant de remettre la feuille.");
            return;
        }
        var request = sheetRequest;
        if (!await Shell.Confirm("Remettre les cotes", $"{Course.Number}. {Course.Name} · {Kind.Label} · {SavedCount}/{Rows.Count} cotes enregistrées. L’administration recevra officiellement la feuille ; vous ne pourrez plus la modifier sans renvoi.", "Remettre"))
            return;
        if (request != sheetRequest || context != SheetContext || HasUnsavedEdits || PendingFor(context) || !Shell.Api.IsOnline)
        {
            Shell.Notify("La feuille ou la connexion a changé : vérifiez les cotes avant de confirmer leur remise.");
            return;
        }
        // Le cache local peut projeter les notes en attente. Une lecture fraîche confirme les lignes réellement présentes au serveur.
        var path = "api/deliberation/feuille" + ScoliaClient.Query(("coursId", context.Course), ("nature", context.Kind), ("anonyme", context.Anonymous ? "true" : "false"));
        var checkedSheet = await Shell.Api.GetFreshAsync<MarkSheetDto>(path);
        if (request != sheetRequest || context != SheetContext || HasUnsavedEdits || PendingFor(context)) return;
        if (checkedSheet is null || checkedSheet.CourseId != context.Course || checkedSheet.Kind != context.Kind
            || checkedSheet.Locked || !checkedSheet.EncodingOpen || checkedSheet.SubmittedAtUtc is not null
            || checkedSheet.Rows is null || checkedSheet.Rows.Count == 0 || (context.Kind != "Appui" && checkedSheet.Rows.Any(r => r.Value is null || (teacher && string.IsNullOrWhiteSpace(r.Code)))))
        {
            Shell.Notify("Le serveur ne confirme plus cette feuille comme complète et ouverte. Actualisez-la avant la remise.");
            return;
        }
        var confirmed = checkedSheet.Rows.Select(r => (r.EnrollmentId, Value: r.Value)).OrderBy(r => r.EnrollmentId);
        if (!confirmed.SequenceEqual(Rows.Select(r => (r.EnrollmentId, Value: Format.TryAmount(r.Original, out var v) ? (decimal?)v : null)).OrderBy(r => r.EnrollmentId)))
        {
            Shell.Notify("Les cotes ont changé au serveur. Actualisez et vérifiez les valeurs avant de remettre la feuille.");
            return;
        }
        var result = await Shell.Api.SendAsync<MarkSubmissionDto>(HttpMethod.Post, "api/deliberation/remise" + ScoliaClient.Query(("coursId", context.Course), ("nature", context.Kind)), new { });
        if (result is null || result.CourseId != context.Course || result.Kind != context.Kind || result.SubmittedAtUtc == default)
        {
            Shell.Notify("Remise non confirmée par la réponse du serveur. Actualisez la feuille avant de réessayer.");
            return;
        }
        Shell.Notify($"Remise reçue par l’administration : {result.Graded} sur {result.Students} apprenant(s).");
        if (request == sheetRequest && context == SheetContext)
        {
            currentSheet = checkedSheet with { SubmittedAtUtc = result.SubmittedAtUtc, SubmittedBy = result.SubmittedBy };
            NotifySheetState();
            await RefreshAsync();
        }
    }

    /// <summary>Le jury renvoie une feuille remise à l'enseignant, avec un motif : elle redevient modifiable.</summary>
    private async Task ReturnAsync()
    {
        if (Course is null || Kind is null)
        {
            Shell.Notify("Choisissez d'abord le cours et la cote.");
            return;
        }
        if (!CanReturnSheet) { Shell.Notify("Sélectionnez une feuille remise non figée."); return; }
        var (courseId, kindValue) = (Course.Id, Kind.Value);
        var form = new FormViewModel("Renvoyer la feuille", $"{Course.Number}. {Course.Name} · {Kind.Label}. La feuille redevient modifiable par l'enseignant.", async f =>
        {
            await Shell.Api.SendAsync(HttpMethod.Post, "api/deliberation/renvoi" + ScoliaClient.Query(("coursId", courseId), ("nature", kindValue)), new { reason = f.Text("motif") });
            Shell.Notify("Feuille renvoyée à l'enseignant.");
            return true;
        });
        form.Add("motif", "Motif du renvoi", required: true);
        if (await Shell.Ask(form)) await RefreshAsync();
    }

    private Task ExportSheetAsync(bool failedOnly, string format)
    {
        if (Course is null || Kind is null)
        {
            Shell.Notify("Choisissez d'abord un cours.");
            return Task.CompletedTask;
        }
        if (!CanDownloadSheet) { Shell.Notify("Le téléchargement de cette feuille n’est pas autorisé ou le serveur est indisponible."); return Task.CompletedTask; }
        if (HasUnsavedEdits || pendingMarks) { Shell.Notify("Enregistrez et synchronisez les cotes avant de télécharger le relevé."); return Task.CompletedTask; }
        var name = failedOnly ? "liste-des-echecs" : "releve-des-cotes";
        return Shell.Download("api/deliberation/feuille/export" + ScoliaClient.Query(("coursId", Course.Id), ("nature", Kind.Value),
            ("echecs", failedOnly ? "true" : "false"), ("format", format)), $"{name}.{format}");
    }

    /// <summary>Saisie en série : code de la copie, puis cote. La boîte reste ouverte pour la copie suivante.</summary>
    private async Task ByCodeAsync()
    {
        if (Course is null || Kind is null)
        {
            Shell.Notify("Choisissez d'abord le cours et la cote à encoder.");
            return;
        }
        if (!CanEditSheet || HasUnsavedEdits) { Shell.Notify("Vérifiez que la feuille est ouverte et enregistrez les modifications."); return; }
        var (courseId, kindValue, label) = (Course.Id, Kind.Value, $"{Course.Number}. {Course.Name} · {Kind.Label}");
        var last = string.Empty;
        while (true)
        {
            var form = new FormViewModel("Saisie par code anonyme", label, async f =>
            {
                var result = await Shell.Api.SendAsync<MarkByCodeResult>(HttpMethod.Post, "api/deliberation/cotes-par-code", new
                {
                    code = f.Text("code"), courseId, kind = kindValue, value = f.Amount("cote"),
                });
                last = $"{result.Code} : {result.Value:0.##}" + (result.Previous is { } p ? $" (avant {p:0.##})" : string.Empty) + $" · reste {result.Remaining} copie(s).";
                return true;
            })
            {
                Message = last.Length == 0 ? "Tapez le code inscrit sur la copie et la cote. Le nom de l'apprenant n'est jamais affiché." : $"Enregistré — {last}",
                SubmitText = "Enregistrer et continuer",
            };
            form.Add("code", "Code anonyme", required: true);
            form.Add("cote", kindValue == "Appui" ? "Moyenne d'appui (sur 10)" : "Cote", FieldKind.Amount, required: true);
            if (!await Shell.Ask(form)) break;
        }
        if (last.Length > 0) await RefreshAsync();
    }
}

/// <summary>Ligne du tableau du jury : rang, code, résultat calculé, décision et motif.</summary>
public sealed record DeliberationRowVm(Guid EnrollmentId, string Rank, string Code, string Matricule, string FullName, string Points, string Percent,
    string Missing, string Failed, string Computed, string Decision, IBrush DecisionBrush, string Mention, string Reason, bool Near, DeliberationRowDto Source);

/// <summary>
/// Délibération (ITMCD) : statistiques de la promotion, résultats calculés par le moteur unique, cas à examiner,
/// décisions motivées du jury, clôture avec mot de passe, réouverture tracée et documents officiels.
/// </summary>
public sealed class DeliberationPage : PageViewModel
{
    private ChoiceItem? promotion;
    private ChoiceItem? period;
    private DeliberationRowVm? selected;
    private bool onlyCases;
    private bool ready;
    private bool closed;
    private string subtitle = string.Empty;
    private string summary = string.Empty;
    private string juryLine = string.Empty;
    private List<DeliberationRowVm> all = [];
    private readonly Guid? initialPromotion;
    private Guid? initialEnrollment;
    private Guid? loadedPromotion;
    private string? loadedPeriod;

    public DeliberationPage(ShellViewModel shell, Guid? initialPromotion = null, Guid? initialEnrollment = null) : base(shell)
    {
        this.initialPromotion = initialPromotion;
        this.initialEnrollment = initialEnrollment;
        DocumentsCommand = new AsyncCommand(() => Shell.Run(DocumentsAsync));
        Action("Bulletins et exports", MaterialIconKind.FilePdfBox, DocumentsAsync, primary: true);
        Action("Fiche de l'apprenant", MaterialIconKind.CardAccountDetailsOutline, ShowStudentAsync, open: true);
        if (Shell.Can(Perm.DeliberationManage))
        {
            Action("Décision du jury", MaterialIconKind.Gavel, DecideAsync, row: true);
            Action("Clôturer la délibération", MaterialIconKind.LockCheck, CloseAsync);
            if (Shell.Can(Perm.StudentsRead) && Shell.Can(Perm.StudentsWrite)) Action("Préparer bulletin WhatsApp", MaterialIconKind.Whatsapp, ParentBulletinAsync, row: true);
            Action("Rouvrir", MaterialIconKind.LockOpenVariant, ReopenAsync, danger: true);
            Action("Paramètres de délibération", MaterialIconKind.Tune, () => SettingsAsync(Shell));
            Action("Créer les épreuves du jury", MaterialIconKind.FormatListChecks, CreateJuryEvaluationsAsync);
        }
        MenuAction("Bulletin (PDF)", MaterialIconKind.FilePdfBox, BulletinAsync);
        Action("Encodage des cotes", MaterialIconKind.Pen, () => Shell.Open(() => new MarksPage(Shell)));
        ActionRefresh();
    }

    public override string Title => "Délibération";
    public override string Subtitle => subtitle;
    public override MaterialIconKind Glyph => MaterialIconKind.Gavel;

    public ObservableCollection<DeliberationRowVm> Items { get; } = [];
    public ObservableCollection<CourseStatDto> CourseStats { get; } = [];
    public IReadOnlyList<ChoiceItem> Promotions { get; private set; } = [];
    public IReadOnlyList<ChoiceItem> Periods { get; } = Labels.DeliberationPeriods;
    public string Summary { get => summary; private set => Set(ref summary, value); }
    public string JuryLine { get => juryLine; private set => Set(ref juryLine, value); }
    public bool IsClosed { get => closed; private set => Set(ref closed, value); }

    public AsyncCommand DocumentsCommand { get; }
    public bool CanExport => loadedPromotion is { } pid && pid == PromotionId && loadedPeriod == PeriodValue;
    public string DocumentsHint => !CanExport ? "Actualisez les résultats avant d'exporter."
        : $"{(IsClosed ? "Session clôturée" : "Session ouverte : documents provisoires")} · sélectionnez un apprenant pour son bulletin, ou exportez la promotion.";
    public ChoiceItem? Promotion { get => promotion; set { if (Set(ref promotion, value) && ready) { InvalidateBoard(); _ = Shell.Run(RefreshAsync); } } }
    public ChoiceItem? Period { get => period; set { if (Set(ref period, value) && ready) { InvalidateBoard(); _ = Shell.Run(RefreshAsync); } } }
    public DeliberationRowVm? Selected { get => selected; set => Set(ref selected, value); }

    private void InvalidateBoard()
    {
        loadedPromotion = null;
        loadedPeriod = null;
        Selected = null;
        all.Clear();
        Items.Clear();
        CourseStats.Clear();
        Summary = string.Empty;
        JuryLine = "Chargement des résultats…";
        IsClosed = false;
        Raise(nameof(CanExport));
        Raise(nameof(DocumentsHint));
    }

    /// <summary>Cas à examiner : dossiers proches du seuil ou avec une seule cote manquante, sans décision du jury.</summary>
    public bool OnlyCases { get => onlyCases; set { if (Set(ref onlyCases, value)) Fill(); } }

    private Guid? PromotionId => Promotion?.Value is { Length: > 0 } v ? Guid.Parse(v) : null;
    private string PeriodValue => Period?.Value ?? "S1";

    public override async Task LoadAsync()
    {
        if (!ready)
        {
            Promotions = await PromotionChoicesAsync(withAll: false);
            promotion = initialPromotion is { } initial
                ? Promotions.FirstOrDefault(p => p.Value == initial.ToString())
                : (Promotions.Count > 0 ? Promotions[0] : null);
            if (initialPromotion is not null && promotion is null)
                Shell.Notify("Cette inscription ne relève pas d'une promotion de l'année scolaire courante.");
            period = Periods[0];
            Raise(nameof(Promotions));
            Raise(nameof(Promotion));
            Raise(nameof(Period));
            ready = true;
        }
        if (PromotionId is not { } pid) { subtitle = "Aucune promotion"; Raise(nameof(Subtitle)); return; }
        var requestedPeriod = PeriodValue;
        var board = await Shell.Api.GetAsync<DeliberationBoardDto>("api/deliberation/resultats" + ScoliaClient.Query(("promotionId", pid), ("periode", requestedPeriod)));
        if (PromotionId != pid || PeriodValue != requestedPeriod) return;
        loadedPromotion = pid;
        loadedPeriod = requestedPeriod;
        IsClosed = board.Status == "Clôturée";
        all = board.Rows.Select(r => new DeliberationRowVm(r.EnrollmentId, r.Rank?.ToString(CultureInfo.InvariantCulture) ?? "—", r.Code ?? "—", r.Matricule, r.FullName,
            $"{r.Points:0.##} / {r.Max:0.##}", $"{r.Percent:0.##} %", r.Missing == 0 ? string.Empty : r.Missing.ToString(CultureInfo.InvariantCulture),
            r.Failed == 0 ? string.Empty : r.Failed.ToString(CultureInfo.InvariantCulture), r.Computed, r.Grade is { } g ? $"{r.Decision} ({g})" : r.Decision,
            ThemeBrush.Get(Tone(r.Decision)), r.Mention,
            r.JuryReason ?? (r.NearThreshold ? "À examiner" : string.Empty), r.NearThreshold, r)).ToList();
        Fill();
        if (initialEnrollment is { } selectedId)
        {
            Selected = Items.FirstOrDefault(r => r.EnrollmentId == selectedId);
            if (Selected is null) Shell.Notify("L'apprenant ne figure pas parmi les résultats de cette promotion.");
            initialEnrollment = null;
        }
        Raise(nameof(CanExport));
        Raise(nameof(DocumentsHint));
        CourseStats.Clear();
        foreach (var c in board.Courses) CourseStats.Add(c);
        Summary = $"{board.Students} apprenant(s) · {board.Admitted} admis · {board.Failed} ajourné(s) · {board.Incomplete} incomplet(s) · réussite {board.SuccessRate:0.##} % · seuil {board.PassPercent:0.##} %";
        JuryLine = IsClosed
            ? $"Clôturée le {board.ClosedAtUtc!.Value.ToLocalTime():dd/MM/yyyy HH:mm} par {board.ClosedBy} · président : {board.President}"
            : board.ReopenCount > 0 ? $"Session rouverte ({board.ReopenCount}) : {board.LastReopenReason}" : "Session ouverte : résultats provisoires, recalculés à chaque cote.";
        subtitle = $"{board.Promotion} · {board.PeriodLabel} · {board.AcademicYear} · {board.Status}";
        Raise(nameof(Subtitle));
    }

    private void Fill()
    {
        var selectedId = Selected?.EnrollmentId;
        Items.Clear();
        foreach (var r in onlyCases ? all.Where(r => r.Near) : all) Items.Add(r);
        Selected = Items.FirstOrDefault(r => r.EnrollmentId == selectedId);
    }

    internal async Task LoadForFlutterAsync(string? promotionId, string? periodId, bool cases)
    {
        if (!ready)
        {
            Promotions = await PromotionChoicesAsync(withAll: false);
            ready = true;
            Raise(nameof(Promotions));
        }
        promotion = string.IsNullOrEmpty(promotionId) ? (Promotions.Count > 0 ? Promotions[0] : null)
            : Promotions.FirstOrDefault(p => p.Value == promotionId) ?? throw new ArgumentException("Promotion invalide.");
        period = string.IsNullOrEmpty(periodId) ? Periods[0]
            : Periods.FirstOrDefault(p => p.Value == periodId) ?? throw new ArgumentException("Période invalide.");
        onlyCases = cases;
        InvalidateBoard();
        Raise(nameof(Promotion)); Raise(nameof(Period)); Raise(nameof(OnlyCases));
        await LoadAsync();
    }

    internal Task ExportForFlutterAsync(string document, Guid? enrollmentId)
    {
        if (PromotionId is null) throw new InvalidOperationException("Sélectionnez une promotion.");
        if (document == "bulletin")
        {
            Selected = Items.FirstOrDefault(r => r.EnrollmentId == enrollmentId)
                ?? throw new UnauthorizedAccessException("Dossier non proposé.");
            return BulletinAsync();
        }
        return document switch
        {
            "pv" => DownloadAsync("proces-verbal.pdf", null, "proces-verbal.pdf"),
            "grille-pdf" => DownloadAsync("grille", "pdf", "grille-des-cotes.pdf"),
            "grille-xlsx" => DownloadAsync("grille", "xlsx", "grille-des-cotes.xlsx"),
            "palmares" => DownloadAsync("palmares", "pdf", "palmares.pdf"),
            "bulletins" => DownloadAsync("bulletins.pdf", null, "bulletins-deliberation.pdf"),
            _ => throw new ArgumentException("Document invalide."),
        };
    }

    private static string Tone(string decision) => decision switch
    {
        _ when decision.StartsWith("Admis", StringComparison.Ordinal) => "ToneGreen",
        "Incomplet" => "ToneOrange",
        _ => "ToneRed",
    };

    private async Task ShowStudentAsync()
    {
        if (!CanExport || Selected is not { } row || PromotionId is not { } pid) return;
        var detail = await Shell.Api.GetAsync<StudentDeliberationDto>($"api/deliberation/resultats/{row.EnrollmentId}" + ScoliaClient.Query(("promotionId", pid), ("periode", PeriodValue)));
        var lines = detail.Courses.Select(c => $"{c.Number}. {c.Course} ({c.Semester}) : "
            + (c.Graded ? $"{c.Points:0.##} / {c.Max:0.##}" + (c.Bonus > 0 ? $" dont appui +{c.Bonus:0.##}" : string.Empty) + (c.Failed ? " · ÉCHEC" : string.Empty) : "COTE MANQUANTE"));
        var r = detail.Result;
        if (r.Totals is { } t)
            lines = lines.Append(string.Empty).Append($"TOTAL 1 (épreuves) {t.Total1:0.##}/{t.Total1Max:0.##} · SOUS-TOTAL 1 (cours) {t.Subtotal1:0.##}/{t.Subtotal1Max:0.##} · "
                + $"SOUS-TOTAL 2 (blocs) {t.Subtotal2:0.##}/{t.Subtotal2Max:0.##} · TOTAL 2 {t.Total2:0.##}/{t.Total2Max:0.##} · TOTAL GÉNÉRAL {t.General:0.##}/{t.GeneralMax:0.##}"
                + (r.Grade is { } g ? $" · code {g}" : string.Empty));
        var form = new FormViewModel(Infrastructure.Format.NameAndCode(r.FullName, r.Matricule), $"{detail.Promotion} · {detail.Period} · {r.Percent:0.##} % · mention {r.Mention} · {r.Decision}", _ => Task.FromResult(true))
        {
            Message = string.Join(Environment.NewLine, lines) + (r.JuryReason is null ? string.Empty : $"{Environment.NewLine}{Environment.NewLine}Décision du jury : {r.JuryReason}"),
            SubmitText = "Fermer",
            ShowCancel = false,
        };
        await Shell.Ask(form);
    }

    private async Task DecideAsync()
    {
        if (!CanExport || Selected is not { } row || PromotionId is not { } pid) return;
        if (IsClosed)
        {
            Shell.Notify("Délibération clôturée : rouvrez-la, avec un motif, pour changer une décision.");
            return;
        }
        var choices = new List<ChoiceItem> { new(string.Empty, $"Résultat calculé ({row.Computed})"), new("Admis", "Admis par délibération"), new("Ajourné", "Ajourné par délibération") };
        var form = new FormViewModel("Décision du jury", $"{row.FullName} · {row.Percent} · calculé : {row.Computed}. Les cotes ne sont jamais modifiées.", async f =>
        {
            await Shell.Api.SendAsync(HttpMethod.Put, "api/deliberation/decisions", new
            {
                promotionId = pid, period = PeriodValue, enrollmentId = row.EnrollmentId, outcome = f.ChoiceValue("decision") is { Length: > 0 } d ? d : null, reason = f.OptionalText("motif"),
            });
            Shell.Notify("Décision du jury enregistrée.");
            return true;
        });
        form.AddChoice("decision", "Décision", choices, row.Source.JuryOutcome is { } current ? (current.StartsWith("Admis", StringComparison.Ordinal) ? "Admis" : "Ajourné") : string.Empty, required: false);
        form.Add("motif", "Motif (obligatoire pour une décision du jury)", FieldKind.Multiline, row.Source.JuryReason);
        if (await Shell.Ask(form)) await RefreshAsync();
    }

    private async Task CloseAsync()
    {
        if (!CanExport || PromotionId is not { } pid) { Shell.Notify("Actualisez les résultats de la promotion avant de continuer."); return; }
        if (IsClosed) { Shell.Notify("Cette délibération est déjà clôturée."); return; }
        var requestedPeriod = PeriodValue;
        var query = ScoliaClient.Query(("promotionId", pid), ("periode", requestedPeriod));
        // Un contrôle de clôture doit provenir du serveur, jamais d'une copie hors ligne.
        var boardTask = Shell.Api.GetFreshAsync<DeliberationBoardDto>("api/deliberation/resultats" + query);
        var progressTask = Shell.Api.GetFreshAsync<EncodingProgressDto>("api/deliberation/suivi" + query);
        var authoritiesTask = Shell.Api.GetFreshAsync<AuthoritiesDto>("api/deliberation/autorites");
        await Task.WhenAll(boardTask, progressTask, authoritiesTask);
        var board = await boardTask;
        var progress = await progressTask;
        var authorities = await authoritiesTask;
        if (PromotionId != pid || PeriodValue != requestedPeriod) { Shell.Notify("La sélection a changé. Relancez le contrôle."); return; }
        if (board.Status == "Clôturée") { await RefreshAsync(); Shell.Notify("Cette délibération est déjà clôturée."); return; }
        if (board.Rows.Count == 0 || board.Courses.Count == 0)
        {
            Shell.Notify("Il faut au moins un apprenant et un cours actif pour clôturer.");
            return;
        }
        if (string.IsNullOrWhiteSpace(board.ReviewKey))
        {
            Shell.Notify("Le serveur ne prend pas encore en charge le contrôle de clôture. Mettez-le à jour.");
            return;
        }
        var incomplete = board.Rows.Count(r => r.Missing > 0 && r.JuryOutcome is null);
        var missing = board.Rows.Sum(r => r.Missing);
        var unsubmitted = progress.Rows.Count(r => r.Students > 0 && !r.Locked && r.SubmittedAtUtc is null);
        var description = $"{board.Promotion} · {board.PeriodLabel} · {board.AcademicYear}. Les résultats seront figés et les cotes verrouillées.";
        var form = new FormViewModel("Contrôle avant clôture", description, async f =>
        {
            if (PromotionId != pid || PeriodValue != requestedPeriod) throw new InvalidOperationException("La sélection a changé. Relancez le contrôle.");
            if (!f.Flag("verification")) throw new InvalidOperationException("Confirmez avoir relu les résultats et les feuilles.");
            var reason = incomplete > 0 ? f.Text("motifIncomplets") : null;
            if (incomplete > 0 && (reason is null || reason.Length is < 10 or > 500))
                throw new InvalidOperationException("Justifiez la clôture exceptionnelle des dossiers incomplets (10 à 500 caractères).");
            await Shell.Api.SendAsync(HttpMethod.Post, "api/deliberation/cloture", new
            {
                promotionId = pid, period = requestedPeriod, password = f.Text("motdepasse"), president = f.Text("president"),
                members = f.OptionalText("membres"), notes = f.OptionalText("notes"), reviewKey = board.ReviewKey, incompleteReason = reason,
            });
            Shell.Notify("Délibération clôturée. Le procès-verbal est disponible.");
            return true;
        })
        {
            Message = $"{board.Students} apprenant(s) · {board.Courses.Count} cours · {missing} cote(s) manquante(s) · {unsubmitted} feuille(s) non remises. " +
                (incomplete > 0 ? $"{incomplete} dossier(s) sans décision seront ajournés si vous clôturez exceptionnellement." : "Toutes les décisions nécessaires ont été prises."),
            SubmitText = "Clôturer",
        };
        if (missing > 0)
        {
            var courses = board.Courses.Where(c => c.Missing > 0).OrderByDescending(c => c.Missing).ToList();
            var sample = string.Join(" · ", courses.Take(5).Select(c => $"{c.Course} : {c.Missing}"));
            form.AddHeader("Cotes à vérifier", sample + (courses.Count > 5 ? $" · et {courses.Count - 5} autre(s) cours" : string.Empty) + ". Une cote de zéro est une cote saisie.");
        }
        if (unsubmitted > 0) form.AddHeader("Feuilles non remises", "Consultez le suivi de l’encodage. Les cotes saisies directement par le jury peuvent être valides sans remise de l’enseignant.");
        if (incomplete > 0) form.Add("motifIncomplets", "Motif de clôture exceptionnelle", FieldKind.Multiline, required: true);
        form.AddFlag("verification", "J’ai vérifié les cotes, les feuilles et les décisions du jury", false);
        form.Add("president", "Président du jury", value: authorities.JuryPresident, required: true);
        form.Add("membres", "Membres présents", FieldKind.Multiline,
            value: authorities.JuryMembers is { Count: > 0 } m ? string.Join(Environment.NewLine, m) : null,
            hint: "Vide : les membres enregistrés dans « Autorités et jury ».");
        form.Add("notes", "Observations", FieldKind.Multiline);
        form.Add("motdepasse", "Votre mot de passe (confirmation)", FieldKind.Secret, required: true);
        if (await Shell.Ask(form)) await RefreshAsync();
    }

    private async Task ReopenAsync()
    {
        if (!CanExport || PromotionId is not { } pid) { Shell.Notify("Actualisez les résultats de la promotion avant de continuer."); return; }
        if (!IsClosed)
        {
            Shell.Notify("Cette délibération n'est pas clôturée.");
            return;
        }
        var form = new FormViewModel("Rouvrir la délibération", "Les résultats figés sont retirés ; la réouverture et son motif restent au journal d'audit.", async f =>
        {
            await Shell.Api.SendAsync(HttpMethod.Post, "api/deliberation/reouverture", new { promotionId = pid, period = PeriodValue, password = f.Text("motdepasse"), reason = f.Text("motif") });
            Shell.Notify("Délibération rouverte.");
            return true;
        }) { SubmitText = "Rouvrir", Danger = true };
        form.Add("motif", "Motif (10 caractères au moins)", FieldKind.Multiline, required: true);
        form.Add("motdepasse", "Votre mot de passe (confirmation)", FieldKind.Secret, required: true);
        if (await Shell.Ask(form)) await RefreshAsync();
    }

    private async Task DocumentsAsync()
    {
        if (!CanExport || PromotionId is not { } pid)
        {
            Shell.Notify("Sélectionnez une promotion et attendez le chargement des résultats.");
            return;
        }
        var periodId = PeriodValue;
        var learner = Selected;
        var choices = new List<ChoiceItem>();
        if (learner is not null) choices.Add(new("bulletin", $"Bulletin individuel (PDF) · {learner.FullName}"));
        choices.AddRange([
            new("bulletins", "Tous les bulletins de la promotion (PDF)"),
            new("grille-pdf", "Grille des cotes de la promotion (PDF)"),
            new("grille-xlsx", "Grille des cotes de la promotion (Excel)"),
            new("pv", "Procès-verbal (PDF)"),
            new("palmares", "Palmarès (PDF)"),
        ]);
        if (Shell.Can(Perm.DeliberationManage)) choices.Add(new("grilles", "Grilles de toutes les promotions (Excel)"));
        string? document = null;
        var form = new FormViewModel("Bulletins et exports",
            $"{Promotion?.Label} · {Period?.Label} · {(IsClosed ? "Clôturée" : "Provisoire")}", f =>
            {
                document = f.ChoiceValue("document");
                return Task.FromResult(true);
            })
        {
            Message = learner is null
                ? "Pour télécharger un bulletin individuel, revenez puis sélectionnez un apprenant."
                : $"Apprenant sélectionné : {learner.FullName}.",
            SubmitText = "Télécharger",
        };
        form.AddChoice("document", "Document", choices, required: true);
        if (!await Shell.Ask(form)) return;
        if (!CanExport || PromotionId != pid || PeriodValue != periodId)
        {
            Shell.Notify("La promotion ou la période a changé : choisissez de nouveau le document.");
            return;
        }
        if (document == "grilles")
        {
            await Shell.Download("api/deliberation/grilles.xlsx" + ScoliaClient.Query(("periode", periodId)),
                "grilles-deliberation-toutes-promotions.xlsx");
            return;
        }
        if (document is not null)
        {
            if (document == "bulletin" && !Items.Any(r => r.EnrollmentId == learner?.EnrollmentId))
            {
                Shell.Notify("L'apprenant sélectionné n'est plus disponible. Actualisez les résultats.");
                return;
            }
            await ExportForFlutterAsync(document, learner?.EnrollmentId);
        }
    }

    private Task DownloadAsync(string path, string? format, string fileName)
    {
        if (CanExport && PromotionId is { } pid)
            return Shell.Download($"api/deliberation/{path}" + ScoliaClient.Query(("promotionId", pid), ("periode", PeriodValue), ("format", format)), fileName);
        Shell.Notify("Actualisez les résultats avant de télécharger un document.");
        return Task.CompletedTask;
    }

    private sealed record ParentBulletinContact(Guid EnrollmentId, string FullName, string Promotion, string AcademicYear, string Period, DateTime ClosedAtUtc, string? ParentPhone);

    private async Task ParentBulletinAsync()
    {
        if (!CanExport || !IsClosed || PromotionId is not { } pid || Selected is not { } learner)
        { Shell.Notify("Sélectionnez un apprenant dans une délibération clôturée."); return; }
        var account = Shell.Session;
        var periodId = PeriodValue;
        bool Current() => account is not null && ReferenceEquals(account, Shell.Session) && !Shell.IsLocked &&
            Shell.Can(Perm.DeliberationManage) && Shell.Can(Perm.StudentsRead) && Shell.Can(Perm.StudentsWrite) && CanExport && IsClosed &&
            PromotionId == pid && PeriodValue == periodId && Selected?.EnrollmentId == learner.EnrollmentId;
        if (!Current()) return;
        var query = ScoliaClient.Query(("promotionId", pid), ("periode", periodId), ("inscriptionId", learner.EnrollmentId));
        var target = await Shell.Api.GetFreshAsync<ParentBulletinContact>("api/deliberation/bulletin-parent" + query);
        if (!Current() || target.EnrollmentId != learner.EnrollmentId || ParentWhatsApp.Digits(target.ParentPhone) is not { } number)
        { Shell.Notify("Contact parent manquant, invalide ou sélection modifiée."); return; }
        if (!await Shell.Confirm("Confirmer le parent du bulletin", $"{target.FullName} · {target.Promotion} · {target.AcademicYear} · {target.Period} · +{number}. Confirmez l’identité et l’autorisation du parent à recevoir ce bulletin confidentiel. Vous devrez joindre le PDF individuel et envoyer vous-même.", "Parent vérifié et consentant") || !Current()) return;
        var data = await Shell.Api.DownloadAsync("api/deliberation/bulletin-parent.pdf" + ScoliaClient.Query(("promotionId", pid), ("periode", periodId), ("inscriptionId", learner.EnrollmentId), ("closedAtUtc", target.ClosedAtUtc.ToString("O", CultureInfo.InvariantCulture))));
        var check = await Shell.Api.GetFreshAsync<ParentBulletinContact>("api/deliberation/bulletin-parent" + query);
        if (!Current() || check.EnrollmentId != target.EnrollmentId || check.ClosedAtUtc != target.ClosedAtUtc || ParentWhatsApp.Digits(check.ParentPhone) != number)
        { Shell.Notify("Le dossier, son parent ou la clôture a changé. Aucun bulletin préparé."); return; }
        var journal = await Shell.Api.SendAsync<ParentPreparationResult>(HttpMethod.Post, "api/notifications-parents/bulletin/preparer", new { enrollmentId = learner.EnrollmentId, expectedParent = number, consentAttested = true, promotionId = pid, period = periodId, closedAtUtc = target.ClosedAtUtc });
        if (!Current()) return;
        if (journal.Status != "manual-prepared") { Shell.Notify(journal.Notice); return; }
        var path = Files.Save(data, $"bulletin-individuel-{learner.EnrollmentId:N}.pdf");
        Shell.Notify($"PDF préparé : {path}. Vérifiez le bulletin individuel avant de transmettre.");
        Files.Open(path);
        if (!await Shell.Confirm("Joindre le bulletin dans WhatsApp", $"Joignez uniquement {Path.GetFileName(path)} au parent +{number}, puis envoyez vous-même. Supprimez la copie locale après usage.", "Ouvrir le chat vérifié") || !Current()) return;
        Files.Open(ParentWhatsApp.Link(number, "Bonjour, votre bulletin scolaire est disponible. Ce message est destiné au parent ou tuteur autorisé."));
    }

    private Task BulletinAsync()
    {
        if (CanExport && Selected is { } row && PromotionId is { } pid)
            return Shell.Download("api/deliberation/bulletin.pdf" + ScoliaClient.Query(("promotionId", pid), ("periode", PeriodValue), ("inscriptionId", row.EnrollmentId)), $"bulletin-{row.Matricule}.pdf");
        Shell.Notify("Sélectionnez un apprenant dans les résultats actualisés.");
        return Task.CompletedTask;
    }

    /// <summary>Autorités de l'année (projet Délibération) : elles signent le bulletin, la grille et le procès-verbal.</summary>
    public static Task AuthoritiesAsync(ShellViewModel shell) => shell.Open(() => new DeliberationSettingsPage(shell));

    /// <summary>Crée les épreuves du jury standard (stage, situation, dossier, épreuve d'intégration, blocs) dans la promotion.</summary>
    private async Task CreateJuryEvaluationsAsync()
    {
        if (!CanExport || PromotionId is not { } pid) { Shell.Notify("Actualisez les résultats de la promotion avant de continuer."); return; }
        if (!await Shell.Confirm("Épreuves du jury", $"{Promotion?.Label} : création du stage (150), de la situation d'intégration (50), du dossier d'évaluation (90), "
            + "de l'épreuve d'intégration (225) et des blocs prévention (60), diagnostic (50) et gestion (50). Elles ne comptent qu'au jury annuel et restent modifiables dans « Cours et notes ».", "Créer"))
            return;
        var result = await Shell.Api.SendAsync<JuryEvaluationsResult>(HttpMethod.Post, "api/deliberation/epreuves-jury" + ScoliaClient.Query(("promotionId", pid)), new { });
        Shell.Notify(result.Created == 0 ? "Les épreuves du jury existaient déjà." : $"{Format.Count(result.Created, "épreuve créée", "épreuves créées")}.");
        await RefreshAsync();
    }

    /// <summary>Les réglages se trouvent dans la page « Paramètres de délibération », rangés par blocs.</summary>
    public static Task SettingsAsync(ShellViewModel shell) => shell.Open(() => new DeliberationSettingsPage(shell));
}

/// <summary>Ligne vérifiable du suivi : identité de la feuille, état et accusé de remise.</summary>
public sealed record EncodingProgressRowVm(Guid CourseId, Guid PromotionId, string Promotion, string Number, string Course,
    string KindValue, string Kind, string Teacher, string Progress, string Percent, string Failed, string Average, string Status,
    IBrush StatusBrush, DateTime? SubmittedAtUtc, string? SubmittedBy, bool Locked, int Graded, int Students)
{
    public string Id => $"{CourseId}:{KindValue}";
    public bool Received => SubmittedAtUtc is not null;
    public bool NeedsFollowUp => Students > 0 && !Locked && (!Received || Graded < Students);
    public string Receipt => SubmittedAtUtc is { } at
        ? $"Reçue le {at.ToLocalTime():dd/MM/yyyy à HH:mm}" + (string.IsNullOrWhiteSpace(SubmittedBy) ? "" : $" · {SubmittedBy}")
        : "Pas encore remise";
    public string Identification => $"{Promotion} · {Kind}";
}

/// <summary>Le secrétariat voit les notes enregistrées, distingue les feuilles remises et ouvre exactement la bonne feuille.</summary>
public sealed class EncodingProgressPage : PageViewModel
{
    private static readonly IReadOnlyList<ChoiceItem> AllPeriods =
        [new(string.Empty, "Toute l'année (S1, S2 et jury)"), new("S1", "Premier semestre"), new("S2", "Second semestre")];
    private static readonly IReadOnlyList<ChoiceItem> AllStates =
        [new("", "Toutes les feuilles"), new("received", "Remises reçues"), new("late", "À remettre / à revoir")];

    private ChoiceItem? promotion;
    private ChoiceItem? period;
    private ChoiceItem? receiptFilter = AllStates[0];
    private bool ready;
    private int loadRequest;
    private string subtitle = string.Empty;
    private string summary = string.Empty;
    private string sourceStatus = "Chargement…";
    private List<EncodingProgressRowVm> all = [];
    private EncodingProgressRowVm? selected;

    public EncodingProgressPage(ShellViewModel shell) : base(shell)
    {
        Action("Ouvrir la feuille", MaterialIconKind.FileDocumentOutline, OpenSelectedAsync, open: true);
        OpenSelected = Actions[^1].Command;
        if (CanImportTransfer)
        {
            Action("Importer un classeur de cotes", MaterialIconKind.FileExcel, ImportTransferAsync, primary: true);
            ImportTransfer = Actions[^1].Command;
        }
        Action("Suivi (PDF)", MaterialIconKind.FilePdfBox, () => ExportAsync("pdf"));
        Action("Suivi (Excel)", MaterialIconKind.FileExcel, () => ExportAsync("xlsx"));
        ActionRefresh();
    }

    public override string Title => "Réception et suivi des cotes";
    public override string Subtitle => subtitle;
    public override MaterialIconKind Glyph => MaterialIconKind.ProgressClock;

    public ObservableCollection<EncodingProgressRowVm> Items { get; } = [];
    public IReadOnlyList<ChoiceItem> Promotions { get; private set; } = [];
    public IReadOnlyList<ChoiceItem> Periods { get; } = AllPeriods;
    public IReadOnlyList<ChoiceItem> ReceiptFilters { get; } = AllStates;
    public string Summary { get => summary; private set => Set(ref summary, value); }
    public string SourceStatus { get => sourceStatus; private set => Set(ref sourceStatus, value); }
    public EncodingProgressRowVm? Selected { get => selected; set { if (Set(ref selected, value)) Raise(nameof(HasSelection)); } }
    public bool HasSelection => Selected is not null && Items.Contains(Selected);
    public System.Windows.Input.ICommand OpenSelected { get; }
    public System.Windows.Input.ICommand? ImportTransfer { get; }
    public bool CanImportTransfer => Shell.Can(Perm.DeliberationManage) && Shell.Can(Perm.AcademicsWrite);
    private async Task ImportTransferAsync()
    {
        if (await MarkTransferWorkflow.ImportAsync(Shell)) await RefreshAsync();
    }

    public ChoiceItem? Promotion { get => promotion; set { if (Set(ref promotion, value) && ready) ChangeFilter(); } }
    public ChoiceItem? Period { get => period; set { if (Set(ref period, value) && ready) ChangeFilter(); } }
    public ChoiceItem? ReceiptFilter
    {
        get => receiptFilter;
        set { if (Set(ref receiptFilter, value)) { Raise(nameof(OnlyLate)); Fill(); } }
    }
    // Conserver la compatibilité de la commande historique Flutter.
    public bool OnlyLate { get => ReceiptFilter?.Value == "late"; set => ReceiptFilter = value ? AllStates[2] : AllStates[0]; }

    private void ChangeFilter()
    {
        ++loadRequest;
        all = [];
        Fill();
        Summary = string.Empty;
        SourceStatus = "Chargement de la sélection…";
        _ = Shell.Run(RefreshAsync);
    }

    private Guid? PromotionId => Promotion?.Value is { Length: > 0 } v ? Guid.Parse(v) : null;

    public override async Task LoadAsync()
    {
        if (!ready)
        {
            Promotions = await PromotionChoicesAsync(withAll: true);
            promotion = Promotions.Count > 0 ? Promotions[0] : null;
            period = AllPeriods[0];
            Raise(nameof(Promotions)); Raise(nameof(Promotion)); Raise(nameof(Period));
            ready = true;
        }
        var request = ++loadRequest;
        var targetPromotion = PromotionId;
        var targetPeriod = Period?.Value;
        var path = "api/deliberation/suivi" + ScoliaClient.Query(("promotionId", targetPromotion),
            ("periode", targetPeriod is { Length: > 0 } ? targetPeriod : null));
        SourceStatus = "Lecture du serveur…";
        var fresh = Shell.Api.IsOnline;
        EncodingProgressDto data;
        try { data = fresh ? await Shell.Api.GetFreshAsync<EncodingProgressDto>(path) : await Shell.Api.GetAsync<EncodingProgressDto>(path); }
        catch (OfflineException) when (!Shell.Api.IsOnline)
        { fresh = false; data = await Shell.Api.GetAsync<EncodingProgressDto>(path); }
        catch (ApiException)
        {
            if (request == loadRequest) SourceStatus = "Actualisation impossible : les anciennes données ne confirment pas de nouvelle remise.";
            throw;
        }
        if (request != loadRequest || PromotionId != targetPromotion || Period?.Value != targetPeriod) return;
        all = data.Rows.Select(r => new EncodingProgressRowVm(r.CourseId, r.PromotionId, r.Promotion, r.Number.ToString(CultureInfo.InvariantCulture), r.Course,
            r.Kind, r.Kind, r.TeacherName ?? "Non attribué", $"{r.Graded} / {r.Students} · {r.Percent:0.#} %", $"{r.Percent:0.#} %",
            r.Failed == 0 ? string.Empty : r.Failed.ToString(CultureInfo.InvariantCulture),
            r.Average is { } a ? a.ToString("0.##") : "—", r.Status,
            ThemeBrush.Get(r.Status switch { "Figé" => "ToneIndigo", "Remis" => "ToneGreen", "Remis · incomplet" => "ToneRed", "Complet" => "ToneTeal", "En cours" => "ToneOrange", _ => "ToneRed" }),
            r.SubmittedAtUtc, r.SubmittedBy, r.Locked, r.Graded, r.Students)).ToList();
        Fill();
        Summary = $"{data.GradedMarks}/{data.ExpectedMarks} cotes enregistrées ({data.Percent:0.#} %) · "
            + $"{data.Submitted} feuilles officiellement remises · {all.Count(r => r.NeedsFollowUp)} à remettre ou à revoir.";
        SourceStatus = fresh ? $"Relevé du serveur à {DateTime.Now:HH:mm}" : "Dernière copie disponible hors ligne · nouvelles réceptions non confirmées.";
        subtitle = $"{data.PeriodLabel} · {data.AcademicYear}";
        Raise(nameof(Subtitle));
    }

    private void Fill()
    {
        var keep = Selected?.Id;
        var visible = ReceiptFilter?.Value switch
        {
            "received" => all.Where(r => r.Received),
            "late" => all.Where(r => r.NeedsFollowUp),
            _ => all.AsEnumerable(),
        };
        Items.Clear();
        foreach (var row in visible) Items.Add(row);
        Selected = keep is null ? null : Items.FirstOrDefault(r => r.Id == keep);
        Raise(nameof(HasSelection));
    }

    private Task OpenSelectedAsync()
    {
        if (Selected is not { } row || !Items.Contains(row))
        {
            Shell.Notify("Sélectionnez une feuille pour consulter ses cotes.");
            return Task.CompletedTask;
        }
        return Shell.Open(() => new MarksPage(Shell, row.PromotionId, row.CourseId, row.KindValue));
    }

    internal async Task LoadForFlutterAsync(string? promotionId, string? periodId, bool late)
    {
        if (!ready)
        {
            Promotions = await PromotionChoicesAsync(withAll: true);
            ready = true;
            Raise(nameof(Promotions));
        }
        promotion = string.IsNullOrEmpty(promotionId) ? (Promotions.Count > 0 ? Promotions[0] : null)
            : Promotions.FirstOrDefault(p => p.Value == promotionId) ?? throw new ArgumentException("Promotion invalide.");
        period = string.IsNullOrEmpty(periodId) ? Periods[0]
            : Periods.FirstOrDefault(p => p.Value == periodId) ?? throw new ArgumentException("Période invalide.");
        receiptFilter = late ? AllStates[2] : AllStates[0];
        Raise(nameof(Promotion)); Raise(nameof(Period)); Raise(nameof(OnlyLate)); Raise(nameof(ReceiptFilter));
        await LoadAsync();
    }

    internal Task ExportForFlutterAsync(string format) => format is "pdf" or "xlsx"
        ? ExportAsync(format) : throw new ArgumentException("Format invalide.");

    private async Task ExportAsync(string format)
    {
        if (ReceiptFilter?.Value is { Length: > 0 })
        {
            Shell.Notify("Pour exporter le suivi complet de cette promotion et période, choisissez « Toutes les feuilles ».");
            return;
        }
        await Shell.Download("api/deliberation/suivi/export" + ScoliaClient.Query(("promotionId", PromotionId),
            ("periode", Period?.Value is { Length: > 0 } p ? p : null), ("format", format)), $"suivi-encodage.{format}");
    }
}

/// <summary>
/// Paramètres de délibération, rangés en blocs comme dans le projet Délibération : encodage des cotes par les enseignants
/// (« Paramètres profs »), règles de la délibération, autorités (administration et jury) et épreuves du jury.
/// Le secrétariat y trouve en un seul endroit tout ce qui gouverne la gestion des cotes.
/// </summary>
public sealed class DeliberationSettingsPage : PageViewModel
{
    private bool s1 = true, s2 = true, support = true, updates, downloads = true;
    private string pass = "60", prefect = string.Empty, principal = string.Empty, president = string.Empty, secretary = string.Empty;
    private string member1 = string.Empty, member2 = string.Empty, member3 = string.Empty, member4 = string.Empty;
    private ChoiceItem? promotion;
    private string subtitle = string.Empty;

    public DeliberationSettingsPage(ShellViewModel shell) : base(shell)
    {
        Action("Enregistrer les paramètres", MaterialIconKind.ContentSave, SaveSettingsAsync, primary: true);
        Action("Enregistrer les autorités", MaterialIconKind.AccountCheck, SaveAuthoritiesAsync);
        Action("Encodage des cotes", MaterialIconKind.Pen, () => Shell.Open(() => new MarksPage(Shell)));
        Action("Délibération", MaterialIconKind.Gavel, () => Shell.Open(() => new DeliberationPage(Shell)));
        ActionRefresh();
    }

    public override string Title => "Paramètres de délibération";
    public override string Subtitle => subtitle;
    public override MaterialIconKind Glyph => MaterialIconKind.Tune;

    // Bloc 1 — Encodage des cotes par les enseignants (« Paramètres profs »).
    public bool EncodingS1Open { get => s1; set => Set(ref s1, value); }
    public bool EncodingS2Open { get => s2; set => Set(ref s2, value); }
    public bool SupportEnabled { get => support; set => Set(ref support, value); }
    public bool TeacherUpdates { get => updates; set => Set(ref updates, value); }
    public bool TeacherDownloads { get => downloads; set => Set(ref downloads, value); }

    // Bloc 2 — Règles de la délibération.
    public string PassPercent { get => pass; set => Set(ref pass, value); }
    public string Rules =>
        "Cote d'un cours de 0 au maxima ; échec sous la moitié du maxima. Moyenne d'appui sur 10 : si la cote ne dépasse pas 75 % du maxima, "
        + "elle ajoute jusqu'à 25 % du maxima. Cours annuel : moyenne du S1 et du S2. Admis au seuil sans cote manquante ; mentions A (90 %), "
        + "B (80 %), C (70 %), D (60 %), E. Jury annuel : codes P (réussite partout), A (cours en échec), E (sous le seuil).";

    // Bloc 3 — Autorités : administration.
    public string Prefect { get => prefect; set => Set(ref prefect, value); }
    public string Principal { get => principal; set => Set(ref principal, value); }

    // Bloc 4 — Autorités : jury.
    public string JuryPresident { get => president; set => Set(ref president, value); }
    public string JurySecretary { get => secretary; set => Set(ref secretary, value); }
    public string Member1 { get => member1; set => Set(ref member1, value); }
    public string Member2 { get => member2; set => Set(ref member2, value); }
    public string Member3 { get => member3; set => Set(ref member3, value); }
    public string Member4 { get => member4; set => Set(ref member4, value); }

    // Bloc 5 — Épreuves du jury.
    public IReadOnlyList<ChoiceItem> Promotions { get; private set; } = [];
    public ChoiceItem? Promotion { get => promotion; set => Set(ref promotion, value); }
    public AsyncCommand CreateJuryCommand => new(() => Shell.Run(CreateJuryEvaluationsAsync));

    public override async Task LoadAsync()
    {
        var settings = await Shell.Api.GetAsync<DeliberationSettingsDto>("api/deliberation/reglages");
        var authorities = await Shell.Api.GetAsync<AuthoritiesDto>("api/deliberation/autorites");
        EncodingS1Open = settings.EncodingS1Open;
        EncodingS2Open = settings.EncodingS2Open;
        SupportEnabled = settings.SupportEnabled;
        TeacherUpdates = settings.TeacherUpdates;
        TeacherDownloads = settings.TeacherDownloads;
        PassPercent = settings.PassPercent.ToString("0.##", CultureInfo.CurrentCulture);
        Prefect = authorities.Prefect ?? string.Empty;
        Principal = authorities.Principal ?? string.Empty;
        JuryPresident = authorities.JuryPresident ?? string.Empty;
        JurySecretary = authorities.JurySecretary ?? string.Empty;
        var members = authorities.JuryMembers ?? [];
        Member1 = members.Count > 0 ? members[0] : string.Empty;
        Member2 = members.Count > 1 ? members[1] : string.Empty;
        Member3 = members.Count > 2 ? members[2] : string.Empty;
        Member4 = members.Count > 3 ? members[3] : string.Empty;
        if (Promotions.Count == 0)
        {
            Promotions = await PromotionChoicesAsync(withAll: false);
            Raise(nameof(Promotions));
            Promotion = Promotions.Count > 0 ? Promotions[0] : null;
        }
        var open = new[] { EncodingS1Open ? "S1" : null, EncodingS2Open ? "S2" : null }.OfType<string>().ToList();
        subtitle = $"Encodage {(open.Count == 0 ? "fermé" : "ouvert : " + string.Join(" et ", open))} · seuil {PassPercent} %";
        Raise(nameof(Subtitle));
    }

    private async Task SaveSettingsAsync()
    {
        if (!Format.TryAmount(PassPercent, out var threshold))
        {
            Shell.Notify("Seuil de réussite : tapez un pourcentage, par exemple 60.");
            return;
        }
        await Shell.Api.SendAsync(HttpMethod.Put, "api/deliberation/reglages", new
        {
            encodingS1Open = EncodingS1Open, encodingS2Open = EncodingS2Open, supportEnabled = SupportEnabled, passPercent = threshold,
            teacherUpdates = TeacherUpdates, teacherDownloads = TeacherDownloads,
        });
        Shell.Notify("Paramètres enregistrés. Les enseignants sont prévenus des changements d'encodage.");
        await RefreshAsync();
    }

    private async Task SaveAuthoritiesAsync()
    {
        await Shell.Api.SendAsync(HttpMethod.Put, "api/deliberation/autorites", new
        {
            prefect = Optional(Prefect), principal = Optional(Principal), juryPresident = Optional(JuryPresident), jurySecretary = Optional(JurySecretary),
            juryMembers = new[] { Member1, Member2, Member3, Member4 }.Where(m => !string.IsNullOrWhiteSpace(m)).Select(m => m.Trim()).ToArray(),
        });
        Shell.Notify("Autorités enregistrées : elles figurent sur le bulletin, la grille et le procès-verbal.");
        await RefreshAsync();
    }

    private static string? Optional(string value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private async Task CreateJuryEvaluationsAsync()
    {
        if (Promotion is not { } p) { Shell.Notify("Choisissez une promotion."); return; }
        if (!await Shell.Confirm("Épreuves du jury", $"{p.Label} : stage (150), situation d'intégration (50), dossier d'évaluation (90), épreuve d'intégration (225), "
            + "blocs prévention (60), diagnostic (50) et gestion (50). Elles ne comptent qu'au jury annuel et restent modifiables dans « Cours et notes ».", "Créer"))
            return;
        var result = await Shell.Api.SendAsync<JuryEvaluationsResult>(HttpMethod.Post, "api/deliberation/epreuves-jury" + ScoliaClient.Query(("promotionId", Guid.Parse(p.Value))), new { });
        Shell.Notify(result.Created == 0 ? "Les épreuves du jury existaient déjà." : $"{Format.Count(result.Created, "épreuve créée", "épreuves créées")} pour {p.Label}.");
    }
}
