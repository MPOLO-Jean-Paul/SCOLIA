using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using Avalonia.Threading;
using Scolia.Bureau.Api;
using Scolia.Bureau.Infrastructure;

namespace Scolia.Bureau.ViewModels;

public sealed class SharedSchoolViewModel : Observable, IAsyncDisposable
{
    private readonly CancellationTokenSource lifetime = new();
    private readonly Func<byte[], Func<bool>, CancellationToken, Task<string?>>? saveWorkbook;
    private readonly Func<Task<PickedFile?>>? pickWorkbook;
    private readonly Func<SharedSchoolClient> createClient;
    private readonly Func<double, CancellationToken, Task<StaffLocationFix>>? locateAttendance;
    private readonly DispatcherTimer positionExpiry = new() { Interval = TimeSpan.FromSeconds(25) };
    private SharedSchoolClient? client;
    private PointageContext? context;
    private SharedRegistry? registry;
    private RegistryFilters appliedFilters;
    private PickedFile? pendingWorkbook;
    private string importSummary = "";
    private readonly bool startOnPointage;
    private readonly bool administrationMode;
    private bool closed, signedIn, busy, pointage, positionAllowed, confirmZone;
    private string school = "", email = "", password = "", query = "", message = "", zonePassword = "", radius = "50";
    private IReadOnlyList<SharedLearner> results = [];
    private IReadOnlyList<ChoiceItem> promotions = [AllPromotions];
    private IReadOnlyList<ChoiceItem> months = [AllMonths];
    private ChoiceItem? promotion = AllPromotions;
    private ChoiceItem? month = AllMonths;
    private static readonly ChoiceItem AllPromotions = new("", "Toutes les promotions");
    private static readonly ChoiceItem AllMonths = new("", "Tous les mois");
    private readonly record struct RegistryFilters(string? Query, string? Promotion, string? Month);
    private RegistryFilters DraftFilters => new(EmptyToNull(Query.Trim()), EmptyToNull(Promotion?.Value), EmptyToNull(Month?.Value));

    internal SharedSchoolViewModel(Action close, Func<byte[], Func<bool>, CancellationToken, Task<string?>>? save = null,
        bool openPointage = false, Func<Task<PickedFile?>>? pick = null, Func<SharedSchoolClient>? createClient = null,
        bool administerAttendance = false, Func<double, CancellationToken, Task<StaffLocationFix>>? locate = null)
    {
        saveWorkbook = save;
        pickWorkbook = pick;
        this.createClient = createClient ?? (() => new SharedSchoolClient());
        locateAttendance = locate;
        administrationMode = administerAttendance;
        startOnPointage = pointage = openPointage || administrationMode;
        Close = new RelayCommand(close);
        SignIn = new AsyncCommand(SignInAsync);
        Search = new AsyncCommand(() => RunAsync((s, ct) => LoadRegistryAsync(s, 1, ct)));
        Previous = new AsyncCommand(() => CanPrevious
            ? RunAsync((s, ct) => LoadRegistryAsync(s, registry!.Page - 1, ct)) : Task.CompletedTask);
        Next = new AsyncCommand(() => CanNext
            ? RunAsync((s, ct) => LoadRegistryAsync(s, registry!.Page + 1, ct)) : Task.CompletedTask);
        ResetFilters = new AsyncCommand(() => RunAsync((s, ct) =>
        {
            Query = "";
            Promotion = AllPromotions;
            Month = AllMonths;
            return LoadRegistryAsync(s, 1, ct);
        }));
        Export = new AsyncCommand(() => RunAsync((s, ct) => ExportAsync(s, false, ct), keepRegistry: true));
        ExportYear = new AsyncCommand(() => RunAsync((s, ct) => ExportAsync(s, true, ct), keepRegistry: true));
        PreviewImport = new AsyncCommand(() => RunAsync(PreviewImportAsync, keepRegistry: true));
        ApplyImport = new AsyncCommand(() => RunAsync(ApplyImportAsync, keepRegistry: true));
        CancelImport = new RelayCommand(() =>
        {
            ClearImport();
            Message = "Import annulé.";
        });
        ShowRegistry = new AsyncCommand(() => NavigateAsync(false));
        ShowPointage = new AsyncCommand(() => NavigateAsync(true));
        RefreshPointage = new AsyncCommand(() => RunAsync(async (s, ct) =>
        {
            DisarmPosition();
            await LoadContextAsync(s, ct);
        }));
        CheckPosition = new AsyncCommand(() => RunAsync(CheckPositionAsync));
        MarkPresent = new AsyncCommand(() => RunAsync((s, ct) => MarkAsync(s, "Present", ct)));
        MarkAbsent = new AsyncCommand(() => RunAsync((s, ct) => MarkAsync(s, "Absent", ct)));
        ConfigureZone = new AsyncCommand(() => RunAsync(ConfigureZoneAsync));
        positionExpiry.Tick += (_, _) =>
        {
            DisarmPosition();
            Message = "Vérifiez de nouveau votre position.";
        };
    }

    public RelayCommand Close { get; }
    public AsyncCommand SignIn { get; }
    public AsyncCommand Search { get; }
    public AsyncCommand ResetFilters { get; }
    public AsyncCommand Previous { get; }
    public AsyncCommand Next { get; }
    public AsyncCommand Export { get; }
    public AsyncCommand ExportYear { get; }
    public bool HasFilters => DraftFilters != default || (registry is not null && appliedFilters != default);
    public bool ShowYearExport => CanExport && HasFilters;
    public AsyncCommand PreviewImport { get; }
    public AsyncCommand ApplyImport { get; }
    public RelayCommand CancelImport { get; }
    public AsyncCommand ShowRegistry { get; }
    public AsyncCommand ShowPointage { get; }
    public AsyncCommand RefreshPointage { get; }
    public AsyncCommand CheckPosition { get; }
    public AsyncCommand MarkPresent { get; }
    public AsyncCommand MarkAbsent { get; }
    public AsyncCommand ConfigureZone { get; }
    public string School { get => school; set => Set(ref school, value); }
    public string Email { get => email; set => Set(ref email, value); }
    public string Password { get => password; set => Set(ref password, value); }
    public string Query { get => query; set { if (Set(ref query, value ?? "")) RaiseFilters(); } }
    public string Message
    {
        get => message;
        private set
        {
            if (Set(ref message, value)) Raise(nameof(HasMessage));
        }
    }
    public bool HasMessage => Message.Length > 0;
    public string Radius { get => radius; set => Set(ref radius, value); }
    public string ZonePassword { get => zonePassword; set => Set(ref zonePassword, value); }
    public bool ConfirmZone { get => confirmZone; set => Set(ref confirmZone, value); }
    public bool SignedIn => signedIn;
    public bool SignInRequired => !signedIn;
    public bool Idle => !busy;
    public bool RegistryShown => signedIn && !pointage;
    public bool PointageShown => signedIn && pointage;
    public bool HasRegistryAccess => !startOnPointage && context?.CanReadRegistry == true;
    public string Heading => administrationMode ? "Administrer les présences" : startOnPointage ? "Mon pointage" : "SCOLIA central";
    public bool AttendanceAdministration => administrationMode;
    public string SignInHint => administrationMode
        ? "Connectez-vous avec le compte administrateur SCOLIA central. Sur place, utilisez le GPS du téléphone pour enregistrer la zone de pointage."
        : startOnPointage
        ? "Identifiez-vous avec votre compte SCOLIA central. La vérification GPS et la déclaration de présence restent dans cette application."
        : "Utilisez l’identifiant de votre établissement et votre compte SCOLIA central.";
    public bool CanExport => registry?.CanExport == true;
    public bool CanImport => registry?.CanImport == true && pickWorkbook is not null && !HasImportPreview;
    public bool HasImportPreview => pendingWorkbook is not null;
    public string? ImportFileName => pendingWorkbook?.Name;
    public string ImportSummary { get => importSummary; private set => Set(ref importSummary, value); }
    public bool FiltersPending => registry is not null && DraftFilters != appliedFilters;
    public bool CanExportResults => CanExport && !FiltersPending;
    public bool CanPrevious => !FiltersPending && registry?.Page > 1;
    public bool CanNext => !FiltersPending && registry?.More == true;
    public bool HasCounts => registry?.Counts.Count > 0;
    public IReadOnlyList<PromotionCount> Counts => registry?.Counts ?? [];
    public string PageLabel => registry is { } page ? $"Page {page.Page}" : "";
    public string Summary => registry is { } page ? $"Effectif · {page.Total:N0} · {page.Year.Label}" : "Apprenants";
    public IReadOnlyList<SharedLearner> Results { get => results; private set => Set(ref results, value); }
    public IReadOnlyList<ChoiceItem> Promotions { get => promotions; private set => Set(ref promotions, value); }
    public IReadOnlyList<ChoiceItem> Months { get => months; private set => Set(ref months, value); }
    public ChoiceItem? Promotion { get => promotion; set { if (Set(ref promotion, value)) RaiseFilters(); } }
    public ChoiceItem? Month { get => month; set { if (Set(ref month, value)) RaiseFilters(); } }

    public bool CanConfigure => signedIn && (!startOnPointage || administrationMode) && context is { CanConfigure: true, Writable: true };
    public bool CanCheck => !administrationMode && context is { StaffId: not null, Available: true, Writable: true, Recorded: false, Radius: not null };
    public bool CanSign => CanCheck && positionAllowed;
    public string PointageStatus => administrationMode ? context switch
    {
        null => "Chargement de la zone de pointage…",
        { Writable: false } => "L’établissement est en lecture seule.",
        { CanConfigure: false } => "Le compte central connecté n’a pas l’autorisation d’administrer les présences.",
        { Radius: { } meters } => $"Zone enregistrée · rayon autorisé de {meters} m. Vous pouvez la modifier.",
        _ => "Aucune zone configurée. Définissez le point de référence de l’établissement."
    } : context switch
    {
        null => "Chargement du pointage",
        { Writable: false } => "L’établissement est en lecture seule.",
        { Recorded: true, Day.Status: "Absent" } => "Absence enregistrée aujourd’hui.",
        { Recorded: true, Day: { Entry: { } hour } } => $"Présence enregistrée à {hour}.",
        { Recorded: true } => "Pointage déjà enregistré aujourd’hui.",
        { StaffId: null } => "Votre compte doit être associé à votre fiche de personnel.",
        { Available: not true } => "Votre fiche de personnel est hors activité.",
        { Radius: null } => "La zone de pointage doit être configurée par l’administrateur.",
        { Radius: { } meters } => $"Zone autorisée · {meters} m autour du point de référence",
    };

    private async Task SignInAsync()
    {
        if (closed || signedIn || busy) return;
        var secret = Password;
        Password = "";
        if (School.Trim().Length is < 1 or > 60 || Email.Trim().Length is < 1 or > 254 || secret.Length is < 1 or > 128)
        {
            Message = "Indiquez l’établissement, votre e-mail et votre mot de passe SCOLIA.";
            return;
        }
        SetBusy(true);
        // Le client de session reste vivant après la connexion et est fermé à la déconnexion.
        var session = createClient();
        try
        {
            Message = "Connexion au service central…";
            var access = await session.OpenSessionAsync(School.Trim(), Email.Trim(), secret, lifetime.Token);
            if (closed) return;
            client = session;
            pointage = startOnPointage || !access.CanReadRegistry;
            signedIn = true;
            ApplyContext(access);
            Message = "";
            RaiseMode();
            if (!pointage) await LoadRegistryAsync(session, 1, lifetime.Token);
        }
        catch (Exception e) when (Expected(e)) { HandleFailure(e); }
        finally
        {
            if (!ReferenceEquals(client, session)) session.Dispose();
            SetBusy(false);
        }
    }

    private async Task NavigateAsync(bool attendance)
    {
        if (busy || !signedIn || pointage == attendance || (!attendance && !HasRegistryAccess)) return;
        pointage = attendance;
        ClearImport();
        DisarmPosition();
        ZonePassword = "";
        Message = "";
        RaiseMode();
        if (pointage) await RunAsync(LoadContextAsync);
        else await RunAsync((s, ct) => LoadRegistryAsync(s, 1, ct));
    }

    private async Task LoadContextAsync(SharedSchoolClient session, CancellationToken ct)
    {
        var next = await session.PointageAsync(ct);
        if (!IsCurrent(session)) return;
        ApplyContext(next);
    }

    private void ApplyContext(PointageContext next)
    {
        context = next;
        if (next.Radius is { } value) Radius = value.ToString(CultureInfo.InvariantCulture);
        Raise(nameof(HasRegistryAccess));
        RaisePointage();
    }

    private async Task LoadRegistryAsync(SharedSchoolClient session, int page, CancellationToken ct, bool useDraft = true)
    {
        var filters = useDraft ? DraftFilters : appliedFilters;
        var result = await session.RegistryAsync(filters.Query ?? "", filters.Promotion, filters.Month, Math.Max(1, page), ct);
        if (!IsCurrent(session)) return;
        registry = result;
        appliedFilters = filters;
        var draft = DraftFilters;
        var nextPromotions = new List<ChoiceItem> { AllPromotions };
        nextPromotions.AddRange(result.Promotions.Select(x => new ChoiceItem(x.Id, $"{x.Code} · {x.Name}")));
        var nextMonths = new List<ChoiceItem> { AllMonths };
        var french = CultureInfo.GetCultureInfo("fr-FR");
        var start = new DateOnly(result.Year.Start.Year, result.Year.Start.Month, 1);
        for (var day = start; day <= result.Year.End; day = day.AddMonths(1))
            nextMonths.Add(new ChoiceItem(day.ToString("yyyy-MM", CultureInfo.InvariantCulture), day.ToString("MMMM yyyy", french)));
        Promotions = nextPromotions;
        Months = nextMonths;
        Promotion = Promotions.FirstOrDefault(x => x.Value == draft.Promotion) ?? AllPromotions;
        Month = Months.FirstOrDefault(x => x.Value == draft.Month) ?? AllMonths;
        Results = result.Items;
        Message = result.Total == 0 ? "Aucun apprenant pour ces filtres." : "";
        RaiseRegistry();
    }

    private async Task ExportAsync(SharedSchoolClient session, bool wholeYear, CancellationToken ct)
    {
        if (!(wholeYear ? CanExport : CanExportResults) || saveWorkbook is null) return;
        Message = "Préparation du classeur…";
        var file = wholeYear
            ? await session.YearWorkbookAsync(ct)
            : await session.RegistryWorkbookAsync(appliedFilters.Query ?? "", appliedFilters.Promotion, appliedFilters.Month, ct);
        if (!IsCurrent(session)) return;
        var name = await saveWorkbook(file, () => IsCurrent(session), ct);
        if (IsCurrent(session)) Message = name is null ? "Enregistrement annulé."
            : wholeYear ? $"Registre annuel enregistré · {name}" : $"Classeur enregistré · {name}";
    }

    private async Task PreviewImportAsync(SharedSchoolClient session, CancellationToken ct)
    {
        if (!CanImport || pickWorkbook is null) return;
        var file = await pickWorkbook();
        if (file is null || !IsCurrent(session)) return;
        Message = "Vérification du classeur…";
        var report = await session.ImportRegistryAsync(file.Data, apply: false, ct);
        if (!IsCurrent(session)) return;
        if (report is { Promotions: 0, Fees: 0, Students: 0, Enrollments: 0, Receipts: 0 })
        {
            Message = report.AlreadyPresent > 0
                ? "Les dossiers et les reçus de ce classeur sont déjà présents."
                : "Le classeur ne contient aucune donnée nouvelle à importer.";
            return;
        }
        ImportSummary = DescribeImport(report);
        pendingWorkbook = file;
        Message = "";
        RaiseImport();
    }

    private async Task ApplyImportAsync(SharedSchoolClient session, CancellationToken ct)
    {
        if (pendingWorkbook is not { } file) return;
        ClearImport();
        Message = "Enregistrement du classeur…";
        var report = await session.ImportRegistryAsync(file.Data, apply: true, ct);
        if (!IsCurrent(session)) return;
        try { await LoadRegistryAsync(session, 1, ct, useDraft: false); }
        catch (Exception e) when (Expected(e) && e is not ApiException { Status: 401 or 423 }) { }
        if (IsCurrent(session)) Message = $"Import enregistré. {DescribeImport(report)}";
    }

    private static string DescribeImport(SharedRegistryImport report)
    {
        static string Count(int value, string noun) => $"{value:N0} {noun}{(value == 1 ? "" : "s")}";
        var lines = new List<string>
        {
            $"{Count(report.Promotions, "promotion")} · {Count(report.Students, "dossier")} · {Count(report.Enrollments, "inscription")}",
            $"{report.Fees:N0} frais · {Count(report.Receipts, "reçu")} · {Count(report.Allocations, "affectation")}",
        };
        if (report.AlreadyPresent > 0)
            lines.Add($"{Count(report.AlreadyPresent, "reçu")} déjà {(report.AlreadyPresent == 1 ? "présent" : "présents")}");
        return string.Join('\n', lines);
    }

    private void ClearImport()
    {
        pendingWorkbook = null;
        ImportSummary = "";
        RaiseImport();
    }

    private void RaiseImport()
    {
        Raise(nameof(HasImportPreview));
        Raise(nameof(CanImport));
        Raise(nameof(ImportFileName));
    }

    private async Task CheckPositionAsync(SharedSchoolClient session, CancellationToken ct)
    {
        if (!CanCheck || context?.StaffId is not { } id) return;
        DisarmPosition();
        Message = "Acquisition GPS en cours (jusqu’à 45 secondes)…";
        var fix = await LocateAsync(ct, Math.Min(15, context.Radius!.Value / 3.0));
        await session.AttendanceActionAsync("staff-location-check", id, fix, null, null, null, ct);
        if (!IsCurrent(session)) return;
        positionAllowed = true;
        positionExpiry.Start();
        RaisePointage();
        Message = "Vous êtes dans la zone. Confirmez votre présence ou absence.";
    }

    private async Task MarkAsync(SharedSchoolClient session, string kind, CancellationToken ct)
    {
        if (!CanSign || context?.StaffId is not { } id) return;
        DisarmPosition();
        Message = "Nouvelle mesure GPS avant enregistrement…";
        var fix = await LocateAsync(ct, Math.Min(15, context.Radius!.Value / 3.0));
        await session.AttendanceActionAsync("staff-sign", id, fix, kind, null, null, ct);
        if (!IsCurrent(session)) return;
        context = context with { Recorded = true, Day = new PointageDay(kind, null) };
        RaisePointage();
        Message = "Pointage enregistré.";
        await LoadContextAsync(session, ct);
    }

    private async Task ConfigureZoneAsync(SharedSchoolClient session, CancellationToken ct)
    {
        if (!CanConfigure || context?.Writable != true) return;
        var secret = ZonePassword;
        ZonePassword = "";
        if (!int.TryParse(Radius, NumberStyles.None, CultureInfo.InvariantCulture, out var meters) ||
            meters is < 15 or > 50 || secret.Length is < 1 or > 128 || !ConfirmZone)
        {
            Message = "Choisissez un rayon de 15 à 50 m, confirmez le point de référence et saisissez votre mot de passe.";
            return;
        }
        DisarmPosition();
        Message = "Acquisition GPS du point de référence (jusqu’à 45 secondes)…";
        var fix = await LocateAsync(ct, Math.Min(15, meters / 3.0));
        await session.AttendanceActionAsync("staff-geofence-configure", null, fix, null, meters, secret, ct);
        if (!IsCurrent(session)) return;
        ConfirmZone = false;
        Message = "Zone de pointage enregistrée.";
        await LoadContextAsync(session, ct);
    }

    private async Task<StaffLocationFix> LocateAsync(CancellationToken token, double maximumError = 15)
    {
        var locate = locateAttendance ?? Platform.LocateForAttendanceAsync
            ?? throw new InvalidOperationException("Cet appareil ne fournit pas de GPS précis. Utilisez SCOLIA natif sur le téléphone : aucun navigateur n’est nécessaire.");
        var fix = await locate(maximumError, token);
        token.ThrowIfCancellationRequested();
        if (!double.IsFinite(fix.Latitude) || !double.IsFinite(fix.Longitude) ||
            Math.Abs(fix.Latitude) > 90 || Math.Abs(fix.Longitude) > 180 ||
            !double.IsFinite(fix.Accuracy) || fix.Accuracy <= 0 || fix.Accuracy > maximumError)
            throw new InvalidOperationException("La précision GPS est insuffisante pour la zone de pointage. Réessayez à ciel ouvert.");
        return fix;
    }

    private async Task RunAsync(Func<SharedSchoolClient, CancellationToken, Task> action, bool keepRegistry = false)
    {
        if (closed || busy || client is not { } session) return;
        SetBusy(true);
        try { await action(session, lifetime.Token); }
        catch (Exception e) when (Expected(e)) { HandleFailure(e, keepRegistry); }
        finally { SetBusy(false); }
    }

    private static bool Expected(Exception e) =>
        e is ApiException or HttpRequestException or OperationCanceledException or IOException or JsonException or InvalidOperationException;

    private void HandleFailure(Exception error, bool keepRegistry = false)
    {
        if (closed) return;
        DisarmPosition();
        if (error is ApiException { Status: 401 or 423 })
        {
            ResetSession();
        }
        else if (!pointage && !keepRegistry)
        {
            registry = null;
            Results = [];
            RaiseRegistry();
        }
        Message = error switch
        {
            ApiException or InvalidOperationException => error.Message,
            OperationCanceledException => "Le serveur central n’a pas répondu à temps. Réessayez.",
            HttpRequestException or IOException => "Connexion au serveur central interrompue. Vérifiez votre accès Internet puis réessayez.",
            _ => "Le service central est momentanément indisponible. Réessayez.",
        };
    }

    private void ResetSession()
    {
        client?.Dispose();
        client = null;
        signedIn = false;
        Password = "";
        Radius = "50";
        context = null;
        registry = null;
        appliedFilters = default;
        Results = [];
        Promotions = [AllPromotions];
        Months = [AllMonths];
        Promotion = AllPromotions;
        Month = AllMonths;
        Query = "";
        ZonePassword = "";
        ConfirmZone = false;
        ClearImport();
        RaiseMode();
        RaiseRegistry();
        RaisePointage();
        Raise(nameof(HasRegistryAccess));
    }

    private static string? EmptyToNull(string? value) => string.IsNullOrEmpty(value) ? null : value;
    private bool IsCurrent(SharedSchoolClient session) => !closed && ReferenceEquals(client, session);
    private void SetBusy(bool value) { busy = value; Raise(nameof(Idle)); }
    private void DisarmPosition() { positionExpiry.Stop(); positionAllowed = false; Raise(nameof(CanSign)); }

    private void RaiseMode()
    {
        Raise(nameof(SignedIn)); Raise(nameof(SignInRequired)); Raise(nameof(RegistryShown)); Raise(nameof(PointageShown));
    }

    private void RaiseRegistry()
    {
        Raise(nameof(Summary)); Raise(nameof(CanExport)); Raise(nameof(CanImport));
        Raise(nameof(PageLabel)); Raise(nameof(Counts)); Raise(nameof(HasCounts));
        RaiseFilters();
    }

    private void RaiseFilters()
    {
        Raise(nameof(FiltersPending)); Raise(nameof(CanExportResults)); Raise(nameof(ShowYearExport)); Raise(nameof(HasFilters));
        Raise(nameof(CanPrevious)); Raise(nameof(CanNext));
    }

    private void RaisePointage()
    {
        Raise(nameof(PointageStatus)); Raise(nameof(CanConfigure)); Raise(nameof(CanCheck)); Raise(nameof(CanSign));
    }

    public async ValueTask DisposeAsync()
    {
        if (closed) return;
        closed = true;
        DisarmPosition();
        var session = client;
        client = null;
        await lifetime.CancelAsync();
        lifetime.Dispose();
        ResetSession();
        Password = "";
        if (session is null) return;
        using (session)
        using (var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5)))
        {
            try { await session.SignOutAsync(timeout.Token); }
            catch (Exception e) when (Expected(e)) { }
        }
    }
}
