using System.Collections.ObjectModel;
using System.Net.Http;
using Material.Icons;
using Scolia.Bureau.Api;
using Scolia.Bureau.Infrastructure;
using Scolia.Bureau.Ribbon;

namespace Scolia.Bureau.ViewModels;

/// <summary>Membre du personnel avec sa journée du jour.</summary>
public sealed record StaffAttendanceRowVm(Guid Id, string Name, string Function, string Entry, string Exit, string Today,
    string EntrySource = "", string ExitSource = "")
{
    public string EntryDisplay => EntrySource.Length == 0 ? Entry : $"{Entry} · {EntrySource}";
    public string ExitDisplay => ExitSource.Length == 0 ? Exit : $"{Exit} · {ExitSource}";
}

internal sealed record StaffJustificationRow(Guid Id, DateOnly Date, string Reason, string RecordedBy, string? CancelReason);

/// <summary>Bilan d'un membre : ce qui sert à préparer la paie.</summary>
public sealed record StaffBilanRowVm(string Name, string Present, string Late, string Absent, string Justified, string Conversions, string Deductible);

/// <summary>
/// Pointage du personnel (version 79) : signer l'entrée et la sortie, justifier une absence, et lire le bilan
/// de la période. Une entrée strictement après 08:00:00 est signalée en retard.
/// </summary>
public sealed class StaffAttendancePage : PageViewModel
{
    private StaffAttendanceRowVm? selected;
    private bool previousMonth;
    private bool showSummary;
    private string subtitle = string.Empty;
    private List<StaffAttendanceRowVm> allRows = [];
    private string search = string.Empty;
    private DateOnly? historyDate;
    private DateOnly? shownDate;
    private string historyMessage = string.Empty;

    public StaffAttendancePage(ShellViewModel shell) : base(shell)
    {
        ConfigureZone = new AsyncCommand(Shell.OpenAttendanceAdministrationAsync);
        ChooseDate = new AsyncCommand(() => Shell.Run(ChooseDateAsync));
        ReturnToday = new AsyncCommand(() => Shell.Run(ReturnTodayAsync));
        Action("Mon pointage", MaterialIconKind.ClockCheckOutline, Shell.OpenPointageAsync);
        if (Shell.Can(Perm.StaffManage))
        {
            Action("Entrée manuelle", MaterialIconKind.LoginVariant, () => MarkAsync("Entree"), primary: true, row: true);
            Action("Sortie manuelle", MaterialIconKind.LogoutVariant, () => MarkAsync("Sortie"), row: true);
            Action("Justifier une absence", MaterialIconKind.FileCheck, JustifyAsync, row: true);
            Action("Historique des justifications", MaterialIconKind.CalendarRange, HistoryAsync, row: true);
            Action("Annuler une justification", MaterialIconKind.CloseCircle, CancelJustificationAsync, row: true);
        }
        Action("Mois précédent ou en cours", MaterialIconKind.CalendarRange, async () =>
        {
            if (HistoryMode) { Shell.Notify("Revenez à aujourd'hui pour afficher le bilan mensuel."); return; }
            previousMonth = !previousMonth;
            ShowSummary = true;
            await RefreshAsync();
            Shell.Notify(previousMonth ? "Pointage du mois précédent affiché." : "Pointage du mois en cours affiché.");
        });
        ActionRefresh();
    }

    public override string Title => "Pointage du personnel";
    public override string Subtitle => subtitle;
    public override MaterialIconKind Glyph => MaterialIconKind.ClockCheckOutline;

    public ObservableCollection<StaffAttendanceRowVm> Members { get; } = [];
    public ObservableCollection<StaffBilanRowVm> Bilan { get; } = [];
    public StaffAttendanceRowVm? Selected { get => selected; set => Set(ref selected, value); }

    public bool ShowSummary { get => showSummary; set => Set(ref showSummary, value && !HistoryMode); }
    public bool CanConfigure => Shell.CanAdministerAttendance;
    public bool CanReadHistory => Shell.Can(Perm.StaffManage);
    public bool HistoryMode => historyDate.HasValue;
    public bool IsTodayView => !HistoryMode;
    public string DateLabel => historyDate is { } date ? Format.Date(date)
        : shownDate is { } day ? $"Journée du {Format.Date(day)}" : "Aujourd’hui";
    public string HistoryMessage { get => historyMessage; private set => Set(ref historyMessage, value); }
    public AsyncCommand ConfigureZone { get; }
    public AsyncCommand ChooseDate { get; }
    public AsyncCommand ReturnToday { get; }
    public string Search
    {
        get => search;
        set { if (Set(ref search, value ?? string.Empty)) ApplySearch(); }
    }
    public bool Empty => Members.Count == 0;

    private void ApplySearch()
    {
        var selectedId = Selected?.Id;
        var query = Search.Trim();
        CollectionSync.Apply(Members, allRows.Where(row => query.Length == 0
            || row.Name.Contains(query, StringComparison.CurrentCultureIgnoreCase)
            || row.Function.Contains(query, StringComparison.CurrentCultureIgnoreCase)));
        Selected = Members.FirstOrDefault(row => row.Id == selectedId);
        Raise(nameof(Empty));
    }

    private void SetHistory(DateOnly? date)
    {
        historyDate = date; ShowSummary = false; allRows = []; ApplySearch();
        HistoryMessage = date.HasValue ? "Chargement de la journée depuis le serveur…" : string.Empty;
        subtitle = DateLabel; Raise(nameof(Subtitle));
        Raise(nameof(HistoryMode)); Raise(nameof(IsTodayView)); Raise(nameof(DateLabel));
    }

    private async Task ChooseDateAsync()
    {
        if (!CanReadHistory || Busy) return;
        var account = Shell.Session;
        var today = shownDate ?? DateOnly.FromDateTime(DateTime.Today);
        var form = new FormViewModel("Consulter une journée", "Consultez les entrées, sorties et statuts réellement enregistrés sur le serveur. Aucun pointage rétroactif.", f => Task.FromResult(f.Day("date") is not null))
            { SubmitText = "Afficher" };
        form.AddDay("date", "Date du registre", historyDate ?? today, required: true);
        if (!await Shell.Ask(form) || !ReferenceEquals(account, Shell.Session)) return;
        var date = form.Day("date") ?? today;
        if (date.Year < 1900 || date > today) { Shell.Notify("Choisissez une date passée ou la journée actuelle."); return; }
        SetHistory(date);
        await RefreshAsync();
    }

    private async Task ReturnTodayAsync()
    {
        if (Busy) return;
        SetHistory(null);
        await RefreshAsync();
    }

    /// <summary>
    /// Journée de chaque membre en une seule requête. Un ordinateur principal pas encore mis à jour ne la connaît pas :
    /// on revient alors à une requête par membre, six à la fois.
    /// </summary>
    private async Task<Dictionary<Guid, StaffDayDto?>> DaysOfAllAsync(IReadOnlyList<StaffDto> staff, DateOnly today)
    {
        try
        {
            var all = await Shell.Api.GetAsync<List<StaffTodayDto>>("api/personnel/pointage/jour" + ScoliaClient.Query(("date", today)));
            return all.ToDictionary(d => d.StaffId, d => d.Day);
        }
        catch (ApiException ex) when (ex.Status is 404 or 405) { }
        using var gate = new SemaphoreSlim(6);
        var pairs = await Task.WhenAll(staff.Select(async s =>
        {
            await gate.WaitAsync();
            try
            {
                var list = await Shell.Api.GetAsync<List<StaffDayDto>>($"api/personnel/{s.Id}/pointage" + ScoliaClient.Query(("du", today), ("au", today)));
                return (s.Id, Day: list.FirstOrDefault());
            }
            finally { gate.Release(); }
        }));
        return pairs.ToDictionary(p => p.Id, p => p.Day);
    }

    public override async Task LoadAsync()
    {
        var session = Shell.Session;
        var scope = Shell.Api.Offline;
        var generation = scope?.ReadGeneration;
        var requestedHistory = historyDate;
        bool SameSession() => ReferenceEquals(Shell.Session, session) && ReferenceEquals(Shell.Api.Offline, scope)
            && scope?.ReadGeneration == generation && historyDate == requestedHistory;

        if (requestedHistory is { } date)
        {
            allRows = []; ApplySearch();
            HistoryMessage = "Chargement de la journée depuis le serveur…";
            try
            {
                var result = await Shell.Api.GetFreshAsync<StaffHistoryDto>("api/personnel/pointage/historique" + ScoliaClient.Query(("date", date)));
                if (!SameSession() || !CanReadHistory) return;
                if (result.SchoolId != session?.SchoolId || result.Date != date)
                    throw new InvalidOperationException("L’établissement ou la date du registre ne correspond pas.");
                allRows = result.Members.Select(member => Row(member.Id, member.Name, member.Function, member.Day)).ToList();
                ApplySearch();
                subtitle = $"{Format.Date(date)} · historique du registre";
                HistoryMessage = $"Registre confirmé par le serveur le {result.CapturedAtUtc.ToLocalTime():dd/MM/yyyy HH:mm}.";
                Raise(nameof(Subtitle));
            }
            catch (ApiException ex) when (ex.Status is 404 or 405)
            { if (SameSession()) HistoryMessage = "Mettez aussi à jour le serveur pour consulter cet historique."; }
            catch (Exception ex) when (ex is ApiException or HttpRequestException or IOException or InvalidOperationException)
            { if (SameSession()) HistoryMessage = "Historique non confirmé : actualisez avec une connexion au serveur."; }
            return;
        }

        try
        {
            var snapshot = await Shell.Api.GetAsync<StaffRegisterDto>(ScoliaClient.StaffRegisterPath);
            if (!SameSession()) return;
            shownDate = snapshot.Date; Raise(nameof(DateLabel));
            var (from, to) = PeriodOf(snapshot.Date);
            Apply(snapshot.Members.Select(s => Row(s.Id, s.Name, s.Function, s.Day)),
                previousMonth ? snapshot.PreviousMonth : snapshot.CurrentMonth, from, to,
                $"{Format.Date(snapshot.Date)} · mis à jour à {snapshot.CapturedAtUtc.ToLocalTime():HH:mm}");
            return;
        }
        catch (ApiException ex) when (ex.Status is 404 or 405) { }
        catch (OfflineException) { /* Anciennes copies de pointage, avant l’aperçu. */ }

        var today = DateOnly.FromDateTime(DateTime.Today);
        shownDate = today; Raise(nameof(DateLabel));
        var (oldFrom, oldTo) = PeriodOf(today);
        var staff = (await Shell.Api.GetAsync<List<StaffDto>>("api/personnel")).Where(s => s.IsActive).ToList();
        var bilanTask = Shell.Api.GetAsync<List<StaffBilanDto>>("api/personnel/pointage/bilan"
            + ScoliaClient.Query(("du", oldFrom), ("au", oldTo)));
        var daysTask = DaysOfAllAsync(staff, today);
        await Task.WhenAll(bilanTask, daysTask);
        if (!SameSession()) return;
        var days = await daysTask;
        Apply(staff.Select(s => Row(s.Id, string.Join(' ', new[] { s.LastName, s.MiddleName, s.FirstName }
            .Where(x => !string.IsNullOrWhiteSpace(x))), s.Function, days.GetValueOrDefault(s.Id))),
            await bilanTask, oldFrom, oldTo, Shell.Api.IsOnline ? Format.Date(today) : "Dernière copie disponible");
    }

    private static StaffAttendanceRowVm Row(Guid id, string name, string function, StaffDayDto? day) =>
        new(id, name, function, day?.Entry is { } entry ? entry + (day.Late ? " (retard)" : string.Empty) : "—",
            day?.Exit ?? "—", day?.Status ?? "—", SourceLabel(day?.Entry, day?.EntrySource), SourceLabel(day?.Exit, day?.ExitSource));

    private static string SourceLabel(string? time, string? source) => string.IsNullOrEmpty(time) ? string.Empty : source switch
    {
        "GPS" => "GPS validé",
        "Manuel" => "Manuel",
        _ => "Source non précisée",
    };

    private void Apply(IEnumerable<StaffAttendanceRowVm> members, IEnumerable<StaffBilanDto> bilan,
        DateOnly from, DateOnly to, string source)
    {
        allRows = members.ToList();
        ApplySearch();
        CollectionSync.Apply(Bilan, bilan.Select(b => new StaffBilanRowVm(b.Name,
            Count(b.Present), Count(b.Late), Count(b.Absent), Count(b.Justified), Count(b.Conversions), Count(b.Deductible))));
        subtitle = $"{source} · bilan du {Format.Date(from)} au {Format.Date(to)}";
        Raise(nameof(Subtitle));
    }

    private static string Count(int value) => value.ToString(System.Globalization.CultureInfo.InvariantCulture);

    internal bool PreviousMonth => previousMonth;

    internal Task LoadForFlutterAsync(bool previous)
    {
        previousMonth = previous;
        return LoadAsync();
    }

    private (DateOnly From, DateOnly To) PeriodOf(DateOnly today)
    {
        if (!previousMonth) return (new DateOnly(today.Year, today.Month, 1), today);
        var firstOfPrevious = new DateOnly(today.Year, today.Month, 1).AddMonths(-1);
        return (firstOfPrevious, firstOfPrevious.AddMonths(1).AddDays(-1));
    }

    private async Task MarkAsync(string kind)
    {
        if (HistoryMode) { Shell.Notify("L’historique est en consultation. Revenez à aujourd’hui pour signer manuellement."); return; }
        if (Selected is not { } row)
        {
            Shell.Notify("Sélectionnez un membre du personnel.");
            return;
        }
        var mark = await Shell.Api.SendAsync<StaffMarkDto>(HttpMethod.Post, $"api/personnel/{row.Id}/signature/{kind}");
        Shell.Notify($"{(kind == "Entree" ? "Entrée" : "Sortie")} de {row.Name} signée à {mark.Time}{(mark.IsLate ? " : en retard" : string.Empty)}.");
        await RefreshAsync();
    }

    private async Task<List<StaffJustificationRow>> ReadJustificationsAsync(Guid id)
    {
        var (from, to) = historyDate is { } date ? (date, date) : PeriodOf(DateOnly.FromDateTime(DateTime.Today));
        return await Shell.Api.GetFreshAsync<List<StaffJustificationRow>>(
            $"api/personnel/{id}/justifications" + ScoliaClient.Query(("du", from), ("au", to)));
    }

    private async Task HistoryAsync()
    {
        if (Selected is not { } row) { Shell.Notify("Sélectionnez un membre du personnel."); return; }
        var session = Shell.Session;
        var records = await ReadJustificationsAsync(row.Id);
        if (!ReferenceEquals(session, Shell.Session)) return;
        if (records.Count == 0) { Shell.Notify("Aucune justification sur la période affichée."); return; }
        var form = new FormViewModel($"Justifications : {row.Name}", "Sélectionnez une entrée pour consulter son motif et son état.", _ => Task.FromResult(true))
        { SubmitText = "Fermer" };
        var choice = form.AddChoice("justification", "Historique de la période", records.Select(j =>
            new ChoiceItem(j.Id.ToString(), $"{Format.Date(j.Date)} · {(j.CancelReason is null ? "Active" : "Annulée")}")).ToList(), required: true);
        choice.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName != nameof(FormField.Choice)) return;
            var item = records.SingleOrDefault(j => j.Id.ToString() == choice.Choice?.Value);
            if (item is null) return;
            form.Message = $"Motif : {item.Reason}\nEnregistré par : {item.RecordedBy}"
                + (item.CancelReason is null ? "" : $"\nAnnulation : {item.CancelReason}");
        };
        await Shell.Ask(form);
    }

    private async Task CancelJustificationAsync()
    {
        if (Selected is not { } row) { Shell.Notify("Sélectionnez un membre du personnel."); return; }
        var session = Shell.Session;
        var records = (await ReadJustificationsAsync(row.Id)).Where(j => j.CancelReason is null).ToList();
        if (!ReferenceEquals(session, Shell.Session)) return;
        if (records.Count == 0) { Shell.Notify("Aucune justification active sur la période affichée."); return; }
        var form = new FormViewModel($"Annuler une justification : {row.Name}", "Cette action conserve le motif initial et rétablit le calcul de l'absence.", async f =>
        {
            if (!ReferenceEquals(session, Shell.Session)) return false;
            var item = records.SingleOrDefault(j => j.Id.ToString() == f.ChoiceValue("justification"));
            if (item is null) return false;
            await Shell.Api.SendAsync(HttpMethod.Post, $"api/personnel/justifications/{item.Id}/annulation", new { reason = f.Text("motif") });
            Shell.Notify("Justification annulée. Le registre conserve l'historique.");
            return true;
        }) { SubmitText = "Annuler la justification", Danger = true };
        var choice = form.AddChoice("justification", "Justification active", records.Select(j =>
            new ChoiceItem(j.Id.ToString(), Format.Date(j.Date))).ToList(), required: true);
        choice.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName != nameof(FormField.Choice)) return;
            var item = records.SingleOrDefault(j => j.Id.ToString() == choice.Choice?.Value);
            if (item is not null) form.Message = $"Motif initial : {item.Reason}\nL'annulation rétablit le calcul de l'absence.";
        };
        form.Add("motif", "Motif d'annulation", FieldKind.Multiline, required: true);
        if (await Shell.Ask(form)) await RefreshAsync();
    }

    private async Task JustifyAsync()
    {
        if (Selected is not { } row)
        {
            Shell.Notify("Sélectionnez un membre du personnel.");
            return;
        }
        var yesterday = DateOnly.FromDateTime(DateTime.Today.AddDays(-1));
        while (yesterday.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday) yesterday = yesterday.AddDays(-1);
        if (historyDate is { } historical && historical < DateOnly.FromDateTime(DateTime.Today)) yesterday = historical;
        var form = new FormViewModel($"Justifier une absence : {row.Name}", "Choisissez une absence constatée ou le jour de conversion de retards. Le motif est obligatoire.", async f =>
        {
            await Shell.Api.SendAsync(HttpMethod.Post, $"api/personnel/{row.Id}/justifications", new { date = f.Day("date") ?? yesterday, reason = f.Text("motif") });
            Shell.Notify("Journée justifiée.");
            return true;
        });
        form.AddDay("date", "Date de l'absence", yesterday, required: true);
        form.Add("motif", "Motif", FieldKind.Multiline, required: true);
        if (await Shell.Ask(form)) await RefreshAsync();
    }
}
