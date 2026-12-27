using System.Globalization;
using System.Net.Http;
using Material.Icons;
using Scolia.Bureau.Api;
using Scolia.Bureau.Infrastructure;
using Scolia.Bureau.Ribbon;

namespace Scolia.Bureau.ViewModels;

/// <summary>Pointage du serveur scolaire natif : les requêtes utilisent exclusivement la session déjà ouverte.</summary>
public sealed class NativeAttendanceViewModel : Observable
{
    private readonly ShellViewModel shell;
    private readonly SessionDto? account;
    private readonly Func<bool> isVisible;
    private CancellationTokenSource? operation;
    private NativeAttendanceZoneDto? zone;
    private NativeAttendanceStatusDto? status;
    private StaffLocationFix? draft;
    private string radius = "50";
    private bool ready;
    private bool busy;
    private string message = "Lecture du serveur de l'établissement…";

    internal NativeAttendanceViewModel(ShellViewModel shell, bool administration, Func<bool> isVisible)
    {
        this.shell = shell;
        this.isVisible = isVisible;
        account = shell.Session;
        Administration = administration;
        Refresh = new AsyncCommand(LoadAsync);
        Capture = new AsyncCommand(CaptureAsync);
        Save = new AsyncCommand(SaveAsync);
        Check = new AsyncCommand(CheckAsync);
        Entry = new AsyncCommand(() => MarkAsync("Entree"));
        Exit = new AsyncCommand(() => MarkAsync("Sortie"));
        LinkAccount = new AsyncCommand(LinkAsync);
        Register = new AsyncCommand(() => Current && shell.Can(Perm.StaffRead)
            ? shell.Open(() => new StaffAttendancePage(shell)) : Task.CompletedTask);
        Administer = new AsyncCommand(() => Current && shell.CanAdministerAttendance
            ? shell.OpenAttendanceAdministrationAsync() : Task.CompletedTask);
    }

    public bool Administration { get; }
    public bool Personal => !Administration;
    public bool ShowAdministrationShortcut => Personal && Current && shell.CanAdministerAttendance;
    public string AdministrationShortcut => status?.ZoneVersion is null ? "Configurer la zone de présence" : "Administrer les présences";
    public bool ZoneConfigured => zone?.Version is not null;
    public string SaveLabel => ZoneConfigured ? "Enregistrer la modification" : "Enregistrer la zone";
    public string CaptureLabel => ZoneConfigured ? "Mesurer un nouveau point GPS" : "Mesurer le point GPS";
    public bool CanReadRegister => Current && shell.Can(Perm.StaffRead);
    public string AccountName => account?.DisplayName ?? string.Empty;
    public string SchoolName => account?.SchoolName ?? string.Empty;
    public bool Busy => busy;
    public bool GpsAvailable => Platform.LocateForAttendanceAsync is not null;
    public bool GpsUnavailable => !GpsAvailable;
    public string Message { get => message; private set => Set(ref message, value); }
    public string Radius
    {
        get => radius;
        set
        {
            if (!Set(ref radius, value)) return;
            draft = null; RaiseAll();
        }
    }
    private int? RadiusNumber => int.TryParse(Radius, NumberStyles.None, CultureInfo.InvariantCulture, out var meters)
        && meters is >= 15 and <= 50 ? meters : null;
    public bool CanCapture => Administration && shell.CanAdministerAttendance && ready && !Busy && GpsAvailable && RadiusNumber.HasValue;
    public bool CanEdit => Administration && shell.CanAdministerAttendance && ready && !Busy;
    public bool CanSave => CanCapture && draft is not null;
    public bool CanLink => CanEdit && shell.Can(Perm.UsersManage) && shell.Can(Perm.StaffManage);
    public bool CanCheck => !Busy && ready && GpsAvailable && (Administration
        ? zone?.Version is not null : status is { Active: true, ZoneVersion: not null, RadiusMeters: not null });
    public bool CanEntry => Personal && CanCheck && status?.Today?.Entry is null;
    public bool CanExit => Personal && CanCheck && status?.Today is { Entry: not null, Exit: null };
    public string ZoneLabel => (Administration ? zone?.Version : status?.ZoneVersion) is null
        ? (ready ? "Zone non configurée" : "État de la zone à actualiser")
        : $"Zone {(ready ? "configurée" : "à vérifier")} · {(Administration ? zone?.RadiusMeters : status?.RadiusMeters)} m";
    public string ZoneDetails => zone is { Version: not null, UpdatedUtc: { } updated }
        ? $"Latitude {zone.Latitude:F6} · Longitude {zone.Longitude:F6}\nPrécision : {zone.AccuracyMeters:F1} m · {updated.ToLocalTime():dd/MM/yyyy HH:mm}"
        : "Capturez le point de référence depuis l'établissement.";
    public string DraftDetails => draft is { } fix
        ? $"Latitude {fix.Latitude:F6} · Longitude {fix.Longitude:F6}\nPrécision : {fix.Accuracy:F1} m"
        : "Aucune mesure en attente.";
    public string PersonLabel => status?.StaffName ?? (ready ? "Aucune fiche de personnel associée" : "Vérification du compte");
    public string TodayLabel => status?.Today is { } day ? $"{day.Date:dd/MM/yyyy} · {day.Status}" + (ready ? "" : " · à actualiser") : "Journée à actualiser";
    public string EntryLabel => status?.Today?.Entry ?? "—";
    public string ExitLabel => status?.Today?.Exit ?? "—";
    public AsyncCommand Refresh { get; }
    public AsyncCommand Capture { get; }
    public AsyncCommand Save { get; }
    public AsyncCommand Check { get; }
    public AsyncCommand Entry { get; }
    public AsyncCommand Exit { get; }
    public AsyncCommand LinkAccount { get; }
    public AsyncCommand Register { get; }
    public AsyncCommand Administer { get; }

    private bool Current => account is { MustChangePassword: false } && ReferenceEquals(shell.Session, account)
        && !shell.IsLocked && isVisible();
    private void RaiseAll()
    {
        foreach (var property in new[] { nameof(Busy), nameof(CanEdit), nameof(CanCapture), nameof(CanSave), nameof(CanLink),
            nameof(CanCheck), nameof(CanEntry), nameof(CanExit), nameof(ZoneLabel), nameof(ZoneDetails),
            nameof(DraftDetails), nameof(PersonLabel), nameof(TodayLabel), nameof(EntryLabel), nameof(ExitLabel), nameof(GpsAvailable), nameof(GpsUnavailable),
            nameof(ZoneConfigured), nameof(SaveLabel), nameof(CaptureLabel), nameof(ShowAdministrationShortcut), nameof(AdministrationShortcut), nameof(CanReadRegister) })
            Raise(property);
    }
    internal void Cancel()
    {
        operation?.Cancel();
        draft = null; ready = false; zone = null; status = null;
        Message = "Actualisez pour vérifier l'état auprès du serveur.";
        RaiseAll();
    }

    private void EnsureSchool(Guid id)
    {
        if (account?.SchoolId != id)
            throw new InvalidOperationException("L'établissement a changé. Reconnectez votre compte scolaire avant le pointage.");
    }

    private async Task ReadAsync(CancellationToken ct)
    {
        if (Administration)
        {
            if (!shell.CanAdministerAttendance) throw new InvalidOperationException("L’administration des présences est réservée au secrétariat autorisé.");
            var updated = await shell.Api.GetFreshAsync<NativeAttendanceZoneDto>("api/localisation/zone", ct);
            if (!Current) return;
            EnsureSchool(updated.SchoolId);
            Radius = (updated.RadiusMeters ?? 50).ToString(CultureInfo.InvariantCulture);
            draft = null;
            zone = updated;
            ready = true;
            Message = updated.Version.HasValue
                ? "Zone de présence enregistrée sur le serveur de cet établissement."
                : "Choisissez le rayon puis mesurez le point GPS de référence.";
        }
        else
        {
            var updated = await shell.Api.GetFreshAsync<NativeAttendanceStatusDto>("api/localisation/moi", ct);
            if (!Current) return;
            EnsureSchool(updated.SchoolId);
            status = updated;
            ready = true;
            Message = updated.StaffName is null
                ? shell.CanAdministerAttendance
                    ? "Configurez la zone et associez votre propre compte à une fiche du personnel dans Localisation et présences."
                    : "Demandez au secrétariat de relier votre compte à votre fiche du personnel."
                : !updated.Active ? "Votre fiche du personnel n'est pas en activité aujourd'hui."
                : updated.ZoneVersion is null ? "Le secrétariat doit d'abord configurer la zone GPS."
                : "La signature sera vérifiée par le serveur à partir d'une nouvelle mesure GPS.";
        }
        RaiseAll();
    }

    internal Task LoadAsync() => RunAsync(ct => ReadAsync(ct), invalidateOnError: true);
    internal Task RefreshIfIdleAsync() => draft is null ? LoadAsync() : Task.CompletedTask;

    private async Task<StaffLocationFix> LocateAsync(int meters, CancellationToken ct)
    {
        var locate = Platform.LocateForAttendanceAsync
            ?? throw new InvalidOperationException("Cet appareil ne fournit pas de GPS précis. Utilisez SCOLIA natif sur un téléphone associé.");
        var maximum = Math.Min(15, meters / 3.0);
        var fix = await locate(maximum, ct);
        ct.ThrowIfCancellationRequested();
        if (!Current) throw new OperationCanceledException();
        if (!double.IsFinite(fix.Latitude) || Math.Abs(fix.Latitude) > 90
            || !double.IsFinite(fix.Longitude) || Math.Abs(fix.Longitude) > 180
            || !double.IsFinite(fix.Accuracy) || fix.Accuracy <= 0 || fix.Accuracy > maximum)
            throw new InvalidOperationException("La précision GPS est insuffisante. Réessayez avec la localisation précise activée.");
        return fix;
    }
    private Task CaptureAsync() => !CanCapture || RadiusNumber is not { } meters ? Task.CompletedTask : RunAsync(async ct =>
    {
        draft = null; RaiseAll();
        Message = "Mesure du point de référence en cours (jusqu'à 45 secondes)…";
        var fix = await LocateAsync(meters, ct);
        if (!Current) return;
        draft = fix;
        Message = "Vérifiez les coordonnées et enregistrez la zone dans les 90 secondes.";
    });

    private Task SaveAsync() => !CanSave || RadiusNumber is not { } meters || zone is not { } saved || draft is not { } fix
        ? Task.CompletedTask : RunAsync(async ct =>
    {
        var form = new FormViewModel(ZoneConfigured ? "Modifier la zone de présence" : "Enregistrer la zone de présence",
            $"Ce point de référence et le rayon de {meters} m seront utilisés pour vérifier les signatures de tous les travailleurs.",
            async f =>
            {
                if (!Current || ct.IsCancellationRequested) return false;
                NativeAttendanceZoneDto result;
                try
                {
                    result = await shell.Api.SendAsync<NativeAttendanceZoneDto>(HttpMethod.Put, "api/localisation/zone",
                        new { schoolId = saved.SchoolId, expectedVersion = saved.Version, radiusMeters = meters, fix, currentPassword = f.Find("code").Text }, ct);
                }
                catch (OperationCanceledException) { return false; }
                if (!Current) return false;
                EnsureSchool(result.SchoolId);
                if (result.Version is null) throw new InvalidOperationException("La zone n'a pas été confirmée par le serveur.");
                zone = result; draft = null; ready = true;
                Message = "Zone enregistrée. Vous pouvez maintenant tester votre position.";
                RaiseAll();
                return true;
            }) { SubmitText = "Enregistrer" };
        form.Add("code", "Votre code d'accès actuel", FieldKind.Secret, required: true,
            hint: "Il s'agit du compte scolaire déjà ouvert, pas d'un autre compte.");
        if (!await shell.Ask(form) && Current) Message = "Modification non enregistrée.";
    }, invalidateOnError: true);

    private Task CheckAsync() => !CanCheck ? Task.CompletedTask : RunAsync(async ct =>
    {
        var (schoolId, version, meters) = PositionContext();
        Message = "Vérification GPS en cours (jusqu'à 45 secondes)…";
        var fix = await LocateAsync(meters, ct);
        if (!Current) return;
        var response = await shell.Api.SendAsync<NativeAttendancePositionDto>(HttpMethod.Post,
            Administration ? "api/localisation/zone/test" : "api/localisation/moi/test", new { schoolId, zoneVersion = version, fix }, ct);
        if (Current) Message = $"Position autorisée · distance {response.DistanceMeters:F1} m · précision {response.AccuracyMeters:F1} m. Ce test n'est pas une signature.";
    });

    private (Guid School, Guid Version, int Meters) PositionContext()
        => Administration && zone is { Version: { } adminVersion, RadiusMeters: { } adminMeters }
            ? (zone.SchoolId, adminVersion, adminMeters)
            : status is { ZoneVersion: { } personalVersion, RadiusMeters: { } personalMeters }
                ? (status.SchoolId, personalVersion, personalMeters)
                : throw new InvalidOperationException("Actualisez la configuration de la zone GPS.");

    private Task MarkAsync(string kind) => !(kind == "Entree" ? CanEntry : CanExit) ? Task.CompletedTask : RunAsync(async ct =>
    {
        var (schoolId, version, meters) = PositionContext();
        Message = "Nouvelle mesure GPS avant la signature…";
        var fix = await LocateAsync(meters, ct);
        if (!Current) return;
        var mark = await shell.Api.SendAsync<StaffMarkDto>(HttpMethod.Post, $"api/localisation/moi/signature/{kind}",
            new { schoolId, zoneVersion = version, fix }, ct);
        if (!Current) return;
        if (mark.Id == Guid.Empty || mark.Kind != kind) throw new InvalidOperationException("Signature non confirmée. Actualisez votre journée.");
        var confirmed = $"{(kind == "Entree" ? "Entrée" : "Sortie")} confirmée par le serveur à {mark.Time}.";
        Message = confirmed;
        ready = false; RaiseAll();
        try { await ReadAsync(ct); if (Current) Message = confirmed; }
        catch (Exception ex) when (ex is ApiException or HttpRequestException or IOException or System.Text.Json.JsonException)
        { if (Current) Message = confirmed + " Actualisez pour relire la journée."; }
    }, invalidateOnError: true);

    private Task LinkAsync() => !CanLink || zone is not { } saved ? Task.CompletedTask : RunAsync(async ct =>
    {
        var accountsTask = shell.Api.GetFreshAsync<List<UserDto>>("api/utilisateurs", ct);
        var rosterTask = shell.Api.GetFreshAsync<List<StaffDto>>("api/personnel", ct);
        await Task.WhenAll(accountsTask, rosterTask);
        if (!Current) return;
        var all = await accountsTask;
        var accounts = all.Where(a => a.IsActive && a.Role is not ("Enseignant" or "Etudiant" or "Parent")).ToList();
        var roster = await rosterTask;
        if (accounts.Count == 0) { Message = "Aucun autre compte actif à associer. Les enseignants sont gérés dans Comptes enseignants."; return; }
        var form = new FormViewModel("Associer un compte au personnel",
            "Choisissez la fiche exacte du travailleur. Les droits du compte ne changent pas ; une modification ferme ses anciennes sessions.",
            async f =>
            {
                if (!Current || ct.IsCancellationRequested || !Guid.TryParse(f.ChoiceValue("compte"), out var selected)) return false;
                var staffId = Guid.TryParse(f.ChoiceValue("fiche"), out var staff) ? staff : (Guid?)null;
                try
                {
                    if (!await shell.Api.SendAsync<bool>(HttpMethod.Post, $"api/localisation/comptes/{selected}",
                        new { schoolId = saved.SchoolId, staffMemberId = staffId, currentPassword = f.Find("code").Text }, ct))
                        throw new InvalidOperationException("Association non confirmée.");
                }
                catch (OperationCanceledException) { return false; }
                if (Current) Message = "Association enregistrée. Le compte modifié doit se reconnecter pour utiliser le pointage.";
                return true;
            }) { SubmitText = "Enregistrer" };
        var accountChoice = form.AddChoice("compte", "Compte du travailleur",
            accounts.Select(a => new ChoiceItem(a.Id.ToString(), $"{a.DisplayName} · {a.RoleLabel}")).ToList(),
            accounts[0].Id.ToString(), required: true);
        var staffChoice = form.AddChoice("fiche", "Fiche du personnel", [], required: true);
        form.Add("code", "Votre code d'accès actuel", FieldKind.Secret, required: true);
        void UpdateChoices()
        {
            var selected = accounts.FirstOrDefault(a => a.Id.ToString() == accountChoice.Choice?.Value);
            if (selected is null) return;
            var used = all.Where(a => a.Id != selected.Id && a.StaffMemberId.HasValue).Select(a => a.StaffMemberId!.Value).ToHashSet();
            IReadOnlyList<ChoiceItem> choices = [new("aucune", "Aucune fiche (retirer l'association)"), .. roster
                .Where(r => !used.Contains(r.Id) && (r.IsActive || r.Id == selected.StaffMemberId))
                .Select(r => new ChoiceItem(r.Id.ToString(), $"{Format.FullName(r.LastName, r.MiddleName, r.FirstName)} · {r.Function} · {r.Number}" + (r.IsActive ? "" : " (fiche inactive)")))];
            staffChoice.Options = choices;
            staffChoice.Choice = choices.FirstOrDefault(c => c.Value == selected.StaffMemberId?.ToString()) ?? choices[0];
        }
        form.Changed = field => { if (field.Key == "compte") UpdateChoices(); };
        UpdateChoices();
        await shell.Ask(form);
    }, invalidateOnError: true);

    private async Task RunAsync(Func<CancellationToken, Task> work, bool invalidateOnError = false)
    {
        if (Busy || !Current) return;
        using var ct = new CancellationTokenSource();
        operation = ct;
        busy = true; RaiseAll();
        try { await work(ct.Token); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested || !Current) { }
        catch (Exception ex) when (ex is ApiException or InvalidOperationException or HttpRequestException or IOException or System.Text.Json.JsonException or OperationCanceledException)
        {
            if (!Current) return;
            if (invalidateOnError || ex is ApiException { Status: 401 or 403 or 409 or 0 })
            { ready = false; draft = null; }
            Message = ex is ApiException { Status: 404 or 405 }
                ? "Mettez aussi à jour le serveur principal de l'établissement pour activer le pointage natif."
                : ex is OfflineException or HttpRequestException or OperationCanceledException
                    ? "Serveur principal injoignable. Aucune signature n'est confirmée ; actualisez au retour de la connexion."
                    : ex.Message;
        }
        finally
        {
            operation = null;
            busy = false; RaiseAll();
        }
    }
}

/// <summary>Page native du travailleur : reste dans la navigation et la session d'origine.</summary>
public sealed class NativePointagePage : PageViewModel
{
    public NativePointagePage(ShellViewModel shell) : base(shell)
        => Panel = new NativeAttendanceViewModel(shell, administration: false, () => ReferenceEquals(Shell.Current, this));
    public NativeAttendanceViewModel Panel { get; }
    public override string Title => "Mon pointage";
    public override string Subtitle => "Entrée et sortie du jour";
    public override MaterialIconKind Glyph => MaterialIconKind.ClockCheckOutline;
    private bool loaded;
    public override Task LoadAsync()
    {
        loaded = true;
        return Panel.LoadAsync();
    }
    public override void Left() => Panel.Cancel();
    public override void Entered()
    {
        if (loaded) _ = Panel.LoadAsync();
    }
}
