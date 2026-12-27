using System.Collections.ObjectModel;
using System.Net.Http;
using Avalonia.Input;
using Avalonia.Threading;
using Scolia.Bureau.Api;
using Scolia.Bureau.Ribbon;
using Scolia.Bureau.Infrastructure;
using Scolia.Domain.School;

namespace Scolia.Bureau.ViewModels;

/// <summary>Fenêtre principale : ruban, écran courant, boîtes de dialogue, notifications et barre d'état.</summary>
public sealed class ShellViewModel : Observable, IAsyncDisposable
{
    /// <summary>Délai entre deux vérifications de la révision des données, pour voir les écritures des autres postes.</summary>
    private static readonly TimeSpan RevisionInterval = TimeSpan.FromSeconds(5);

    private readonly ScoliaClient api;
    private readonly DispatcherTimer revisionTimer;
    private readonly List<(string Label, Func<PageViewModel> Open)> recents = [];
    private long knownRevision = -1;
    private DateTime nextLicenseCheckUtc = DateTime.MinValue;
    private DateTime nextCentralSyncUtc = DateTime.MinValue;
    private DateTime nextCentralCatalogSyncUtc = DateTime.MinValue;
    private int centralSyncBusy;
    private CancellationTokenSource? centralSyncCancellation;
    private SessionDto? session;
    private PageViewModel? current;
    private object? dialog;
    private bool backstage;
    private string status = "Démarrage de SCOLIA…";
    private string? notice;
    private RibbonTabVm? selectedTab;
    private ILocalServer? localServer;
    private bool choosingServer;
    private SharedSchoolViewModel? sharedSchool;

    public ShellViewModel(ScoliaClient api, Preferences prefs)
    {
        this.api = api;
        Prefs = prefs;
        Login = new LoginViewModel(api);
        Setup = new SetupViewModel(this);
        Connection = new ConnectionViewModel(this);
        Connection.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName != nameof(ConnectionViewModel.PairingInProgress)) return;
            Raise(nameof(ShowConnection));
            Raise(nameof(ShowLogin));
            RefreshEntryContents();
        };
        Login.LoggedIn += s => _ = OpenSessionAsync(s);
        Login.ResumeRequested += ReturnToLockedSession;
        Login.ChangeServerRequested += () => _ = ChooseServerAsync();
        Login.SharedSchoolRequested += OpenSharedSchool;
        Login.ConfirmAccountRemoval = account => Confirm("Retirer le compte de cet appareil",
            $"Le compte « {account} » ne sera plus proposé à la connexion et son accès hors ligne sera effacé. Son compte sur le serveur et ses cotes resteront intacts.",
            "Retirer ce compte", danger: true);
        Login.ForgetLinkedServerRequested += ForgetLinkedServerAsync;
        Sync = new SyncCenter(this, api);
        License = new SchoolLicenseViewModel(this);
        // Connexion réussie : le compte est gardé sur l'appareil pour une connexion hors ligne, et en mémoire pour
        // rouvrir seul la session quand l'ordinateur principal revient après une coupure.
        Login.Authenticated += (user, secret, s) =>
        {
            api.Offline = new OfflineStore(ConnectionStore.CacheAddress(api.Server)) { User = s.UserName };
            api.LicenseReadOnly = s.RecoveryPending || api.Offline.IsLicenseReadOnlyFor(s.UserName);
            if (s.RecoveryPending) api.Offline.SaveLicenseReadOnlyFor(s.UserName, true);
            api.Offline.SaveCredential(user, secret, s, api.SessionCookie);
            api.Offline.RememberAccount(s.UserName);
            Login.RememberAccount(s.UserName);
            Sync.Remember(user, secret);
        };
        Sync.RemoteChange += OnRemoteChange;
        Backstage = new BackstageViewModel(this);
        ReloadCommand = new AsyncCommand(() => Run(Reload));
        SearchCommand = new RelayCommand(FindInHeader);
        ContextSearchCommand = new RelayCommand(ShowContextSearch);
        SettingsSearch = new PhoneSettingsSearchVm(this);
        HeaderSearch = new PhoneHeaderSearchVm(this);
        ToggleSidebarCommand = new RelayCommand(ToggleSidebar);
        BackCommand = new RelayCommand(GoBack);
        ForwardCommand = new RelayCommand(GoForward);
        revisionTimer = new DispatcherTimer(RevisionInterval, DispatcherPriority.Background, (_, _) => _ = CheckRevisionAsync());
        revisionTimer.Start();
        prefs.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(Preferences.EffectiveAnimations)) return; // valeur dérivée, ne pas enregistrer deux fois
            if (args.PropertyName == nameof(Preferences.Sidebar)) Raise(nameof(SidebarShown));
            if (args.PropertyName == nameof(Preferences.Tips)) current?.RefreshGuidance();
            if (args.PropertyName == nameof(Preferences.StatusBar)) Raise(nameof(ShowStatusBar));
            // Les sons et la vitesse de transition ne changent pas les ressources
            // graphiques : les réappliquer ici reconstruirait inutilement toute l'interface.
            if (args.PropertyName is nameof(Preferences.Theme) or nameof(Preferences.Accent)
                or nameof(Preferences.Font) or nameof(Preferences.Scale)
                or nameof(Preferences.LineSpacing) or nameof(Preferences.ContentSpacing)
                or nameof(Preferences.Compact) or nameof(Preferences.Grid))
                prefs.Apply();
            prefs.Save();
            // Une préférence ne change pas les permissions ni les pages disponibles :
            // conserver les objets de navigation et leurs états, sans recréer le menu.
            if (IsLoggedIn && args.PropertyName is
                nameof(Preferences.Theme) or nameof(Preferences.Compact) or
                nameof(Preferences.Animations) or nameof(Preferences.Grid) or
                nameof(Preferences.StatusBar) or nameof(Preferences.Sidebar) or
                nameof(Preferences.RibbonCollapsed) or nameof(Preferences.Tips))
                RebuildRibbon(rebuildNavigation: false);
        };
        prefs.Apply();
        FormViewModel.Finished += ok => Sounds.Play(Prefs, ok ? SoundKind.Success : SoundKind.Error);
    }

    public ScoliaClient Api => api;
    public Preferences Prefs { get; }
    public LoginViewModel Login { get; }
    public SharedSchoolViewModel? SharedSchool => sharedSchool;
    public bool HasSharedSchool => sharedSchool is not null;

    internal void OpenSharedSchool() => OpenSharedSchool(false);

    private void OpenSharedSchool(bool pointage, bool administerAttendance = false)
    {
        if (HasSharedSchool || locked || Opening || Connection.PairingInProgress || Login.Busy ||
            (!pointage && IsLoggedIn) || session is { MustChangePassword: true }) return;
        sharedSchool = new SharedSchoolViewModel(CloseSharedSchool, SaveWorkbookAsync, pointage,
            () => PickFileHandler?.Invoke([".xlsx"]) ?? Task.FromResult<PickedFile?>(null), administerAttendance: administerAttendance);
        NoteActivity();
        StartIdleWatch();
        RaiseSharedSchool();
    }

    internal void CloseSharedSchool() => _ = CloseSharedSchoolAsync();

    private async Task CloseSharedSchoolAsync()
    {
        if (sharedSchool is not { } previous) return;
        sharedSchool = null;
        RaiseSharedSchool();
        await previous.DisposeAsync();
    }

    public async ValueTask DisposeAsync()
    {
        revisionTimer.Stop();
        idleTimer?.Stop();
        Platform.AppResumed -= CheckIdleOnResume;
        await CloseSharedSchoolAsync();
    }

    private void RaiseSharedSchool()
    {
        Raise(nameof(SharedSchool));
        Raise(nameof(HasSharedSchool));
        Raise(nameof(ShowSetup));
        Raise(nameof(ShowLogin));
        Raise(nameof(ShowConnection));
        Raise(nameof(ShowApp));
        Raise(nameof(CompactWindow));
    }

    /// <summary>Menu Fichier : informations, mot de passe, préférences, déconnexion.</summary>
    public BackstageViewModel Backstage { get; private set; } = null!;

    /// <summary>Commandes de la barre d'accès rapide.</summary>
    public AsyncCommand ReloadCommand { get; private set; } = null!;
    /// <summary>Ctrl+K : recherche générale, indépendamment de l'écran actif.</summary>
    public RelayCommand SearchCommand { get; private set; } = null!;
    /// <summary>Bandeau de la page : recherche limitée au métier ou aux réglages actifs.</summary>
    public RelayCommand ContextSearchCommand { get; }
    public bool ContextSearchAvailable => Current is StartPage or HomePage or PromoterDashboardPage or SettingsPage ||
                                          PhoneHeaderSearchVm.Scope(Current).Length > 0;
    public string ContextSearchPlaceholder => Current is StartPage or HomePage or PromoterDashboardPage
        ? "Recherche générale : dossiers, reçus, fonctionnalités…"
        : HeaderSearch.Placeholder;
    /// <summary>Recherche locale des réglages dans le bandeau mobile, jamais dans les apprenants.</summary>
    public PhoneSettingsSearchVm SettingsSearch { get; }
    public PhoneHeaderSearchVm HeaderSearch { get; }
    public RelayCommand ToggleSidebarCommand { get; private set; } = null!;
    public SessionDto? Session => session;
    /// <summary>Vocabulaire partagé par Windows et Android, conservé hors ligne dans la session.</summary>
    public InstitutionTerminology StudentTerms => InstitutionTerminology.For(session?.InstitutionType);
    public string GlobalSearchTip => $"Dossiers des {StudentTerms.Plural}, reçus, pages et réglages";

    private Avalonia.Media.Imaging.Bitmap? schoolLogo;

    /// <summary>Logo de l'établissement, servi par le serveur : il figure sur l'écran de connexion et en tête du volet.</summary>
    /// <summary>Travail à plusieurs postes et hors ligne : direct, présence, verrous, envois en attente.</summary>
    public SyncCenter Sync { get; }
    public SchoolLicenseViewModel License { get; }

    /// <summary>La vue dit si l'utilisateur est en train d'écrire : une mise à jour venue d'ailleurs attend alors.</summary>
    public Func<bool>? IsTyping { get; set; }

    private bool remoteWaiting;
    private bool awaitingResumeInteraction;

    /// <summary>Des données ont changé ailleurs pendant une saisie : un bouton discret propose de les afficher.</summary>
    public bool RemoteWaiting { get => remoteWaiting; private set => Set(ref remoteWaiting, value); }

    public AsyncCommand ApplyRemoteCommand => applyRemote ??= new AsyncCommand(() => RefreshQuietlyAsync(requested: true));
    private AsyncCommand? applyRemote;

    /// <summary>
    /// Écriture d'un autre poste : l'écran se met à jour seul, en gardant la ligne choisie et la position.
    /// Pendant une saisie, une fenêtre ouverte ou un encaissement, rien ne bouge : la mise à jour attend.
    /// </summary>
    private void OnRemoteChange(LiveEventDto change)
    {
        if (Infrastructure.Alerts.From(change, Prefs, Can) is { } alert) ShowAlert(alert);
        knownRevision = Math.Max(knownRevision, change.Revision);
        _ = RefreshQuietlyAsync();
    }

    private bool CanRefreshPage => IsLoggedIn && !IsLocked && !Opening && !HasSharedSchool
        && Platform.IsInForeground?.Invoke() != false;

    private bool HasPageOverlay => HasDialog || BackstageOpen || HasSheet || PhoneMenuOpen;

    private bool MustWait => awaitingResumeInteraction || Current?.Busy == true || running > 0 || HasPageOverlay || IsTyping?.Invoke() == true
        || Current is CashierPage { HasStudent: true } or BatchPaymentPage;

    /// <summary>Recharge l'écran sans notification ni perte de la ligne choisie, ni de la hauteur où il était lu.</summary>
    private bool refreshingQuietly;
    private bool quietRefreshRequested;

    public Task RefreshQuietlyAsync() => RefreshQuietlyAsync(requested: false);

    private async Task RefreshQuietlyAsync(bool requested)
    {
        if (Current is not { } page || session is not { } account) return;
        bool CanContinue() => CanRefreshPage && (!MustWait || requested && !HasPageOverlay && running == 0 && !page.Busy);
        if (!CanContinue()) { RemoteWaiting = true; return; }
        if (refreshingQuietly) { quietRefreshRequested = true; return; }
        refreshingQuietly = true;
        try
        {
            do
            {
                if (!ReferenceEquals(Current, page) || !ReferenceEquals(session, account)) return;
                if (!CanContinue()) { RemoteWaiting = true; return; }
                quietRefreshRequested = false;
                RemoteWaiting = false;
                await page.RefreshQuietlyAsync();
                // Un nouvel événement du direct reste soumis aux protections de la saisie.
                requested = false;
            } while (quietRefreshRequested);
            // Le défilement reste sous le contrôle du doigt : aucune ancienne position n'est réimposée.
        }
        finally { refreshingQuietly = false; }
    }

    /// <summary>
    /// Fourni par la vue : relève la position de défilement de la page et rend l'action qui la remet,
    /// une fois l'écran rechargé. Une mise à jour venue d'un autre poste ne ramène pas la page en haut.
    /// </summary>
    public Func<Action>? KeepScrollPosition { get; set; }

    public Avalonia.Media.Imaging.Bitmap? SchoolLogo
    {
        get => schoolLogo;
        private set { if (Set(ref schoolLogo, value)) { Raise(nameof(HasSchoolLogo)); Login.Logo = value; } }
    }

    public bool HasSchoolLogo => schoolLogo is not null;

    /// <summary>Année scolaire en cours, sous le nom de l'établissement dans le volet.</summary>
    public string SchoolYearLine => session?.CurrentYear is { } year ? $"Année {year}" : string.Empty;

    /// <summary>Nom court de l'établissement pour l'en-tête du volet.</summary>
    public string SchoolTitle => session?.SchoolShortName is { Length: > 0 } shortName ? shortName : session?.SchoolName ?? Login.SchoolName;

    /// <summary>Libellé compact et lisible sur les petits écrans, sans modifier le nom officiel des documents.</summary>
    public string SchoolHeaderTitle
    {
        get
        {
            var title = SchoolTitle.Trim();
            const string prefix = "INSTITUT TECHNIQUE MÉDICAL";
            if (title.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                var rest = title[prefix.Length..].Trim();
                return "ITM" + (rest.Length == 0 ? string.Empty : " " +
                    System.Globalization.CultureInfo.GetCultureInfo("fr-FR").TextInfo.ToTitleCase(rest.ToLowerInvariant()));
            }
            return title;
        }
    }

    private int logoRequest;
    /// <summary>Recharge uniquement le logo de l'établissement actif, jamais un logo en cache d'un ancien serveur.</summary>
    public async Task RefreshLogoAsync()
    {
        var request = ++logoRequest;
        var server = api.Server;
        SchoolLogo = null;
        try
        {
            var bytes = await api.DownloadAsync("api/etablissement/logo");
            if (request != logoRequest || api.Server != server) return;
            using var stream = new MemoryStream(bytes);
            SchoolLogo = new Avalonia.Media.Imaging.Bitmap(stream);
        }
        catch (Exception ex) when (ex is ApiException or HttpRequestException or TaskCanceledException or ArgumentException or InvalidOperationException or NotSupportedException)
        {
            if (request == logoRequest) SchoolLogo = null;
        }
    }
    public bool IsLoggedIn => session is not null;

    private bool setupRequired;
    private bool entryChecked;

    /// <summary>Un écran neutre apparaît durant la détection, jamais une fausse connexion.</summary>
    private bool launchIntro;
    private bool launchIntroPlayed;
    public static readonly TimeSpan LaunchIntroDuration = Motion.LaunchPresentation;
    public bool ShowOpening => !launchIntro && Opening;
    public bool ShowStartup => launchIntro || (!entryChecked && !ChoosingServer && !Opening && !IsLoggedIn);

    /// <summary>Une réponse vérifiée du serveur décide entre connexion et assistant.</summary>
    public void ApplyInstallationStatus(bool configured)
    {
        IsSetupRequired = !configured;
        if (entryChecked) return;
        entryChecked = true;
        RaiseLogin();
    }

    private void MarkEntryChecked()
    {
        if (entryChecked) return;
        entryChecked = true;
        RaiseLogin();
    }

    /// <summary>Premier lancement : aucune configuration sur ce serveur, l'assistant remplace la connexion.</summary>
    public bool IsSetupRequired { get => setupRequired; set { if (Set(ref setupRequired, value)) { RaiseLogin(); Raise(nameof(ShowSetup)); } } }
    public bool ShowSetup => !HasSharedSchool && !launchIntro && entryChecked && IsSetupRequired && !Opening;

    /// <summary>La connexion s'affiche seulement quand une configuration existe et qu'aucune session n'est ouverte.</summary>
    public bool ShowLogin => !HasSharedSchool && !launchIntro && entryChecked && (!IsLoggedIn || switchingAccount) && !IsSetupRequired
        && !ChoosingServer && !Connection.PairingInProgress && !Opening;

    /// <summary>Conserver l'écran QR visible pendant la vérification, même après bascule vers le serveur reconnu.</summary>
    public bool ShowConnection => !HasSharedSchool && !launchIntro && (ChoosingServer || (Connection.PairingInProgress && !Opening && !IsLoggedIn));

    /// <summary>L'application s'affiche une fois l'ouverture terminée.</summary>
    public bool ShowApp => !HasSharedSchool && !launchIntro && IsLoggedIn && !Opening && !switchingAccount;

    // ---------- Ouverture : entre la connexion et l'accueil, une roue et les étapes, au moins deux secondes ----------
    /// <summary>Durée minimale de l'écran d'ouverture : le passage à l'accueil reste lisible, sans cassure.</summary>
    public static TimeSpan MinimumOpening { get; set; } = TimeSpan.FromSeconds(2);

    private bool opening;
    private bool openingCompact;
    private string openingStep = string.Empty;
    private double openingProgress;

    public bool Opening
    {
        get => opening;
        private set
        {
            if (!Set(ref opening, value)) return;
            Raise(nameof(ShowLogin)); Raise(nameof(ShowSetup)); Raise(nameof(ShowStartup)); Raise(nameof(ShowOpening)); Raise(nameof(ShowApp)); Raise(nameof(CompactWindow)); Raise(nameof(ShowConnection));
            RefreshEntryContents();
        }
    }

    /// <summary>La petite fenêtre de connexion reste petite pendant l'ouverture qui suit la connexion.</summary>
    public bool CompactWindow => ShowStartup || ShowLogin || (Opening && openingCompact);
    public string OpeningStep { get => openingStep; private set => Set(ref openingStep, value); }
    public double OpeningProgress { get => openingProgress; private set => Set(ref openingProgress, value); }
    private string openingTitle = string.Empty;
    public string OpeningTitle { get => openingTitle; private set => Set(ref openingTitle, value); }
    private string openingContext = string.Empty;
    /// <summary>Contexte clair entre la reconnaissance du QR et l'arrivée à l'accueil.</summary>
    public string OpeningContext { get => openingContext; private set => Set(ref openingContext, value); }

    private void SetOpeningStep(string step, double progress)
    {
        OpeningStep = step;
        OpeningProgress = progress;
    }

    /// <summary>Choix du serveur de l'établissement, affiché quand le choix n'est pas évident.</summary>
    public ConnectionViewModel Connection { get; }

    public bool ChoosingServer { get => choosingServer; private set { if (Set(ref choosingServer, value)) RaiseLogin(); } }

    /// <summary>Vrai quand cet ordinateur est le serveur de l'établissement, faux quand il est relié à un autre.</summary>
    public bool IsServerComputer => api.Server.IsLoopback;

    public SetupViewModel Setup { get; }

    // Les formes d'entrée invisibles sont coûteuses à construire sur le téléphone.
    // Leur VM reste la même; chaque vue visitée garde ensuite son contenu (pas de
    // reconstruction de formulaire à chaque aller-retour). Le bureau reste inchangé.
    private bool setupContentVisited, loginContentVisited, connectionContentVisited;
    public SetupViewModel? SetupEntryContent => !Platform.IsMobile || setupContentVisited || ShowSetup ? Setup : null;
    public LoginViewModel? LoginEntryContent => !Platform.IsMobile || loginContentVisited || ShowLogin ? Login : null;
    public ConnectionViewModel? ConnectionEntryContent => !Platform.IsMobile || connectionContentVisited || ShowConnection ? Connection : null;

    private void RefreshEntryContents()
    {
        setupContentVisited |= ShowSetup;
        // Après lecture d'une invitation, préparer le formulaire pendant le vrai
        // jumelage (qui vérifie déjà le serveur), avant qu'il puisse être affiché.
        loginContentVisited |= ShowLogin || Connection.PairingInProgress;
        connectionContentVisited |= ShowConnection;
        Raise(nameof(SetupEntryContent));
        Raise(nameof(LoginEntryContent));
        Raise(nameof(ConnectionEntryContent));
    }

    private void RaiseLogin()
    {
        Login.ConfigureClientMode(!IsServerComputer);
        Login.RefreshServer();
        Raise(nameof(IsLoggedIn));
        Raise(nameof(ShowLogin));
        Raise(nameof(ShowSetup));
        Raise(nameof(ShowStartup));
        Raise(nameof(ShowOpening));
        Raise(nameof(ShowApp));
        Raise(nameof(ShowConnection));
        Raise(nameof(CompactWindow));
        RefreshEntryContents();
    }

    /// <summary>L'assistant a créé la configuration et ouvert la première session ; l'ouverture garde la grande fenêtre.</summary>
    public Task CompleteSetupAsync(SessionDto session) => OpenSessionAsync(session, compact: false);
    public string SchoolLine => session is null ? string.Empty : $"{session.SchoolName}{(session.CurrentYear is null ? string.Empty : $" · année {session.CurrentYear}")}";
    public string UserLine => session is null ? string.Empty : $"{session.DisplayName} · {session.RoleLabel}";
    public string UserInitials => session is null ? string.Empty : Initials(session.DisplayName);
    /// <summary>Nom affiché en tête du volet latéral, au-dessus de « Compte et poste ».</summary>
    public string AccountName => session?.DisplayName ?? string.Empty;
    public string ServerLine => api.AuthorityRetired ? "Ancien serveur retiré · rejoindre le nouveau serveur" : IsServerComputer
        ? $"Serveur de l'établissement · port {api.Server.Port}"
        : api.IsLongDistance ? "Internet chiffré · relais SCOLIA"
        : ConnectionStore.Load() is { IsRemote: true } direct ? $"Réseau local · {direct.School ?? direct.Machine}" : $"Serveur {api.Server.Host}:{api.Server.Port}";

    public PageViewModel? Current
    {
        get => current;
        private set
        {
            var previous = current;
            if (!Set(ref current, value)) return;
            previous?.Left();
            value?.Entered();
            value?.RefreshGuidance();
            Notice = null;
            RemoteWaiting = false;
            Raise(nameof(HasPage));
            Raise(nameof(IsStartPage));
            Raise(nameof(IsHomePage));
            Raise(nameof(ShowPhoneThemeToggle));
            Raise(nameof(ShowWorkspaceTab));
            Raise(nameof(StartNavigation));
            Raise(nameof(SidebarShown));
            // Le sens du passage est connu avant la nouvelle page : la transition part du bon côté.
            Raise(nameof(NavigatingBack));
            // Le surlignage de l'onglet précède la construction de la nouvelle vue.
            MarkNavigation();
            Raise(nameof(DesktopPage));
            Raise(nameof(PhonePage));
            Raise(nameof(PageScroll));
            HeaderSearch.PageChanged();
            Raise(nameof(ContextSearchAvailable));
            Raise(nameof(ContextSearchPlaceholder));
            PhoneMenuOpen = false;
            Sheet = null;
            // Entrer dans une fonctionnalité referme son accordéon, y compris au clavier.
            CollapseGroups();
        }
    }
    public bool HasPage => current is not null;
    public bool IsStartPage => current is StartPage;
    public bool IsHomePage => current is HomePage;

    // Toutes les destinations initiales des métiers, sans afficher cette
    // commande sur les dossiers, les paiements ou les pages de détail.
    public bool ShowPhoneThemeToggle => phone && (Platform.IsMobile || Preferences.MobileLayout)
        && current is not null && PhoneTabs.Count > 0 && PhoneTabs[0].PageType == current.GetType()
        && current is HomePage or LeadershipHomePage or TeacherHomePage or TeacherCurriculumPage or PromoterDashboardPage
            or StudentResultsPage or ParentPortalPage;
    public bool ShowWorkspaceTab => HasPage && !IsStartPage && !IsHomePage;
    public StartPage? StartNavigation => current as StartPage;

    /// <summary>Boîte de dialogue ouverte : formulaire, recherche. Null quand aucune n'est affichée.</summary>
    public object? Dialog
    {
        get => dialog;
        private set
        {
            var previousDialog = dialog;
            if (!Set(ref dialog, value)) return;
            if (previousDialog is SearchViewModel oldSearch)
            {
                oldSearch.StopListening();
                oldSearch.CancelSearch();
            }
            Raise(nameof(HasDialog));
            Raise(nameof(CenteredDialog));
            Raise(nameof(FullScreenDialog));
            Raise(nameof(CenteredDialogContent));
            Raise(nameof(FullScreenDialogContent));
            Raise(nameof(Working));
            // La fenêtre se ferme : les mises à jour venues d'un autre poste pendant la saisie s'affichent.
            if (value is null && remoteWaiting) _ = RefreshQuietlyAsync();
        }
    }
    public bool HasDialog => dialog is not null;
    /// <summary>Téléphone : la recherche couvre tout l'écran, comme celle du Play Store, au lieu d'une petite fenêtre.</summary>
    public bool FullScreenDialog => phone && dialog is SearchViewModel or AppInfoViewModel;
    public bool CenteredDialog => dialog is not null && !FullScreenDialog;
    /// <summary>Une seule vue par boîte : chaque hôte ne reçoit la boîte que lorsqu'elle lui revient.</summary>
    public object? CenteredDialogContent => CenteredDialog ? dialog : null;
    public object? FullScreenDialogContent => FullScreenDialog ? dialog : null;

    public bool BackstageOpen { get => backstage; private set => Set(ref backstage, value); }

    public string Status { get => status; private set => Set(ref status, value); }
    public string? Notice { get => notice; private set { if (Set(ref notice, value)) Raise(nameof(HasNotice)); } }
    public bool HasNotice => !string.IsNullOrEmpty(notice);

    public ObservableCollection<RibbonTabVm> Tabs { get; } = [];

    public RibbonTabVm? SelectedTab
    {
        get => selectedTab;
        private set
        {
            if (selectedTab is not null) selectedTab.IsSelected = false;
            if (Set(ref selectedTab, value) && value is not null) value.IsSelected = true;
            Raise(nameof(SelectedGroups));
        }
    }

    public IReadOnlyList<RibbonGroupVm> SelectedGroups => SelectedTab?.Groups ?? [];

    /// <summary>Lit un fichier choisi par l'utilisateur. Fourni par la fenêtre, qui détient le sélecteur de fichiers.</summary>
    public Func<IReadOnlyList<string>, Task<PickedFile?>>? PickFileHandler { get; set; }

    /// <summary>Copie un texte dans le presse-papiers du poste ; fourni par la fenêtre.</summary>
    public Func<string, Task>? CopyHandler { get; set; }

    /// <summary>Ne confirme une copie que lorsque le presse-papiers l'a effectivement acceptée.</summary>
    public async Task<bool> TryCopyAsync(string text)
    {
        if (CopyHandler is not { } copy)
        {
            Notify("Le presse-papiers est indisponible sur cet appareil.");
            return false;
        }
        try { await copy(text); return true; }
        catch (OperationCanceledException) { Notify("Copie annulée."); return false; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or InvalidOperationException or System.Runtime.InteropServices.ExternalException)
        {
            Notify("Impossible de copier dans le presse-papiers. Réessayez.", SoundKind.Error);
            return false;
        }
    }

    public bool Can(string permission)
    {
        if (session is null) return false;
        if (session.Permissions.Contains(permission)) return true;
        // Compatibilité avec les serveurs antérieurs au type de gestion ; les serveurs récents restent seuls maîtres des droits.
        if (session.PermissionPolicyVersion >= 2 || session.ManagementMode != "Mixte") return false;
        return permission switch
        {
            Perm.StudentFinanceRead => session.Permissions.Contains(Perm.PaymentsRead),
            Perm.StaffRead or Perm.PayrollManage => session.Permissions.Contains(Perm.StaffManage),
            Perm.SponsorshipManage => session.Permissions.Contains(Perm.StudentsWrite),
            _ => false
        };
    }

    /// <summary>Compte enseignant : son espace se limite à ses cours (encodage et remise des cotes).</summary>
    public bool TeacherOnly => (Can(Perm.MarksEncode) || Can(Perm.JuryEncode)) && !Can(Perm.AcademicsRead);

    /// <summary>Compte étudiant : consultation de ses résultats publiés seulement, sans synchronisation ni direct.</summary>
    public bool ParentOnly => Can(Perm.ParentRead);
    public bool StudentOnly => Can(Perm.OwnResultsRead) || ParentOnly;

    /// <summary>Plein écran : la fenêtre gère l'affichage réel, le shell garde l'état pour le ruban.</summary>
    public bool IsFullscreen { get; private set; }

    /// <summary>Fourni par la fenêtre, qui applique l'état d'affichage.</summary>
    public Action<bool>? FullscreenHandler { get; set; }

    /// <summary>Synchronise le ruban avec l'état réel de la fenêtre, y compris au lancement en plein écran.</summary>
    public void SyncFullscreenState(bool full)
    {
        if (IsFullscreen == full) return;
        IsFullscreen = full;
        Raise(nameof(IsFullscreen));
        if (IsLoggedIn) RebuildRibbon();
    }

    public void ToggleFullscreen()
    {
        SyncFullscreenState(!IsFullscreen);
        FullscreenHandler?.Invoke(IsFullscreen);
    }

    public IReadOnlyList<(string Label, Func<PageViewModel> Open)> Recents => recents;

    /// <summary>
    /// Démarrage : trouve le serveur de l'établissement sans adresse à saisir, comme la version 79.
    /// Un poste qui porte la base en est le serveur. Un poste sans base cherche SCOLIA sur le réseau et le rejoint.
    /// Un serveur mémorisé dont l'adresse a changé est retrouvé par l'identifiant de son établissement.
    /// </summary>
    public async Task StartAsync(ILocalServer? server)
    {
        // Android présente déjà son écran natif de lancement : ne pas lui superposer
        // une seconde animation qui retarde le premier écran utilisable.
        var animate = !Platform.IsMobile && !launchIntroPlayed && Prefs.EffectiveAnimations;
        launchIntroPlayed = true;
        if (!animate) { await StartCoreAsync(server); return; }
        launchIntro = true;
        RaiseLogin();
        var presentation = Task.Delay(LaunchIntroDuration);
        try
        {
            // La recherche du serveur avance pendant l'animation ; aucun travail n'attend son dessin.
            await StartCoreAsync(server);
        }
        finally
        {
            await presentation;
            launchIntro = false;
            RaiseLogin();
        }
    }

    private async Task StartCoreAsync(ILocalServer? server)
    {
        localServer = server;
        var forced = Environment.GetEnvironmentVariable("SCOLIA_SERVEUR");
        if (!string.IsNullOrWhiteSpace(forced))
        {
            api.Retarget(new Uri(forced));
            await ShowEntryAsync();
            return;
        }

        var saved = ConnectionStore.Load();
        if (RemoteConnection.Load() is { Host: false } remote && saved?.Mode == ConnectionSettings.Internet)
        {
            if (remote.Link.ExpiresUtc <= DateTime.UtcNow)
            {
                api.UseOfflineAddress(remote.Link.VirtualServer);
                if (OfferOfflineEntry(remote.School)) return;
                ShowChooser([], "La liaison Internet a expiré. Demandez au secrétariat de la renouveler, puis collez la nouvelle invitation. Les données et opérations locales restent conservées.");
                return;
            }
            api.UseRemote(remote.Link);
            if (Platform.IsMobile && await TryPresentKnownMobileEntryAsync(remote.School)) return;
            // Un compte déjà connu peut ouvrir sa copie locale sans attendre
            // le réveil des deux relais. La reprise normale garde ses délais.
            var known = new OfflineStore(ConnectionStore.CacheAddress(api.Server)).HasCredential;
            if (await api.IsRunningAsync(maximumWait: known ? TimeSpan.FromSeconds(4) : null)) await ShowEntryAsync();
            else if (!OfferOfflineEntry(remote.School)) ShowChooser([], "L'appareil principal est indisponible sur Internet. Vos données locales restent conservées. Vérifiez sa connexion ou rejoignez-le sur le Wi-Fi.");
            return;
        }
        if (RemoteConnection.Load() is { Host: true } && saved?.Mode == ConnectionSettings.Local)
        {
            // Android peut reconstruire sa fenêtre alors que son service héberge
            // déjà les autres postes. Ne pas jeter les deux sessions relayées
            // pour une simple recréation de l'interface.
            if (Platform.IsMobile) RemoteConnection.StartHostIfMissing(ConnectionStore.LocalAddress);
            else RemoteConnection.StartHost(ConnectionStore.LocalAddress);
        }
        if (saved is { IsRemote: true })
        {
            if (!Uri.TryCreate(saved.Url, UriKind.Absolute, out var remembered))
            {
                ShowChooser([], "L'adresse de connexion mémorisée est invalide. Rejoignez de nouveau votre établissement.");
                return;
            }
            // Migration des anciens appareils enregistrés avec un VPN : pas
            // d'ouverture de Tailscale. Seules les invitations WSS déjà vérifiées
            // peuvent reprendre la session, sinon le responsable renouvelle le QR.
            if (TailscaleEndpoint.IsTailnetAddress(remembered))
            {
                if (await TryReconnectRelayAsync()) return;
                if (OfferOfflineEntry(saved.School ?? string.Empty)) return;
                ShowChooser([], "Cet appareil utilisait une ancienne adresse privée. Rejoignez de nouveau l'établissement avec un nouveau code QR (Wi-Fi ou Internet).");
                return;
            }
            api.Retarget(remembered);
            if (Platform.IsMobile && await TryPresentKnownMobileEntryAsync(saved.School ?? string.Empty)) return;
            if (await api.IsRunningAsync())
            {
                await ShowEntryAsync();
                return;
            }
            // Ne pas bloquer l'ouverture de la session locale par une découverte
            // réseau si cet appareil possède déjà un compte vérifié.
            // La boucle de reconnexion retrouvera ensuite le serveur authentifié.
            if (OfferOfflineEntry(saved.School ?? string.Empty)) return;
            Status = $"Recherche du serveur de {saved.School}…";
            var servers = await LanDiscovery.FindAsync();
            if (servers.Count > 0 && await TryReconnectPairedLanAsync()) return;
            if (await TryReconnectRelayAsync()) return;
            // Une annonce UDP peut usurper un nom/identifiant d'établissement.
            // Jamais de bascule silencieuse sans preuve du jumelage historique.
            if (OfferOfflineEntry(saved.School ?? string.Empty)) return;
            ShowChooser(servers, $"Le serveur de {saved.School} (ordinateur {saved.Machine}) ne répond pas. Allumez-le ou ouvrez SCOLIA dessus, puis recherchez à nouveau.");
            return;
        }

        if (Platform.IsMobile)
        {
            // Téléphone serveur de l'établissement : son serveur démarre avec l'application.
            if (saved?.Mode == ConnectionSettings.Local && localServer is not null)
            {
                api.Retarget(ConnectionStore.LocalAddress);
                if (await TryPresentKnownMobileEntryAsync(saved.School ?? string.Empty)) return;
                await ShowEntryAsync();
                return;
            }
            // Le QR, l'adresse et la configuration locale sont utilisables tout de
            // suite. La découverte Wi-Fi ne bloque plus le premier dessin ni le QR.
            _ = PresentMobileChooser();
            return;
        }

        if (saved?.Mode == ConnectionSettings.Local || ConnectionStore.HasLocalData())
        {
            await ShowEntryAsync();
            return;
        }

#if SCOLIA_FLUTTER_EXPERIMENT
        // Premier lancement de validation : créer un contexte local de test au lieu
        // de rejoindre automatiquement un établissement réel trouvé sur le Wi-Fi.
        if (saved is null)
        {
            if (!ConnectionStore.TrySave(new ConnectionSettings(ConnectionSettings.Local)))
                throw new IOException("Impossible d'enregistrer le poste de validation.");
            api.Retarget(ConnectionStore.LocalAddress);
            await ShowEntryAsync();
            return;
        }
#endif
        // Premier lancement d'un poste sans base : SCOLIA cherche d'abord l'établissement sur le réseau.
        Status = "Recherche de SCOLIA sur le réseau de l'établissement…";
        var found = await LanDiscovery.FindAsync();
        if (found.Count == 1)
        {
            await JoinAsync(found[0]);
            return;
        }
        if (found.Count > 1)
        {
            ShowChooser(found, "Plusieurs SCOLIA répondent sur ce réseau : choisissez celui de votre établissement.");
            return;
        }
        // Aucun serveur sur le réseau : cet ordinateur devient celui de l'établissement.
        ConnectionStore.Save(new ConnectionSettings(ConnectionSettings.Local));
        await ShowEntryAsync();
    }

    internal Task PresentMobileChooser(Func<Task<IReadOnlyList<DiscoveredServer>>>? discover = null)
    {
        ShowChooser([], "Recherche des établissements à proximité… Vous pouvez déjà scanner un QR ou saisir une adresse.");
        Platform.StartupPhase?.Invoke("entry-chooser-prepared");
        return Connection.DiscoverAtStartupAsync(discover);
    }

    // Le cache atteste seulement qu'un compte s'est déjà connecté sur CE serveur.
    // Il ne crée ni une session, ni des privilèges, ni un état en ligne fictif.
    private async Task<bool> TryPresentKnownMobileEntryAsync(string school)
    {
        var address = api.Server;
        var cacheAddress = ConnectionStore.CacheAddress(address);
        OfflineStore? store;
        Platform.StartupPhase?.Invoke("known-entry-cache-enter");
        try
        {
            store = await Task.Run(() =>
            {
                var candidate = new OfflineStore(cacheAddress);
                return candidate.HasCredential ? candidate : null;
            });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or
            System.Security.Cryptography.CryptographicException or System.Text.Json.JsonException) { return false; }
        Platform.StartupPhase?.Invoke("known-entry-cache-loaded");
        if (store is null || api.Server != address) return false;
        api.Offline = store;
        Login.SchoolName = school;
        Login.RefreshServer();
        Login.Notice = "Vérification du serveur en arrière-plan. Connectez-vous avec votre compte.";
        IsSetupRequired = false;
        ChoosingServer = false;
        MarkEntryChecked();
        Platform.StartupPhase?.Invoke("known-entry-form-prepared");
        _ = ProbeKnownMobileEntryAsync(address, store);
        return true;
    }

    private async Task ProbeKnownMobileEntryAsync(Uri address, OfflineStore store)
    {
        // La vraie sonde continue sur le transport authentifié déjà choisi. Tant
        // qu'elle n'a pas répondu, une connexion normale utilise le serveur et
        // n'accorde pas prématurément de session hors ligne.
        var ready = await api.IsRunningAsync(maximumWait: TimeSpan.FromSeconds(4));
        if (api.Server != address || !ReferenceEquals(api.Offline, store) || IsLoggedIn || ChoosingServer) return;
        if (!ready && IsServerComputer && !api.AuthorityRetired && localServer is not null)
        {
            try { localServer.Start(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException) { }
        }
        if (Login.Busy) return;
        Login.Notice = api.AuthorityRetired
            ? "Cet ancien serveur a été retiré. Rejoignez le nouveau serveur de votre établissement."
            : ready ? "Serveur disponible. Connectez-vous avec votre compte."
                : "Serveur indisponible · Connexion locale avec un compte déjà vérifié.";
    }

    /// <summary>
    /// Ordinateur principal injoignable au lancement : si un compte s'est déjà connecté sur cet appareil, la connexion
    /// hors ligne est proposée. Le travail continue sur les données gardées, et part au retour du serveur.
    /// </summary>
    private bool OfferOfflineEntry(string school)
    {
        var store = new OfflineStore(ConnectionStore.CacheAddress(api.Server));
        if (!store.HasCredential) return false;
        api.Offline = store;
        if (school.Length > 0) Login.SchoolName = school;
        Login.Notice = "Serveur historique indisponible · Connectez-vous avec votre compte";
        IsSetupRequired = false;
        ChoosingServer = false;
        MarkEntryChecked();
        Status = "Hors ligne : connexion avec les données de cet appareil.";
        return true;
    }

    /// <summary>Si le QR n'ouvre pas une session, garder le diagnostic et permettre un nouveau scan.</summary>
    public void ReturnToPairingChooser(string message) => ShowChooser([], message);

    private void ShowChooser(IReadOnlyList<DiscoveredServer> servers, string message)
    {
        Connection.BackAction = null;
        IsSetupRequired = false;
        Connection.Show(servers, message);
        ChoosingServer = true;
        Status = "Choix du serveur de l'établissement.";
    }

    /// <summary>Affiche le choix du serveur et lance une recherche : depuis l'assistant ou depuis Poste et réseau.</summary>
    public async Task ChooseServerAsync()
    {
        ShowChooser([], string.Empty);
        // Venu de la connexion ou de Poste et réseau : un établissement est déjà relié, on peut y revenir.
        Connection.BackAction = LeaveChooser;
        await Connection.SearchAsync();
    }

    /// <summary>
    /// Retrait volontaire du serveur mémorisé sur CET appareil, jamais suppression
    /// de la machine principale ni de ses données. Les opérations hors ligne non
    /// envoyées rendent ce retrait impossible jusqu'à leur synchronisation.
    /// </summary>
    private async Task ForgetLinkedServerAsync()
    {
        if (IsServerComputer || IsLoggedIn) return;
        var oldServer = api.Server;
        var store = api.Offline ?? new OfflineStore(ConnectionStore.CacheAddress(oldServer));
        if (store.KnownAccounts.Any(name => store.OutboxFor(name).Count > 0))
        {
            Notify("Ce serveur comporte des opérations en attente : synchronisez-les avant de retirer la liaison.");
            return;
        }
        if (!await Confirm("Retirer le serveur de cet appareil",
                "Ce téléphone ou poste oubliera sa liaison à l'ordinateur principal. Vous devrez le relier à nouveau par QR ou adresse. Le serveur principal, les comptes et les données de l'établissement restent intacts.",
                "Retirer la liaison", danger: true)) return;
        var saved = ConnectionStore.Load();
        if (saved?.Mode == ConnectionSettings.Internet && !RemoteConnection.ForgetClient())
        {
            Notify("Impossible de retirer la liaison Internet enregistrée.");
            return;
        }
        if (!ConnectionStore.TryForget())
        {
            Notify("Impossible d'oublier le serveur : vérifiez le stockage de cet appareil.");
            return;
        }
        DevicePairingStore.Forget(oldServer);
        api.Retarget(ConnectionStore.LocalAddress);
        Login.ChangeAccount.Execute(null);
        await ChooseServerAsync();
        Notify("Liaison de ce poste retirée. La base de l'établissement n'a pas été modifiée.");
    }

    /// <summary>Ferme le choix du serveur sans rien changer : retour à la connexion ou à l'application.</summary>
    public void LeaveChooser()
    {
        Connection.BackAction = null;
        ChoosingServer = false;
        Status = string.Empty;
    }

    /// <summary>Relie ce poste au serveur choisi et le mémorise.</summary>
    public Task JoinAsync(DiscoveredServer server) => JoinAsync(server, null);

    private async Task JoinAsync(DiscoveredServer server, ConnectionSettings? rememberedProfile)
    {
        var previous = ConnectionStore.Load();
        // Ne pas abandonner la liaison actuelle si le nouvel établissement ne peut
        // pas être mémorisé : après redémarrage, un changement silencieux serait trompeur.
        if (!ConnectionStore.TrySave(new ConnectionSettings(ConnectionSettings.Remote,
            server.Address.ToString(), server.SchoolId, server.School, server.Machine,
            previous?.LanPromptDone ?? false, rememberedProfile?.CacheUrl)))
            throw new IOException("Impossible d'enregistrer la connexion SCOLIA sur cet appareil. Vérifiez l'espace de stockage et les autorisations.");
        if (IsLoggedIn) await LogoutAsync();
        // Un changement volontaire d'établissement retire le rôle serveur, sur PC
        // comme sur téléphone. En revanche réduire la fenêtre, verrouiller la session
        // ou ouvrir une autre application ne passent jamais par cette commande.
        if (localServer is not null && !server.Address.IsLoopback) localServer.Stop();
        RemoteConnection.StopHost();
        api.Retarget(server.Address);
        Connection.BackAction = null;
        ChoosingServer = false;
        await ShowEntryAsync();
        Notify($"Ce poste est relié à SCOLIA · {server.School} (ordinateur {server.Machine}).");
    }

    internal async Task JoinRememberedSchoolAsync(ConnectionSettings profile)
    {
        if (IsServerComputer || !ChoosingServer || !Uri.TryCreate(profile.Url, UriKind.Absolute, out var address))
        { Notify("Laissez le serveur local en activité. Ce choix est réservé aux postes clients."); return; }
        var previous = ConnectionStore.Load();
        var activeServer = api.Server;
        var activeSession = Session;
        try
        {
            if (!Guid.TryParse(profile.SchoolId, out var schoolId) ||
                !Uri.TryCreate(profile.CacheUrl ?? profile.Url, UriKind.Absolute, out var cacheAddress) ||
                !new OfflineStore(cacheAddress).IsBoundToSchool(schoolId))
            { Notify("Le magasin mémorisé ne correspond plus à cet établissement. Utilisez son QR officiel."); return; }
            var grant = DevicePairingStore.Read(address);
            using var proof = new ScoliaClient(address);
            if (grant is null || !await proof.ProvesPairedServerAsync(grant))
            { Notify("Établissement non reconnu à cette adresse. Reliez-le à nouveau avec son QR officiel."); return; }
            if (!ChoosingServer || previous != ConnectionStore.Load() || activeServer != api.Server ||
                !ReferenceEquals(activeSession, Session)) return;
            await JoinAsync(new DiscoveredServer(address.Host, profile.School ?? "Établissement",
                profile.Machine ?? address.Host, profile.SchoolId!, address), profile);
        }
        catch (Exception ex) when (ex is ApiException or HttpRequestException or TaskCanceledException or IOException or UnauthorizedAccessException)
        { Notify("Impossible de vérifier cet établissement. La liaison précédente reste conservée."); }
    }

    /// <summary>
    /// Retrouve automatiquement le même serveur après changement de Wi-Fi/IP.
    /// Le poste ne transmet aucun secret à une annonce UDP non vérifiée.
    /// Le jeton et le cache restent attachés à l'établissement déjà autorisé.
    /// </summary>
    public async Task<bool> TryReconnectPairedLanAsync(CancellationToken ct = default)
    {
        var saved = ConnectionStore.Load();
        if (saved is not { IsRemote: true, Url: { Length: > 0 } url } ||
            !Uri.TryCreate(url, UriKind.Absolute, out var previous)) return false;
        var found = await TrustedLanReconnect.FindAsync(saved, ct: ct);
        if (found is null) return false;
        try
        {
            // Copier d'abord l'autorisation approuvée sous la nouvelle adresse.
            // Aucune reliaison du compte ni perte des saisies hors ligne.
            TrustedLanReconnect.PreserveGrant(previous, found.Address);
            if (!ConnectionStore.TrySave(saved with
                {
                    Url = found.Address.ToString(), CacheUrl = saved.CacheUrl ?? saved.Url,
                    SchoolId = found.SchoolId,
                    School = found.School, Machine = found.Machine,
                })) return false;
            if (api.Offline is null)
            {
                var old = new OfflineStore(ConnectionStore.CacheAddress(previous));
                if (old.HasCredential) api.Offline = old;
            }
            api.Retarget(found.Address, sameVerifiedSchool: true);
            Raise(nameof(ServerLine));
            if (!IsLoggedIn) await ShowEntryAsync();
            return true;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or
            System.Security.Cryptography.CryptographicException or InvalidOperationException)
        {
            System.Diagnostics.Trace.WriteLine($"SCOLIA : reprise du serveur déjà jumelé impossible ({ex.GetType().Name}).");
            return false;
        }
    }

    /// <summary>
    /// Réseau local indisponible : utilise seulement le relais du QR officiel
    /// déjà approuvé, jamais une simple annonce réseau ni une adresse publique
    /// trouvée automatiquement. Préserve le cache et la file SQLite de ce poste.
    /// </summary>
    public async Task<bool> TryReconnectRelayAsync(CancellationToken ct = default)
    {
        var saved = ConnectionStore.Load();
        var remote = RemoteConnection.Load();
        if (saved is not { IsRemote: true } || remote is not { Host: false, Enabled: true } ||
            remote.Link.ExpiresUtc <= DateTime.UtcNow || api.IsLongDistance ||
            DevicePairingStore.Read(remote.Link.VirtualServer) is not { } remoteGrant ||
            !Uri.TryCreate(saved.Url, UriKind.Absolute, out var lanAddress) ||
            DevicePairingStore.Read(lanAddress) is not { } lanGrant ||
            lanGrant.GrantId != remoteGrant.GrantId ||
            !string.Equals(lanGrant.DeviceSecret, remoteGrant.DeviceSecret, StringComparison.Ordinal) ||
            (saved.School is { Length: > 0 } && !string.Equals(
                saved.School.Trim(), remote.School.Trim(), StringComparison.OrdinalIgnoreCase)))
            return false;
        try
        {
            // Tester d'abord la clé du dispositif sur l'hôte réel via WSS.
            using var proof = new Api.ScoliaClient(remote.Link.VirtualServer);
            proof.UseRemote(remote.Link);
            if (!await proof.IsRunningAsync(ct) || !await proof.VerifyLinkedDeviceAsync(ct))
                return false;

            // Ne jamais déplacer la sauvegarde, les brouillons et l'outbox vers
            // l'identifiant virtuel .invalid du relais.
            if (!ConnectionStore.TrySave(saved with { CacheUrl = saved.CacheUrl ?? saved.Url }))
                return false;
            var previousAddress = api.Server;
            var previousOffline = api.Offline;
            try
            {
                api.UseRemote(remote.Link);
                api.Offline = previousOffline;
                if (!await api.VerifyLinkedDeviceAsync(ct))
                {
                    api.Retarget(previousAddress, sameVerifiedSchool: true);
                    api.Offline = previousOffline;
                    return false;
                }
                Raise(nameof(ServerLine));
                if (!IsLoggedIn) await ShowEntryAsync();
                return true;
            }
            catch
            {
                api.Retarget(previousAddress, sameVerifiedSchool: true);
                api.Offline = previousOffline;
                throw;
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) when (ex is HttpRequestException or IOException or
            ApiException or InvalidOperationException or UnauthorizedAccessException or
            TaskCanceledException or System.Security.Cryptography.CryptographicException)
        {
            System.Diagnostics.Trace.WriteLine($"SCOLIA : reconnexion Render indisponible ({ex.GetType().Name}).");
            return false;
        }
    }

    /// <summary>L'invitation atteste le poste, sans ouvrir le compte qui a généré le QR.</summary>
    public bool DevicePairingSucceeded { get; private set; }
    public void BeginDevicePairing() => DevicePairingSucceeded = false;

    public async Task<string> AcceptDeviceInvitationAsync(string invitationToken)
    {
        if (IsServerComputer)
            return "Ce poste héberge déjà SCOLIA ; il n'a pas besoin d'être invité.";

        var linked = await api.AcceptDeviceInvitationAsync(invitationToken);
        return CompleteDeviceInvitation(linked);
    }

    public string CompleteDeviceInvitation(ScoliaClient.PairedDevice linked)
    {
        if (IsLoggedIn) CloseLocalSession();

        // Le nom vient du serveur vérifié et non du QR, qui reste une simple invitation.
        Login.SchoolName = linked.SchoolName;
        Login.Password = string.Empty;
        Login.Notice = "Appareil reconnu par l'établissement. Connectez-vous avec votre propre identifiant et mot de passe.";
        IsSetupRequired = false;
        ChoosingServer = false;
        MarkEntryChecked();
        DevicePairingSucceeded = true;
        _ = RefreshLogoAsync();
        return $"Appareil relié à {linked.SchoolName}. Connexion individuelle requise.";
    }

    /// <summary>La clé d'appareil peut être vérifiée à la reprise, sans émettre de cookie utilisateur.</summary>
    private async Task<bool> ResumeDeviceSessionAsync()
    {
        if (IsServerComputer || DevicePairingStore.Read(api.Server) is null)
            return false;
        try
        {
            if (!await api.VerifyLinkedDeviceAsync())
                Login.Notice = "L'autorisation de cet appareil est expirée ou révoquée. Demandez un nouveau QR au responsable.";
        }
        catch (Exception ex) when (ex is OfflineException or HttpRequestException or TaskCanceledException)
        {
            Login.Notice = "Hors ligne · Connectez-vous localement";
        }
        // Même avec un appareil reconnu, seul un mot de passe ouvre la session.
        return false;
    }

    public Task JoinInternetAsync(Scolia.Transport.RemoteLink link) => JoinInternetAsync(link, null);

    internal async Task JoinInternetAsync(Scolia.Transport.RemoteLink link, string? verifiedSchool)
    {
        // Obtenir l'identité et persister la configuration avant de déconnecter
        // l'utilisateur, arrêter son serveur ou retargeter le client courant.
        var school = verifiedSchool;
        if (string.IsNullOrWhiteSpace(school))
        {
            using var probe = new ScoliaClient(link.VirtualServer);
            probe.UseRemote(link);
            var installation = await probe.GetAsync<SetupStatusDto>("api/installation");
            school = installation.SchoolName ?? "Établissement";
        }
        var previous = ConnectionStore.Load();
        var next = new ConnectionSettings(ConnectionSettings.Internet, link.VirtualServer.ToString(),
            School: school, Machine: "Internet chiffré", LanPromptDone: previous?.LanPromptDone ?? false);
        if (!ConnectionStore.TrySave(next))
            throw new IOException("Impossible de mémoriser la nouvelle connexion Internet.");
        try
        {
            RemoteConnection.Save(new RemoteConfiguration(link, false, school));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException)
        {
            var restored = previous is null ? ConnectionStore.TryForget() : ConnectionStore.TrySave(previous);
            throw new IOException(restored
                ? "Impossible de mémoriser la liaison Internet ; la connexion précédente est conservée."
                : "La liaison Internet n'a pas été mémorisée et le stockage de l'ancienne connexion n'a pas pu être restauré.", ex);
        }

        if (IsLoggedIn) await LogoutAsync();
        // Aucun effacement de l'établissement précédemment porté par cet appareil.
        localServer?.Stop();
        RemoteConnection.StopHost();
        api.UseRemote(link);
        ChoosingServer = false;
        await ShowEntryAsync();
        Notify("Liaison Internet sécurisée prête. Connectez-vous avec votre compte habituel.");
    }

    /// <summary>Attente maximale du démarrage du serveur de ce poste ; les tests la raccourcissent.</summary>
    public static TimeSpan? LocalServerStartLimit { get; set; }

    /// <summary>Cet ordinateur, ou ce téléphone, devient (ou redevient) le serveur de l'établissement.</summary>
    public async Task UseThisComputerAsync()
    {
        var previous = ConnectionStore.Load();
        if (!ConnectionStore.TrySave(new ConnectionSettings(ConnectionSettings.Local,
            LanPromptDone: previous?.LanPromptDone ?? false)))
            throw new IOException("Impossible de mémoriser ce téléphone comme serveur SCOLIA. Vérifiez son stockage.");
        if (IsLoggedIn) await LogoutAsync();
        api.Retarget(ConnectionStore.LocalAddress);
        RemoteConnection.StartHost(ConnectionStore.LocalAddress);
        // L'écran de choix reste affiché pendant le démarrage : la connexion ne doit pas apparaître avant
        // que le serveur de ce poste réponde (sinon l'utilisateur croit être renvoyé à la connexion).
        if (localServer is not null && !await api.IsRunningAsync())
        {
            Connection.BeginProgress(Platform.IsMobile
                ? "Démarrage du serveur SCOLIA sur ce téléphone… La première fois, la préparation de la base peut prendre jusqu'à deux minutes."
                : "Démarrage du serveur SCOLIA sur cet ordinateur…");
            Status = Connection.Message;
            localServer.Start();
            var limit = DateTime.UtcNow + (LocalServerStartLimit ?? (Platform.IsMobile ? TimeSpan.FromMinutes(2) : TimeSpan.FromSeconds(40)));
            var ready = false;
            while (!(ready = await api.IsRunningAsync()) && DateTime.UtcNow < limit) await Task.Delay(400);
            if (!ready)
            {
                var detail = localServer.Diagnostic is { Length: > 0 } d ? $" Détail : {d}" : string.Empty;
                Connection.EndProgress((Platform.IsMobile
                    ? "Le serveur de ce téléphone n'a pas démarré. Vérifiez l'espace de stockage et autorisez les notifications de SCOLIA, puis touchez à nouveau « Configurer ce téléphone comme serveur »."
                    : "Le serveur de cet ordinateur n'a pas démarré. Réessayez ou redémarrez SCOLIA.") + detail);
                Status = "Le serveur SCOLIA ne répond pas.";
                ChoosingServer = true;
                return;
            }
            Connection.EndProgress("Serveur prêt. Ouverture de la configuration de l'établissement…");
        }
        ChoosingServer = false;
        await ShowEntryAsync();
        // Déjà configuré (ce poste a déjà été le serveur) : la connexion s'affiche, avec une explication claire.
        if (!ChoosingServer && !IsSetupRequired && IsServerComputer)
            Login.Notice = Platform.IsMobile
                ? $"Ce téléphone est déjà le serveur de « {Login.SchoolName} ». Connectez-vous avec un compte créé sur ce téléphone (par exemple le compte secrétariat)."
                : $"Cet ordinateur est déjà le serveur de « {Login.SchoolName} ». Connectez-vous avec un compte de cet établissement.";
    }

    /// <summary>
    /// Ouvre ou ferme le réseau de l'établissement et l'applique tout de suite. Windows demande l'autorisation ;
    /// SCOLIA gère la découverte locale et la reconnexion chiffrée par Internet.
    /// </summary>
    public async Task SetNetworkAsync(bool open)
    {
        var message = await PosteAdmin.RunAsync(open ? "reseau-on" : "reseau-off");
        await RestartLocalServerAsync();
        Notify(message.Replace(Environment.NewLine, " "));
    }

    /// <summary>Relance le serveur de ce poste pour appliquer un réglage. Le service Windows, lui, est relancé par l'opération élevée.</summary>
    public async Task RestartLocalServerAsync()
    {
        if (localServer is not null && IsServerComputer && !(OperatingSystem.IsWindows() && PosteAdmin.ServiceInstalled()))
        {
            Status = "Application du réglage réseau…";
            localServer.Restart();
        }
        for (var i = 0; i < 80 && !await api.IsRunningAsync(); i++) await Task.Delay(250);
        Status = await api.IsRunningAsync() ? $"Serveur prêt : {api.Server}" : "Le serveur SCOLIA ne répond pas.";
    }

    /// <summary>
    /// Sur l'ordinateur principal, une seule fois : propose d'ouvrir SCOLIA aux autres ordinateurs de l'établissement.
    /// </summary>
    private async Task OfferNetworkAsync()
    {
        if (!OperatingSystem.IsWindows() || !IsServerComputer || !Can(Perm.SettingsWrite) || PosteAdmin.LanEnabled()) return;
        var saved = ConnectionStore.Load() ?? new ConnectionSettings(ConnectionSettings.Local);
        if (saved.LanPromptDone) return;
        ConnectionStore.Save(saved with { LanPromptDone = true });
        var accepted = await Confirm("Partager SCOLIA avec les autres ordinateurs",
            "Les autres ordinateurs de l'établissement qui ont SCOLIA s'y connecteront automatiquement, sans aucun réglage. "
            + "Attention : sur le réseau local, SCOLIA utilise HTTP sans chiffrement HTTPS. "
            + "N'activez le partage que sur un Wi-Fi privé de confiance, jamais sur un réseau public. "
            + "Windows demandera l'autorisation du pare-feu ; vous pourrez désactiver ce partage dans Fichier > Poste et réseau.",
            "Autoriser");
        if (accepted) await Run(() => SetNetworkAsync(true));
    }

    /// <summary>Serveur choisi : le démarre s'il est sur ce poste, puis affiche la connexion ou l'installation.</summary>
    private async Task ShowEntryAsync()
    {
        Raise(nameof(IsServerComputer));
        Raise(nameof(ServerLine));
        if (!await api.IsRunningAsync() && IsServerComputer && localServer is not null)
        {
            Status = Platform.IsMobile ? "Démarrage du serveur SCOLIA sur ce téléphone…" : "Démarrage du serveur SCOLIA…";
            localServer.Start();
            // Un téléphone met plus de temps qu'un ordinateur à préparer le serveur, surtout la première fois.
            var tries = Platform.IsMobile ? 240 : 80;
            for (var i = 0; i < tries && !await api.IsRunningAsync(); i++) await Task.Delay(250);
        }
        var ready = await api.IsRunningAsync();
        Status = ready ? $"Serveur prêt : {api.Server}" : "Le serveur SCOLIA ne répond pas.";
        if (!ready)
        {
            if (IsServerComputer)
            {
                // Jamais une page de connexion muette : le choix du serveur explique l'échec et permet de réessayer.
                var detail = localServer?.Diagnostic is { Length: > 0 } d ? $" Détail : {d}" : string.Empty;
                ShowChooser([], (Platform.IsMobile
                    ? "Le serveur SCOLIA de ce téléphone ne répond pas. Touchez « Configurer ce téléphone comme serveur » pour le relancer."
                    : "Le serveur SCOLIA de cet ordinateur ne répond pas. Touchez « Configurer cet ordinateur comme serveur » pour le relancer.") + detail);
            }
            else if (!OfferOfflineEntry(Login.SchoolName))
                ShowChooser([], "Le serveur de l'établissement ne répond pas. Vérifiez que l'ordinateur principal est allumé, puis recherchez à nouveau.");
            return;
        }
        // Configuration reconnue : la connexion s'affiche directement. Sinon, l'assistant de première installation.
        try
        {
            var status = await api.GetAsync<SetupStatusDto>("api/installation");
            if (status.IsConfigured) api.Offline ??= new OfflineStore(ConnectionStore.CacheAddress(api.Server));
            Login.SchoolName = status.SchoolName ?? string.Empty;
            // La proposition d’année et le logo sont accessoires : ils ne bloquent plus la première page.
            if (!status.IsConfigured)
            {
                SchoolLogo = null;
                _ = Setup.LoadAsync();
            }
            else _ = RefreshLogoAsync();
            ApplyInstallationStatus(status.IsConfigured);
            if (status.IsConfigured && !await ResumeDeviceSessionAsync())
                _ = Login.DetectAccountAsync();
        }
        catch (Exception ex) when (ex is ApiException or HttpRequestException or TaskCanceledException)
        {
            Status = "Impossible de vérifier la configuration de SCOLIA.";
            ShowChooser([], "Impossible de vérifier la configuration. Réessayez la connexion au serveur.");
        }
    }

    /// <summary>
    /// Ouvre la session : l'écran d'ouverture montre une roue et les étapes, au moins deux secondes,
    /// pendant que le ruban et l'accueil se préparent ; l'accueil apparaît ensuite d'un seul geste.
    /// </summary>
    public async Task OpenSessionAsync(SessionDto s, bool compact = true, bool paired = false, bool refreshPermissions = false)
    {
        CloseSharedSchool();
        var watch = System.Diagnostics.Stopwatch.StartNew();
        // Durée choisie dans Paramètres, Animations et fluidité ; l'outil de captures peut la fixer à part.
        // Après la création du premier compte, éviter la séquence d’attente de connexion.
        // Hors ligne : conserver la transition sans ajouter une animation de
        // deux secondes à un chargement déjà local et quasi immédiat.
        var minimum = Motion.OpeningPresentation(Prefs.EffectiveAnimations, refreshPermissions, api.IsOnline,
            IsSetupRequired, Prefs.OpeningSeconds, MinimumOpening);
        // Une autre personne vient de se connecter depuis l'écran de veille : la session verrouillée se ferme ici.
        // Le serveur a déjà remplacé l'accès par celui du nouveau compte, il n'y a rien à lui envoyer.
        if (switchingAccount) CloseLocalSession();
        openingCompact = compact;
        session = s;
        Backstage.RefreshEntries();
        Vocabulary.Current = StudentTerms;
        knownRevision = -1;
        // Données gardées sur l'appareil, propres à ce compte ; puis le direct avec les autres postes.
        api.Offline ??= new OfflineStore(ConnectionStore.CacheAddress(api.Server));
        api.Offline.User = s.UserName;
        api.Offline.RememberAccount(s.UserName);
        // Autoriser la reprise centrale uniquement après ouverture effective
        // de la session locale. Une déconnexion la désactive par compte.
        api.Offline.SetCentralBackgroundAllowedFor(
            s.UserName, !s.MustChangePassword && !s.Permissions.Contains(Perm.ParentRead));
        nextCentralSyncUtc = DateTime.MinValue;
        nextCentralCatalogSyncUtc = DateTime.MinValue;
        api.LicenseReadOnly = s.RecoveryPending || api.Offline.IsLicenseReadOnlyFor(s.UserName);
        if (s.RecoveryPending) api.Offline.SaveLicenseReadOnlyFor(s.UserName, true);
        Login.RememberAccount(s.UserName);
        // Un étudiant ne lit que ses résultats : ni données gardées des autres, ni direct, ni licence.
        var student = s.Permissions.Contains(Perm.OwnResultsRead) || s.Permissions.Contains(Perm.ParentRead);
        if (!student)
        {
            Sync.Start();
            // Accès de dépôt en ligne du compte, pour les opérations faites pendant une coupure du serveur.
            if (api.IsOnline)
            {
                _ = api.RefreshCloudAccessAsync();
                _ = PrepareSchoolPortalAsync(s);
                if (Can(Perm.StaffRead)) _ = PrepareStaffRegisterAsync(s);
            }
            if (api.IsOnline && s.Permissions.Contains(Perm.BackupManage)) _ = RemindRecoveryCodeAsync();
            nextLicenseCheckUtc = DateTime.MinValue;
            _ = License.RefreshAsync();
        }
        // Une première session Promoteur vérifiée mémorise son appareil :
        // reconnexion future au même serveur, sans QR et sans privilèges ajoutés.
        if (s.Role == "Promoteur" && s.Permissions.Contains(Perm.PilotageRead) &&
            !s.Permissions.Contains(Perm.ReportsRead) &&
            !s.MustChangePassword && !api.Server.IsLoopback && api.IsOnline)
            _ = RememberPromoterDeviceAsync(s.UserName);
        OpeningTitle = paired ? "Appareil reconnu"
            : IsSetupRequired ? "Configuration terminée" : $"Bienvenue, {s.DisplayName}";
        OpeningContext = paired
            ? $"Connexion sécurisée à {s.SchoolName} pour {s.DisplayName}."
            : api.IsOnline ? $"Accès à {s.SchoolName}." : $"Données locales de {s.SchoolName}.";
        OpeningStep = paired ? "Validation de la liaison…" : "Préparation de votre espace…";
        OpeningProgress = 0;
        Opening = !refreshPermissions;
        IsSetupRequired = false;
        RaiseLogin();
        try
        {
            SetOpeningStep(paired ? "Autorisation confirmée" : "Vérification du compte", 20);
            Raise(nameof(SchoolTitle));
            Raise(nameof(SchoolHeaderTitle));
            Raise(nameof(SchoolYearLine));
            SetOpeningStep($"Chargement de {s.SchoolName}", 45);
            if (SchoolLogo is null) _ = RefreshLogoAsync(); // identité facultative : ne pas retarder l'accès aux données
            Raise(nameof(SchoolLine));
            Raise(nameof(GlobalSearchTip));
            Raise(nameof(UserLine));
            Raise(nameof(UserInitials));
            Raise(nameof(AccountName));
            Status = api.IsOnline
                ? $"Connecté : {s.DisplayName} · {s.SchoolName}"
                : $"Hors ligne · {s.DisplayName} · données locales de {s.SchoolName}";
            Login.Reset();
            SetOpeningStep(paired ? "Actualisation de votre espace" : "Préparation des menus", 70);
            RebuildRibbon();
            current = null;
            ClearHistory();
            OpeningStep = "Ouverture de l'accueil";
            OpeningProgress = 90;
            // L'enseignant d'une école ou d'une université ouvre ses branches et ses EC ; celui d'un ITM, son espace habituel.
            var teacherOnly = (s.Permissions.Contains(Perm.MarksEncode) || s.Permissions.Contains(Perm.JuryEncode)) && !s.Permissions.Contains(Perm.AcademicsRead);
            var itmTeacher = Scolia.Domain.School.InstitutionProfiles.Canonicalize(s.InstitutionType) == Scolia.Domain.School.InstitutionProfiles.ItmIm;
            await Open(() => s.Permissions.Contains(Perm.ParentRead) ? new ParentPortalPage(this)
                : s.Permissions.Contains(Perm.OwnResultsRead) ? new StudentResultsPage(this)
                : s.Role is "Proviseur" or "Prefet" ? new LeadershipHomePage(this)
                : teacherOnly && !itmTeacher ? new TeacherCurriculumPage(this)
                : teacherOnly
                ? new TeacherHomePage(this)
                : s.Permissions.Contains(Perm.PilotageRead) && !s.Permissions.Contains(Perm.ReportsRead)
                ? new PromoterDashboardPage(this)
                : Platform.IsMobile || Preferences.MobileLayout
                ? new HomePage(this) : new StartPage(this));
            var rest = minimum - watch.Elapsed;
            if (rest > TimeSpan.Zero) await Task.Delay(rest);
            OpeningProgress = 100;
        }
        finally { Opening = false; }
        // La mise en veille compte à partir de l'ouverture de la session.
        awaitingResumeInteraction = false;
        lastActivity = DateTime.UtcNow;
        IsLocked = false;
        StartIdleWatch();
        Sounds.Play(Prefs, SoundKind.Opening);
        // Code provisoire donné par le secrétariat : la personne choisit tout de suite son propre code PIN ou mot de passe.
        if (s.MustChangePassword)
        {
            AskForOwnCode();
            return;
        }
        await OfferNetworkAsync();
    }

    /// <summary>
    /// Sauvegarde en ligne active (par l'école ou à la demande de JP-Services) mais code de secours pas encore noté :
    /// le responsable est prévenu à chaque connexion, sans bloquer son travail.
    /// </summary>
    private async Task RemindRecoveryCodeAsync()
    {
        try
        {
            var cloud = await api.GetAsync<CloudStatusDto>("api/nuage");
            if (cloud.Enabled && !cloud.RecoveryConfirmed)
                Notify("Sauvegarde en ligne active : notez le code de secours (Données › Sauvegarde en ligne › Code de secours).");
        }
        catch (Exception ex) when (ex is ApiException or HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
        {
            System.Diagnostics.Trace.WriteLine($"SCOLIA : état de la sauvegarde en ligne non lu ({ex.GetType().Name}).");
        }
    }

    private async Task RememberPromoterDeviceAsync(string userName)
    {
        var established = Session;
        var endpoint = api.Server;
        try
        {
            await api.EnsurePromoterDeviceGrantAsync(userName);
            if (established?.SchoolId is not { } schoolId || schoolId == Guid.Empty ||
                !ReferenceEquals(established, Session) || endpoint != api.Server ||
                ConnectionStore.Load() is not { IsRemote: true } saved ||
                saved.Url != endpoint.ToString() || DevicePairingStore.Read(endpoint) is null) return;
            var profile = saved with { SchoolId = schoolId.ToString("D"), School = established.SchoolName };
            if (ConnectionStore.RememberAuthenticatedLan(profile)) _ = ConnectionStore.TrySave(profile);
        }
        catch (Exception ex) when (ex is ApiException or HttpRequestException or
            TaskCanceledException or IOException or UnauthorizedAccessException or
            System.Security.Cryptography.CryptographicException)
        {
            System.Diagnostics.Trace.WriteLine($"SCOLIA : mémorisation du poste Promoteur différée ({ex.GetType().Name}).");
        }
    }

    /// <summary>Écrans précédents et suivants, comme les flèches des Réglages de macOS. Chaque écran garde sa saisie.</summary>
    private readonly List<PageViewModel> backStack = [];
    private readonly Stack<PageViewModel> forwardStack = new();

    /// <summary>Au-delà, les écrans les plus anciens sortent de l'historique.</summary>
    private const int MaxHistory = 30;

    public bool CanGoBack => backStack.Count > 0;
    public bool CanGoForward => forwardStack.Count > 0;
    public RelayCommand BackCommand { get; private set; } = null!;
    public RelayCommand ForwardCommand { get; private set; } = null!;

    public bool TryGoBackOnPhone()
    {
        if (TryBackPhoneMenu()) return true;
        if (HeaderSearch.IsOpen)
        {
            HeaderSearch.Close.Execute(null);
            return true;
        }
        if (Current is SettingsPage settings && settings.TryBackToMobileSections()) return true;
        if (!IsLoggedIn || !CanGoBack) return false;
        GoBack();
        return true;
    }

    // Les listes de lecture les plus utilisées gardent brièvement leur modèle et leurs filtres.
    // Aucun écran de saisie, aucune fiche nominative détaillée, aucun cache inter-session.
    private readonly Dictionary<Type, (PageViewModel Page, DateTime Used)> phoneTabPages = [];
    private static readonly TimeSpan PhoneTabReuse = TimeSpan.FromSeconds(30);
    private static bool IsReusablePhoneRoot(Type type) =>
        type == typeof(HomePage) || type == typeof(StudentsPage) || type == typeof(ReceiptsPage);

    private bool phoneTabSwitch;
    public bool PhoneTabSwitch { get => phoneTabSwitch; private set => Set(ref phoneTabSwitch, value); }

    // Un glissement ne concerne que les onglets visibles et le menu à sa racine,
    // jamais une fiche, un formulaire, une recherche ou la navigation système.
    internal int PhoneSwipeTabIndex
    {
        get
        {
            if (!phone || !PhoneBottomTabs || !(Platform.IsMobile || Preferences.MobileLayout)
                || !CanRefreshPage || HasDialog || BackstageOpen || HasSheet || HeaderSearch.IsOpen
                || PhoneTabs.Count == 0) return -1;
            if (PhoneMenuOpen) return PhoneMenuAtRoot && !SettingsSearch.IsOpen ? PhoneTabs.Count : -1;
            for (var i = 0; i < PhoneTabs.Count; i++)
                if (PhoneTabs[i].IsSelected && Current?.GetType() == PhoneTabs[i].PageType) return i;
            return -1;
        }
    }

    internal bool TrySwipePhoneTab(int startIndex, int direction)
    {
        if (PhoneSwipeTabIndex != startIndex || startIndex < 0) return false;
        var target = PhoneTabSwipe.Neighbor(startIndex, direction, PhoneTabs.Count);
        if (target < 0) return false;
        if (target == PhoneTabs.Count) PhoneMenuOpen = true;
        else
        {
            var tab = PhoneTabs[target];
            if (!tab.OpenTab.CanExecute(null)) return false;
            tab.OpenTab.Execute(null); // même cache et mêmes droits que la barre inférieure
        }
        return true;
    }

    /// <summary>Chaque toucher change immédiatement la destination, sans attendre une requête précédente.</summary>
    internal async Task OpenPhoneTabAsync(NavItemVm tab, Func<PageViewModel> create)
    {
        if (!phone || !CanRefreshPage || !PhoneTabs.Contains(tab) || session is not { } account) return;
        if (Current?.GetType() == tab.PageType)
        {
            PhoneMenuOpen = false;
            return;
        }
        PageViewModel? page = null;
        try
        {
            var now = DateTime.UtcNow;
            if (IsReusablePhoneRoot(tab.PageType) && phoneTabPages.TryGetValue(tab.PageType, out var cached)
                && (cached.Page.Busy || now - cached.Used <= PhoneTabReuse))
                page = cached.Page;
            else
                page = create();
            if (IsReusablePhoneRoot(tab.PageType))
                phoneTabPages[tab.PageType] = (page, now);
            Remember(page.Title, create);
            BackstageOpen = false;
            if (narrow && narrowSidebarOpen)
            {
                narrowSidebarOpen = false;
                Raise(nameof(SidebarShown));
            }
            backStack.RemoveAll(p => ReferenceEquals(p, page));
            if (Current is { } previous)
            {
                backStack.Add(previous);
                if (backStack.Count > MaxHistory) backStack.RemoveAt(0);
            }
            forwardStack.Clear();
            Show(page, fromPhoneTab: true);

            // Laisser à Avalonia une vraie opportunité de peindre la sélection et la page.
            // Il ne s'agit pas d'une minuterie : aucune durée forcée, aucune attente réseau.
            await Dispatcher.UIThread.InvokeAsync(static () => { }, DispatcherPriority.Background);
            if (!ReferenceEquals(Current, page) || !ReferenceEquals(session, account) || !CanRefreshPage) return;
            await page.RefreshForPhoneTabAsync();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ReferenceEquals(session, account) && (page is null || ReferenceEquals(Current, page)))
        {
            Notify($"Navigation : {ex.Message}", SoundKind.Error);
        }
        catch (Exception ex)
        {
            // Une ancienne navigation ne doit jamais afficher une erreur dans le nouveau compte.
            System.Diagnostics.Trace.WriteLine($"SCOLIA : navigation quittée ({ex.GetType().Name}).");
        }
    }

    /// <summary>Affiche un écran, le mémorise dans les récents et l'historique, puis charge ses données.</summary>
    public async Task Open(Func<PageViewModel> create)
    {
        // Les chemins métier peuvent changer les catégories, promotions ou droits :
        // la prochaine visite de l'onglet repart alors d'un modèle neuf.
        phoneTabPages.Clear();
        var page = create();
        if (phone && session is not null && page is HomePage)
            phoneTabPages[typeof(HomePage)] = (page, DateTime.UtcNow);
        Remember(page.Title, create);
        BackstageOpen = false;
        if (narrow && narrowSidebarOpen)
        {
            narrowSidebarOpen = false;
            Raise(nameof(SidebarShown));
        }
        if (current is not null)
        {
            backStack.Add(current);
            if (backStack.Count > MaxHistory) backStack.RemoveAt(0);
        }
        forwardStack.Clear();
        Show(page);
        await page.RefreshAsync();
    }

    /// <summary>Revient à l'écran précédent, tel qu'il était laissé.</summary>
    public void GoBack()
    {
        if (backStack.Count == 0 || current is null) return;
        forwardStack.Push(current);
        var page = backStack[^1];
        backStack.RemoveAt(backStack.Count - 1);
        BackstageOpen = false;
        navigatingBack = true;
        try { Show(page); }
        finally { navigatingBack = false; }
        RefreshReturnedFinancePage(page);
    }

    private bool navigatingBack;
    /// <summary>Vrai pendant un retour à l'écran précédent : la page glisse alors dans l'autre sens.</summary>
    public bool NavigatingBack => navigatingBack;

    /// <summary>
    /// Quitte un écran dont l'objet vient d'être supprimé : retour à l'écran précédent, ou à celui proposé,
    /// sans le garder dans « Suivant » ni dans l'historique, puisqu'il ne s'ouvrirait plus.
    /// </summary>
    public async Task LeaveDeletedAsync(PageViewModel deleted, Func<PageViewModel> fallback)
    {
        backStack.RemoveAll(p => p == deleted);
        forwardStack.Clear();
        if (current != deleted) return;
        if (backStack.Count > 0)
        {
            var page = backStack[^1];
            backStack.RemoveAt(backStack.Count - 1);
            BackstageOpen = false;
            Show(page);
            await page.RefreshAsync();
        }
        else
        {
            var page = fallback();
            Show(page);
            await page.RefreshAsync();
        }
    }

    public void GoForward()
    {
        if (forwardStack.Count == 0 || current is null) return;
        backStack.Add(current);
        BackstageOpen = false;
        var page = forwardStack.Pop();
        Show(page);
        RefreshReturnedFinancePage(page);
    }

    private void RefreshReturnedFinancePage(PageViewModel page)
    {
        if (page is MonthlyPage or HomePage or ReceiptsPage or DashboardPage or StudentsPage or StudentDetailPage or DebtorsPage or CashPage or ManagementModePage)
            _ = Run(page.RefreshQuietlyAsync);
    }

    private bool rowTipShown;

    private void Show(PageViewModel page, bool fromPhoneTab = false)
    {
        var previous = Current;
        PhoneTabSwitch = fromPhoneTab;
        Current = page;
        // Le menu mobile est stable : changer de page ne reconstruit pas tous ses boutons.
        // Seules les fiches ont des commandes contextuelles à remplacer.
        if (!phone || previous is ReceiptDetailPage or StudentDetailPage || page is ReceiptDetailPage or StudentDetailPage)
            RebuildRibbon(rebuildNavigation: false);
        Raise(nameof(CanGoBack));
        Raise(nameof(CanGoForward));
        // Une fois par session, sur la première liste qui en propose : où trouver les actions d'une ligne.
        if (!rowTipShown && Prefs.Tips && page.RowActions.Count > 0)
        {
            rowTipShown = true;
            Notify(phone ? "Astuce : touchez « … » sur une carte pour ses actions, ou appuyez longuement dessus."
                : "Astuce : clic droit sur une ligne pour ses actions, double-clic pour l'ouvrir.");
        }
    }

    private void ClearHistory()
    {
        // Les raccourcis récents ne doivent jamais passer d'un compte à l'autre.
        recents.Clear();
        phoneTabPages.Clear();
        PhoneTabSwitch = false;
        backStack.Clear();
        forwardStack.Clear();
        Raise(nameof(CanGoBack));
        Raise(nameof(CanGoForward));
    }

    /// <summary>Recharge l'écran affiché et indique le résultat.</summary>
    public Task Reload() => Current?.ReloadAsync() ?? Task.CompletedTask;

    /// <summary>Exécute une action métier : les erreurs deviennent une notification, jamais un plantage.</summary>
    private int running;
    private bool workingDue;
    private int workGeneration;

    /// <summary>
    /// Traitement en cours depuis plus d'un instant : un indicateur s'affiche au centre de la fenêtre, sauf pendant
    /// qu'une boîte de dialogue attend une saisie. Les actions brèves n'affichent rien, pour ne pas faire clignoter l'écran.
    /// </summary>
    public bool Working => !IsLocked && workingDue && running > 0 && !HasDialog && Current?.Busy != true;

    /// <summary>Délai avant l'affichage de l'indicateur de traitement.</summary>
    private static readonly TimeSpan WorkingDelay = TimeSpan.FromMilliseconds(350);

    public async Task Run(Func<Task> work)
    {
        if (running++ == 0) _ = ShowWorkingLaterAsync(++workGeneration);
        try { await work(); }
        // Opération gardée hors ligne : ce n'est pas une erreur, la notification vient de la file d'envoi.
        catch (OfflineQueuedException) { }
        catch (ApiException ex) { Notify(ex.Message, SoundKind.Error); }
        catch (HttpRequestException) { Notify("Le serveur SCOLIA ne répond pas. Vérifiez qu'il est lancé sur ce poste.", SoundKind.Error); }
        catch (Exception ex) when (ex is not OperationCanceledException) { Notify($"Erreur inattendue : {ex.Message}", SoundKind.Error); }
        finally
        {
            running--;
            if (running == 0)
            {
                workingDue = false;
                Raise(nameof(Working));
            }
            // Nos propres écritures ne doivent pas déclencher un rechargement : on mémorise la révision après l'action.
            lastOwnActionUtc = DateTime.UtcNow;
            if (IsLoggedIn) _ = RememberRevisionAsync();
        }
    }

    private async Task ShowWorkingLaterAsync(int generation)
    {
        await Task.Delay(WorkingDelay);
        if (running == 0 || generation != workGeneration) return;
        workingDue = true;
        Raise(nameof(Working));
    }

    private DateTime lastOwnActionUtc = DateTime.MinValue;
    private static readonly TimeSpan OwnWriteWindow = TimeSpan.FromSeconds(3);

    private async Task RememberRevisionAsync()
    {
        if (await ReadRevisionAsync() is { } latest) knownRevision = Math.Max(knownRevision, latest);
    }

    /// <summary>
    /// Vérifie si une autre station a modifié les données. L'écran courant se recharge seul, sauf quand un
    /// formulaire ou l'encaissement est ouvert : on prévient alors l'utilisateur, pour ne pas effacer sa saisie.
    /// </summary>
    private bool checkingRevision;

    private async Task CheckRevisionAsync()
    {
        if (session is not { } account) return;
        // Le cycle Cloudflare est distinct de la sonde du PC principal :
        // il fonctionne même quand api/revision est inaccessible. Le service
        // reste totalement inactif tant qu'aucune origine n'a été approuvée.
        if (DateTime.UtcNow >= nextCentralSyncUtc &&
            Interlocked.CompareExchange(ref centralSyncBusy, 1, 0) == 0)
        {
            nextCentralSyncUtc = DateTime.UtcNow.AddMinutes(2);
            _ = SyncCentralQuietlyAsync(account.UserName);
        }
        if (checkingRevision) return;
        if (DateTime.UtcNow >= nextLicenseCheckUtc)
        {
            nextLicenseCheckUtc = DateTime.UtcNow.AddMinutes(5);
            _ = License.RefreshAsync();
        }
        checkingRevision = true;
        try
        {
            if (await ReadRevisionAsync() is not { } latest) return;
            if (!ReferenceEquals(session, account)) return;
            if (latest <= knownRevision) return;
            // Révision lue pendant ou juste après une action de ce poste : c'est notre propre écriture
            // (les changements des autres postes arrivent aussi par le direct, filtré par appareil).
            if (knownRevision < 0 || running > 0 || DateTime.UtcNow - lastOwnActionUtc < OwnWriteWindow)
            {
                knownRevision = latest;
                return;
            }
            knownRevision = latest;
            await RefreshQuietlyAsync();
        }
        finally { checkingRevision = false; }
    }

    /// <summary>
    /// Synchronisation des sections du pilote sur le bureau ET au premier plan
    /// Android. Ni bannière réseau ni blocage des formulaires. Le cache et
    /// l'outbox restent gérés par SQLite ; HTTP n'est jamais une condition
    /// préalable à une saisie locale.
    /// </summary>
    private async Task SyncCentralQuietlyAsync(string account)
    {
        try
        {
            // Même si une minuterie a déjà démarré, une déconnexion
            // invalide immédiatement sa tentative de synchronisation.
            if (api.Offline?.CanSyncCentralInBackgroundFor(account) != true)
                return;
            using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(35));
            centralSyncCancellation = budget;
            // Une seule année courante, toutes les dix minutes hors rattrapage.
            // Les écritures en attente sont éligibles à chaque cycle.
            var refreshCatalog = DateTime.UtcNow >= nextCentralCatalogSyncUtc;
            var state = await Task.Run(() => api.SyncActiveCentralCopyAsync(
                account, refreshCatalog, budget.Token), budget.Token);
            if (session?.UserName != account || budget.IsCancellationRequested) return;
            if (state is { NeedsRetry: true, Offline: false })
                nextCentralSyncUtc = DateTime.UtcNow.AddSeconds(30);
            if (state?.CatalogRefreshed == true)
                nextCentralCatalogSyncUtc = DateTime.UtcNow.AddMinutes(10);
        }
        catch (CentralPairingException exception)
        {
            // Appareil révoqué ou jeton refusé : ne pas saturer le service.
            if (exception.Status is 401 or 403 or 409)
                nextCentralSyncUtc = DateTime.UtcNow.AddMinutes(30);
            System.Diagnostics.Trace.WriteLine(
                $"SCOLIA central : reprise différée ({exception.Status}).");
        }
        catch (Exception exception) when (exception is HttpRequestException or
            TaskCanceledException or IOException or InvalidDataException or
            System.Security.Cryptography.CryptographicException or
            UnauthorizedAccessException or InvalidOperationException or
            ArgumentException or System.Text.Json.JsonException)
        {
            System.Diagnostics.Trace.WriteLine(
                $"SCOLIA central : reprise différée ({exception.GetType().Name}).");
        }
        finally
        {
            centralSyncCancellation = null;
            Interlocked.Exchange(ref centralSyncBusy, 0);
        }
    }

    private async Task PrepareSchoolPortalAsync(SessionDto account)
    {
        if (account.MustChangePassword || !ReferenceEquals(session, account)) return;
        try { await api.ReadSchoolPortalAsync(); }
        catch (Exception exception) when (exception is ApiException or HttpRequestException or IOException
            or System.Text.Json.JsonException or OperationCanceledException)
        {
            System.Diagnostics.Trace.WriteLine($"SCOLIA : portail scolaire différé ({exception.GetType().Name}).");
        }
    }

    private async Task PrepareStaffRegisterAsync(SessionDto account)
    {
        if (account.MustChangePassword || !ReferenceEquals(session, account)) return;
        try { await api.GetFreshAsync<StaffRegisterDto>(ScoliaClient.StaffRegisterPath); }
        catch (Exception exception) when (exception is ApiException or HttpRequestException or IOException
            or System.Text.Json.JsonException or OperationCanceledException)
        {
            System.Diagnostics.Trace.WriteLine($"SCOLIA : copie du pointage différée ({exception.GetType().Name}).");
        }
    }

    internal Task OpenPointageAsync()
    {
        if (StudentOnly || session is not { MustChangePassword: false } || IsLocked) return Task.CompletedTask;
        PhoneMenuOpen = false;
        return Open(() => new NativePointagePage(this));
    }

    internal bool CanAdministerAttendance => session is { MustChangePassword: false, Role: "Secretariat" or "Administrateur" or "Direction" }
        && !IsLocked && Can(Perm.SettingsWrite) && Can(Perm.StaffManage);

    internal Task OpenAttendanceAdministrationAsync()
    {
        if (!CanAdministerAttendance)
        {
            Notify("L’administration des présences est réservée au secrétariat autorisé.");
            return Task.CompletedTask;
        }
        PhoneMenuOpen = false;
        return Open(() => new SchoolSettingsPage(this, "presences"));
    }

    internal async Task OpenSchoolPortalAsync()
    {
        if (session is not { MustChangePassword: false } account) return;
        var portal = await api.ReadSchoolPortalAsync();
        if (!ReferenceEquals(session, account)) return;
        if (portal is null)
        {
            Notify(api.IsOnline ? "L’établissement doit configurer son portail web."
                : "L’adresse du portail web n’est pas encore disponible sur cet appareil.");
            return;
        }
        Files.Open(portal.AbsoluteUri);
    }

    internal async Task RefreshCentralCopyAsync(SessionDto account)
    {
        if (!ReferenceEquals(session, account)) return;
        nextCentralCatalogSyncUtc = DateTime.MinValue;
        nextCentralSyncUtc = DateTime.MinValue;
        if (Interlocked.CompareExchange(ref centralSyncBusy, 1, 0) == 0)
            await SyncCentralQuietlyAsync(account.UserName);
    }

    private async Task<long?> ReadRevisionAsync()
    {
        try { return (await api.GetAsync<RevisionDto>("api/revision")).Revision; }
        catch (Exception ex) when (ex is ApiException or HttpRequestException or TaskCanceledException) { return null; }
    }

    /// <summary>Affiche un formulaire et attend la décision de l'utilisateur.</summary>
    public async Task<bool> Ask(FormViewModel form)
    {
        Dialog = form;
        try { return await form.Completion; }
        finally { Dialog = null; }
    }

    /// <summary>Une fiche explicite est créée dans un sous-formulaire sans effacer le compte en cours de saisie.</summary>
    internal async Task<bool> AskChild(FormViewModel parent, FormViewModel child)
    {
        if (!ReferenceEquals(Dialog, parent) || parent.Completion.IsCompleted) return false;
        Dialog = child;
        try { return await child.Completion; }
        finally
        {
            // Ne pas rouvrir le parent si le compte a changé, si le poste a été verrouillé ou si un autre écran a pris la place.
            if (ReferenceEquals(Dialog, child)) Dialog = parent.Completion.IsCompleted ? null : parent;
        }
    }

    /// <summary>Demande une confirmation avant une action irréversible ou sensible.</summary>
    public Task<bool> Confirm(string title, string message, string okText = "Confirmer", bool danger = false) =>
        Ask(new FormViewModel(title, string.Empty, _ => Task.FromResult(true)) { Message = message, SubmitText = okText, Danger = danger, PlaysSound = false });

    public void CloseDialog() => Dialog = null;

    /// <summary>Ctrl+K et Accueil : cherche globalement dans les droits du compte.</summary>
    public void ShowSearch() => Dialog = new SearchViewModel(this);

    /// <summary>« Relier un autre appareil » : le code QR de ce serveur, au-dessus de la page ou du menu Fichier.</summary>
    public void ShowPairing() => Dialog = new PairingViewModel(this);

    // ---------- Recherche générale dans la barre du haut de l'ordinateur ----------
    private SearchViewModel? headerFinder;
    private bool headerFinderOpen;

    /// <summary>La recherche de l'accueil, directement dans la barre du haut : on tape, les résultats se déroulent dessous.</summary>
    public SearchViewModel HeaderFinder => headerFinder ??= NewHeaderFinder();

    /// <summary>Liste des résultats ouverte sous la barre du haut.</summary>
    public bool HeaderFinderOpen { get => headerFinderOpen; set => Set(ref headerFinderOpen, value); }

    /// <summary>La vue de l'ordinateur place le curseur dans la barre ; sans elle, la fenêtre de recherche s'ouvre.</summary>
    public event Action? HeaderFinderRequested;

    /// <summary>
    /// Ctrl+K et « Rechercher » : sur l'ordinateur, le curseur va dans la barre du haut, sans autre fenêtre.
    /// Le téléphone et les listes filtrées ouvrent la fenêtre de recherche.
    /// </summary>
    public void FindInHeader()
    {
        if (!Phone && !HeaderSearch.IsOpen && !HasDialog
            && !BackstageOpen && HeaderFinderRequested is not null)
        {
            HeaderFinderOpen = true;
            HeaderFinderRequested();
        }
        else ShowSearch();
    }

    /// <summary>
    /// Recherche reprise à neuf (récentes et accès rapides à jour, selon les droits du compte connecté)
    /// tant que rien n'est saisi. Une saisie en cours est gardée.
    /// </summary>
    public void FreshHeaderFinder()
    {
        // Conserver la même commande et le même jeton pendant la dictée, sans
        // reconstruire le champ au premier ou au deuxième clic sur le micro.
        if (headerFinder is { HasQuery: true } or { Listening: true }) return;
        if (headerFinder is not null) headerFinder.PropertyChanged -= OnHeaderFinderChanged;
        headerFinder = NewHeaderFinder();
        Raise(nameof(HeaderFinder));
    }

    /// <summary>Résultat ouvert, page changée : la liste se referme et la barre se vide.</summary>
    public void CloseHeaderFinder()
    {
        headerFinder?.StopListening();
        HeaderFinderOpen = false;
        if (headerFinder is { HasQuery: true }) headerFinder.Query = string.Empty;
    }

    private SearchViewModel NewHeaderFinder()
    {
        var finder = new SearchViewModel(this);
        finder.PropertyChanged += OnHeaderFinderChanged;
        return finder;
    }

    // Une saisie, au clavier ou à la voix, déroule les résultats sous la barre.
    private void OnHeaderFinderChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(SearchViewModel.Query) && sender is SearchViewModel { HasQuery: true }) HeaderFinderOpen = true;
    }

    /// <summary>Menu Paramètres ou rubrique Configuration : index local des options seulement.</summary>
    public void ShowSettingsSearch() => Dialog = new SearchViewModel(this, settingsOnly: true);

    /// <summary>Recherche de l'en-tête : son périmètre vient exclusivement de la page affichée.</summary>
    public void ShowContextSearch() => HeaderSearch.ActivateOrClose();

    /// <summary>Fenêtre « À propos » : version, éditeur et développeur.</summary>
    public void ShowAbout() => Dialog = new AboutViewModel(this);

    /// <summary>« Info sur l'application » : le catalogue du fonctionnement général, après « À propos ».</summary>
    public void ShowAppInfo() => Dialog = new AppInfoViewModel(this);

    /// <summary>Aide des raccourcis clavier, rangés par onglet.</summary>
    public void ShowShortcuts() => Dialog = new ShortcutsViewModel(this);

    /// <summary>Réseau et activité : qui travaille ailleurs, et ce qui attend d'être envoyé.</summary>
    public void ShowNetwork() => Dialog = new NetworkViewModel(this);

    public RelayCommand NetworkCommand => networkCommand ??= new RelayCommand(ShowNetwork);
    private RelayCommand? networkCommand;

    public void OpenBackstage()
    {
        Backstage.RefreshEntries();
        BackstageOpen = true;
    }

    public async Task ApplyManagementSessionAsync(SessionDto updated, string currentPassword)
    {
        if (session?.Id != updated.Id) throw new InvalidOperationException("Le compte connecté a changé. Reconnectez-vous.");
        api.Offline?.InvalidateReadSnapshotsFor(updated.UserName);
        api.Offline?.SaveCredential(updated.UserName, currentPassword, updated, api.SessionCookie);
        CloseBackstage();
        await OpenSessionAsync(updated, compact: false, refreshPermissions: true);
    }

    /// <summary>
    /// Code provisoire remis par le secrétariat : ouvre « Sécurité du compte » pour choisir son propre code.
    /// Un nouveau compte doit pouvoir le faire même lorsque le menu Compte ne présente plus la sécurité ;
    /// l'ouverture provisoire reste obligatoire et ne contourne aucun contrôle (le serveur refuse l'encodage avant).
    /// </summary>
    public void AskForOwnCode()
    {
        OpenBackstage();
        Backstage.Section = Backstage.Items.FirstOrDefault(i => i.Value == "mot-de-passe")
            ?? new BackstageItemVm("mot-de-passe", "Sécurité du compte",
                Material.Icons.MaterialIconKind.ShieldLockOutline, "ToneOrange");
        Backstage.AskForOwnCode();
    }

    public void CloseBackstage() => BackstageOpen = false;

    // ---------- Mise en veille : après un temps sans activité, l'écran se verrouille ----------
    private DateTime lastActivity = DateTime.UtcNow;
    private bool locked;
    private DispatcherTimer? idleTimer;
    private Action? restoreScrollAfterUnlock;

    /// <summary>Écran de verrouillage, au-dessus de tout le reste quand SCOLIA est en veille.</summary>
    public LockScreenViewModel LockScreen => lockScreen ??= new LockScreenViewModel(this);
    private LockScreenViewModel? lockScreen;

    public bool IsLocked
    {
        get => locked;
        private set
        {
            if (!Set(ref locked, value)) return;
            current?.RefreshGuidance();
            Raise(nameof(ShowLockScreen));
            Raise(nameof(Working));
        }
    }
    public bool ShowLockScreen => locked && IsLoggedIn && !switchingAccount;

    // ---------- Changer de compte depuis l'écran de veille, sans perdre la session verrouillée ----------
    private bool switchingAccount;
    /// <summary>Vrai pendant qu'une autre personne se connecte : la session verrouillée attend derrière, intacte.</summary>
    public bool SwitchingAccount => switchingAccount;

    /// <summary>
    /// « Changer de compte » : la page de connexion s'affiche, la session verrouillée reste ouverte derrière. La page de
    /// connexion propose d'y revenir ; une nouvelle connexion réussie la ferme.
    /// </summary>
    public void BeginAccountSwitch()
    {
        if (!IsLoggedIn || switchingAccount) return;
        switchingAccount = true;
        if (string.IsNullOrWhiteSpace(Login.SchoolName)) Login.SchoolName = session!.SchoolName;
        Login.OfferResume(session!.DisplayName, session.UserName);
        RaiseLogin();
        Raise(nameof(ShowLockScreen));
        Raise(nameof(SwitchingAccount));
    }

    /// <summary>Retour à l'écran de veille : la session verrouillée reprend, le code est demandé comme avant.</summary>
    public void ReturnToLockedSession()
    {
        if (!switchingAccount) return;
        switchingAccount = false;
        Login.OfferResume(null, null);
        LockScreen.Shown(byRequest: true);
        IsLocked = true;
        RaiseLogin();
        Raise(nameof(ShowLockScreen));
        Raise(nameof(SwitchingAccount));
    }

    /// <summary>Un toucher, un clic ou une frappe : le compte à rebours de la mise en veille repart.</summary>
    public void NoteActivity()
    {
        if (locked || Platform.IsInForeground?.Invoke() == false) return;
        awaitingResumeInteraction = false;
        lastActivity = DateTime.UtcNow;
    }

    /// <summary>
    /// Vérifie le délai : appelée toutes les dix secondes et au retour de l'arrière-plan, pour que le temps passé hors de
    /// SCOLIA compte aussi.
    /// </summary>
    public void CheckIdle(DateTime? now = null)
    {
        if (locked || (!IsLoggedIn && SharedSchool?.SignedIn != true) || Opening || Prefs.LockMinutes <= 0) return;
        if ((now ?? DateTime.UtcNow) - lastActivity < TimeSpan.FromMinutes(Prefs.LockMinutes)) return;
        if (IsLoggedIn) LockNow(byRequest: false);
        else if (HasSharedSchool) CloseSharedSchool();
    }

    /// <summary>Met SCOLIA en veille tout de suite : la session reste ouverte, l'écran est caché.</summary>
    public void LockNow(bool byRequest = true)
    {
        if (!IsLoggedIn || IsLocked) return;
        restoreScrollAfterUnlock = KeepScrollPosition?.Invoke();
        Banner = null;
        LockScreen.Shown(byRequest);
        IsLocked = true;
        if (Dialog is SearchViewModel) CloseDialog();
        CloseHeaderFinder();
        CloseSharedSchool();
    }

    /// <summary>Code ou empreinte vérifiés : retour exact là où la personne était.</summary>
    public void Unlock()
    {
        lastActivity = DateTime.UtcNow;
        IsLocked = false;
        var restore = restoreScrollAfterUnlock;
        restoreScrollAfterUnlock = null;
        restore?.Invoke();
    }

    private void StartIdleWatch()
    {
        if (idleTimer is not null || Avalonia.Application.Current is null) return;
        idleTimer = new DispatcherTimer(TimeSpan.FromSeconds(10), DispatcherPriority.Background, (_, _) => CheckIdle());
        idleTimer.Start();
        Platform.AppResumed += CheckIdleOnResume;
    }

    private void CheckIdleOnResume()
    {
        // Android reprend sur le thread de l'interface. Vérifier le délai avant le prochain geste.
        if (Dispatcher.UIThread.CheckAccess()) Resume();
        else Dispatcher.UIThread.Post(Resume, DispatcherPriority.Input);

        void Resume()
        {
            // La synchronisation continue, mais elle ne déplace pas la page que l'utilisateur retrouve.
            awaitingResumeInteraction = Platform.IsMobile && IsLoggedIn;
            CheckIdle();
        }
    }

    // ---------- Bannière en haut de l'écran : encaissement ou sauvegarde faits sur un autre poste ----------
    private AppAlert? banner;
    private int bannerToken;

    /// <summary>Alerte affichée en haut de l'écran ; elle disparaît seule après quelques secondes.</summary>
    public AppAlert? Banner
    {
        get => banner;
        private set
        {
            if (!Set(ref banner, value)) return;
            Raise(nameof(HasBanner));
            Raise(nameof(BannerBrush));
        }
    }
    public bool HasBanner => banner is not null;
    public Avalonia.Media.IBrush? BannerBrush => banner is null ? null : ThemeBrush.Get(banner.Tone);
    public static readonly TimeSpan BannerTime = TimeSpan.FromSeconds(6);

    /// <summary>
    /// Montre l'alerte : bannière dans SCOLIA, et notification du téléphone quand SCOLIA est en arrière-plan,
    /// pour qu'elle apparaisse aussi en haut de l'écran d'accueil du téléphone.
    /// </summary>
    public void ShowAlert(AppAlert alert)
    {
        if (Platform.IsInForeground?.Invoke() == false) Platform.ShowSystemNotification?.Invoke(alert);
        // En veille, rien n'apparaît sur l'écran verrouillé : le contenu de l'alerte reste privé.
        if (locked) return;
        var token = ++bannerToken;
        Banner = null;
        Banner = alert;
        Sounds.Play(Prefs, SoundKind.Notification);
        Platform.Haptic?.Invoke(HapticKind.Tap);
        if (Avalonia.Application.Current is null) return;
        DispatcherTimer.RunOnce(() => { if (token == bannerToken) Banner = null; }, BannerTime);
    }

    public RelayCommand DismissBanner => dismissBanner ??= new RelayCommand(() => { bannerToken++; Banner = null; });
    private RelayCommand? dismissBanner;

    /// <summary>Toucher la bannière ouvre ce dont elle parle : le journal des reçus ou les sauvegardes.</summary>
    public AsyncCommand OpenBanner => openBanner ??= new AsyncCommand(async () =>
    {
        var alert = banner;
        bannerToken++;
        Banner = null;
        if (alert is null || !IsLoggedIn || HasDialog) return;
        if (alert.Kind == AlertKind.DailyReport)
        {
            var day = alert.Data ?? DateTime.Today.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
            if (Can(Perm.ReportsRead)) await Run(() => Download($"api/rapports/journalier?date={day}", $"rapport-journalier-{day}.pdf"));
            return;
        }
        if (alert.Kind == AlertKind.Backup && Can(Perm.BackupManage)) await Run(() => Open(() => new DataPage(this)));
        else if (alert.Kind != AlertKind.Backup && Can(Perm.PaymentsRead)) await Run(() => Open(() => new ReceiptsPage(this)));
    });
    private AsyncCommand? openBanner;

    /// <summary>Message discret, effacé après quelques secondes.</summary>
    public void Notify(string text, SoundKind sound = SoundKind.Notification)
    {
        text = Vocabulary.Adapt(text);
        Sounds.Play(Prefs, sound);
        // Le même message relancé se réaffiche et repart pour quatre secondes : un second clic ne paraît pas ignoré.
        var token = ++noticeToken;
        if (Notice == text) Notice = null;
        Notice = text;
        DispatcherTimer.RunOnce(() => { if (noticeToken == token) Notice = null; }, TimeSpan.FromSeconds(4));
    }

    private int noticeToken;

    public void SetStatus(string text) => Status = text;

    public void SelectTab(RibbonTabVm tab)
    {
        if (tab.Id == "fichier")
        {
            OpenBackstage();
            return;
        }
        BackstageOpen = false;
        SelectedTab = tab;
    }

    internal Func<string, byte[], Func<bool>, CancellationToken, Task<string?>>? SaveWorkbookHandler { get; set; }

    internal async Task<bool> SaveRegistryAsync(bool includePayments, string? promotionId = null, DateOnly? enrolledMonth = null)
    {
        var account = session;
        var store = api.Offline;
        var generation = store?.ReadGeneration;
        bool IsCurrent() => ReferenceEquals(session, account) && ReferenceEquals(api.Offline, store)
            && store?.ReadGeneration == generation && IsLoggedIn && !locked;
        var query = ScoliaClient.Query(("version", includePayments ? 2 : 1), ("promotionId", promotionId), ("inscritMois", enrolledMonth));
        var data = await api.DownloadAsync("api/apprenants/registre.xlsx" + query);
        if (!IsCurrent()) return false;
        if (includePayments) RegistryWorkbook.RequirePaymentSheets(data);
        var fileName = includePayments ? "registre-apprenants-scolia.xlsx" : "registre-apprenants-sans-paiements.xlsx";
        var saved = await SaveWorkbookAsync(fileName, data, IsCurrent, CancellationToken.None);
        if (saved is not null) Notify($"Classeur enregistré : {saved}");
        return saved is not null;
    }

    private Task<string?> SaveWorkbookAsync(byte[] data, Func<bool> isCurrent, CancellationToken cancellationToken) =>
        SaveWorkbookAsync("registre-apprenants-scolia.xlsx", data, isCurrent, cancellationToken);

    private Task<string?> SaveWorkbookAsync(string fileName, byte[] data, Func<bool> isCurrent, CancellationToken cancellationToken) =>
        SaveWorkbookHandler is { } handler
            ? handler(fileName, data, isCurrent, cancellationToken)
            : throw new IOException("Le sélecteur d’enregistrement est indisponible sur cet appareil.");

    /// <summary>Télécharge un document servi par l'API, l'enregistre et l'ouvre.</summary>
    public async Task Download(string apiPath, string fileName)
    {
        var account = session;
        var store = api.Offline;
        var generation = store?.ReadGeneration;
        var data = await api.DownloadAsync(apiPath);
        if (!ReferenceEquals(session, account) || !ReferenceEquals(api.Offline, store) || store?.ReadGeneration != generation) return;
        var path = Files.Save(data, fileName);
        Notify($"Document enregistré : {path}");
        Files.Open(path);
    }

    /// <summary>Reconstruit le ruban selon la session, la page et les préférences.</summary>
    public void RebuildRibbon(bool rebuildNavigation = true)
    {
        var keep = SelectedTab?.Id ?? "accueil";
        Tabs.Clear();
        foreach (var tab in RibbonCatalog.Build(this)) Tabs.Add(tab);
        SelectedTab = Tabs.FirstOrDefault(t => t.Id == keep) ?? Tabs.FirstOrDefault(t => t.Id == "accueil");
        Raise(nameof(SelectedGroups));
        RebuildShortcuts();
        // La barre latérale suit le rôle et le thème (ses couleurs sont lues au moment de la construction).
        if (rebuildNavigation)
        {
            phoneTabPages.Clear();
            var expandedTitle = Navigation.FirstOrDefault(g => g.HasTitle && g.IsExpanded)?.Title;
            Navigation = IsLoggedIn ? Sidebar.Build(this) : [];
            if (expandedTitle is not null)
            {
                var active = Navigation.FirstOrDefault(g => g.Title == expandedTitle);
                if (active is not null) active.IsExpanded = true;
            }
            NavigationBlocks = Sidebar.Blocks(Navigation);
            Raise(nameof(Navigation));
            Raise(nameof(NavigationBlocks));
            RebuildPhoneTabs();
        }
        else RebuildPhoneTools();
        MarkNavigation();
    }

    /// <summary>Navigation principale, à gauche : un écran par ligne, rangés par métier.</summary>
    public IReadOnlyList<NavGroupVm> Navigation { get; private set; } = [];
    public IReadOnlyList<NavBlockVm> NavigationBlocks { get; private set; } = [];

    /// <summary>Un seul accordéon ouvert, qu'il appartienne au menu ou au ruban mobile.</summary>
    public void CollapseGroups()
    {
        foreach (var group in Navigation)
            if (group.HasTitle) group.IsExpanded = false;
        foreach (var group in PhoneTools)
            group.IsExpanded = false;
    }

    public void ToggleNavGroup(NavGroupVm selected)
    {
        var wasOpen = selected.IsExpanded;
        CollapseGroups();
        if (!wasOpen) selected.IsExpanded = true;
    }

    public void TogglePhoneToolGroup(PhoneToolGroupVm selected)
    {
        var wasOpen = selected.IsExpanded;
        CollapseGroups();
        if (!wasOpen) selected.IsExpanded = true;
    }

    /// <summary>Surligne l'entrée de la barre latérale qui correspond à l'écran affiché.</summary>
    private void MarkNavigation()
    {
        // Une fiche de détail appartient à sa liste : la fiche apprenant éclaire « Apprenants », le reçu « Journal des reçus ».
        var type = Current switch
        {
            StudentDetailPage => typeof(StudentsPage),
            ReceiptDetailPage => typeof(ReceiptsPage),
            NetworkHubPage => typeof(ConnectivityPage),
            ClientAccessPage => typeof(ConnectivityPage),
            _ => Current?.GetType(),
        };
        NavItemVm? match = null;
        foreach (var group in Navigation)
            foreach (var item in group.Items)
            {
                item.IsSelected = item.PageType == type;
                if (item.IsSelected) match = item;
            }
        // L'icône de la page reprend celle de son outil dans le volet latéral, avec la même couleur.
        CurrentIcon = match?.Icon ?? Current?.FeatureGlyph ?? Material.Icons.MaterialIconKind.FileDocument;
        CurrentIconBrush = match?.Brush ?? ThemeBrush.Get("ToneNeutral");
        Raise(nameof(CurrentIcon));
        Raise(nameof(CurrentIconBrush));
        Raise(nameof(PhoneMenuSelected));
    }

    /// <summary>Icône de couleur affichée devant le titre de la page, comme dans les Réglages de macOS.</summary>
    public Material.Icons.MaterialIconKind CurrentIcon { get; private set; } = Material.Icons.MaterialIconKind.Home;
    public Avalonia.Media.IBrush CurrentIconBrush { get; private set; } = Avalonia.Media.Brushes.Gray;

    private bool narrow;
    private bool narrowSidebarOpen;

    /// <summary>
    /// Fenêtre étroite : le volet se replie seul pour laisser la place à la page, puis revient quand la fenêtre s'élargit.
    /// Il s'ouvre au besoin avec le bouton du volet et se referme dès qu'on choisit une page.
    /// </summary>
    public bool Narrow
    {
        get => narrow;
        set
        {
            if (narrow == value) return;
            narrow = value;
            narrowSidebarOpen = false;
            Raise();
            Raise(nameof(SidebarShown));
        }
    }

    private bool phone;

    /// <summary>Écran de téléphone : barre d'état masquée, fenêtres à la largeur de l'écran, blocs rangés l'un sous l'autre.</summary>
    public bool Phone
    {
        get => phone;
        set
        {
            if (!Set(ref phone, value)) return;
            Raise(nameof(SidebarShown));
            Raise(nameof(FullScreenDialog));
            Raise(nameof(CenteredDialog));
            Raise(nameof(CenteredDialogContent));
            Raise(nameof(FullScreenDialogContent));
            Raise(nameof(ShowStatusBar));
            Raise(nameof(PageScroll));
            Raise(nameof(DesktopPage));
            Raise(nameof(PhonePage));
            Raise(nameof(ShowPhoneThemeToggle));
            Current?.PhoneChanged();
        }
    }

    /// <summary>Page montrée dans la fenêtre de l'ordinateur : aucune sur le téléphone, qui a son propre cadre.</summary>
    public PageViewModel? DesktopPage => phone ? null : current;

    /// <summary>Page montrée dans le cadre du téléphone : chaque vue y est construite dans sa forme de téléphone.</summary>
    public PageViewModel? PhonePage => phone ? current : null;

    /// <summary>Onglets du bas de l'écran du téléphone : l'accueil et les outils du quotidien permis par le rôle.</summary>
    public IReadOnlyList<NavItemVm> PhoneTabs { get; private set; } = [];

    private static readonly Type[] PhoneTabOrder =
        [typeof(StartPage), typeof(HomePage), typeof(PromoterDashboardPage), typeof(LeadershipHomePage), typeof(TeacherHomePage), typeof(TeacherCurriculumPage), typeof(StudentResultsPage), typeof(ParentPortalPage), typeof(StudentsPage), typeof(ReceiptsPage),
            typeof(MonthlyPage), typeof(DebtorsPage), typeof(CashPage), typeof(MarksPage)];

    private void RebuildPhoneTabs()
    {
        var items = Navigation.SelectMany(g => g.Items).ToList();
        var nativeMobile = Platform.IsMobile || Preferences.MobileLayout;
        var limit = phoneWidth >= 600 ? (nativeMobile ? 5 : 6) : (nativeMobile ? 3 : 4);
        PhoneTabs = PhoneTabOrder.Where(t => !nativeMobile || t != typeof(StartPage))
            .Select(t => items.FirstOrDefault(i => i.PageType == t)).OfType<NavItemVm>().Take(limit).ToList();
        Raise(nameof(PhoneTabs));
        Raise(nameof(ShowPhoneThemeToggle));
        RebuildPhoneTools();
    }

    private double phoneWidth;

    /// <summary>
    /// Largeur de l'écran mobile, en points. Une tablette en largeur a un volet de navigation à gauche, comme l'iPad ;
    /// un téléphone, ou une tablette en hauteur, garde les onglets du bas, plus nombreux sur une tablette.
    /// </summary>
    public double PhoneWidth
    {
        get => phoneWidth;
        set
        {
            if (Math.Abs(phoneWidth - value) < 0.5) return;
            var tabs = phoneWidth >= 600;
            var rail = PhoneRail;
            phoneWidth = value;
            if (tabs != phoneWidth >= 600) RebuildPhoneTabs();
            if (rail != PhoneRail)
            {
                Raise(nameof(PhoneRail));
                Raise(nameof(PhoneBottomTabs));
            }
        }
    }

    /// <summary>Tablette en largeur : la navigation passe dans un volet à gauche, toujours visible.</summary>
    public bool PhoneRail => phoneWidth >= 900;
    public bool PhoneBottomTabs => !PhoneRail;

    /// <summary>
    /// Commandes du téléphone qui ne sont pas des pages : créations, exports, sauvegardes et contrôles, rangées par métier.
    /// Ce qui ne sert qu'à l'ordinateur en est exclu : fenêtre, zoom, ruban, info-bulles et quadrillage.
    /// </summary>
    public IReadOnlyList<PhoneToolGroupVm> PhoneTools { get; private set; } = [];
    public IReadOnlyList<PhoneToolBlockVm> PhoneToolBlocks { get; private set; } = [];
    /// <summary>Une seule liste de blocs métier sur téléphone, pages et actions réunies.</summary>
    public IReadOnlyList<PhoneMenuBlockVm> PhoneMenuBlocks { get; private set; } = [];

    private static readonly HashSet<string> DesktopOnly = new(StringComparer.Ordinal)
    {
        "Rechercher", "Actualiser", "Imprimer", "Plein écran", "Barre d'état", "Quadrillage", "Info-bulles", "Barre latérale",
        "Réduire le ruban", "Zoom arrière", "Zoom avant", "Zoom 100 %", "Densité compacte", "Animations",
        // Le réglage complet est accessible dans Paramètres ; ne pas dupliquer le même écran dans Affichage.
        "Préférences",
        // Toutes ces commandes sont déjà dans Paramètres de l'établissement ou
        // concernent exclusivement un ordinateur : ne pas les dupliquer sur mobile.
        "Mode sombre", "Taille du texte",
        // Ces préférences sont déjà accessibles dans Configuration.
        "Thème", "Couleurs", "Couleur d'accent", "Thème et couleurs",
        "Police et taille du texte", "Texte et polices", "Police",
        "Taille de police", "Sons",
        // La destination Rapports figure déjà dans la navigation du même menu.
        "Rapports et exports",
    };

    // Un menu mobile est classé par finalité, non par l'onglet du ruban Windows.
    // Une même action est conservée une seule fois par RebuildPhoneTools.
    public static string CanonicalPhoneGroup(string label, string originalTab, string ribbonGroup = "")
    {
        var name = label.Trim();
        if (name is "Thème" or "Couleurs" or "Couleur d'accent" or "Thème et couleurs"
            or "Police et taille du texte" or "Texte et polices" or "Police"
            or "Taille de police" or "Animations et fluidité" or "Sons"
            or "Apparence" or "Préférences")
            return "Paramètres";

        if (name is "Nouvelle promotion" or "Nouvelle année" or "Importer automatiquement les cours" or "Configuration de l’établissement")
            return "Établissement";

        if (name is "À propos" or "Info sur l'application" or "Aide" or "Aide et gestes" or "Documentation"
            or "Guide utilisateur" or "Raccourcis clavier")
            return "Aide";

        // Les comptes de connexion se règlent avec l'établissement ; les membres du personnel ont leur propre groupe.
        if (name is "Gestion des utilisateurs" or "Gestion des comptes"
            or "Permissions" or "Nouvel utilisateur")
            return "Comptes et droits";
        if (name is "Nouveau membre" or "Pointage")
            return "Personnel";
        if (name == "Inventaire du matériel") return "Ressources et stocks";
        if (name == "Mon emploi du temps") return "Espace enseignant";

        if (name is "Nouvelle inscription" or "Modifier" or "Liste des apprenants" or "Liste des élèves" or "Liste des étudiants")
            return "Secrétariat";
        if (name is "Nouveau cours" or "Nouvelle évaluation") return "Scolarité";
        if (name == "Nouvel incident") return "Vie scolaire";
        if (name is "Nouvelle dépense" or "Arrêter la caisse") return "Caisse et dépenses";
        if (name is "Annuler le reçu" or "Vérifier en ligne" or "Encaisser" or "Encaissement par lot"
            or "Journal des reçus" or "Reçus (Excel)" or "Reçus (PDF)") return "Encaissements";
        if (name is "Relevé de compte" or "Situation (PDF)" or "Débiteurs (Excel)" or "Débiteurs (PDF)"
            or "Recouvrement" or "Suivi mensuel" or "Prises en charge") return "Suivi des frais";
        if (name is "Apprenants (Excel)" or "Élèves (Excel)" or "Étudiants (Excel)") return "Secrétariat";
        if (ribbonGroup == "Enseignants et cours") return "Enseignants et cours";
        if (ribbonGroup == "Préparation" && originalTab == "Délibérations") return "Préparation des délibérations";
        if (ribbonGroup is "Encodage" or "Jury") return "Cotes et bulletins";
        if (ribbonGroup == "Vie de classe") return "Vie scolaire";
        if (originalTab == "Finances") return ribbonGroup switch
        {
            "Encaissement" => "Encaissements",
            "Suivi" => "Suivi des frais",
            "Caisse" => "Caisse et dépenses",
            _ => "Encaissements"
        };

        // Un seul groupe par finalité, comme dans le volet : regarder les chiffres (Pilotage),
        // protéger les données (Données : sauvegardes, contrôle et effacement).
        if (ribbonGroup is "Exports rapides" or "Pilotage") return "Pilotage";
        if (ribbonGroup is "Sauvegardes" or "Contrôle" or "Effacement") return "Données";

        return originalTab switch
        {
            "Apprenant" or "Élève" or "Étudiant" => "Secrétariat",
            "Reçu" => "Encaissements",
            "Affichage" => "Paramètres",
            "Administration" => "Personnel",
            "Mon espace" => "Espace enseignant",
            "Délibérations" => "Cotes et bulletins",
            _ => originalTab
        };
    }

    internal static string PhoneNavigationKey(string label) => label.Trim() switch
    {
        "Journal des reçus" => "Paiements",
        "Délibération" or "Délibération de fin d'année" => "Délibération et bulletins",
        "Mes cours et cotes" => "Encodage des cotes",
        "Liste des apprenants" => "Apprenants",
        "Liste des élèves" => "Élèves",
        "Liste des étudiants" => "Étudiants",
        _ => label.Trim(),
    };

    private void RebuildPhoneTools()
    {
        var pages = Navigation.SelectMany(g => g.Items).Select(i => PhoneNavigationKey(i.Label)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var expandedTitle = PhoneTools.FirstOrDefault(g => g.IsExpanded)?.Title;
        var groups = new List<PhoneToolGroupVm>();
        // Attribution canonique : une fonction n'appartient qu'à un seul groupe,
        // même si les rubans de bureau la proposent dans plusieurs onglets.
        var usedCommands = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var entries = Tabs.Where(t => t.Id is not ("fichier" or "accueil"))
            .SelectMany(tab => tab.Groups.SelectMany(g => g.Commands
                .Select(command => (Tab: tab, Group: g, Command: command))))
            .Where(x => !DesktopOnly.Contains(x.Command.Label) && !pages.Contains(PhoneNavigationKey(x.Command.Label)))
            .Select(x => (x.Tab, x.Group, Command: x.Command.Label == "Raccourcis clavier"
                ? new RibbonCommandVm("Aide et gestes", Material.Icons.MaterialIconKind.GestureTap, string.Empty, x.Command.Command, false, "ToneBlue")
                : x.Command))
            .GroupBy(x => CanonicalPhoneGroup(x.Command.Label, x.Tab.Title, x.Group.Title),
                StringComparer.Ordinal)
            .ToList();
        foreach (var entry in entries)
        {
            var commands = entry.Select(x => x.Command)
                .Where(c => usedCommands.Add(c.Label.Trim()))
                .ToList();
            if (commands.Count > 0)
            {
                var group = new PhoneToolGroupVm(entry.Key, commands, TogglePhoneToolGroup)
                {
                    IsExpanded = expandedTitle == entry.Key &&
                        !Navigation.Any(g => g.HasTitle && g.IsExpanded)
                };
                groups.Add(group);
            }
        }
        PhoneTools = groups;
        PhoneToolBlocks = PhoneToolBlockVm.Organize(groups);
        PhoneMenuBlocks = PhoneMenuBlockVm.Build(Navigation, PhoneTools, OpenPhoneMenuBlock);
        // Recomposition des droits : aucun ancien sous-menu ni ancienne commande ne survit.
        ReturnToPhoneMenuRoot();
        Raise(nameof(PhoneTools));
        Raise(nameof(PhoneToolBlocks));
        Raise(nameof(PhoneMenuBlocks));
    }

    private PhoneMenuBlockVm? activePhoneMenuBlock;
    public PhoneMenuBlockVm? ActivePhoneMenuBlock
    {
        get => activePhoneMenuBlock;
        private set
        {
            if (Set(ref activePhoneMenuBlock, value)) Raise(nameof(PhoneMenuAtRoot));
        }
    }
    public bool PhoneMenuAtRoot => ActivePhoneMenuBlock is null;

    public void OpenPhoneMenuBlock(string title)
    {
        if (!PhoneMenuOpen || IsLocked || PhoneMenuBlocks.FirstOrDefault(b => b.Title == title) is not { } block) return;
        SettingsSearch.Reset();
        CollapseGroups();
        ActivePhoneMenuBlock = block;
        // Une catégorie n'ayant qu'une rubrique montre d'emblée ses outils.
        if (block.NavigationGroups.Count + block.ToolGroups.Count == 1)
        {
            if (block.NavigationGroups.Count == 1) block.NavigationGroups[0].IsExpanded = true;
            if (block.ToolGroups.Count == 1) block.ToolGroups[0].IsExpanded = true;
        }
    }

    public bool ReturnToPhoneMenuRoot()
    {
        if (PhoneMenuAtRoot) return false;
        CollapseGroups();
        ActivePhoneMenuBlock = null;
        return true;
    }

    public bool TryBackPhoneMenu()
    {
        if (!PhoneMenuOpen) return false;
        if (SettingsSearch.IsOpen) SettingsSearch.Reset();
        else if (!ReturnToPhoneMenuRoot()) PhoneMenuOpen = false;
        return true;
    }

    private bool phoneMenuOpen;

    /// <summary>Menu du téléphone : tous les outils, rangés par métier, en plein écran.</summary>
    public bool PhoneMenuOpen
    {
        get => phoneMenuOpen;
        set
        {
            if (!Set(ref phoneMenuOpen, value)) return;
            if (!value)
            {
                ReturnToPhoneMenuRoot();
                CollapseGroups();
                SettingsSearch.Reset();
            }
            Raise(nameof(PhoneMenuSelected));
            HeaderSearch.MenuChanged();
        }
    }

    /// <summary>L'onglet « Menu » est éclairé quand le menu est ouvert, ou quand la page n'a pas d'onglet à elle.</summary>
    public bool PhoneMenuSelected => phoneMenuOpen || (current is not null && !PhoneTabs.Any(t => t.IsSelected));

    public void TogglePhoneMenu()
    {
        Sheet = null;
        if (PhoneMenuOpen && ReturnToPhoneMenuRoot()) return;
        PhoneMenuOpen = !PhoneMenuOpen;
    }

    private SheetVm? sheet;

    /// <summary>Feuille d'actions ouverte en bas de l'écran du téléphone, ou null.</summary>
    public SheetVm? Sheet { get => sheet; private set { if (Set(ref sheet, value)) Raise(nameof(HasSheet)); } }
    public bool HasSheet => sheet is not null;

    public void CloseSheet() => Sheet = null;

    /// <summary>Ouvre une feuille d'actions ; chaque action referme la feuille avant de s'exécuter.</summary>
    public void ShowSheet(string title, string subtitle, IEnumerable<(string Label, Material.Icons.MaterialIconKind Icon, System.Windows.Input.ICommand Command, bool Danger, bool Emphasis)> items)
    {
        var list = items.Select(i => new SheetItemVm(i.Label, i.Icon, new RelayCommand(() =>
        {
            Sheet = null;
            if (i.Command.CanExecute(null)) i.Command.Execute(null);
        }), i.Danger, i.Emphasis)).ToList();
        if (list.Count == 0) return;
        Sheet = new SheetVm(title, subtitle, list);
    }

    /// <summary>
    /// Feuille de choix : une ligne par valeur, la valeur en cours cochée. Toucher une ligne l'applique tout de suite
    /// et referme la feuille.
    /// </summary>
    public void ShowChoiceSheet(string title, string subtitle, IEnumerable<SheetChoice> choices)
    {
        var list = choices.Select(c => new SheetItemVm(c.Label, c.Icon, new RelayCommand(() =>
        {
            Sheet = null;
            c.Choose();
        }), isChecked: c.IsChecked, detail: c.Detail, brush: c.Brush)).ToList();
        if (list.Count > 0) Sheet = new SheetVm(title, subtitle, list);
    }

    /// <summary>Thème du téléphone : système, clair ou sombre.</summary>
    public void ShowThemeSheet()
    {
        PhoneMenuOpen = false;
        Material.Icons.MaterialIconKind IconOf(string key) => key switch
        {
            "light" => Material.Icons.MaterialIconKind.WeatherSunny,
            "dark" => Material.Icons.MaterialIconKind.WeatherNight,
            _ => Material.Icons.MaterialIconKind.ThemeLightDark,
        };
        string? DetailOf(string key) => key switch
        {
            "system" => "Suit le réglage clair ou sombre de l'appareil.",
            "light" => "Fond blanc, idéal en journée.",
            _ => "Fond sombre, reposant le soir et plus économe.",
        };
        ShowChoiceSheet("Thème", "Choisissez l'apparence de SCOLIA sur cet appareil.",
            Preferences.Themes.Select(t => new SheetChoice(t.Label, IconOf(t.Value), Prefs.Theme == t.Value, () => Prefs.Theme = t.Value, DetailOf(t.Value))));
    }

    /// <summary>Couleur d'accent : boutons, sélection et liens.</summary>
    public void ShowAccentSheet()
    {
        PhoneMenuOpen = false;
        ShowChoiceSheet("Couleur d'accent", "Couleur des boutons, de la sélection et des liens.",
            Preferences.AccentSwatches.Select(a => new SheetChoice(a.Label, Material.Icons.MaterialIconKind.Circle, Prefs.Accent == a.Key,
                () => Prefs.Accent = a.Key, Brush: new Avalonia.Media.SolidColorBrush(a.Color))));
    }

    /// <summary>Police et taille du texte, avec un aperçu qui change en direct.</summary>
    public void ShowTextSettings()
    {
        PhoneMenuOpen = false;
        Sheet = null;
        Dialog = new TextSettingsViewModel(this);
    }

    /// <summary>Feuille des actions de la page affichée, depuis le bouton « … » de la barre du téléphone.</summary>
    public void ShowPageSheet()
    {
        if (current is not { } page) return;
        // Les actions d'un élément sont sur le « … » de sa carte : la feuille de la page ne garde que les siennes.
        ShowSheet(page.Heading, page.Subtitle, page.HeaderActions.Where(a => !a.Row).Select(a => (a.Label, a.Icon, a.Command, a.Danger, a.IsPrimary)));
    }

    /// <summary>
    /// Les pages bureautiques defilent dans leurs tableaux. La preparation des cartes,
    /// avec ses filtres et son panneau d'impression, peut toutefois depasser une petite
    /// fenetre Windows : permettre son defilement sans toucher aux autres rubriques.
    /// </summary>
    public Avalonia.Controls.Primitives.ScrollBarVisibility PageScroll =>
        phone || Current is CardsPage or GuidedUsePage
            ? Avalonia.Controls.Primitives.ScrollBarVisibility.Auto
            : Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled;

    /// <summary>La barre d'état suit la préférence, sauf sur un téléphone où la place manque.</summary>
    public bool ShowStatusBar => Prefs.StatusBar && !phone;

    /// <summary>Volet affiché : le choix enregistré en fenêtre large, une ouverture passagère en fenêtre étroite.</summary>
    public bool SidebarShown => IsStartPage && !Phone || (narrow ? narrowSidebarOpen : Prefs.Sidebar);

    public void ToggleSidebar()
    {
        // Sur Démarrer, le volet contient les seules commandes : il reste accessible.
        if (IsStartPage && !Phone) return;
        if (narrow)
        {
            narrowSidebarOpen = !narrowSidebarOpen;
            Raise(nameof(SidebarShown));
        }
        else Prefs.Sidebar = !Prefs.Sidebar;
    }

    /// <summary>Affiche le volet, par exemple depuis « Afficher tous les outils » de l'accueil.</summary>
    public void ShowSidebar()
    {
        // Sur le mobile, tous les outils sont dans le menu plein écran.
        if (phone) PhoneMenuOpen = true;
        else if (!SidebarShown) ToggleSidebar();
    }

    /// <summary>Commandes ayant un raccourci, dans l'ordre affiché par la boîte des raccourcis.</summary>
    public IReadOnlyList<RibbonCommandVm> ShortcutCommands { get; private set; } = [];

    private readonly Dictionary<KeyGesture, RibbonCommandVm> shortcuts = [];

    /// <summary>Un raccourci suit les commandes visibles : l'onglet contextuel, plus récent, passe avant le ruban général.</summary>
    private void RebuildShortcuts()
    {
        shortcuts.Clear();
        foreach (var command in Tabs.SelectMany(t => t.Groups).SelectMany(g => g.Commands))
            if (command.Gesture is { } gesture) shortcuts[gesture] = command;
        ShortcutCommands = shortcuts.Values.OrderBy(c => c.ShortcutText, StringComparer.Ordinal).ToList();
    }

    /// <summary>Lance la commande liée à ce raccourci, si elle est disponible. Une boîte de dialogue ouverte bloque les raccourcis.</summary>
    public bool RunShortcut(Key key, KeyModifiers modifiers)
    {
        if (!IsLoggedIn || HasDialog || BackstageOpen) return false;
        if (!shortcuts.TryGetValue(new KeyGesture(key, modifiers), out var command) || !command.Command.CanExecute(null)) return false;
        command.Command.Execute(null);
        return true;
    }

    private bool loggingOut;

    /// <summary>
    /// Déconnexion individuelle, même lorsque le réseau a disparu ou que le
    /// serveur a déjà invalidé la session. L'autorisation QR de l'appareil
    /// reste intacte : seul le compte courant est fermé.
    /// </summary>
    public async Task LogoutAsync()
    {
        if (!IsLoggedIn || loggingOut) return;
        loggingOut = true;
        try
        {
            // Arrêter la reconnexion silencieuse AVANT d'invalider le cookie.
            Sync.Stop();
            Sync.Forget();
            try
            {
                // Une coupure Wi-Fi ou VPN ne doit pas figer le bouton Android.
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                await api.LogoutAsync(timeout.Token);
            }
            catch (Exception ex) when (ex is ApiException or OfflineException or OfflineQueuedException
                or HttpRequestException or TaskCanceledException or IOException
                or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException
                or InvalidOperationException)
            {
                System.Diagnostics.Trace.WriteLine($"SCOLIA : déconnexion distante indisponible ({ex.GetType().Name}). Session locale fermée.");
            }
        }
        finally
        {
            // Ne jamais retirer DevicePairingStore : il identifie le poste, pas
            // l'utilisateur. Un nouvel identifiant et mot de passe restent exigés.
            try { CloseLocalSession(); }
            finally { loggingOut = false; }
        }
    }

    /// <summary>Ferme la session sur cet appareil : pages, onglets, direct et verrou. Le serveur n'est pas prévenu.</summary>
    private void CloseLocalSession()
    {
        switchingAccount = false;
        Login.OfferResume(null, null);
        Raise(nameof(SwitchingAccount));
        Sync.Stop();
        Sync.Forget();
        try { centralSyncCancellation?.Cancel(); }
        catch (ObjectDisposedException) { }
        // Déconnexion locale : bloquer D1 et effacer le cookie persistant de
        // CET utilisateur atomiquement. Ne pas dépendre de store.User : une
        // authentification du compte suivant peut déjà avoir commencé.
        // Les données et opérations hors ligne restent accessibles après
        // une nouvelle authentification avec le secret du compte.
        try
        {
            if (session is { } leaving && api.Offline is { } store)
                store.SuspendBackgroundAccessFor(leaving.UserName);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            System.Diagnostics.Trace.WriteLine(
                $"SCOLIA central : arrêt de fond non persisté ({exception.GetType().Name}).");
        }
        restoreScrollAfterUnlock = null;
        session = null;
        IsLocked = false;
        if (HasDialog) CloseDialog();
        Tabs.Clear();
        ClearHistory();
        Navigation = [];
        NavigationBlocks = [];
        Raise(nameof(Navigation));
        Raise(nameof(NavigationBlocks));
        RebuildPhoneTabs();
        PhoneMenuOpen = false;
        Sheet = null;
        SelectedTab = null;
        Current = null;
        BackstageOpen = false;
        Login.Reset(); // Effacer PIN, codes de secours et états de récupération de la vue précédente.
        RaiseLogin();
        Raise(nameof(SchoolLine));
        Raise(nameof(UserLine));
        Raise(nameof(UserInitials));
        Status = "Session fermée.";
    }

    private void Remember(string label, Func<PageViewModel> create)
    {
        recents.RemoveAll(r => r.Label == label);
        recents.Insert(0, (label, create));
        if (recents.Count > 6) recents.RemoveRange(6, recents.Count - 6);
    }

    private static string Initials(string name)
    {
        var parts = name.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length switch
        {
            0 => "?",
            1 => parts[0][..1].ToUpperInvariant(),
            _ => $"{parts[0][0]}{parts[^1][0]}".ToUpperInvariant(),
        };
    }
}
