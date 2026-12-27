using System.Collections.ObjectModel;
using Avalonia.Media;
using Material.Icons;
using Scolia.Bureau.Api;
using Scolia.Bureau.Infrastructure;
using Scolia.Bureau.Ribbon;

namespace Scolia.Bureau.ViewModels;

/// <summary>Outil proposé sur l'accueil : son icône de couleur, son nom, ce qu'il fait et le bouton qui l'ouvre.</summary>
public sealed record ToolCardVm(string Title, string Description, MaterialIconKind Icon, IBrush Brush, AsyncCommand Open)
{
    /// <summary>Libellé d'un seul mot pour les gros boutons du téléphone : jamais coupé au milieu d'un mot.</summary>
    public string ShortTitle { get; init; } = Title;
    /// <summary>Repère Fluent de la fonctionnalité, dans les couleurs du logo.</summary>
    public Avalonia.Media.IImage Illustration => Infrastructure.Illustrations.For(Icon, Brush);
    /// <summary>Numéro de la carte sur l'accueil (« 01 », « 02 »…).</summary>
    public string Number { get; init; } = string.Empty;
}

/// <summary>Reçu récent de l'accueil : une ligne de la liste « Récents », qui ouvre le reçu.</summary>
public sealed record RecentReceiptVm(string Number, string Student, string Date, string Method, string Amount, string Status, AsyncCommand Open)
{
    private static readonly IBrush ReceiptBrush = new SolidColorBrush(Color.Parse("#7C3AED"));
    /// <summary>Avatar illustré du reçu, le même dessin que la carte « Reçus » de l'accueil.</summary>
    public IImage Illustration => Illustrations.For(MaterialIconKind.ReceiptTextOutline, ReceiptBrush);
}

/// <summary>Indicateur de l'accueil : une icône, un chiffre, une précision ; un clic ouvre la page détaillée.</summary>
public sealed record HomeKpiVm(string Label, string Value, string Hint, MaterialIconKind Icon, IBrush Brush, AsyncCommand Open)
{
    /// <summary>Repère Fluent de l'indicateur.</summary>
    public IImage Illustration => Illustrations.For(Icon, Brush);
}

/// <summary>Point de la liste « Aujourd'hui » : ce qui demande une action dans la journée.</summary>
public sealed record HomeTaskVm(string Text, string Detail, MaterialIconKind Icon, IBrush Brush, AsyncCommand Open)
{
    /// <summary>Avatar illustré de la tâche du jour.</summary>
    public IImage Illustration => Illustrations.For(Icon, Brush);
}

/// <summary>
/// Accueil : un bandeau de bienvenue avec la date et l'état de la caisse, quatre indicateurs, les outils
/// recommandés, puis les derniers reçus et ce qui reste à faire aujourd'hui. Le détail reste dans le Tableau de bord.
/// </summary>
public sealed class HomePage : PageViewModel
{
    private string subtitle = string.Empty;
    private string todayLine = string.Empty;

    public HomePage(ShellViewModel shell) : base(shell)
    {
        ShowAllTools = new RelayCommand(() =>
        {
            AllToolsVisible = !AllToolsVisible;
            Raise(nameof(AllToolsLabel));
            Raise(nameof(AllToolGroups));
        });
        OpenRecentReceipts = new AsyncCommand(() => CanReadRecentReceipts
            ? Shell.Run(() => Shell.Open(() => new ReceiptsPage(Shell)))
            : Task.CompletedTask);
        PropertyChanged += (_, e) => { if (e.PropertyName == nameof(Busy)) Raise(nameof(OverviewUnavailable)); };
        BuildTools();
    }

    public override string Title => "Accueil";
    public override string Subtitle => subtitle;
    public override MaterialIconKind Glyph => MaterialIconKind.HomeOutline;

    public ObservableCollection<ToolCardVm> Tools { get; } = [];
    internal ShellViewModel CarouselShell => Shell;
    public bool CanReadRecentReceipts => Shell.Can(Perm.PaymentsRead);
    public AsyncCommand OpenRecentReceipts { get; }
    public ObservableCollection<RecentReceiptVm> Receipts { get; } = [];
    public ObservableCollection<HomeKpiVm> Kpis { get; } = [];
    public ObservableCollection<HomeTaskVm> Tasks { get; } = [];

    /// <summary>Bonjour le jour, bonsoir à partir de 18 heures.</summary>
    public string Greeting => $"{(DateTime.Now.Hour >= 18 ? "Bonsoir" : "Bonjour")}, {Shell.AccountName}";
    public string DateLine => Format.LongDate(DateOnly.FromDateTime(DateTime.Today));
    public string SchoolLine => Shell.SchoolLine;
    /// <summary>
    /// Sous le salut : le nom complet de l'établissement ; le rôle seulement s'il ne répète pas le nom du compte
    /// (« Bonjour, Secrétariat » n'a pas besoin de « Secrétariat » une seconde fois).
    /// </summary>
    public string AccountContextLine
    {
        get
        {
            var school = Shell.SchoolLine.Split(" · ")[0] is { Length: > 0 } full ? full : Shell.SchoolHeaderTitle;
            var role = Shell.Session?.RoleLabel;
            return string.IsNullOrWhiteSpace(role) || string.Equals(role, Shell.AccountName, StringComparison.OrdinalIgnoreCase)
                ? school : $"{role} · {school}";
        }
    }
    public string HeaderSchoolLine => $"{Shell.SchoolHeaderTitle}{(string.IsNullOrWhiteSpace(Shell.SchoolYearLine) ? string.Empty : $" · {Shell.SchoolYearLine}")}";
    /// <summary>Mobile : l'accueil montre l'état de la connexion et l'activité des autres postes.</summary>
    public SyncCenter Sync => Shell.Sync;
    public RelayCommand Network => Shell.NetworkCommand;
    public AsyncCommand Refresh => Shell.ReloadCommand;
    public Avalonia.Media.Imaging.Bitmap? SchoolLogo => Shell.SchoolLogo;
    public bool HasSchoolLogo => Shell.HasSchoolLogo;
    public string Initials => Shell.UserInitials;
    private string cashLine = string.Empty;
    private IBrush cashBrush = Brushes.Transparent;
    public string CashLine { get => cashLine; private set { if (Set(ref cashLine, value)) Raise(nameof(HasCashLine)); } }
    public bool HasCashLine => cashLine.Length > 0;
    public IBrush CashBrush { get => cashBrush; private set => Set(ref cashBrush, value); }
    public bool CanReadOverview => Shell.Can(Perm.ReportsRead);
    private bool overviewAvailable;
    public bool OverviewAvailable
    {
        get => overviewAvailable;
        private set
        {
            if (Set(ref overviewAvailable, value)) Raise(nameof(OverviewUnavailable));
        }
    }
    private bool overviewAttempted;
    public bool OverviewUnavailable => overviewAttempted && CanReadOverview && !OverviewAvailable && !Busy;
    private bool dailyDetailsAvailable;
    public bool DailyDetailsAvailable
    {
        get => dailyDetailsAvailable;
        private set => Set(ref dailyDetailsAvailable, value);
    }
    public bool HasKpis => Kpis.Count > 0;
    public bool HasTasks => Tasks.Count > 0;
    public RelayCommand ShowAllTools { get; }
    private bool allToolsVisible;
    /// <summary>Le bouton ouvre le catalogue des fonctionnalités, même si le menu gauche est déjà affiché.</summary>
    public bool AllToolsVisible
    {
        get => allToolsVisible;
        private set => Set(ref allToolsVisible, value);
    }
    public string AllToolsLabel => AllToolsVisible ? "Réduire les outils" : "Afficher tous les outils";
    /// <summary>Le catalogue utilise les droits effectifs du compte, pas une liste fixe de six raccourcis.</summary>
    public IReadOnlyList<NavGroupVm> AllToolGroups => Shell.Navigation.Where(g => g.HasTitle && g.Items.Count > 0).ToList();


    /// <summary>Les deux premiers outils, en boutons dans le bandeau de bienvenue : l'action du jour d'un clic.</summary>
    public IReadOnlyList<ToolCardVm> QuickActions => Tools.Take(2).ToList();
    /// <summary>Ordinateur : les outils suivants, sans redire les deux actions déjà dans le bandeau.</summary>
    public IReadOnlyList<ToolCardVm> MoreTools => Tools.Skip(2).Take(4).ToList();
    /// <summary>Téléphone : les quatre premiers outils, en grille.</summary>
    public IReadOnlyList<ToolCardVm> PhoneTools => Tools.Take(4).ToList();
    public string TodayLine { get => todayLine; private set { if (Set(ref todayLine, value)) Raise(nameof(HasTodayLine)); } }
    public bool HasTodayLine => todayLine.Length > 0;

    public override async Task LoadAsync()
    {
        subtitle = HeaderSchoolLine;
        Raise(nameof(Subtitle));
        Raise(nameof(Greeting));
        Raise(nameof(SchoolLine));
        Raise(nameof(AccountContextLine));
        Raise(nameof(HeaderSchoolLine));
        Raise(nameof(AllToolGroups));
        Raise(nameof(CanReadOverview));
        Raise(nameof(CanReadRecentReceipts));
        if (!CanReadOverview) { RaiseLists(); return; }

        // Hors connexion, l'absence de copie locale ne doit pas empêcher
        // l'ouverture de l'accueil ni produire des chiffres inventés.
        var account = Shell.Session;
        DashboardDto d;
        overviewAttempted = true;
        async Task<TodayDto?> ReadTodayAsync()
        {
            try { return await Shell.Api.GetAsync<TodayDto>("api/rapports/aujourdhui"); }
            catch (ApiException) { return null; }
        }
        var overviewTask = Shell.Api.GetAsync<DashboardDto>("api/rapports/tableau-de-bord");
        var todayTask = ReadTodayAsync();
        try
        {
            await Task.WhenAll(overviewTask, todayTask);
            d = await overviewTask;
        }
        catch (ApiException)
        {
            // Une erreur serveur ne doit pas conserver de chiffres périmés sous le titre du jour.
            OverviewAvailable = false;
            Raise(nameof(OverviewUnavailable));
            DailyDetailsAvailable = false;
            Kpis.Clear();
            Tasks.Clear();
            Receipts.Clear();
            CashLine = string.Empty;
            TodayLine = string.Empty;
            RaiseLists();
            return;
        }
        if (!ReferenceEquals(Shell.Session, account)) return;
        var t = await todayTask;
        OverviewAvailable = true;
        DailyDetailsAvailable = t is not null;
        var nextReceipts = new List<RecentReceiptVm>();
        var nextKpis = new List<HomeKpiVm>();
        var nextTasks = new List<HomeTaskVm>();
        foreach (var r in d.LatestReceipts.Where(_ => Shell.Can(Perm.PaymentsRead)).Take(6))
            nextReceipts.Add(new RecentReceiptVm(r.Number, Student(r.Allocations), Format.Date(r.Date), Labels.Method(r.Method), Money(r.Amount), r.Status,
                new AsyncCommand(() => Shell.Run(() => Shell.Open(() => new ReceiptDetailPage(Shell, r.Id))))));

        AsyncCommand Go(Func<PageViewModel> page) => new(() => Shell.Run(() => Shell.Open(page)));
        var today = DateTime.Today;
        var monthStart = new DateTime(today.Year, today.Month, 1);
        nextKpis.Add(new HomeKpiVm("Encaissé aujourd'hui", Money(t?.CollectedToday ?? d.CollectedToday),
            t is null ? "Journée en cours" : Format.Count(t.ReceiptsToday, "reçu émis", "reçus émis"), MaterialIconKind.HandCoin, ThemeBrush.Get("ToneGreen"),
            Go(() => Shell.Can(Perm.PaymentsRead) ? new ReceiptsPage(Shell, today, today) : new DashboardPage(Shell))));
        nextKpis.Add(new HomeKpiVm("Encaissé ce mois", Money(d.CollectedThisMonth), $"{Money(d.CollectedTotal)} depuis la rentrée", MaterialIconKind.CalendarMonth, ThemeBrush.Get("ToneBlue"),
            Go(() => Shell.Can(Perm.PaymentsRead) ? new ReceiptsPage(Shell, monthStart, today) : new DashboardPage(Shell))));
        nextKpis.Add(new HomeKpiVm($"{Shell.StudentTerms.PluralTitle} actifs", d.ActiveStudents.ToString("N0", System.Globalization.CultureInfo.GetCultureInfo("fr-FR")),
            d.NewThisMonth > 0 ? $"{Format.Count(d.NewThisMonth, "inscrit", "inscrits")} ce mois" : "Aucune inscription ce mois", MaterialIconKind.AccountGroup, ThemeBrush.Get("ToneIndigo"),
            Go(() => Shell.Can(Perm.StudentsRead) ? new StudentsPage(Shell) : new DashboardPage(Shell))));
        nextKpis.Add(new HomeKpiVm("Recouvrement", $"{d.RecoveryRate:0} %", d.StudentsLate > 0 ? $"{Format.Count(d.StudentsLate, $"{Shell.StudentTerms.Singular} en retard", $"{Shell.StudentTerms.Plural} en retard")}" : "Tout le monde est à jour",
            MaterialIconKind.ChartBar, ThemeBrush.Get(d.StudentsLate > 0 ? "ToneOrange" : "ToneGreen"), Go(() => new DebtorsPage(Shell))));

        // Établissement tout neuf : les premiers pas, dans l'ordre, avant les tâches du quotidien.
        var starting = d.ActiveStudents == 0;
        TasksTitle = starting ? "Pour bien démarrer" : "Aujourd'hui";
        Raise(nameof(TasksTitle));
        if (starting)
        {
            var promotions = Shell.Can(Perm.SettingsWrite) ? await PromotionsAsync() : [];
            if (Shell.Can(Perm.SettingsWrite) && promotions.Count == 0)
                nextTasks.Add(new HomeTaskVm("1. Créer les promotions et leurs frais", $"Chaque {Shell.StudentTerms.Singular} est inscrit dans une promotion, avec sa mensualité",
                    MaterialIconKind.School, ThemeBrush.Get("ToneIndigo"), new AsyncCommand(() => Shell.Run(() => SettingsPage.NewPromotionAsync(Shell)))));
            if (Shell.Can(Perm.StudentsWrite))
                nextTasks.Add(new HomeTaskVm($"{(nextTasks.Count + 1)}. Inscrire le premier {Shell.StudentTerms.Singular}", "Le matricule reste vide jusqu’à l’attribution du code anonyme",
                    MaterialIconKind.AccountPlus, ThemeBrush.Get("ToneBlue"), new AsyncCommand(() => Shell.Run(() => StudentForms.CreateAsync(Shell)))));
            if (Shell.Can(Perm.PaymentsCreate))
                nextTasks.Add(new HomeTaskVm($"{(nextTasks.Count + 1)}. Encaisser une mensualité", "Le reçu numéroté s'imprime aussitôt",
                    MaterialIconKind.HandCoin, ThemeBrush.Get("ToneGreen"), Go(() => new CashierPage(Shell))));
        }

        if (t is not null)
        {
            CashLine = t.CashClosed ? "Caisse arrêtée" : t.ReceiptsToday > 0 ? "Caisse à arrêter" : "Caisse ouverte";
            CashBrush = ThemeBrush.Get(t.CashClosed ? "ToneGreen" : t.ReceiptsToday > 0 ? "ToneOrange" : "ToneBlue");
            if (!t.CashClosed && t.ReceiptsToday > 0 && Shell.Can(Perm.CashClose))
                nextTasks.Add(new HomeTaskVm("Arrêter la caisse", $"{Format.Count(t.ReceiptsToday, "reçu", "reçus")} pour {Money(t.CollectedToday)}", MaterialIconKind.CashRegister,
                    ThemeBrush.Get("ToneOrange"), Go(() => new CashPage(Shell))));
            if (!starting && t.AttendanceMarked == 0 && Shell.Can(Perm.AcademicsWrite))
                nextTasks.Add(new HomeTaskVm("Faire l'appel", $"Aucun {Shell.StudentTerms.Singular} pointé aujourd'hui", MaterialIconKind.ClipboardCheck, ThemeBrush.Get("ToneTeal"),
                    Go(() => new AttendancePage(Shell))));
            foreach (var a in t.Appointments.Where(_ => Shell.Can(Perm.StudentsRead)).Take(3))
                nextTasks.Add(new HomeTaskVm($"Parent convoqué : {a.Name}", $"{a.Promotion} · {a.Detail}", MaterialIconKind.AccountClock, ThemeBrush.Get("ToneRed"),
                    Go(() => new StudentDetailPage(Shell, a.StudentId))));
            foreach (var b in t.Birthdays.Where(_ => Shell.Can(Perm.StudentsRead)).Take(3))
                nextTasks.Add(new HomeTaskVm($"Anniversaire : {b.Name}", b.Promotion, MaterialIconKind.CakeVariant, ThemeBrush.Get("TonePink"),
                    Go(() => new StudentDetailPage(Shell, b.StudentId))));
            TodayLine = Format.Count(t.ReceiptsToday, "reçu aujourd'hui", "reçus aujourd'hui");
        }
        else
        {
            CashLine = string.Empty;
            TodayLine = string.Empty;
        }
        CollectionSync.Apply(Receipts, nextReceipts, (a, b) => a with { Open = b.Open } == b);
        CollectionSync.Apply(Kpis, nextKpis, (a, b) => a with { Open = b.Open } == b);
        CollectionSync.Apply(Tasks, nextTasks);
        RaiseLists();
    }

    /// <summary>« Pour bien démarrer » tant que l'établissement n'a aucun apprenant, puis « Aujourd'hui ».</summary>
    public string TasksTitle { get; private set; } = "Aujourd'hui";

    private void RaiseLists()
    {
        Raise(nameof(HasKpis));
        Raise(nameof(HasTasks));
    }

    /// <summary>Le libellé du serveur est « matricule · nom » : seul le nom est affiché, le matricule en tête de ligne serait du bruit.</summary>
    private static string Student(string? allocations) =>
        allocations is null ? string.Empty : allocations.Split(" · ", 2) is [_, var name] ? name : allocations;

    /// <summary>Les outils les plus utilisés, selon les droits du compte : quatre en tête, comme sur l'accueil d'Acrobat.</summary>
    private void BuildTools()
    {
        void Add(string? perm, string title, string description, MaterialIconKind icon, string tone, Func<Task> run, string? shortTitle = null)
        {
            if (perm is null || Shell.Can(perm))
                Tools.Add(new ToolCardVm(title, description, icon, ThemeBrush.Get(FeatureVisuals.NavigationTone(tone)), new AsyncCommand(() => Shell.Run(run)))
                    { ShortTitle = shortTitle ?? title, Number = (Tools.Count + 1).ToString("00", System.Globalization.CultureInfo.InvariantCulture) });
        }

        Add(Perm.PaymentsCreate, "Encaisser", "Choisir les mois payés, imprimer le reçu.", MaterialIconKind.HandCoin, "ToneGreen",
            () => Shell.Open(() => new CashierPage(Shell)));
        if (Shell.Can(Perm.PaymentsRead) && !Shell.Can(Perm.StudentsWrite))
        {
            Add(Perm.PaymentsRead, "Caisse", "Vérifier les mouvements et la situation de caisse.", MaterialIconKind.CashRegister, "ToneGreen",
                () => Shell.Open(() => new CashPage(Shell)));
            Add(Perm.PaymentsRead, "Dépenses", "Consulter les dépenses et les mouvements de stock.", MaterialIconKind.Wallet, "ToneRed",
                () => Shell.Open(() => new ExpensesPage(Shell)));
        }
        Add(Perm.StudentsWrite,  $"Inscrire {Shell.StudentTerms.Indefinite}", "Créer un dossier et enregistrer son code anonyme lorsqu’il est disponible.", MaterialIconKind.AccountPlus, "ToneBlue",
            () => StudentForms.CreateAsync(Shell), "Inscrire");
        Add(Perm.PaymentsRead, "Paiements", "Consulter les encaissements et leurs reçus.", MaterialIconKind.ReceiptText, "TonePurple",
            () => Shell.Open(() => new ReceiptsPage(Shell)));
        Add(Perm.StudentsRead, Shell.StudentTerms.PluralTitle, "Rechercher un dossier et ouvrir sa fiche.", MaterialIconKind.AccountGroup, "ToneBlue",
            () => Shell.Open(() => new StudentsPage(Shell)));
        if (Shell.Can(Perm.AcademicsRead) && Shell.Can(Perm.StudentsWrite) && Shell.Session?.InstitutionType == "ItmIm")
            Add(Perm.AcademicsRead, "Réception des cotes", "Vérifier les feuilles remises et les cotes manquantes.", MaterialIconKind.Pen, "TonePurple",
                () => Shell.Open(() => new EncodingProgressPage(Shell)));
        Add(Perm.ReportsRead, "Recouvrement", "Voir les retards et relancer les parents.", MaterialIconKind.ChartBar, "ToneOrange",
            () => Shell.Open(() => new DebtorsPage(Shell)), "Retards");
        Add(Perm.ReportsRead, "Rapports et exports", "Tous les documents en PDF ou en Excel.", MaterialIconKind.FileChart, "ToneRed",
            () => Shell.Open(() => new ReportsPage(Shell)), "Rapports");
        Add(Perm.AcademicsRead, "Présences", "Faire l'appel du jour par promotion.", MaterialIconKind.ClipboardCheck, "ToneTeal",
            () => Shell.Open(() => new AttendancePage(Shell)));
        Add(Perm.ReportsRead, "Tableau de bord", "Recettes, retards et indicateurs de l'année.", MaterialIconKind.ChartBox, "ToneBlue",
            () => Shell.Open(() => new DashboardPage(Shell)), "Indicateurs");
        while (Tools.Count > 6) Tools.RemoveAt(Tools.Count - 1);
    }
}
