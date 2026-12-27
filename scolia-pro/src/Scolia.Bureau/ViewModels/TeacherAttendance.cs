using System.Collections.ObjectModel;
using Material.Icons;
using Scolia.Bureau.Api;
using Scolia.Bureau.Infrastructure;

namespace Scolia.Bureau.ViewModels;

public sealed class TeacherAttendanceRowVm : Observable
{
    private readonly Action changed;
    private string? status;
    private bool enabled;
    public TeacherAttendanceRowVm(DailyAttendanceRowDto row, bool canWrite, Action changed)
    {
        Source = row; status = row.Status; enabled = canWrite; this.changed = changed;
    }
    public DailyAttendanceRowDto Source { get; }
    public string Name => Source.FullName;
    public string? Status => status;
    public string StatusLabel => Source.Excluded ? "Exclu (discipline)" : status switch
    {
        "Present" => "Présent", "Absent" => "Absent", "Retard" => "Retard", "AbsenceJustifiee" => "Justifié", _ => "Non pointé",
    };
    public bool CanChange => enabled && !Source.Excluded && Source.Status != "AbsenceJustifiee";
    public bool Changed => status is not null && status != Source.Status;
    public bool CanUndo => CanChange && Changed;
    public bool PresentSelected => status == "Present";
    public bool AbsentSelected => status == "Absent";
    public bool LateSelected => status == "Retard";
    public string PresentButtonLabel => PresentSelected ? "✓ Présent" : "Présent";
    public string AbsentButtonLabel => AbsentSelected ? "✓ Absent" : "Absent";
    public string LateButtonLabel => LateSelected ? "✓ Retard" : "Retard";
    public void Enable(bool value) { enabled = value; Raise(nameof(CanChange)); Raise(nameof(CanUndo)); }
    public void Mark(string value)
    {
        if (!CanChange || status == value) return;
        status = value;
        Raise(nameof(StatusLabel)); Raise(nameof(Status)); Raise(nameof(PresentSelected));
        Raise(nameof(AbsentSelected)); Raise(nameof(LateSelected));
        Raise(nameof(PresentButtonLabel)); Raise(nameof(AbsentButtonLabel)); Raise(nameof(LateButtonLabel)); Raise(nameof(CanUndo));
        changed();
    }
    private void Undo()
    {
        if (!CanUndo) return;
        status = Source.Status;
        Raise(nameof(StatusLabel)); Raise(nameof(Status)); Raise(nameof(PresentSelected));
        Raise(nameof(AbsentSelected)); Raise(nameof(LateSelected));
        Raise(nameof(PresentButtonLabel)); Raise(nameof(AbsentButtonLabel)); Raise(nameof(LateButtonLabel)); Raise(nameof(CanUndo)); changed();
    }
    public RelayCommand Reset => new(Undo);
    public RelayCommand Present => new(() => Mark("Present"));
    public RelayCommand Absent => new(() => Mark("Absent"));
    public RelayCommand Late => new(() => Mark("Retard"));
}

public sealed class TeacherAttendancePage : PageViewModel
{
    private ChoiceItem? promotion;
    private DailyAttendancePromotionsDto? catalog;
    private DailyAttendanceSheetDto? sheet;
    private SessionDto? sessionAtLoad;
    private string message = "Choisissez une promotion pour l'appel de sortie.";
    private bool loading;
    private bool submitting;
    private bool pendingLocal;
    private readonly bool supervisor;
    private long selectionGeneration;
    public TeacherAttendancePage(ShellViewModel shell, bool supervisor = false) : base(shell)
    {
        this.supervisor = supervisor;
        if (!supervisor)
        {
            Sticky = new StickyBarVm("Valider l'appel", new AsyncCommand(() => Shell.Run(() => SaveAsync(true))))
            { IsVisible = true, CanRun = false, Title = "Appel de sortie" };
        }
        Action("Actualiser", MaterialIconKind.Refresh, RefreshRequestedAsync);
    }
    public override string Title => supervisor ? "Registre des présences" : "Appel de sortie";
    public override string Subtitle => "Présences des apprenants · un appel par jour";
    public override MaterialIconKind Glyph => MaterialIconKind.ClipboardCheckOutline;
    private string Endpoint => supervisor ? "api/presences-apprenants" : "api/enseignant/presences";
    public ObservableCollection<TeacherAttendanceRowVm> Rows { get; } = [];
    public IReadOnlyList<ChoiceItem> Promotions { get; private set; } = [];
    public ChoiceItem? Promotion
    {
        get => promotion;
        set
        {
            if (Equals(promotion,value) || submitting) return;
            if (Rows.Any(r => r.Changed) && !pendingLocal)
            { Shell.Notify("Enregistrez le brouillon ou actualisez avant de changer de promotion."); Raise(nameof(Promotion)); return; }
            if (Set(ref promotion,value)) _ = Shell.Run(LoadSheetAsync);
        }
    }
    public string Message { get => message; private set => Set(ref message,value); }
    public string DateLabel => sheet is null ? "" : $"Journée du {sheet.Date:dd/MM/yyyy}";
    public int UnmarkedCount => Rows.Count(r => !r.Source.Excluded && r.Status is null);
    public int PresentCount => Rows.Count(r => r.Status == "Present");
    public int AbsentCount => Rows.Count(r => r.Status == "Absent");
    public int LateCount => Rows.Count(r => r.Status == "Retard");
    public string Counters => $"Non pointés {UnmarkedCount} · Présents {PresentCount} · Absents {AbsentCount} · Retards {LateCount}";
    public bool CanEdit => !supervisor && !loading && !submitting && !pendingLocal && sheet is { CanWrite: true, Pending: false } &&
        ReferenceEquals(sessionAtLoad,Shell.Session);
    public bool CanSelect => !loading && !submitting;
    public bool IsEmpty => Rows.Count == 0;
    public bool IsSupervisor => supervisor;
    private DateTime? selectedDay = DateTime.UtcNow.AddHours(2);
    public DateTime? SelectedDay
    {
        get => selectedDay;
        set { if (supervisor && Set(ref selectedDay,value) && promotion is not null) _ = Shell.Run(LoadSheetAsync); }
    }
    public AsyncCommand DraftCommand => new(() => Shell.Run(() => SaveAsync(false)));
    public AsyncCommand MarkAllCommand => new(() => Shell.Run(MarkAllAsync));
    private bool discardRequested;
    private async Task RefreshRequestedAsync()
    {
        if (Rows.Any(r => r.Changed) && !pendingLocal &&
            !await Shell.Confirm("Actualiser le registre", "Les modifications non enregistrées seront abandonnées.", "Actualiser")) return;
        discardRequested = true;
        try { await RefreshAsync(); } finally { discardRequested = false; }
    }
    public override async Task LoadAsync()
    {
        if (!discardRequested && !pendingLocal && ReferenceEquals(sessionAtLoad,Shell.Session) && Rows.Any(r => r.Changed)) return;
        if (!ReferenceEquals(sessionAtLoad, Shell.Session) && sessionAtLoad is not null)
        { sheet = null; Rows.Clear(); promotion = null; pendingLocal = false; }
        var active = Shell.Session;
        catalog = await Shell.Api.GetAsync<DailyAttendancePromotionsDto>(supervisor ? Endpoint+"/promotions" : Endpoint);
        if (!ReferenceEquals(active,Shell.Session)) return;
        Promotions = catalog.Promotions.Select(p => new ChoiceItem(p.Id.ToString("D"),$"{p.Code} · {p.Name}")).ToList();
        Raise(nameof(Promotions));
        promotion = Promotions.FirstOrDefault(p => p.Value == promotion?.Value);
        Raise(nameof(Promotion));
        if (promotion is null)
        {
            Rows.Clear(); sheet = null; sessionAtLoad = active;
            Message = Promotions.Count == 0 ? "Aucune promotion autorisée pour cette année." : "Sélectionnez votre promotion.";
            Update();
            return;
        }
        await LoadSheetAsync();
    }

    private async Task LoadSheetAsync()
    {
        var active = Shell.Session;
        var selected = promotion;
        var generation = ++selectionGeneration;
        loading = true; Rows.Clear(); sheet = null; pendingLocal = false; Update();
        if (selected is null) { loading = false; Update(); return; }
        try
        {
            var path = $"{Endpoint}/{selected.Value}";
            if (supervisor && selectedDay is { } date) path += ScoliaClient.Query(("date", DateOnly.FromDateTime(date)));
            var loaded = await Shell.Api.GetAsync<DailyAttendanceSheetDto>(path);
            if (generation != selectionGeneration || !ReferenceEquals(active,Shell.Session) || promotion?.Value != selected.Value) return;
            if (catalog is null || loaded.SchoolId != catalog.SchoolId || loaded.AcademicYearId != catalog.AcademicYearId || loaded.PromotionId.ToString("D") != selected.Value)
                throw new InvalidOperationException("La copie ne correspond pas à la promotion ou l'établissement actif.");
            sessionAtLoad = active; sheet = loaded;
            foreach (var row in loaded.Rows)
                Rows.Add(new TeacherAttendanceRowVm(row,loaded.CanWrite && !loaded.Pending && !supervisor,Update));
            Message = loaded.Pending ? "Appel en attente. Le serveur doit encore confirmer cette saisie."
                : loaded.Finalized ? "Appel déjà validé. Consultez-le ; les corrections passent par le secrétariat."
                : loaded.OfflineTemplate ? $"Hors ligne : liste du {loaded.SourceDate:dd/MM}. Le serveur vérifiera la liste et les éventuels appels concurrents."
                : supervisor ? "Consultation uniquement, aucun statut ne peut être modifié ici."
                : "Choisissez les statuts de l'appel, puis validez.";
        }
        finally
        {
            if (generation == selectionGeneration) { loading = false; Update(); }
        }
    }

    private void Update()
    {
        foreach (var row in Rows) row.Enable(CanEdit);
        Raise(nameof(CanEdit)); Raise(nameof(CanSelect)); Raise(nameof(Counters)); Raise(nameof(UnmarkedCount)); Raise(nameof(PresentCount)); Raise(nameof(AbsentCount)); Raise(nameof(LateCount)); Raise(nameof(DateLabel)); Raise(nameof(IsEmpty));
        if (Sticky is { } sticky)
        {
            sticky.CanRun = CanEdit && Rows.Count > 0 && Rows.All(r => r.Source.Excluded || r.Status is not null);
            sticky.Value = $"{Rows.Count(r => !r.Source.Excluded && r.Status is null)} non pointé(s)";
            sticky.Detail = sticky.CanRun ? "Vérifiez et validez le registre unique." : "Complétez tous les statuts avant validation.";
        }
    }

    private async Task MarkAllAsync()
    {
        if (!CanEdit) return;
        if (!await Shell.Confirm("Marquer les non-pointés présents",
            "Les statuts déjà saisis sont conservés. Confirmez que tous les apprenants encore non pointés étaient présents.", "Confirmer")) return;
        foreach (var row in Rows.Where(r => r.Status is null)) row.Mark("Present");
        Update();
    }

    private async Task SaveAsync(bool finalize)
    {
        if (!CanEdit || sheet is not { } current || Promotion is not { } selected) { Shell.Notify("Attendez la feuille ou sa synchronisation."); return; }
        var changed = Rows.Where(r => r.Changed).Select(r => new DailyAttendanceChangeDto(r.Source.RowToken,r.Status!)).ToList();
        if (!finalize && changed.Count == 0) { Shell.Notify("Aucun statut modifié."); return; }
        if (finalize)
        {
            if (Rows.Count == 0 || Rows.Any(r => !r.Source.Excluded && r.Status is null))
            { Shell.Notify("Il reste des apprenants non pointés."); return; }
            var confirmed = await Shell.Confirm("Valider l'appel de sortie",
                $"{selected.Label}, {current.Date:dd/MM/yyyy}. {Counters}. Une fois confirmé, le registre est fermé aux enseignants.", "Valider");
            if (!confirmed || !ReferenceEquals(current,sheet) || Promotion?.Value != selected.Value || !CanEdit) return;
        }
        submitting = true; Update();
        try
        {
            var input = new DailyAttendanceInputDto(Guid.NewGuid(),current.SchoolId,current.AcademicYearId,current.Date,
                current.DayId,current.Revision,current.RosterFingerprint,finalize,changed);
            var receipt = await Shell.Api.SendAsync<DailyAttendanceReceiptDto>(HttpMethod.Put,$"{Endpoint}/{selected.Value}",input);
            if (!ReferenceEquals(sessionAtLoad,Shell.Session)) return;
            sheet = current with { Revision = receipt.Revision, DayId = receipt.DayId, Finalized = receipt.Finalized,
                CanWrite = !receipt.Finalized && current.YearOpen,
                Rows = Rows.Select(row => row.Source with { Status = row.Status }).ToArray() };
            var saved = sheet;
            Rows.Clear();
            foreach (var row in saved.Rows) Rows.Add(new TeacherAttendanceRowVm(row,saved.CanWrite,Update));
            Message = finalize ? "Appel validé par le serveur." : "Brouillon enregistré par le serveur.";
            Shell.Notify(Message);
        }
        catch (OfflineQueuedException)
        {
            pendingLocal = true;
            Message = "Appel conservé sur cet appareil ; transmission automatique. La validation serveur reste en attente.";
            Shell.Notify(Message);
        }
        catch (ApiException ex) when (ex.Status == 409)
        {
            Message = "Conflit : un autre poste ou la liste a changé. Actualisez le registre et vérifiez votre saisie.";
            Shell.Notify(Message);
            // Ne jamais renvoyer silencieusement une saisie sur un nouveau registre.
            pendingLocal = true;
        }
        finally { submitting = false; Update(); }
    }
}
