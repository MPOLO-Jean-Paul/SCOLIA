using Avalonia;
using Avalonia.Animation;
using Avalonia.Media;
using Material.Icons;
using Material.Icons.Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;
using Avalonia.Input;
using Avalonia.Platform.Storage;
using Scolia.Bureau.Infrastructure;
using Scolia.Bureau.Ribbon;
using Scolia.Bureau.ViewModels;

namespace Scolia.Bureau.Views;

/// <summary>
/// Toute l'interface de SCOLIA : connexion, volet, pages, fenêtres et barre d'état. La même vue sert dans la fenêtre
/// de l'ordinateur et en plein écran sur le téléphone, où elle montre le cadre du téléphone à la place du volet.
/// Elle relie le clavier, le sélecteur de fichiers et le presse-papiers au shell, et adapte la mise en page à la place disponible.
/// </summary>
public partial class MainView : UserControl
{
    /// <summary>Durée du fondu entre deux pages : assez courte pour ne pas ralentir la saisie.</summary>

    /// <summary>Clavier du téléphone : l'écran s'arrête au-dessus de lui et le champ actif reste visible.</summary>
    public KeyboardAvoidance Keyboard { get; }

    private ShellViewModel? subscribedShell;
    private PageViewModel? observedPage;
    private TopLevel? backHost;
    private bool fitActionsQueued;
    private bool fittingWindow;
    private bool resizeQueued;
    private bool themeChanging;
    private CancellationTokenSource? themeFadeCancellation;
    private readonly Func<IReadOnlyList<string>, Task<PickedFile?>> pickFileHandler;
    private readonly Func<string, Task> copyHandler;
    private readonly Func<bool> isTypingHandler;

    public MainView()
    {
        // Même trait doux partout : lissage en niveaux de gris et calage léger, sur Windows comme sur Android.
        Avalonia.Media.TextOptions.SetTextRenderingMode(this, Avalonia.Media.TextRenderingMode.Antialias);
        Avalonia.Media.TextOptions.SetTextHintingMode(this, Avalonia.Media.TextHintingMode.Light);
        pickFileHandler = PickFileAsync;
        copyHandler = CopyAsync;
        isTypingHandler = IsTypingInView;
        InitializeComponent();
        Platform.StartupPhase?.Invoke(DesktopArea is null ? "mobile-desktop-tree-omitted" : "desktop-tree-loaded");
        // Le mode tactile est connu avant le shell et le premier rendu, y compris
        // au démarrage et sur tablette. Il ne dépend pas d'une préférence chargée plus tard.
        Scaler.Classes.Set("phone", Platform.IsMobile || PhoneLayout.Active);
        Keyboard = new KeyboardAvoidance(this, RootContent);
        if (DesktopArea is not null)
            StickyLayout.Track(DesktopStickyBar, PageHost, new Thickness(20, 8, 20, 16), 92);
        // Onde au toucher sur les boutons et les lignes, comme sur Android ; coupée avec les animations.
        TouchFeedback.Attach(this, () => (Shell?.Prefs.Animations ?? true) && Platform.SystemAnimationsEnabled(),
            () => Platform.Haptic?.Invoke(HapticKind.Tap), allButtons: Platform.IsMobile);
        // Toute activité repousse la mise en veille : toucher, clic, molette, frappe.
        AddHandler(PointerPressedEvent, (_, _) => Shell?.NoteActivity(), Avalonia.Interactivity.RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(PointerMovedEvent, (_, e) =>
        {
            if (e.Pointer.Type == PointerType.Touch) Shell?.NoteActivity();
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(PointerReleasedEvent, (_, _) => Shell?.NoteActivity(), Avalonia.Interactivity.RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(PointerWheelChangedEvent, (_, _) => Shell?.NoteActivity(), Avalonia.Interactivity.RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(KeyDownEvent, (_, _) => Shell?.NoteActivity(), Avalonia.Interactivity.RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(TextInputEvent, (_, _) => Shell?.NoteActivity(), Avalonia.Interactivity.RoutingStrategies.Tunnel, handledEventsToo: true);
        SizeChanged += (_, _) => QueueResize();
        if (DesktopArea is not null) DesktopArea.SizeChanged += (_, _) => PlaceCommandMenu();
        AttachedToVisualTree += (_, _) =>
        {
            ShowThemeIcon();
            ReleaseBackHost();
            backHost = TopLevel.GetTopLevel(this);
            if (backHost is not null) backHost.BackRequested += OnBackRequested;
            Platform.AppResumed += OnAppResumed;
            AttachShell();
        };
        DetachedFromVisualTree += (_, _) =>
        {
            themeFadeCancellation?.Cancel();
            Platform.AppResumed -= OnAppResumed;
            ReleaseBackHost();
            ReleaseShell();
        };
        ActualThemeVariantChanged += (_, _) => ShowThemeIcon();
        if (DesktopArea is not null)
        {
            PageBar.SizeChanged += (_, _) => QueueFitPageActions();
            HeaderFinderBar.SizeChanged += (_, _) =>
            {
                if (Shell?.HeaderFinderOpen == true) QueuePlaceHeaderFinder();
            };
            PageHost.AddHandler(PointerReleasedEvent, OnPagePointerReleased, Avalonia.Interactivity.RoutingStrategies.Bubble);
        }
        DataContextChanged += (_, _) => AttachShell();
    }

    private void OnAppResumed()
    {
        if (Platform.IsMobile)
            Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                subscribedShell?.Prefs.RefreshEffectiveAnimations();
                Keyboard.Update(reveal: false);
            }, Avalonia.Threading.DispatcherPriority.Loaded);
    }

    private void ReleaseBackHost()
    {
        if (backHost is not null) backHost.BackRequested -= OnBackRequested;
        backHost = null;
    }

    private void AttachShell()
    {
        themeFadeCancellation?.Cancel();
        ReleaseShell();
        if (Shell is not { } shell) return;
        subscribedShell = shell;
        shell.Prefs.LayoutScaleChanged += OnLayoutScaleChanged;
        shell.Prefs.PropertyChanged += OnPreferencesChanged;
        shell.PropertyChanged += OnShellChanged;
        // Premier affichage : l'écran de lancement est déjà là, son logo s'assemble tout de suite.
        if (shell.ShowStartup) Avalonia.Threading.Dispatcher.UIThread.Post(() => { if (Shell == shell && shell.ShowStartup) PlayIntro(StartupLogo, StartupContent, shell, assemble: !shell.Phone && !Platform.IsMobile); });
        shell.HeaderSearch.PropertyChanged += OnContextSearchChanged;
        shell.HeaderFinderRequested += FocusHeaderFinder;
        shell.PickFileHandler = pickFileHandler;
        shell.SaveWorkbookHandler = SaveWorkbookAsync;
        shell.IsTyping = isTypingHandler;
        shell.CopyHandler = copyHandler;
        WatchPage(shell.Current);
        ApplyPageTransition(shell.Prefs);
        UpdateZoomControls(shell.Prefs);
        FitWindow(Bounds.Size);
        QueueFitPageActions();
    }

    private void ReleaseShell()
    {
        CloseCommandMenu();
        WatchPage(null);
        if (subscribedShell is { } shell)
        {
            shell.Prefs.LayoutScaleChanged -= OnLayoutScaleChanged;
            shell.Prefs.PropertyChanged -= OnPreferencesChanged;
            shell.PropertyChanged -= OnShellChanged;
            shell.HeaderSearch.PropertyChanged -= OnContextSearchChanged;
            shell.HeaderFinderRequested -= FocusHeaderFinder;
            if (shell.PickFileHandler == pickFileHandler) shell.PickFileHandler = null;
            if (shell.SaveWorkbookHandler == SaveWorkbookAsync) shell.SaveWorkbookHandler = null;
            if (shell.IsTyping == isTypingHandler) shell.IsTyping = null;
            if (shell.CopyHandler == copyHandler) shell.CopyHandler = null;
        }
        subscribedShell = null;
    }

    private void WatchPage(PageViewModel? page)
    {
        if (observedPage is not null)
        {
            observedPage.Actions.CollectionChanged -= OnActionsChanged;
            observedPage.PropertyChanged -= OnPageTextChanged;
        }
        observedPage = page;
        if (page is null) return;
        page.Actions.CollectionChanged += OnActionsChanged;
        page.PropertyChanged += OnPageTextChanged;
    }

    private void OnLayoutScaleChanged(double _) => FitWindow(Bounds.Size);

    private void OnPreferencesChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs args)
    {
        if (subscribedShell is not { } shell) return;
        if (args.PropertyName is nameof(Preferences.EffectiveAnimations) or nameof(Preferences.PageTransitions) or nameof(Preferences.Speed))
            ApplyPageTransition(shell.Prefs);
        if (args.PropertyName == nameof(Preferences.Scale)) UpdateZoomControls(shell.Prefs);
        // Ne pas mesurer de nouveau l'en-tête quand un son, une animation ou
        // une préférence sans incidence géométrique est modifié.
        if (args.PropertyName is nameof(Preferences.Scale) or nameof(Preferences.Font)
            or nameof(Preferences.Compact) or nameof(Preferences.Sidebar)
            or nameof(Preferences.RibbonCollapsed))
            QueueFitPageActions();
        // L'ouverture du volet décale le champ sans nécessairement changer sa largeur.
        // Repositionner la liste de suggestions après la nouvelle mise en page.
        if (args.PropertyName == nameof(Preferences.Sidebar) && shell.HeaderFinderOpen)
            QueuePlaceHeaderFinder();
    }

    /// <summary>Place le curseur dans le filtre de la page sans ouvrir la recherche globale.</summary>
    private void OnContextSearchChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs args)
    {
        if (DesktopArea is null) return;
        // Filtre ouvert ou fermé : la place laissée aux boutons de la page change.
        if (args.PropertyName == nameof(PhoneHeaderSearchVm.IsOpen)) QueueFitPageActions();
        if (args.PropertyName != nameof(PhoneHeaderSearchVm.IsOpen) ||
            subscribedShell is not { } shell || !ReferenceEquals(sender, shell.HeaderSearch)
            || !shell.HeaderSearch.IsOpen || shell.Phone) return;
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            if (ReferenceEquals(subscribedShell, shell) && ReferenceEquals(Shell, shell)
                && shell.HeaderSearch.IsOpen && !shell.Phone)
                DesktopContextSearchBox.Focus();
        }, Avalonia.Threading.DispatcherPriority.Loaded);
    }

    private void OnShellChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs args)
    {
        if (subscribedShell is not { } shell) return;
        if (args.PropertyName is nameof(ShellViewModel.Current) or nameof(ShellViewModel.Dialog)
            or nameof(ShellViewModel.BackstageOpen) or nameof(ShellViewModel.IsLocked) or nameof(ShellViewModel.IsLoggedIn))
            CloseCommandMenu();
        if (args.PropertyName == nameof(ShellViewModel.CompactWindow)) FitWindow(Bounds.Size);
        if (args.PropertyName is nameof(ShellViewModel.SidebarShown) or nameof(ShellViewModel.Narrow)
            && shell.HeaderFinderOpen)
            QueuePlaceHeaderFinder();
        // Un résultat ouvert (page, fiche, fenêtre, menu Fichier) ou la veille : la liste de la barre se referme et se vide.
        if (shell.HeaderFinderOpen && args.PropertyName is nameof(ShellViewModel.Current) or nameof(ShellViewModel.Dialog)
                or nameof(ShellViewModel.BackstageOpen) or nameof(ShellViewModel.IsLocked) or nameof(ShellViewModel.IsLoggedIn))
            shell.CloseHeaderFinder();
        // Lancement et ouverture de session : le logo s'assemble, puis le nom, le message et les trois points suivent.
        if (args.PropertyName == nameof(ShellViewModel.ShowStartup) && shell.ShowStartup) PlayIntro(StartupLogo, StartupContent, shell, assemble: !shell.Phone && !Platform.IsMobile);
        if (args.PropertyName == nameof(ShellViewModel.ShowLockScreen) && shell.ShowLockScreen)
            Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                if (ReferenceEquals(subscribedShell, shell) && ReferenceEquals(Shell, shell) && shell.ShowLockScreen)
                    LockHost.GetVisualDescendants().OfType<LockScreenView>().FirstOrDefault()?.FocusCode();
            }, Avalonia.Threading.DispatcherPriority.Loaded);
        // Accueil après la connexion : le logo, déjà assemblé au lancement, se pose seulement ; le message suit aussitôt.
        if (args.PropertyName == nameof(ShellViewModel.Opening) && shell.Opening) PlayIntro(OpeningLogo, WelcomeContent, shell, assemble: false);
        if (args.PropertyName != nameof(ShellViewModel.Current)) return;
        WatchPage(shell.Current);
        QueueFitPageActions();
        if (PageScroll is not null) PageScroll.Offset = default;
    }

    /// <summary>
    /// Ouverture animée : le logo s'assemble (voir <see cref="Controls.LogoAssembly"/>) pendant que le reste de l'écran
    /// attend, puis le nom, le message, les trois points et la progression apparaissent l'un après l'autre.
    /// </summary>
    private static void PlayIntro(Controls.LogoAssembly logo, Panel content, ShellViewModel shell, bool assemble = true)
    {
        var animate = shell.Prefs.EffectiveAnimations;
        var followers = content.Children.Where(c => !c.GetVisualDescendants().Contains(logo)).ToList();
        foreach (var follower in followers)
        {
            // Le titre et les trois points restent lisibles dès la première image.
            follower.Transitions = animate
                ?
                [
                    new Avalonia.Animation.DoubleTransition { Property = OpacityProperty, Duration = TimeSpan.FromMilliseconds(150), Easing = Infrastructure.Motion.Spring },
                    new Avalonia.Animation.TransformOperationsTransition { Property = RenderTransformProperty, Duration = TimeSpan.FromMilliseconds(160), Easing = Infrastructure.Motion.Spring },
                ]
                : null;
            follower.Opacity = animate ? 0.85 : 1;
            follower.RenderTransform = animate ? Avalonia.Media.Transformation.TransformOperations.Parse("translateY(3px)") : null;
        }
        logo.Play(animate, assemble);
        // Ne pas attendre la fin de l'assemblage ni créer une temporisation par ligne.
        foreach (var follower in followers)
        {
            follower.Opacity = 1;
            follower.RenderTransform = animate
                ? Avalonia.Media.Transformation.TransformOperations.Parse("translateY(0px)") : null;
        }
    }

    // ---------- Recherche générale dans la barre du haut ----------

    /// <summary>Ctrl+K ou « Rechercher » : le curseur dans la barre, la liste ouverte dessous. Aucune autre fenêtre.</summary>
    private void FocusHeaderFinder()
    {
        if (DesktopArea is null) return;
        if (subscribedShell is not { } shell) return;
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            if (!ReferenceEquals(subscribedShell, shell) || !ReferenceEquals(Shell, shell)
                || !HeaderFinderBar.IsEffectivelyVisible) return;
            HeaderFinderBox.Focus();
            HeaderFinderBox.SelectAll();
            OpenHeaderFinder(shell);
        }, Avalonia.Threading.DispatcherPriority.Loaded);
    }

    private void OnHeaderFinderFocus(object? sender, FocusChangedEventArgs e)
    {
        if (Shell is { } shell) OpenHeaderFinder(shell);
    }

    private void OpenHeaderFinder(ShellViewModel shell)
    {
        // Champ vide : récentes et accès rapides relus pour le compte connecté.
        shell.FreshHeaderFinder();
        PlaceHeaderFinder();
        shell.HeaderFinderOpen = true;
    }

    /// <summary>La liste se pose juste sous la barre, au moins aussi large qu'elle, sans sortir de la fenêtre.</summary>
    private void PlaceHeaderFinder()
    {
        if (DesktopArea is null) return;
        if (HeaderFinderBar.Bounds.Width <= 0 || HeaderFinderBar.TranslatePoint(new Point(0, HeaderFinderBar.Bounds.Height), DesktopArea) is not { } corner) return;
        // La liste se cale sous le champ et se recompose même après redimensionnement.
        var space = Math.Max(0, DesktopArea.Bounds.Width - 24);
        if (space <= 0) return;
        var width = Math.Min(Math.Max(HeaderFinderBar.Bounds.Width, 500), 580);
        width = Math.Min(width, space);
        var left = Math.Max(12, Math.Min(corner.X, DesktopArea.Bounds.Width - width - 12));
        var top = Math.Max(0, corner.Y + 8);
        var height = Adaptive.PopupHeight(DesktopArea.Bounds.Height, top, 490);
        var margin = new Thickness(left, top, 0, 0);
        if (HeaderFinderDrop.Width != width) HeaderFinderDrop.Width = width;
        if (HeaderFinderDrop.MaxHeight != height) HeaderFinderDrop.MaxHeight = height;
        if (HeaderFinderDrop.Margin != margin) HeaderFinderDrop.Margin = margin;
    }

    private void OnHeaderFinderOutside(object? sender, PointerPressedEventArgs e)
    {
        if (Shell is { } shell) shell.HeaderFinderOpen = false;
    }

    /// <summary>Entrée ouvre le premier résultat, Bas descend dans la liste, Échap vide puis referme.</summary>
    private async void OnHeaderFinderKeyDown(object? sender, KeyEventArgs e)
    {
        if (Shell is not { } shell) return;
        var finder = shell.HeaderFinder;
        switch (e.Key)
        {
            case Key.Escape:
                e.Handled = true;
                if (finder.HasQuery) finder.Query = string.Empty;
                else shell.HeaderFinderOpen = false;
                break;
            case Key.Down:
                e.Handled = true;
                if (!shell.HeaderFinderOpen) OpenHeaderFinder(shell);
                FinderButtons().FirstOrDefault()?.Focus();
                break;
            case Key.Enter:
                e.Handled = true;
                if (!finder.HasQuery) break;
                // Saisie à peine tapée : la recherche part tout de suite, puis le premier résultat s'ouvre.
                var query = finder.Query;
                if (finder.Selected is null) await finder.SearchAsync();
                // Une nouvelle frappe, une déconnexion ou la fermeture du volet
                // ne doit jamais ouvrir un résultat provenant de l'ancienne recherche.
                if (Shell == shell && shell.HeaderFinderOpen && finder.Query == query &&
                    finder.Open.CanExecute(null)) finder.Open.Execute(null);
                break;
        }
    }

    /// <summary>Haut et Bas passent d'un résultat à l'autre ; au-dessus du premier, retour dans la barre.</summary>
    private void OnHeaderFinderDropKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key is not (Key.Up or Key.Down or Key.Escape)) return;
        e.Handled = true;
        if (e.Key == Key.Escape)
        {
            HeaderFinderBox.Focus();
            if (Shell is { } shell) shell.HeaderFinderOpen = false;
            return;
        }
        var buttons = FinderButtons();
        var index = buttons.FindIndex(b => b.IsFocused);
        var next = index + (e.Key == Key.Down ? 1 : -1);
        if (next < 0) HeaderFinderBox.Focus();
        else if (next < buttons.Count) buttons[next].Focus();
    }

    private List<Button> FinderButtons() => HeaderFinderDrop is null ? [] : HeaderFinderDrop.GetVisualDescendants().OfType<Button>()
        .Where(b => b.IsEffectivelyVisible && b.IsEffectivelyEnabled && (b.Classes.Contains("searchrow") || b.Classes.Contains("searchtile")))
        .ToList();

    private void OnDesktopContextSearchKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape || Shell is not { } shell) return;
        // Échap vide le filtre ; le champ reste à sa place, comme dans l'Explorateur de Windows.
        if (!shell.HeaderSearch.HasQuery) return;
        shell.HeaderSearch.Clear.Execute(null);
        e.Handled = true;
    }

    private bool IsTypingInView() => TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is TextBox;

    private async Task CopyAsync(string text)
    {
        var clipboard = TopLevel.GetTopLevel(this)?.Clipboard
            ?? throw new NotSupportedException("Le presse-papiers n'est pas disponible pour cette fenêtre.");
        await Avalonia.Input.Platform.ClipboardExtensions.SetTextAsync(clipboard, text);
    }

    // Plusieurs événements de taille pendant une même passe de rendu ne demandent qu'un seul recalcul.
    private void QueueResize()
    {
        if (resizeQueued) return;
        resizeQueued = true;
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            resizeQueued = false;
            if (subscribedShell is null) return;
            FitWindow(Bounds.Size);
            if (Shell?.HeaderFinderOpen == true) QueuePlaceHeaderFinder();
        }, Avalonia.Threading.DispatcherPriority.Loaded);
    }

    // La barre peut changer de largeur plusieurs fois pendant le même redimensionnement.
    private bool finderPlacementQueued;

    private void QueuePlaceHeaderFinder()
    {
        if (finderPlacementQueued) return;
        finderPlacementQueued = true;
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            finderPlacementQueued = false;
            if (subscribedShell is { } shell && ReferenceEquals(Shell, shell) && shell.HeaderFinderOpen)
                PlaceHeaderFinder();
        }, Avalonia.Threading.DispatcherPriority.Loaded);
    }

    private void QueueFitPageActions()
    {
        if (fitActionsQueued) return;
        fitActionsQueued = true;
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            fitActionsQueued = false;
            if (subscribedShell is not null) FitPageActions();
        }, Avalonia.Threading.DispatcherPriority.Loaded);
    }

    /// <summary>Largeur, en points de la mise en page, sous laquelle le volet se replie pour laisser la place à la page.</summary>
    private const double NarrowBelow = 1200;

    /// <summary>Place occupée dans l'en-tête par le bouton du volet, les flèches, le menu et les marges.</summary>
    private const double PageBarFixed = 250;

    /// <summary>Largeur, en points de la mise en page, sous laquelle l'écran est traité comme un téléphone.</summary>
    private const double PhoneBelow = 720;

    /// <summary>Bascule du thème clair au thème sombre : l'ancien rendu s'efface en fondu sur le nouveau.</summary>
    private async void OnThemeToggle(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (Shell is not { } shell || themeChanging) return;
        var next = ActualThemeVariant == Avalonia.Styling.ThemeVariant.Dark ? "light" : "dark";
        var size = Scaler.Bounds.Size;
        // Une capture bitmap du plein écran est coûteuse sur Android : la plateforme
        // applique le thème directement, sans surcharge GPU ni gel de la saisie.
        if (OperatingSystem.IsWindows() || shell.Phone || Platform.IsMobile || !shell.Prefs.EffectiveAnimations || size.Width <= 0 || size.Height <= 0)
        {
            shell.Prefs.Theme = next;
            return;
        }
        themeChanging = true;
        using var cancellation = new CancellationTokenSource();
        themeFadeCancellation = cancellation;
        Avalonia.Media.Imaging.RenderTargetBitmap? snapshot = null;
        try
        {
            // Le fondu reste léger sur les écrans à haute densité : au plus 32 Mo de pixels.
            var scaling = Math.Min(TopLevel.GetTopLevel(this)?.RenderScaling ?? 1,
                Math.Sqrt(8_000_000 / (size.Width * size.Height)));
            snapshot = new Avalonia.Media.Imaging.RenderTargetBitmap(
                new PixelSize(Math.Max(1, (int)Math.Ceiling(size.Width * scaling)), Math.Max(1, (int)Math.Ceiling(size.Height * scaling))),
                new Vector(96 * scaling, 96 * scaling));
            snapshot.Render(Scaler);
            ThemeFade.Source = snapshot;
            ThemeFade.Opacity = 1;
            ThemeFade.IsVisible = true;
            shell.Prefs.Theme = next;
            var fade = new Animation
            {
                Duration = TimeSpan.FromMilliseconds(220) * shell.Prefs.SpeedFactor,
                Easing = Infrastructure.Motion.Smooth,
                FillMode = FillMode.Forward,
                Children =
                {
                    new KeyFrame { Cue = new Cue(0), Setters = { new Avalonia.Styling.Setter(OpacityProperty, 1d) } },
                    new KeyFrame { Cue = new Cue(1), Setters = { new Avalonia.Styling.Setter(OpacityProperty, 0d) } },
                },
            };
            await fade.RunAsync(ThemeFade, cancellation.Token);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException or ArgumentException)
        {
            // Une plateforme sans capture garde une bascule immédiate et opérationnelle.
            shell.Prefs.Theme = next;
        }
        finally
        {
            ThemeFade.IsVisible = false;
            ThemeFade.Source = null;
            snapshot?.Dispose();
            themeFadeCancellation = null;
            themeChanging = false;
        }
    }

    private void ShowThemeIcon()
    {
        if (DesktopArea is null) return;
        var dark = ActualThemeVariant == Avalonia.Styling.ThemeVariant.Dark;
        ThemeIcon.Kind = dark ? MaterialIconKind.WeatherSunny : MaterialIconKind.WeatherNight;
        var action = dark ? "Activer le thème clair" : "Activer le thème sombre";
        ToolTip.SetTip(DesktopThemeToggle, action);
        Avalonia.Automation.AutomationProperties.SetName(DesktopThemeToggle, action);
    }

    private void UpdateZoomControls(Preferences prefs)
    {
        if (DesktopArea is null) return;
        DesktopZoomOut.IsEnabled = prefs.Scale > Preferences.MinimumTextScale;
        DesktopZoomIn.IsEnabled = prefs.Scale < Preferences.MaximumTextScale;
    }

    /// <summary>
    /// Met toute l'interface à l'échelle de la place disponible, replie le volet si la page manque de place,
    /// et passe en mise en page de téléphone sur un écran étroit : les blocs côte à côte se rangent l'un sous l'autre.
    /// </summary>
    private void FitWindow(Size size)
    {
        if (Shell is not { } shell || size.Width <= 0 || fittingWindow) return;
        fittingWindow = true;
        try
        {
            // La barre de titre dessinée par SCOLIA garde la taille du système : seule la place en dessous compte.
            if (TitleRow.IsVisible) size = size.WithHeight(Math.Max(0, size.Height - TitleRow.Height));
            // La petite fenêtre de connexion garde la taille normale : son formulaire y tient tout entier.
            if (shell.CompactWindow && !Preferences.MobileLayout) shell.Prefs.Fit(1280, 720);
            else shell.Prefs.Fit(size.Width, size.Height);
            var k = shell.Prefs.LayoutScale;
            if (Math.Abs(k - 1) < 0.001)
            {
                if (Scaler.LayoutTransform is not null) Scaler.LayoutTransform = null;
            }
            else if (Scaler.LayoutTransform is not ScaleTransform currentScale || Math.Abs(currentScale.ScaleX - k) >= 0.001)
                Scaler.LayoutTransform = new ScaleTransform(k, k);
            shell.Narrow = size.Width / k < NarrowBelow;
            // L'application mobile garde sa forme sur une tablette aussi ; sur l'ordinateur, une fenêtre très étroite la prend.
            var phone = Platform.IsMobile || Preferences.MobileLayout || size.Width / k < PhoneBelow;
            // Connue avant le changement de page : les vues construites ensuite prennent leur forme de téléphone.
            PhoneLayout.Set(phone);
            shell.PhoneWidth = size.Width / k;
            Scaler.Classes.Set("phone", phone);
            shell.Phone = phone;
            QueueFitPageActions();
        }
        finally { fittingWindow = false; }
    }

    private void OnPagePointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (e.Handled || e.InitialPressMouseButton != MouseButton.Right || Shell?.Current is not { } page) return;
        if (e.Source is Avalonia.Visual v && (v is TextBox || Avalonia.VisualTree.VisualExtensions.FindAncestorOfType<TextBox>(v) is not null)) return;
        if (RowMenu.PageMenu(page) is not { } menu) return;
        menu.ShowAt(PageHost, true);
        e.Handled = true;
    }

    private void OnPageTextChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(PageViewModel.Subtitle) or nameof(PageViewModel.Heading) && sender == Shell?.Current)
            QueueFitPageActions();
    }

    private void OnActionsChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e) => QueueFitPageActions();

    /// <summary>
    /// Garde dans l'en-tête autant de boutons que la largeur le permet, à côté d'un titre lisible.
    /// Les autres passent dans le menu « … ».
    /// </summary>
    private void FitPageActions()
    {
        if (DesktopArea is null || Shell is not { } shell || shell.Phone || shell.Current is not { } page || PageBar.Bounds.Width <= 0) return;
        var actions = page.HeaderActions;
        if (actions.Count == 0) { page.FitActions(0); return; }
        var font = shell.Prefs.Factor * 13.5;
        // Le bloc du titre prend la largeur du titre ou du sous-titre, le plus long des deux, dans sa limite.
        var heading = TextWidth(page.Heading, 17 * Shell.Prefs.Factor, FontWeight.SemiBold);
        var sub = TextWidth(page.Subtitle, 12 * Shell.Prefs.Factor, FontWeight.Normal);
        var title = Math.Clamp(Math.Max(heading, sub) + 8 + 42, 140, TitleMax);
        // Le bandeau garde aussi la recherche, au moins sur une largeur lisible, l'état du réseau et le compte.
        var extras = HeaderExtras.Bounds.Width > 0 ? HeaderExtras.Bounds.Width + 12 : 200;
        // Le filtre d'une liste garde sa largeur de saisie ; le bouton de recherche générale peut se resserrer.
        var search = Shell.HeaderSearch.IsOpen ? SearchMin : 220;
        var room = PageBar.Bounds.Width - PageBarFixed - title - extras - search;
        // Au maximum trois commandes sont affichées.
        var widths = actions.Take(3).Select(a => TextWidth(a.Label, font, FontWeight.Normal) + 58).ToArray();
        page.FitActions(FitHeaderActionCount(actions.Count, widths, room));
    }

    public static int FitHeaderActionCount(int total, IReadOnlyList<double> widths, double room)
    {
        const double more = 46;
        if (total <= 0) return 0;
        if (total <= 3 && widths.Count >= total && widths.Take(total).Sum() <= room) return total;
        for (var k = Math.Min(Math.Min(2, total - 1), widths.Count); k > 0; k--)
            if (widths.Take(k).Sum() + more <= room) return k;
        return 0;
    }

    private readonly Dictionary<(string Text, double Size, FontWeight Weight), double> textWidths = new();
    private FontFamily? measuredFont;
    private string? measuredCulture;

    private double TextWidth(string text, double size, FontWeight weight)
    {
        var culture = System.Globalization.CultureInfo.CurrentCulture;
        var family = Shell is { } shell ? Preferences.FamilyOf(shell.Prefs.Font) : FontFamily;
        if (!Equals(measuredFont, family) || measuredCulture != culture.Name)
        {
            textWidths.Clear();
            measuredFont = family;
            measuredCulture = culture.Name;
        }
        var key = (text, size, weight);
        if (textWidths.TryGetValue(key, out var width)) return width;
        // Cache borné : des libellés dynamiques ne doivent pas croître toute la session.
        if (textWidths.Count >= 128) textWidths.Clear();
        width = new FormattedText(text, culture, FlowDirection.LeftToRight,
            new Typeface(family, FontStyle.Normal, weight), size, null).Width;
        textWidths[key] = width;
        return width;
    }

    /// <summary>Fondu entre les pages, désactivé par la préférence « Animations ».</summary>
    private void ApplyPageTransition(Preferences prefs)
    {
        if (PageHost is not null)
            PageHost.PageTransition = prefs.EffectiveAnimations && prefs.PageTransitions
            ? new SharedAxisTransition(TimeSpan.FromMilliseconds(Math.Clamp(200 * prefs.SpeedFactor, 140, 280)),
                Platform.IsMobile || Shell?.Phone == true ? 0 : 6, lightweight: true, initialOpacity: 0.76)
            : null;
        CenteredDialogPresenter.PageTransition = prefs.EffectiveAnimations
            ? new SharedAxisTransition(TimeSpan.FromMilliseconds(190), 0, lightweight: true, initialOpacity: 0.76) : null;
        FullDialogPresenter.PageTransition = prefs.EffectiveAnimations
            ? new SharedAxisTransition(TimeSpan.FromMilliseconds(180), 0, lightweight: true, initialOpacity: 0.76) : null;
    }

    private ShellViewModel? Shell => DataContext as ShellViewModel;

    /// <summary>Largeur gardée au champ de recherche du bandeau avant de replier les actions de la page.</summary>
    private const double SearchMin = 300;

    /// <summary>Largeur maximale du bloc titre du bandeau (icône, titre et sous-titre), la même que dans la vue.</summary>
    private const double TitleMax = 340;

    /// <summary>
    /// Barre de titre dessinée par SCOLIA, quand la fenêtre s'étend sous celle de Windows : elle prend la hauteur
    /// de la barre du système, et 0 la masque, en plein écran par exemple.
    /// </summary>
    public void ShowTitleBar(double height)
    {
        TitleRow.Height = Math.Max(0, height);
        TitleRow.IsVisible = height > 0;
        FitWindow(Bounds.Size);
    }

    private void OnBackRequested(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (Shell is not { } shell) return;
        if (shell.HasSharedSchool) { shell.CloseSharedSchool(); e.Handled = true; return; }
        // Choix de l'ordinateur principal ouvert depuis la connexion : le geste retour y ramène.
        if (shell.ChoosingServer && shell.Connection.CanGoBack) { shell.LeaveChooser(); e.Handled = true; return; }
        // Page de connexion ouverte depuis l'écran de veille : le geste retour y ramène, comme le bouton « Revenir ».
        if (shell.SwitchingAccount) { if (!shell.Login.Busy) shell.ReturnToLockedSession(); e.Handled = true; return; }
        // En veille, le geste retour ne doit rien ouvrir derrière l'écran verrouillé.
        if (shell.IsLocked) { e.Handled = true; return; }
        if (shell.HasSheet) shell.CloseSheet();
        else if (shell.Dialog is FormViewModel form) { if (!form.Busy) form.Cancel.Execute(null); }
        else if (shell.HasDialog) shell.CloseDialog();
        else if (shell.BackstageOpen) { if (shell.Backstage.ShowDetail) shell.Backstage.BackToList.Execute(null); else shell.CloseBackstage(); }
        else if (shell.TryBackPhoneMenu()) { }
        else if (shell.Phone)
        {
            if (!shell.TryGoBackOnPhone()) return;
        }
        else if (!shell.Phone && shell.Narrow && shell.SidebarShown) shell.ToggleSidebar();
        else if (shell.IsLoggedIn && shell.CanGoBack) shell.GoBack();
        else return;
        e.Handled = true;
    }

    private void OnTabClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (sender is Button { Tag: RibbonTabVm tab } && Shell is { } shell) shell.SelectTab(tab);
    }

    private void OnToggleRibbon(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (Shell is { } shell) shell.Prefs.RibbonCollapsed = !shell.Prefs.RibbonCollapsed;
    }

    private void OnZoomIn(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (Shell is { } shell) shell.Prefs.Scale += 0.1;
    }

    private void OnZoomOut(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (Shell is { } shell) shell.Prefs.Scale -= 0.1;
    }

    // Le menu natif ouvre des fenêtres Popup indépendantes, contraintes à l'écran et non à SCOLIA.
    // Ce panneau reste dans le DesktopArea, y compris lors d'un redimensionnement ou d'un changement de zoom.
    private Grid? commandMenuOverlay;
    private Border? commandMenuPanel;
    private Control? commandMenuAnchor;

    private void PlaceCommandMenu()
    {
        if (DesktopArea is null || commandMenuPanel is not { } panel || commandMenuAnchor is not { } anchor) return;
        var width = DesktopArea.Bounds.Width;
        var height = DesktopArea.Bounds.Height;
        if (width <= 0 || height <= 0) return;
        var corner = anchor.TranslatePoint(new Point(0, anchor.Bounds.Height), DesktopArea);
        var bounds = CommandMenuBounds(new Size(width, height), corner?.Y ?? 0);
        if (panel.Width != bounds.Width) panel.Width = bounds.Width;
        if (panel.MaxHeight != bounds.Height) panel.MaxHeight = bounds.Height;
        var margin = new Thickness(0, bounds.Y, 8, 8);
        if (panel.Margin != margin) panel.Margin = margin;
    }

    /// <summary>Dimensions logiques du panneau, limitées au viewport client (indépendantes du DPI de l'écran).</summary>
    public static Rect CommandMenuBounds(Size viewport, double anchorBottom)
    {
        var width = Math.Max(0, viewport.Width);
        var height = Math.Max(0, viewport.Height);
        var top = Math.Clamp(anchorBottom + 6, 0, Math.Max(0, height - 160));
        var panelWidth = Math.Min(420, Math.Max(0, width - 16));
        return new Rect(Math.Max(0, width - 8 - panelWidth), top, panelWidth,
            Math.Max(0, height - top - 8));
    }

    private void CloseCommandMenu(bool restoreFocus = false)
    {
        if (commandMenuOverlay is not { } overlay) return;
        var anchor = commandMenuAnchor;
        DesktopArea?.Children.Remove(overlay);
        commandMenuOverlay = null;
        commandMenuPanel = null;
        commandMenuAnchor = null;
        if (restoreFocus) anchor?.Focus();
    }

    /// <summary>Commandes autorisées, présentées dans un panneau interne défilant, avec navigation par catégorie.</summary>
    private void OnMenuClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (DesktopArea is null || Shell is not { } shell || sender is not Control anchor) return;
        if (commandMenuOverlay is not null) { CloseCommandMenu(true); return; }
        shell.HeaderFinderOpen = false;
        var overlay = new Grid { ClipToBounds = true, ZIndex = 20 };
        Grid.SetRowSpan(overlay, 4);
        Grid.SetColumnSpan(overlay, 2);
        var catcher = new Border { Background = Brushes.Transparent };
        catcher.PointerPressed += (_, args) => { CloseCommandMenu(true); args.Handled = true; };
        overlay.Children.Add(catcher);

        var panel = new Border
        {
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right,
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Top,
            ClipToBounds = true,
        };
        panel.Classes.Add("finderdrop");
        overlay.Children.Add(panel);
        var layout = new DockPanel { LastChildFill = true };
        panel.Child = layout;
        var heading = new TextBlock { Text = "Toutes les commandes", FontWeight = FontWeight.SemiBold,
            Margin = new Thickness(10, 8, 10, 6), TextWrapping = TextWrapping.Wrap };
        DockPanel.SetDock(heading, Dock.Top);
        layout.Children.Add(heading);
        var rows = new StackPanel { Spacing = 2, Margin = new Thickness(4) };
        var scroll = new ScrollViewer
        {
            Content = rows,
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
        };
        layout.Children.Add(scroll);

        Button AddRow(string label, MaterialIconKind icon, System.Windows.Input.ICommand? command = null,
            KeyGesture? gesture = null, Action? navigate = null)
        {
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), ColumnSpacing = 10 };
            var glyph = Glyph(icon);
            glyph.VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center;
            row.Children.Add(glyph);
            var title = new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap,
                VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center };
            Grid.SetColumn(title, 1);
            row.Children.Add(title);
            if (gesture is not null || navigate is not null)
            {
                var hint = new TextBlock { Text = gesture?.ToString() ?? "›", FontSize = 12,
                    VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap, MaxWidth = 100 };
                hint.Classes.Add("muted");
                Grid.SetColumn(hint, 2);
                row.Children.Add(hint);
            }
            var button = new Button { Content = row, Command = command, MinHeight = 38,
                HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch,
                HorizontalContentAlignment = Avalonia.Layout.HorizontalAlignment.Stretch };
            button.Classes.Add("searchrow");
            button.Click += (_, _) =>
            {
                if (navigate is not null) navigate();
                else CloseCommandMenu();
            };
            rows.Children.Add(button);
            return button;
        }

        void ShowRoot()
        {
            rows.Children.Clear();
            heading.Text = "Toutes les commandes";
            scroll.Offset = default;
            foreach (var tab in shell.Tabs.Where(t => t.Id != "fichier"))
            {
                AddRow(tab.Title, TabIcon(tab.Id), navigate: () =>
                {
                    rows.Children.Clear();
                    heading.Text = tab.Title;
                    scroll.Offset = default;
                    var back = AddRow("Revenir aux commandes", MaterialIconKind.ChevronLeft, navigate: ShowRoot);
                    foreach (var group in tab.Groups.Where(g => g.Title != "Récents"))
                    {
                        if (!string.IsNullOrWhiteSpace(group.Title))
                        {
                            var section = new TextBlock { Text = group.Title, FontWeight = FontWeight.SemiBold,
                                TextWrapping = TextWrapping.Wrap, Margin = new Thickness(10, 8, 10, 2) };
                            section.Classes.Add("muted");
                            rows.Children.Add(section);
                        }
                        foreach (var command in group.Commands)
                            AddRow(command.Label, command.Icon, command.Command, command.Gesture);
                    }
                    back.Focus();
                });
            }
            rows.Children.Add(new Separator());
            AddRow("Rechercher…", MaterialIconKind.Magnify, shell.SearchCommand, new KeyGesture(Key.K, KeyModifiers.Control));
            AddRow("Précédent", MaterialIconKind.ChevronLeft, shell.BackCommand, new KeyGesture(Key.Left, KeyModifiers.Alt));
            AddRow("Suivant", MaterialIconKind.ChevronRight, shell.ForwardCommand, new KeyGesture(Key.Right, KeyModifiers.Alt));
            rows.Children.Add(new Separator());
            AddRow("Compte et poste…", MaterialIconKind.AccountCircleOutline, new RelayCommand(shell.OpenBackstage));
            AddRow("Se déconnecter", MaterialIconKind.Logout, new AsyncCommand(shell.LogoutAsync));
            if (rows.Children.FirstOrDefault() is Button first) first.Focus();
        }

        commandMenuAnchor = anchor;
        commandMenuOverlay = overlay;
        commandMenuPanel = panel;
        DesktopArea.Children.Add(overlay);
        PlaceCommandMenu();
        ShowRoot();
    }

    private static MaterialIcon Glyph(MaterialIconKind kind) => new() { Kind = Infrastructure.Icons.Line(kind), Width = Infrastructure.Icons.ButtonSize, Height = Infrastructure.Icons.ButtonSize };

    private static MaterialIconKind TabIcon(string id) => id switch
    {
        "accueil" => MaterialIconKind.HomeOutline,
        "secretariat" => MaterialIconKind.AccountGroupOutline,
        "finances" => MaterialIconKind.CashMultiple,
        "scolarite" => MaterialIconKind.SchoolOutline,
        "deliberation" => MaterialIconKind.Gavel,
        "enseignant" => MaterialIconKind.AccountSchoolOutline,
        "personnel" => MaterialIconKind.BriefcaseOutline,
        "pilotage" => MaterialIconKind.ViewDashboardOutline,
        "parametres" => MaterialIconKind.CogOutline,
        "donnees" => MaterialIconKind.DatabaseOutline,
        "affichage" => MaterialIconKind.MonitorEye,
        "aide" => MaterialIconKind.HelpCircleOutline,
        _ => MaterialIconKind.FileDocumentOutline,
    };

    private void OnHelpClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (Shell is { } shell) _ = shell.Run(() => ShortcutsDialog.ShowAsync(shell));
    }

    private void OnAccountClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e) => Shell?.OpenBackstage();

    /// <summary>Raccourcis : F5 actualiser, Ctrl+K recherche, F2 encaisser, Ctrl+P imprimer, Alt+Gauche et Alt+Droite pour naviguer, Échap fermer.</summary>
    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && Shell is { HasSharedSchool: true } central)
        {
            central.CloseSharedSchool();
            e.Handled = true;
            return;
        }
        if (Shell is not { IsLoggedIn: true } shell) return;
        // En veille, aucun raccourci n'agit derrière l'écran verrouillé.
        if (shell.IsLocked) return;
        // Le voile de traitement et les fenêtres modales bloquent aussi la navigation au clavier.
        if (shell.Working || (e.Key != Key.Escape && (shell.HasDialog || shell.HasSheet || shell.BackstageOpen))) return;
        if (e.KeyModifiers == KeyModifiers.Alt && e.Key is Key.Left or Key.Right && !shell.HasDialog)
        {
            if (e.Key == Key.Left) shell.GoBack();
            else shell.GoForward();
            e.Handled = true;
            return;
        }
        // Les raccourcis des commandes du ruban passent d'abord.
        if (shell.RunShortcut(e.Key, e.KeyModifiers))
        {
            e.Handled = true;
            return;
        }
        if (e.Key != Key.Escape) return;
        if (commandMenuOverlay is not null) CloseCommandMenu(true);
        else if (shell.HeaderFinderOpen) shell.HeaderFinderOpen = false;
        else if (shell.HasSheet) shell.CloseSheet();
        else if (shell.Dialog is FormViewModel form) { if (!form.Busy) form.Cancel.Execute(null); }
        else if (shell.HasDialog) shell.CloseDialog();
        else if (shell.BackstageOpen) { if (shell.Backstage.ShowDetail) shell.Backstage.BackToList.Execute(null); else shell.CloseBackstage(); }
        else if (shell.TryBackPhoneMenu()) { }
        else return;
        e.Handled = true;
    }

    private async Task<string?> SaveWorkbookAsync(string suggestedName, byte[] contents, Func<bool> isCurrent,
        CancellationToken cancellationToken)
    {
        if (TopLevel.GetTopLevel(this)?.StorageProvider is not { CanSave: true } storage)
            throw new IOException("Le sélecteur d’enregistrement est indisponible sur cet appareil.");
        if (!isCurrent() || cancellationToken.IsCancellationRequested) return null;
        using var file = await storage.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Enregistrer le classeur Excel",
            SuggestedFileName = suggestedName,
            DefaultExtension = "xlsx",
            FileTypeChoices = [new FilePickerFileType("Classeur Excel")
            {
                Patterns = ["*.xlsx"],
                MimeTypes = ["application/vnd.openxmlformats-officedocument.spreadsheetml.sheet"],
            }],
            ShowOverwritePrompt = true,
        });
        if (file is null || !isCurrent() || cancellationToken.IsCancellationRequested) return null;
        await using var target = await file.OpenWriteAsync();
        if (!isCurrent() || cancellationToken.IsCancellationRequested) return null;
        if (target.CanSeek) target.SetLength(0);
        await target.WriteAsync(contents, cancellationToken);
        return file.Name;
    }

    private async Task<PickedFile?> PickFileAsync(IReadOnlyList<string> extensions)
    {
        if (TopLevel.GetTopLevel(this)?.StorageProvider is not { } storage) return null;
        var files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Choisir un fichier",
            AllowMultiple = false,
            FileTypeFilter = [FileTypeFor(extensions)],
        });
        if (files.Count == 0) return null;
        await using var stream = await files[0].OpenReadAsync();
        using var memory = new MemoryStream();
        await stream.CopyToAsync(memory);
        return new PickedFile(files[0].Name, memory.ToArray());
    }

    /// <summary>
    /// Filtre du sélecteur. Pour une image, le téléphone filtre par type (image/*) et non par extension :
    /// toutes les photos et images de la galerie restent proposées.
    /// </summary>
    private static FilePickerFileType FileTypeFor(IReadOnlyList<string> extensions)
    {
        var images = extensions.Count > 0 && extensions.All(e => LogoImage.Extensions.Contains(e, StringComparer.OrdinalIgnoreCase));
        return images
            ? new FilePickerFileType("Images")
            {
                Patterns = extensions.Select(e => "*" + e).ToList(),
                MimeTypes = ["image/*"],
                AppleUniformTypeIdentifiers = ["public.image", "public.svg-image"],
            }
            : new FilePickerFileType("Fichiers acceptés") { Patterns = extensions.Select(e => "*" + e).ToList() };
    }
}
