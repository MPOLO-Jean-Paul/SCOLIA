using System.Collections.ObjectModel;
using System.Net.Http;
using Avalonia.Media;
using Avalonia.Threading;
using Material.Icons;
using Scolia.Bureau.Api;
using Scolia.Bureau.Infrastructure;
using Scolia.Bureau.Ribbon;

namespace Scolia.Bureau.ViewModels;

/// <summary>Ligne du recouvrement : un apprenant en retard, avec ses liens de relance.</summary>
public sealed record DebtorRowVm(Guid StudentId, string Matricule, string Name, string Promotion, string Balance, string Overdue, string Count, string Periods, string Bucket, string Guardian, string Phone, string? WhatsAppLink, string? SmsLink);

/// <summary>Recouvrement : retards classés par ancienneté, filtrables, avec relances WhatsApp et SMS.</summary>
public sealed class DebtorsPage : PageViewModel
{
    private string search = string.Empty;
    private ChoiceItem? promotion;
    private ChoiceItem? bucket;
    private string minMonths = string.Empty;
    private readonly HashSet<Guid> prepared = [];
    private DebtorRowVm? selected;
    private string subtitle = string.Empty;
    private bool ready;
    private DispatcherTimer? timer;

    public DebtorsPage(ShellViewModel shell) : base(shell)
    {
        if (Shell.Can(Perm.StudentsWrite))
        {
            Action("Préparer les relances (2 mois et plus)", MaterialIconKind.Whatsapp, PrepareWhatsAppAsync, primary: true);
            MenuAction("Retirer le consentement WhatsApp", MaterialIconKind.Whatsapp, RevokeWhatsAppAsync);
        }
        Action("Relancer par SMS", MaterialIconKind.MessageText, () => OpenLinkAsync(r => r.SmsLink), row: true);
        Action("Excel", MaterialIconKind.FileExcel, () => ExportAsync("xlsx"));
        Action("PDF", MaterialIconKind.FilePdfBox, () => ExportAsync("pdf"));
        ActionRefresh();
        MenuAction("Aperçu rapide", MaterialIconKind.Eye, () => WithSelected(id => QuickView.StudentAsync(Shell, id)));
        MenuAction("Ouvrir la fiche", MaterialIconKind.Account, () => WithSelected(id => Shell.Open(() => new StudentDetailPage(Shell, id))), open: true);
        if (Shell.Can(Perm.PaymentsCreate)) MenuAction("Encaisser", MaterialIconKind.HandCoin, () => WithSelected(id => Shell.Open(() => new CashierPage(Shell, id))));
    }

    private Task WithSelected(Func<Guid, Task> work)
    {
        if (Selected is null)
        {
            Shell.Notify($"Sélectionnez un {Shell.StudentTerms.Singular} dans la liste.");
            return Task.CompletedTask;
        }
        return work(Selected.StudentId);
    }

    public override string Title => "Recouvrement";
    public override string Subtitle => subtitle;
    public override MaterialIconKind Glyph => MaterialIconKind.ChartBar;

    public ObservableCollection<DebtorRowVm> Items { get; } = [];
    public IReadOnlyList<ChoiceItem> Promotions { get; private set; } = [];
    public IReadOnlyList<ChoiceItem> Buckets { get; } = Labels.Buckets;

    public string Search
    {
        get => search;
        set
        {
            if (!Set(ref search, value)) return;
            timer?.Stop();
            timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
            timer.Tick += async (_, _) => { timer?.Stop(); await Shell.Run(RefreshAsync); };
            timer.Start();
        }
    }

    public ChoiceItem? Promotion { get => promotion; set { if (Set(ref promotion, value) && ready) _ = Shell.Run(RefreshAsync); } }
    public ChoiceItem? Bucket { get => bucket; set { if (Set(ref bucket, value) && ready) _ = Shell.Run(RefreshAsync); } }
    public string MinMonths { get => minMonths; set { if (Set(ref minMonths, value) && ready) _ = Shell.Run(RefreshAsync); } }
    public DebtorRowVm? Selected { get => selected; set => Set(ref selected, value); }

    public override async Task LoadAsync()
    {
        if (!ready)
        {
            Promotions = await PromotionChoicesAsync(withAll: true);
            promotion = Promotions[0];
            bucket = Buckets[0];
            Raise(nameof(Promotions));
            Raise(nameof(Promotion));
            Raise(nameof(Bucket));
            ready = true;
        }

        var months = int.TryParse(MinMonths, out var m) ? m : (int?)null;
        var rows = await Shell.Api.GetAsync<List<DebtorDto>>("api/rapports/debiteurs" + ScoliaClient.Query(
            ("promotionId", Promotion?.Value), ("minOverdueMonths", months), ("bucket", Bucket?.Value), ("search", Search.Trim())));

        CollectionSync.Apply(Items, rows.Select(d => new DebtorRowVm(d.StudentId, d.Matricule,
                d.FullName + (d.Sponsorship is { Length: > 0 } ? " (prise en charge partielle)" : string.Empty), d.PromotionCode, Money(d.Balance), Money(d.Overdue),
                $"{d.OverdueCount}", d.Periods, d.AgingBucket, d.GuardianName ?? "—", d.GuardianPhone ?? "—", d.WhatsAppLink, d.SmsLink)));

        subtitle = $"{Format.Count(rows.Count, "en retard", "en retard")} · {Money(rows.Sum(r => r.Overdue))} exigibles";
        Raise(nameof(Subtitle));
    }

    private async Task PrepareWhatsAppAsync()
    {
        var session = Shell.Session;
        if (!Shell.Can(Perm.PaymentsRead) || !Shell.Can(Perm.StudentsWrite) || session is null || Shell.IsLocked) return;
        var rows = await Shell.Api.GetFreshAsync<List<DebtorDto>>("api/rapports/debiteurs?minOverdueMonths=2");
        if (!ReferenceEquals(session, Shell.Session) || Shell.IsLocked) return;
        var eligible = rows.Where(r => r.OverdueMonths >= 2 && r.Overdue > 0 && !prepared.Contains(r.EnrollmentId) && ParentWhatsApp.Digits(r.ParentContact) is not null).ToList();
        if (eligible.Count == 0) { Shell.Notify("Aucune nouvelle relance éligible avec un contact parent valide. Vérifiez les dossiers."); return; }
        Guid chosen = Guid.Empty;
        var form = new FormViewModel("Relances WhatsApp à préparer", $"{eligible.Count} dossier(s) · toutes les promotions", f => { chosen = Guid.Parse(f.ChoiceValue("parent")!); return Task.FromResult(true); })
        { Message = "Sélectionnez un dossier. Les messages sont préparés un par un ; aucun n’est envoyé automatiquement.", SubmitText = "Vérifier le destinataire" };
        form.AddChoice("parent", "Dossier", eligible.Select(r => new ChoiceItem(r.EnrollmentId.ToString(), $"{r.FullName} · {r.PromotionCode} · {r.OverdueMonths} mois")).ToList(), required: true);
        if (!await Shell.Ask(form) || !ReferenceEquals(session, Shell.Session) || Shell.IsLocked) return;
        var row = eligible.FirstOrDefault(r => r.EnrollmentId == chosen);
        if (row is null || ParentWhatsApp.Digits(row.ParentContact) is not { } number) return;
        if (!await Shell.Confirm("Vérifier le parent", $"{row.FullName} · {row.PromotionCode} · +{number}. Confirmez que ce parent a autorisé les relances WhatsApp et que ce numéro est vérifié. Le message sera ouvert en brouillon.", "Parent vérifié et consentant")) return;
        if (!ReferenceEquals(session, Shell.Session) || Shell.IsLocked || !Shell.Can(Perm.PaymentsRead)) return;
        var refreshed = (await Shell.Api.GetFreshAsync<List<DebtorDto>>("api/rapports/debiteurs?minOverdueMonths=2")).FirstOrDefault(r => r.EnrollmentId == chosen);
        if (!ReferenceEquals(session, Shell.Session) || Shell.IsLocked || refreshed is null || refreshed.OverdueMonths < 2 || refreshed.Overdue <= 0 || ParentWhatsApp.Digits(refreshed.ParentContact) != number) { Shell.Notify("Le dossier ou le contact a changé. Actualisez la relance."); return; }
        var journal = await Shell.Api.SendAsync<ParentPreparationResult>(HttpMethod.Post, "api/notifications-parents/relance/preparer", new { enrollmentId = chosen, expectedParent = number, consentAttested = true });
        if (!ReferenceEquals(session, Shell.Session) || Shell.IsLocked || !Shell.Can(Perm.StudentsWrite)) return;
        if (journal.Status != "manual-prepared") { Shell.Notify(journal.Notice); return; }
        Files.Open(ParentWhatsApp.Link(number, "Bonjour, le secrétariat vous invite à consulter la situation des paiements scolaires. Merci de nous contacter."));
        prepared.Add(chosen);
        Shell.Notify("Message préparé, pas envoyé. Vérifiez le chat dans WhatsApp et appuyez sur Envoyer.");
    }

    private async Task RevokeWhatsAppAsync()
    {
        if (Selected is not { } selected || !Shell.Can(Perm.StudentsWrite)) return;
        var account = Shell.Session;
        var rows = await Shell.Api.GetFreshAsync<List<DebtorDto>>("api/rapports/debiteurs");
        var row = rows.FirstOrDefault(r => r.StudentId == selected.StudentId);
        if (row is null || !ReferenceEquals(account, Shell.Session) || Shell.IsLocked) return;
        if (!await Shell.Confirm("Retirer le consentement", $"{row.FullName} · {row.PromotionCode}. Annuler les futures notifications WhatsApp pour ce dossier ?", "Retirer") || !ReferenceEquals(account,Shell.Session) || Shell.IsLocked) return;
        await Shell.Api.SendAsync(HttpMethod.Delete, $"api/notifications-parents/consentement/{row.EnrollmentId}", new { });
        Shell.Notify("Consentement retiré. Les préparations futures exigent une nouvelle autorisation.");
    }

    private async Task ExportAsync(string format)
    {
        var months = int.TryParse(MinMonths, out var m) ? m : (int?)null;
        var query = ScoliaClient.Query(("promotionId", Promotion?.Value), ("minOverdueMonths", months), ("bucket", Bucket?.Value),
            ("search", Search.Trim()), ("format", format));
        await Shell.Download($"api/rapports/debiteurs/export{query}", $"debiteurs.{format}");
    }

    private Task OpenLinkAsync(Func<DebtorRowVm, string?> link)
    {
        if (Selected is null)
        {
            Shell.Notify("Sélectionnez un dossier dans la liste.");
            return Task.CompletedTask;
        }
        var url = link(Selected);
        if (string.IsNullOrEmpty(url))
        {
            Shell.Notify("Ce garant n'a pas de numéro de téléphone enregistré.");
            return Task.CompletedTask;
        }
        Files.Open(url);
        return Task.CompletedTask;
    }
}

/// <summary>Ligne des prises en charge : bourses, sponsors et exonérations.</summary>
public sealed record SponsorshipRowVm(Guid Id, Guid EnrollmentId, string Matricule, string Name, string Promotion, string Sponsor, string Reason, string Since, string Covered, string Status, IBrush StatusBrush, string Type);

/// <summary>Prises en charge de l'année : liste et fin d'une prise en charge.</summary>
public sealed class SponsorshipsPage : PageViewModel
{
    private SponsorshipRowVm? selected;
    private string subtitle = string.Empty;

    public SponsorshipsPage(ShellViewModel shell) : base(shell)
    {
        if (Shell.Can(Perm.SponsorshipManage)) Action("Terminer la prise en charge", MaterialIconKind.ShieldOff, EndSelectedAsync, row: true);
        ActionRefresh();
    }

    public override string Title => "Prises en charge";
    public override string Subtitle => subtitle;
    public override MaterialIconKind Glyph => MaterialIconKind.ShieldCheckOutline;

    public ObservableCollection<SponsorshipRowVm> Items { get; } = [];
    public SponsorshipRowVm? Selected { get => selected; set => Set(ref selected, value); }

    public override async Task LoadAsync()
    {
        var rows = await Shell.Api.GetAsync<List<SponsorshipListItem>>("api/prises-en-charge");
        Items.Clear();
        // Rangées par promotion, avec le total couvert : les pris en charge ont leur propre récapitulatif.
        foreach (var s in rows.OrderBy(r => r.Promotion, StringComparer.Ordinal).ThenByDescending(r => r.IsActive).ThenBy(r => r.FullName, StringComparer.CurrentCulture))
            Items.Add(new SponsorshipRowVm(s.Id, s.EnrollmentId, s.Matricule, s.FullName, s.Promotion, s.SponsorName, s.Reason,
                Format.Date(s.EffectiveFrom), Money(s.Covered), s.IsActive ? "Active" : "Terminée", ThemeBrush.Get(s.IsActive ? "ToneGreen" : "ToneNeutral"),
                s.Type == "Partielle (reste fixe)" ? $"Partielle · {Money(s.MonthlyAmount)}/mois à payer" : s.Type));
        var active = rows.Where(r => r.IsActive).ToList();
        var byPromotion = string.Join(", ", active.GroupBy(r => r.Promotion).OrderBy(g => g.Key, StringComparer.Ordinal).Select(g => $"{g.Key} {g.Count()}"));
        // Sur le téléphone, le sous-titre reste court ; le détail par promotion se lit dans la liste, rangée par promotion.
        subtitle = $"{Format.Count(active.Count, "prise en charge active", "prises en charge actives")} · total couvert {Money(active.Sum(r => r.Covered))}"
            + (byPromotion.Length > 0 && !Phone ? $" · {byPromotion}" : string.Empty);
        Raise(nameof(Subtitle));
    }

    private async Task EndSelectedAsync()
    {
        if (Selected is null || Selected.Status != "Active")
        {
            Shell.Notify("Sélectionnez une prise en charge active.");
            return;
        }
        var row = Selected;
        var form = new FormViewModel("Terminer la prise en charge", $"{row.Name} · {row.Sponsor}", async f =>
        {
            await Shell.Api.SendAsync(HttpMethod.Post, $"api/inscriptions/{row.EnrollmentId}/prises-en-charge/{row.Id}/fin", new { reason = f.Text("motif") });
            Shell.Notify("Prise en charge terminée. Son historique est conservé.");
            return true;
        })
        { SubmitText = "Terminer", Danger = true };
        form.Add("motif", "Motif de fin", required: true);
        if (await Shell.Ask(form)) await RefreshAsync();
    }
}

/// <summary>Ligne de mouvement de caisse.</summary>
public sealed record MovementRowVm(string Date, string Type, string Number, string Label, string Method, string In, string Out);

/// <summary>Ligne d'arrêté de caisse passé.</summary>
public sealed record ClosingRowVm(string Date, string Expected, string Counted, string Difference, IBrush DifferenceBrush, string ClosedBy, string Note);

/// <summary>Caisse : situation de la journée, mouvements et historique des arrêtés.</summary>
public sealed class CashPage : PageViewModel
{
    private DateTime? day = DateTime.Now;
    private bool ready;
    private string subtitle = string.Empty;
    private CashSituationDto? situation;

    public CashPage(ShellViewModel shell) : base(shell)
    {
        if (Shell.Can(Perm.CashClose)) Action("Arrêter la caisse", MaterialIconKind.Lock, () => ClosingAsync(Shell), primary: true);
        ActionRefresh();
    }

    public override string Title => "Caisse";
    public override string Subtitle => subtitle;
    public override MaterialIconKind Glyph => MaterialIconKind.CashMultiple;

    public ObservableCollection<KpiVm> Figures { get; } = [];
    public ObservableCollection<MovementRowVm> Movements { get; } = [];
    public ObservableCollection<InfoLine> MethodSummaries { get; } = [];
    public ObservableCollection<ClosingRowVm> Closings { get; } = [];

    public DateTime? Day
    {
        get => day;
        set { if (Set(ref day, value) && ready) _ = Shell.Run(RefreshAsync); }
    }

    public override async Task LoadAsync()
    {
        ready = true;
        var date = ToDay(Day);
        situation = await Shell.Api.GetAsync<CashSituationDto>("api/caisse/situation" + ScoliaClient.Query(("date", date)));

        Figures.Clear();
        Figures.Add(new KpiVm("Solde d'ouverture", Money(situation.OpeningBalance), $"Période depuis le {Format.Date(situation.PeriodStart)}", ThemeBrush.Get("ToneNeutral"), MaterialIconKind.Safe));
        Figures.Add(new KpiVm("Recettes en espèces", Money(situation.CashReceipts), $"Autres recettes : {Money(situation.OtherReceipts)}", ThemeBrush.Get("ToneGreen"), MaterialIconKind.CashPlus));
        Figures.Add(new KpiVm("Dépenses en espèces", Money(situation.CashExpenses), "Sorties de caisse de la période", ThemeBrush.Get("ToneRed"), MaterialIconKind.CashMinus));
        Figures.Add(new KpiVm("Espèces attendues", Money(situation.ExpectedCash), $"Au {Format.Date(date)}", ThemeBrush.Get("ToneBlue"), MaterialIconKind.CashCheck));

        MethodSummaries.Clear();
        var byMethod = situation.Methods ?? situation.Movements.GroupBy(m => m.Method, StringComparer.Ordinal)
            .Select(g => new CashMethodDto(g.Key, g.Sum(m => m.In), g.Sum(m => m.Out), g.Sum(m => m.In - m.Out))).ToList();
        foreach (var m in byMethod)
            MethodSummaries.Add(new InfoLine(Labels.Method(m.Method), $"Entrées {Money(m.Receipts)} · sorties {Money(m.Expenses)} · flux net {Money(m.NetMovements)}"));
        Movements.Clear();
        foreach (var m in situation.Movements)
            Movements.Add(new MovementRowVm(Format.Date(m.Date), m.Type, m.Number, m.Label, Labels.Method(m.Method),
                m.In == 0 ? "—" : Money(m.In), m.Out == 0 ? "—" : Money(m.Out)));

        var closings = await Shell.Api.GetAsync<List<CashClosingDto>>("api/caisse/arretes");
        Closings.Clear();
        foreach (var c in closings)
            Closings.Add(new ClosingRowVm(Format.Date(c.Date), Money(c.ExpectedCash), Money(c.CountedCash), Money(c.Difference),
                ThemeBrush.Get(c.Difference == 0 ? "ToneGreen" : "ToneRed"), c.ClosedBy, c.Note ?? "—"));

        subtitle = situation.LastClosingDate is { } last ? $"Dernier arrêté le {Format.Date(last)}" : "Aucun arrêté de caisse pour l'instant";
        Raise(nameof(Subtitle));
    }

    /// <summary>Compte les espèces et verrouille la période.</summary>
    public static async Task ClosingAsync(ShellViewModel shell)
    {
        // L'arrêté de caisse se fait sur un seul poste à la fois. La situation est lue une fois le verrou pris,
        // pour qu'aucun encaissement d'un autre poste ne s'intercale entre l'affichage et l'arrêté.
        if (await shell.Sync.WithLockAsync("caisse:arrete", "Arrêté de caisse", () => AskClosingAsync(shell)) && shell.Current is CashPage page)
            await page.RefreshAsync();
    }

    private static async Task<bool> AskClosingAsync(ShellViewModel shell)
    {
        var today = DateOnly.FromDateTime(DateTime.Today);
        var situation = await shell.Api.GetFreshAsync<CashSituationDto>("api/caisse/situation" + ScoliaClient.Query(("date", today)));
        var money = shell.Session?.CurrencySymbol ?? string.Empty;
        DateOnly? confirmedDay = null;
        decimal? confirmedCount = null;
        string? confirmedKey = null;
        var form = new FormViewModel("Arrêter la caisse", $"Espèces attendues au {Format.Date(today)} : {Format.Money(situation.ExpectedCash, money)}. Vérifiez le compte physique, puis confirmez.",
            async f =>
        {
            var day = f.Day("date");
            if (day is null || day > today) throw new InvalidOperationException("Choisissez une date actuelle ou passée.");
            var counted = f.Amount("compte");
            if (counted < 0) throw new InvalidOperationException("Les espèces comptées ne peuvent pas être négatives.");
            var fresh = await shell.Api.GetFreshAsync<CashSituationDto>("api/caisse/situation" + ScoliaClient.Query(("date", day)));
            if (string.IsNullOrWhiteSpace(fresh.ReviewKey))
                throw new InvalidOperationException("Le serveur ne prend pas encore en charge le contrôle de clôture. Mettez-le à jour.");
            var difference = counted - fresh.ExpectedCash;
            if (difference != 0 && string.IsNullOrWhiteSpace(f.OptionalText("note")))
                throw new InvalidOperationException("Justifiez l'écart entre les espèces comptées et attendues.");
            // Un changement de date, montant ou mouvement exige une nouvelle validation.
            if (confirmedDay != day || confirmedCount != counted || confirmedKey != fresh.ReviewKey)
            {
                confirmedDay = day; confirmedCount = counted; confirmedKey = fresh.ReviewKey;
                f.Message = $"Au {Format.Date(day.Value)} : attendu {Format.Money(fresh.ExpectedCash, money)} · compté {Format.Money(counted, money)} · écart {Format.Money(difference, money)}. Cliquez à nouveau pour confirmer cet arrêté.";
                return false;
            }
            await shell.Api.SendAsync(HttpMethod.Post, "api/caisse/arretes", new { date = day, countedCash = counted, note = f.OptionalText("note"), reviewKey = fresh.ReviewKey });
            shell.Notify("Caisse arrêtée. La période est verrouillée.");
            return true;
        }) { SubmitText = "Arrêter la caisse", Danger = true };
        form.AddDay("date", "Date de l'arrêté", today, required: true);
        form.Add("compte", "Espèces comptées", FieldKind.Amount, required: true);
        form.Add("note", "Observation (obligatoire en cas d'écart)", FieldKind.Multiline);
        return await shell.Ask(form);
    }
}

/// <summary>Ligne de dépense : sortie de caisse ou de banque.</summary>
public sealed record ExpenseRowVm(Guid Id, string Number, string Date, string Category, string Beneficiary, string Description, string Amount, string Method, string Status, IBrush StatusBrush, string? Reference, string RecordedBy);

/// <summary>Dépenses : filtres par période et catégorie, création et annulation motivée.</summary>
public sealed class ExpensesPage : PageViewModel
{
    private string search = string.Empty;
    private DateTime? from;
    private DateTime? to;
    private ChoiceItem? category;
    private ExpenseRowVm? selected;
    private string subtitle = string.Empty;
    private bool ready;
    private DispatcherTimer? timer;
    private const int PageSize = 200;
    private int pageNumber = 1;
    private int total;
    private (string Search, DateOnly? From, DateOnly? To, string? Category) Criteria => (Search.Trim(), ToDayOrNull(From), ToDayOrNull(To), Category?.Value);
    public AsyncCommand PreviousPage { get; }
    public AsyncCommand NextPage { get; }
    public bool CanPrevious => !Busy && pageNumber > 1;
    public bool CanNext => !Busy && (long)pageNumber * PageSize < total;
    public bool HasPages => total > PageSize;
    public string PageText => $"Page {pageNumber} sur {Math.Max(1, (int)Math.Ceiling((double)total / PageSize))}";

    private void NotifyPages()
    {
        Raise(nameof(CanPrevious)); Raise(nameof(CanNext)); Raise(nameof(HasPages)); Raise(nameof(PageText));
    }

    private void ResetPage()
    {
        pageNumber = 1;
        Selected = null;
        NotifyPages();
    }

    private async Task ChangePageAsync(int direction)
    {
        if (direction < 0 ? !CanPrevious : !CanNext) return;
        pageNumber += direction;
        Selected = null;
        await RefreshAsync();
    }

    public ExpensesPage(ShellViewModel shell) : base(shell)
    {
        PreviousPage = new AsyncCommand(() => Shell.Run(() => ChangePageAsync(-1)));
        NextPage = new AsyncCommand(() => Shell.Run(() => ChangePageAsync(1)));
        PropertyChanged += (_, e) => { if (e.PropertyName == nameof(Busy)) NotifyPages(); };
        if (Shell.Can(Perm.ExpensesWrite)) Action("Nouvelle dépense", MaterialIconKind.CashMinus, () => NewExpenseAsync(Shell), primary: true);
        Action("Budget par catégorie", MaterialIconKind.ChartBar, () => ExpenseBudgetDialog.OpenAsync(Shell));
        Action("Inventaire du matériel", MaterialIconKind.Archive, () => InventoryDialog.OpenAsync(Shell));
        if (Shell.Can(Perm.PaymentsCancel)) Action("Annuler la dépense", MaterialIconKind.CloseCircle, CancelSelectedAsync, row: true);
        ActionRefresh();
    }

    public override string Title => "Dépenses";
    public override string Subtitle => subtitle;
    public override MaterialIconKind Glyph => MaterialIconKind.WalletOutline;

    public ObservableCollection<ExpenseRowVm> Items { get; } = [];
    public IReadOnlyList<ChoiceItem> Categories { get; private set; } = [];

    public string Search
    {
        get => search;
        set
        {
            if (!Set(ref search, value)) return;
            ResetPage();
            timer?.Stop();
            timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
            timer.Tick += async (_, _) => { timer?.Stop(); await Shell.Run(RefreshAsync); };
            timer.Start();
        }
    }

    public DateTime? From { get => from; set { if (Set(ref from, value) && ready) { ResetPage(); _ = Shell.Run(RefreshAsync); } } }
    public DateTime? To { get => to; set { if (Set(ref to, value) && ready) { ResetPage(); _ = Shell.Run(RefreshAsync); } } }
    public ChoiceItem? Category { get => category; set { if (Set(ref category, value) && ready) { ResetPage(); _ = Shell.Run(RefreshAsync); } } }
    public ExpenseRowVm? Selected { get => selected; set => Set(ref selected, value); }

    public override async Task LoadAsync()
    {
        if (!ready)
        {
            var names = await Shell.Api.GetAsync<List<string>>("api/depenses/categories");
            Categories = new[] { new ChoiceItem(string.Empty, "Toutes les catégories") }.Concat(Choices.Categories(names)).ToList();
            category = Categories[0];
            Raise(nameof(Categories));
            Raise(nameof(Category));
            ready = true;
        }

        var criteria = Criteria;
        var requestedPage = pageNumber;
        var result = await ReadPageAsync(requestedPage, criteria);
        if (criteria != Criteria || requestedPage != pageNumber) return;
        var lastPage = Math.Max(1, (int)Math.Ceiling((double)result.Total / PageSize));
        if (requestedPage > lastPage)
        {
            pageNumber = requestedPage = lastPage;
            result = await ReadPageAsync(requestedPage, criteria);
            if (criteria != Criteria || requestedPage != pageNumber) return;
        }
        var selectedId = Selected?.Id;
        Items.Clear();
        foreach (var e in result.Items)
            Items.Add(new ExpenseRowVm(e.Id, e.Number, Format.Date(e.Date), e.Category, e.Beneficiary, e.Description, Money(e.Amount),
                Labels.Method(e.Method), Labels.Status(e.Status), ThemeBrush.Get(e.Status == "Valide" ? "ToneGreen" : "ToneRed"), e.Reference, e.RecordedBy));
        Selected = Items.FirstOrDefault(e => e.Id == selectedId);
        total = result.Total;
        var sum = result.Sum ?? result.Items.Where(e => e.Status == "Valide").Sum(e => e.Amount);
        subtitle = $"{Format.Count(total, "dépense", "dépenses")} · total valide {Money(sum)}";
        Raise(nameof(Subtitle));
        NotifyPages();
    }

    private Task<PagedResult<ExpenseDto>> ReadPageAsync(int page, (string Search, DateOnly? From, DateOnly? To, string? Category) criteria) =>
        Shell.Api.GetAsync<PagedResult<ExpenseDto>>("api/depenses" + ScoliaClient.Query(
            ("du", criteria.From), ("au", criteria.To), ("categorie", criteria.Category), ("q", criteria.Search), ("page", page), ("taille", PageSize)));

    private static DateOnly? ToDayOrNull(DateTime? value) => value is null ? null : ToDay(value);

    private async Task CancelSelectedAsync()
    {
        if (Selected is null || Selected.Status == "Annulé")
        {
            Shell.Notify("Sélectionnez une dépense valide à annuler.");
            return;
        }
        var row = Selected;
        var form = new FormViewModel("Annuler la dépense", $"{row.Number} · {row.Beneficiary} · {row.Amount}", async f =>
        {
            await Shell.Api.SendAsync(HttpMethod.Post, $"api/depenses/{row.Id}/annulation", new { reason = f.Text("motif") });
            Shell.Notify("Dépense annulée. Elle reste dans le journal.");
            return true;
        })
        { SubmitText = "Annuler la dépense", Danger = true };
        form.Add("motif", "Motif de l'annulation", FieldKind.Multiline, required: true);
        if (await Shell.Ask(form)) await RefreshAsync();
    }

    /// <summary>Formulaire d'une nouvelle dépense, numérotée à l'enregistrement.</summary>
    public static async Task NewExpenseAsync(ShellViewModel shell)
    {
        var categories = await shell.Api.GetAsync<List<string>>("api/depenses/categories");
        var form = new FormViewModel("Nouvelle dépense", "Chaque dépense reçoit un numéro et reste dans le journal.", async f =>
        {
            await shell.Api.SendAsync(HttpMethod.Post, "api/depenses", new
            {
                date = f.Day("date"),
                category = f.ChoiceValue("categorie"),
                beneficiary = f.Text("beneficiaire"),
                description = f.Text("description"),
                amount = f.Amount("montant"),
                method = f.ChoiceValue("mode"),
                reference = f.OptionalText("reference"),
            });
            shell.Notify("Dépense enregistrée.");
            return true;
        });
        form.AddDay("date", "Date", DateOnly.FromDateTime(DateTime.Today), required: true);
        form.AddChoice("categorie", "Catégorie", Choices.Categories(categories), null, required: true);
        form.Add("beneficiaire", "Bénéficiaire", required: true);
        form.Add("description", "Description", FieldKind.Multiline, required: true);
        form.Add("montant", "Montant", FieldKind.Amount, required: true);
        form.AddChoice("mode", "Mode", Labels.Methods, "Especes", required: true);
        form.Add("reference", "Référence / pièce");
        if (await shell.Ask(form) && shell.Current is ExpensesPage page) await page.RefreshAsync();
    }
}

/// <summary>Ligne de réinscription : un apprenant à reconduire, avec sa promotion cible.</summary>
public sealed class ReEnrollRowVm : Observable
{
    private bool selected;
    private ChoiceItem? target;

    public ReEnrollRowVm(Guid studentId, string matricule, string name, string fromPromotion, string previousBalance, bool selected,
        ChoiceItem? target, IReadOnlyList<ChoiceItem> choices)
    {
        StudentId = studentId;
        Matricule = matricule;
        Name = name;
        FromPromotion = fromPromotion;
        PreviousBalance = previousBalance;
        this.selected = selected;
        this.target = target;
        Choices = choices;
    }

    /// <summary>Promotions proposées pour la ligne : celles de l'année cible.</summary>
    public IReadOnlyList<ChoiceItem> Choices { get; }
    public Guid StudentId { get; }
    public string Matricule { get; }
    public string Name { get; }
    public string FromPromotion { get; }
    public string PreviousBalance { get; }
    public bool Selected { get => selected; set => Set(ref selected, value); }
    public ChoiceItem? Target { get => target; set => Set(ref target, value); }
}

/// <summary>Réinscriptions : reconduit les apprenants vers la promotion suivante de l'année choisie.</summary>
public sealed class ReEnrollmentPage : PageViewModel
{
    private ChoiceItem? year;
    private string subtitle = string.Empty;
    private bool ready;
    private string? loadedYear;
    private IReadOnlyList<ChoiceItem> promotions = [];

    public ReEnrollmentPage(ShellViewModel shell) : base(shell)
    {
        if (Shell.Can(Perm.StudentsWrite)) Action("Lancer les réinscriptions", MaterialIconKind.School, ApplyAsync, primary: true);
        if (Shell.Can(Perm.SettingsWrite)) Action("Nouvelle année", MaterialIconKind.CalendarPlus, async () =>
        {
            await SettingsPage.NewYearAsync(Shell);
            ready = false;
            await RefreshAsync();
        });
        ActionRefresh();
    }

    private string emptyHint = "Les dossiers à reconduire apparaissent ici une fois l'année précédente clôturée.";

    /// <summary>Explication de la liste vide : elle dit quoi faire, sans message d'erreur.</summary>
    public string EmptyHint { get => emptyHint; private set => Set(ref emptyHint, value); }

    public override string Title => "Réinscriptions";
    public override string Subtitle => subtitle;
    public override MaterialIconKind Glyph => MaterialIconKind.SchoolOutline;

    public ObservableCollection<ReEnrollRowVm> Items { get; } = [];
    public IReadOnlyList<ChoiceItem> Years { get; private set; } = [];
    public string SelectionSummary => $"{Items.Count(i => i.Selected)} sélectionné(s) sur {Items.Count}";

    private void SelectionChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ReEnrollRowVm.Selected)) Raise(nameof(SelectionSummary));
    }

    private void ClearPlan()
    {
        foreach (var row in Items) row.PropertyChanged -= SelectionChanged;
        Items.Clear();
        Raise(nameof(SelectionSummary));
    }

    public ChoiceItem? Year
    {
        get => year;
        set
        {
            if (!Set(ref year, value) || !ready) return;
            loadedYear = null;
            ClearPlan();
            _ = Shell.Run(RefreshAsync);
        }
    }

    public override async Task LoadAsync()
    {
        if (!ready)
        {
            var years = await Shell.Api.GetAsync<List<AcademicYearDto>>("api/etablissement/annees");
            Years = years.Where(y => y.Status != "Closed" && years.Any(previous => previous.StartDate < y.StartDate))
                .OrderByDescending(y => y.StartDate).Select(y => new ChoiceItem(y.Id.ToString(), $"{y.Label}{(y.IsCurrent ? " (courante)" : string.Empty)}")).ToList();
            Raise(nameof(Years));
            // Proposer l'année la plus récente, indépendamment de son statut « courante ».
            // Le serveur retrouve toujours l'année précédente à cette cible.
            year = Years.Count == 0 ? null : Years[0];
            Raise(nameof(Year));
            ready = true;
        }
        if (Year is null)
        {
            loadedYear = null;
            ClearPlan();
            EmptyHint = "Créez ou choisissez une année scolaire cible pour préparer les réinscriptions.";
            subtitle = "Aucune année scolaire cible";
            Raise(nameof(Subtitle));
            return;
        }

        EmptyHint = "Les dossiers à reconduire apparaissent ici une fois l'année précédente clôturée.";

        var requestedYear = Year.Value;
        var promotionTask = PromotionChoicesFor(Guid.Parse(requestedYear));
        var planTask = Shell.Api.GetAsync<List<ReEnrollmentItemDto>>("api/reinscriptions/plan" + ScoliaClient.Query(("anneeId", requestedYear)));
        await Task.WhenAll(promotionTask, planTask);
        if (Year?.Value != requestedYear) return;
        var allPromotions = await promotionTask;
        promotions = allPromotions.Where(p => p.IsActive && (p.Capacity is null || p.StudentCount < p.Capacity.Value)).Select(Choices.Promotion).ToList();
        var plan = await planTask;
        // Une proposition virtuelle apparaît lorsque la promotion cible n'existe pas.
        // La création réelle intervient seulement lorsque l'utilisateur confirme le lot.
        var choices = promotions.ToList();
        foreach (var code in plan.Select(p => p.ToPromotion).Where(c => !string.IsNullOrWhiteSpace(c))
                     .Distinct(StringComparer.OrdinalIgnoreCase))
        {
            // Une classe déjà existante, mais complète ou désactivée, n'est jamais recréée virtuellement.
            if (!allPromotions.Any(c => string.Equals(c.Code, code, StringComparison.OrdinalIgnoreCase)))
                choices.Add(new ChoiceItem("auto:" + code, code + " · Créer automatiquement"));
        }
        promotions = choices;
        // Une actualisation de la même année conserve les choix explicites du lecteur.
        var previous = loadedYear == requestedYear ? Items.ToDictionary(r => r.StudentId) : new Dictionary<Guid, ReEnrollRowVm>();
        ClearPlan();
        foreach (var p in plan)
        {
            var target = promotions.FirstOrDefault(c => p.ToPromotion is not null
                && c.Label.StartsWith(p.ToPromotion + " ·", StringComparison.OrdinalIgnoreCase));
            // La décision du jury annuel clôturé guide la proposition : admis, promotion suivante ; ajourné, redoublement.
            var selected = p.Selected && target is not null;
            if (previous.TryGetValue(p.StudentId, out var old))
            {
                target = old.Target is null ? null : promotions.FirstOrDefault(c => c.Value == old.Target.Value);
                selected = old.Selected && target is not null;
            }
            var juryText = p.JuryDecision is { } jury ? jury : "Jury non clôturé · à vérifier";
            var from = $"{p.FromPromotion} · {juryText}" + (target is null ? " · Choisir une classe disponible" : "");
            var row = new ReEnrollRowVm(p.StudentId, p.Matricule, p.FullName, from,
                Money(p.PreviousBalance), selected, target, promotions);
            row.PropertyChanged += SelectionChanged;
            Items.Add(row);
        }
        loadedYear = requestedYear;
        Raise(nameof(SelectionSummary));
        subtitle = Format.Count(plan.Count, $"{Shell.StudentTerms.Singular} à reconduire", $"{Shell.StudentTerms.Plural} à reconduire");
        Raise(nameof(Subtitle));
    }

    private async Task<IReadOnlyList<PromotionDto>> PromotionChoicesFor(Guid yearId)
        => await Shell.Api.GetAsync<List<PromotionDto>>("api/etablissement/promotions" + ScoliaClient.Query(("anneeId", yearId)));

    private async Task ApplyAsync()
    {
        var targetYear = Year;
        if (targetYear is null || loadedYear != targetYear.Value || Busy)
        {
            Shell.Notify("Attendez le chargement du plan de réinscription de l’année choisie.");
            return;
        }
        var selected = Items.Where(i => i.Selected).ToList();
        if (selected.Count == 0)
        {
            Shell.Notify($"Sélectionnez au moins un {Shell.StudentTerms.Singular} à réinscrire.");
            return;
        }
        if (selected.Any(i => i.Target is null))
        {
            Shell.Notify($"Certains {Shell.StudentTerms.Plural} n'ont pas de promotion cible. Choisissez leur classe avant de continuer.");
            return;
        }
        var newPromotions = selected.Select(i => i.Target!.Value)
            .Where(v => v.StartsWith("auto:", StringComparison.Ordinal))
            .Select(v => v["auto:".Length..]).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var choices = selected.Select(i => new
        {
            studentId = i.StudentId,
            promotionId = Guid.TryParse(i.Target!.Value, out var id) ? (Guid?)id : null,
            promotionCode = i.Target!.Value.StartsWith("auto:", StringComparison.Ordinal)
                ? i.Target.Value["auto:".Length..] : null,
        }).ToList();
        var automatic = newPromotions.Count == 0 ? string.Empty
            : $" {newPromotions.Count} promotion(s) absente(s) seront créées automatiquement ({string.Join(", ", newPromotions)}). Leurs frais seront repris comme paramètres initiaux et pourront être vérifiés dans Configuration.";
        var confirmed = await Shell.Confirm("Lancer les réinscriptions",
            $"{Format.Count(choices.Count, $"{Shell.StudentTerms.Singular} sera inscrit", $"{Shell.StudentTerms.Plural} seront inscrits")} dans l'année {targetYear.Label}. Les soldes restent attachés aux dossiers.{automatic}",
            "Réinscrire");
        if (!confirmed) return;
        if (Year?.Value != targetYear.Value || loadedYear != targetYear.Value)
        {
            Shell.Notify("L’année cible a changé. Vérifiez le nouveau plan avant de confirmer.");
            return;
        }
        var created = await Shell.Api.SendAsync<int>(HttpMethod.Post, "api/reinscriptions", new { targetYearId = Guid.Parse(targetYear.Value), choices });
        loadedYear = null;
        Shell.Notify($"{created} réinscription(s) enregistrée(s).");
        await RefreshAsync();
    }
}
