using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Scolia.Bureau.ViewModels;

namespace Scolia.Bureau.Views;

/// <summary>
/// Cadre de SCOLIA sur le téléphone : une barre de titre avec le retour, la page qui défile en entier, des onglets
/// en bas pour les outils du quotidien, et le menu de tous les outils en plein écran. Les actions de la page et des
/// lignes s'ouvrent en feuille, depuis le bas de l'écran, à portée du pouce.
/// </summary>
public partial class PhoneFrame : UserControl
{
    public PhoneFrame()
    {
        InitializeComponent();
        ActualThemeVariantChanged += (_, _) => UpdateHomeThemeIcon();
        UpdateHomeThemeIcon();
        Infrastructure.StickyLayout.Track(PhoneStickyBar, PhoneHost, new Avalonia.Thickness(16, 14, 16, 24), 120);
        // Une navigation ferme son menu dans Shell.Current / NavItemVm.Open.
        // Avalonia lève Click AVANT de lire Button.Command : refermer ici pour
        // une ligne de navigation détruirait le sous-menu et son binding.
        MenuPanel.AddHandler(Button.ClickEvent, OnMenuActionClick, RoutingStrategies.Bubble);
        RailPanel.AddHandler(Button.ClickEvent, OnMenuActionClick, RoutingStrategies.Bubble);
        // Ne prendre le pointeur qu'après une intention horizontale certaine.
        // Les entrées, le défilement vertical et les gestes système restent natifs.
        AddHandler(InputElement.PointerPressedEvent, OnTabSwipePressed, RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(InputElement.PointerMovedEvent, OnTabSwipeMoved, RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(InputElement.PointerReleasedEvent, OnTabSwipeReleased, RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(InputElement.PointerCaptureLostEvent, (_, e) =>
        {
            if (ReferenceEquals(e.Source, this) && ReferenceEquals(tabSwipePointer, e.Pointer))
                CancelTabSwipe();
        }, RoutingStrategies.Direct, handledEventsToo: true);
        // Une actualisation asynchrone ne doit pas ramener le lecteur vers une position ancienne après un nouveau geste.
        PhoneScroll.AddHandler(InputElement.PointerPressedEvent, (_, _) => scrollInteractionRevision++, RoutingStrategies.Tunnel, handledEventsToo: true);
        PhoneScroll.AddHandler(InputElement.PointerWheelChangedEvent, (_, _) => scrollInteractionRevision++, RoutingStrategies.Tunnel, handledEventsToo: true);
        DataContextChanged += (_, _) => AttachShell();
        AttachedToVisualTree += (_, _) => AttachShell();
        DetachedFromVisualTree += (_, _) => ReleaseShell();
        SizeChanged += (_, e) =>
        {
            ActionSheet.MaxHeight = Math.Max(0, e.NewSize.Height - 24);
            // Le clavier et le paysage réservent la place à la saisie ; le titre redevient compact.
            Classes.Set("lowphone", e.NewSize.Height < 520);
            // Sur un téléphone étroit, même avec le clavier ouvert, ne pas comprimer le titre entre cinq commandes.
            Classes.Set("shortphone", e.NewSize.Height < 520 && e.NewSize.Width >= 420);
        };
        // Le bouton Menu occupe la même largeur qu'un onglet ordinaire, quel que
        // soit le nombre d'outils visibles pour le rôle (enseignant/secrétariat).
        TabGrid.SizeChanged += (_, e) =>
        {
            if (Math.Abs(e.NewSize.Width - e.PreviousSize.Width) > 0.5) QueueAlignBottomTabs();
        };
    }

    private Infrastructure.PhoneTabSwipe? tabSwipe;
    private IPointer? tabSwipePointer;
    private int tabSwipeIndex;
    private PageViewModel? tabSwipePage;
    private bool tabSwipeMenu;
    private ShellViewModel? subscribedShell;
    private Func<Action>? captureScroll;
    private long navigationRevision;
    private long scrollInteractionRevision;
    private readonly ConditionalWeakTable<PageViewModel, ScrollPosition> scrollPositions = new();
    private PageViewModel? displayedPage;
    private Vector menuRootOffset;
    private long menuNavigationRevision;
    private string? menuCategoryTitle;

    private sealed class ScrollPosition
    {
        public Vector Offset { get; set; }
    }

    private bool IsTabSwipeSurface(Visual source, ShellViewModel shell)
    {
        var surface = shell.PhoneMenuOpen ? MenuScroll : PhoneScroll;
        foreach (var item in source.GetSelfAndVisualAncestors())
        {
            // Pendant la première lecture, les silhouettes occupent la zone de contenu.
            // Elles reçoivent les touches pour ne pas actionner un champ masqué ; seuls les
            // glissements reconnus par la même navigation des onglets y sont autorisés.
            if (!shell.PhoneMenuOpen && ReferenceEquals(item, PhoneLoadingSkeleton)
                && PhoneLoadingSkeleton.IsEffectivelyVisible && shell.Current?.ShowSkeleton == true) return true;
            if (ReferenceEquals(item, surface)) return true;
            if (item is Control control && control.Classes.Contains("swipeexcluded")) return false;
            if (item is TextBox or SelectableTextBlock or ComboBox or DatePicker or CalendarDatePicker
                or NumericUpDown or AutoCompleteBox or Slider or ScrollBar or DataGrid or ToggleButton or ListBox)
                return false;
            if (item is ScrollViewer viewer && viewer.HorizontalScrollBarVisibility != ScrollBarVisibility.Disabled)
                return false;
            // Les cartes/rubriques de navigation acceptent le glissement, les commandes
            // de formulaire et actions métier non. La prise de capture annule leur clic.
            if (item is Button button && !button.Classes.Any(c => c is "phonerow" or "phonecategory" or "settingsentry"
                or "mobileactionrow" or "mobilemetriccard" or "studentcard" or "receiptcard" or "mobilecourse"))
                return false;
        }
        return false;
    }

    private void OnTabSwipePressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.Pointer.Type != PointerType.Touch) return;
        if (tabSwipePointer is not null) { CancelTabSwipe(); return; } // pas de geste à deux doigts
        if (Shell is not { } shell || shell.PhoneSwipeTabIndex < 0 || e.Source is not Visual source
            || !IsTabSwipeSurface(source, shell)) return;
        var point = e.GetPosition(this);
        if (!Infrastructure.PhoneTabSwipe.CanBegin(point, Bounds.Width)) return;
        tabSwipe = new Infrastructure.PhoneTabSwipe(point);
        tabSwipePointer = e.Pointer;
        tabSwipeIndex = shell.PhoneSwipeTabIndex;
        tabSwipePage = shell.Current;
        tabSwipeMenu = shell.PhoneMenuOpen;
    }

    private bool TabSwipeStillCurrent() => Shell is { } shell && shell.PhoneSwipeTabIndex == tabSwipeIndex
        && ReferenceEquals(shell.Current, tabSwipePage) && shell.PhoneMenuOpen == tabSwipeMenu;

    private void OnTabSwipeMoved(object? sender, PointerEventArgs e)
    {
        if (!ReferenceEquals(e.Pointer, tabSwipePointer) || tabSwipe is not { } gesture) return;
        if (!TabSwipeStillCurrent()) { CancelTabSwipe(); return; }
        gesture.Observe(e.GetPosition(this));
        if (gesture.Claimed)
        {
            // Annuler le clic de la carte sous le doigt et réserver seulement
            // ce geste. Une fois pris, ne jamais le transmettre à un autre onglet.
            if (!ReferenceEquals(e.Pointer.Captured, this)) e.Pointer.Capture(this);
            e.Handled = true;
        }
        else if (gesture.Cancelled) CancelTabSwipe();
    }

    private void OnTabSwipeReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (!ReferenceEquals(e.Pointer, tabSwipePointer) || tabSwipe is not { } gesture) return;
        var direction = gesture.Complete(e.GetPosition(this));
        if (gesture.Claimed)
        {
            e.Handled = true;
            if (!ReferenceEquals(e.Pointer.Captured, this)) e.Pointer.Capture(this);
        }
        var index = tabSwipeIndex;
        var valid = TabSwipeStillCurrent();
        CancelTabSwipe();
        if (valid && direction != 0 && Shell is { } shell && shell.TrySwipePhoneTab(index, direction))
            Infrastructure.Platform.Haptic?.Invoke(Infrastructure.HapticKind.Tap);
    }

    private void CancelTabSwipe()
    {
        var pointer = tabSwipePointer;
        tabSwipe = null;
        tabSwipePointer = null;
        tabSwipePage = null;
        if (pointer is not null && ReferenceEquals(pointer.Captured, this)) pointer.Capture(null);
    }

    private void AttachShell()
    {
        ReleaseShell();
        if (Shell is not { } shell) return;
        subscribedShell = shell;
        displayedPage = shell.PhonePage;
        ApplyTransition();
        QueueAlignBottomTabs();
        shell.Prefs.PropertyChanged += OnPreferencesChanged;
        shell.PropertyChanged += OnShellChanged;
        shell.SettingsSearch.PropertyChanged += OnSettingsSearchChanged;
        shell.HeaderSearch.PropertyChanged += OnHeaderSearchChanged;
        // Restauration après la mesure naturelle : aucune mise en page forcée pendant le défilement.
        captureScroll = () =>
        {
            if (!shell.Phone) return () => { };
            var page = shell.PhonePage;
            var revision = navigationRevision;
            var interaction = scrollInteractionRevision;
            var offset = PhoneScroll.Offset;
            return () => Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                // Même si l'utilisateur revient à la même page, une ancienne actualisation
                // ne doit pas lui imposer la position d'une visite précédente.
                if (ReferenceEquals(subscribedShell, shell) && ReferenceEquals(Shell, shell)
                    && navigationRevision == revision && scrollInteractionRevision == interaction
                    && shell.PhonePage == page && shell.Phone
                    && PhoneScroll.Offset != offset) PhoneScroll.Offset = offset;
            }, Avalonia.Threading.DispatcherPriority.Loaded);
        };
        shell.KeepScrollPosition = captureScroll;
    }

    private void ReleaseShell()
    {
        CancelTabSwipe();
        navigationRevision++;
        if (subscribedShell is { } shell)
        {
            shell.Prefs.PropertyChanged -= OnPreferencesChanged;
            shell.PropertyChanged -= OnShellChanged;
            shell.SettingsSearch.PropertyChanged -= OnSettingsSearchChanged;
            shell.HeaderSearch.PropertyChanged -= OnHeaderSearchChanged;
            if (shell.KeepScrollPosition == captureScroll) shell.KeepScrollPosition = null;
        }
        subscribedShell = null;
        displayedPage = null;
        menuRootOffset = default;
        menuCategoryTitle = null;
        menuNavigationRevision++;
        captureScroll = null;
    }

    /// <summary>
    /// Motion Android : transition native Avalonia non bloquante.
    /// Onglets du bas, raccourcis et pages utilisent le même mouvement court,
    /// tandis que l'utilisateur peut déjà toucher la nouvelle page.
    /// </summary>
    private void ApplyTransition()
    {
        if (subscribedShell is not { } shell || shell.PhoneTabSwitch || !shell.Prefs.EffectiveAnimations || !shell.Prefs.PageTransitions)
        {
            PhoneHost.PageTransition = null;
            return;
        }

        // Les durées restent bornées même si l'utilisateur choisit « Douce ».
        // Aucun Task.Delay ni animation de toute la fenêtre : le menu demeure aussi réactif que les onglets.
        // Le contenu reste en place : seul un fondu bref accompagne la navigation confirmée.
        // Aucun glissement ni zoom des cartes lors du toucher ou du défilement.
        PhoneHost.PageTransition = new Infrastructure.SharedAxisTransition(
            TimeSpan.FromMilliseconds(Math.Clamp(150 * shell.Prefs.SpeedFactor, 110, 190)), 0, lightweight: true, initialOpacity: 0.92);
    }

    private void OnPreferencesChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs args)
    {
        if (args.PropertyName is nameof(Infrastructure.Preferences.EffectiveAnimations) or nameof(Infrastructure.Preferences.PageTransitions) or nameof(Infrastructure.Preferences.Speed))
            ApplyTransition();
    }

    private void OnShellChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs args)
    {
        // Les principaux onglets remplacent leur contenu sans fondu ni double vue ;
        // les transitions restent disponibles pour les pages de détail.
        if (args.PropertyName == nameof(ShellViewModel.PhoneTabSwitch)) ApplyTransition();
        if (args.PropertyName == nameof(ShellViewModel.PhonePage) && subscribedShell is { } shell)
        {
            var next = shell.PhonePage;
            if (ReferenceEquals(displayedPage, next)) return;
            if (displayedPage is { } previous)
                scrollPositions.GetValue(previous, static _ => new ScrollPosition()).Offset = PhoneScroll.Offset;
            displayedPage = next;
            var revision = ++navigationRevision;
            var interaction = scrollInteractionRevision;
            if (PhoneScroll.Offset != default) PhoneScroll.Offset = default;
            if (next is not null && scrollPositions.TryGetValue(next, out var saved) && saved.Offset != default)
            {
                var offset = saved.Offset;
                // Les limites du défilement appartiennent à la page suivante après sa mesure.
                Avalonia.Threading.Dispatcher.UIThread.Post(() =>
                {
                    if (ReferenceEquals(Shell, shell) && navigationRevision == revision
                        && scrollInteractionRevision == interaction) PhoneScroll.Offset = offset;
                }, Avalonia.Threading.DispatcherPriority.Loaded);
            }
        }
        if (args.PropertyName == nameof(ShellViewModel.PhoneTabs)) QueueAlignBottomTabs();
        if (args.PropertyName == nameof(ShellViewModel.PhoneMenuOpen) && subscribedShell is { PhoneMenuOpen: false })
        {
            menuRootOffset = default;
            menuCategoryTitle = null;
            menuNavigationRevision++;
            MenuScroll.Offset = default;
        }
        if (args.PropertyName == nameof(ShellViewModel.ActivePhoneMenuBlock) && subscribedShell is { } menuShell)
        {
            var revision = ++menuNavigationRevision;
            if (menuShell.ActivePhoneMenuBlock is { } block)
            {
                if (menuCategoryTitle is null) menuRootOffset = MenuScroll.Offset;
                menuCategoryTitle = block.Title;
                MenuScroll.Offset = default;
            }
            else
            {
                var previous = menuCategoryTitle;
                menuCategoryTitle = null;
                var offset = menuRootOffset;
                Avalonia.Threading.Dispatcher.UIThread.Post(() =>
                {
                    if (!ReferenceEquals(Shell, menuShell) || menuNavigationRevision != revision ||
                        !menuShell.PhoneMenuOpen || !menuShell.PhoneMenuAtRoot || menuShell.SettingsSearch.IsOpen) return;
                    var target = MenuPanel.GetVisualDescendants().OfType<Button>()
                        .FirstOrDefault(b => b.IsEffectivelyVisible && b.Classes.Contains("phonecategorycard")
                            && b.DataContext is PhoneMenuBlockVm vm && vm.Title == previous);
                    target?.Focus();
                    MenuScroll.Offset = offset;
                }, Avalonia.Threading.DispatcherPriority.Loaded);
            }
        }
    }

    private void OnSettingsSearchChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(PhoneSettingsSearchVm.IsOpen) or nameof(PhoneSettingsSearchVm.Query))
        {
            if (subscribedShell is not { } shell || !ReferenceEquals(sender, shell.SettingsSearch)
                || !shell.SettingsSearch.IsOpen) return;
            var focus = e.PropertyName == nameof(PhoneSettingsSearchVm.IsOpen);
            Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                // Une demande différée d'un ancien compte ne doit jamais déplacer
                // le défilement ni ouvrir le clavier dans le compte suivant.
                if (!ReferenceEquals(subscribedShell, shell) || !ReferenceEquals(Shell, shell)
                    || !shell.SettingsSearch.IsOpen) return;
                MenuScroll.Offset = default;
                if (focus) MenuSearchBox.Focus();
            }, Avalonia.Threading.DispatcherPriority.Loaded);
        }
    }

    private void OnHeaderSearchChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(PhoneHeaderSearchVm.IsOpen)
            || subscribedShell is not { } shell || !ReferenceEquals(sender, shell.HeaderSearch)
            || !shell.HeaderSearch.IsOpen) return;
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            if (ReferenceEquals(subscribedShell, shell) && ReferenceEquals(Shell, shell)
                && shell.HeaderSearch.IsOpen) ContextSearchBox.Focus();
        }, Avalonia.Threading.DispatcherPriority.Loaded);
    }

    private void OnContextSearchKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape || Shell is not { } shell) return;
        shell.HeaderSearch.Close.Execute(null);
        e.Handled = true;
    }

    // Le bouton mobile utilise directement la préférence existante. Le thème
    // effectif est indispensable lorsque l'utilisateur suit le système.
    private void OnHomeThemeToggle(object? sender, RoutedEventArgs e)
    {
        if (Shell is not { ShowPhoneThemeToggle: true } shell) return;
        shell.Prefs.Theme = ActualThemeVariant == Avalonia.Styling.ThemeVariant.Dark ? "light" : "dark";
    }

    private void UpdateHomeThemeIcon()
    {
        var dark = ActualThemeVariant == Avalonia.Styling.ThemeVariant.Dark;
        PhoneThemeIcon.Kind = dark ? Material.Icons.MaterialIconKind.WeatherSunny : Material.Icons.MaterialIconKind.WeatherNight;
        var action = dark ? "Activer le thème clair" : "Activer le thème sombre";
        ToolTip.SetTip(PhoneThemeToggle, action);
        Avalonia.Automation.AutomationProperties.SetName(PhoneThemeToggle, action);
    }

    private void OnPageBackClick(object? sender, RoutedEventArgs e) => Shell?.TryGoBackOnPhone();

    private void OnMenuCategoryBackClick(object? sender, RoutedEventArgs e) => Shell?.ReturnToPhoneMenuRoot();

    /// <summary>Le clavier entre dans le résultat sans ouvrir de recherche globale.</summary>
    private void OnSettingsSearchKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && Shell?.SettingsSearch.IsOpen == true)
        {
            Shell.SettingsSearch.Reset();
            e.Handled = true;
        }
        else if (e.Key == Key.Enter && Shell is { } shell && shell.SettingsSearch.Results.Count > 0)
        {
            var result = shell.SettingsSearch.Results[0];
            if (result.Open.CanExecute(null)) result.Open.Execute(null);
            e.Handled = true;
        }
    }

    private bool tabAlignmentQueued;

    private void QueueAlignBottomTabs()
    {
        if (tabAlignmentQueued) return;
        tabAlignmentQueued = true;
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            tabAlignmentQueued = false;
            if (subscribedShell == Shell && Shell is not null) AlignBottomTabs();
        }, Avalonia.Threading.DispatcherPriority.Loaded);
    }

    private void AlignBottomTabs()
    {
        if (Shell is not { } shell || TabGrid.Bounds.Width <= 0) return;
        var count = shell.PhoneTabs.Count + 1; // dernier onglet = Menu
        // Un rôle sans raccourci conserve un bouton Menu centré, sans
        // réutiliser la largeur d'un autre compte.
        var width = count <= 1 ? TabGrid.Bounds.Width : TabGrid.Bounds.Width / count;
        if (double.IsNaN(MenuTab.Width) || Math.Abs(MenuTab.Width - width) > 0.5)
            MenuTab.Width = width;
    }

    private ShellViewModel? Shell => DataContext as ShellViewModel;

    private void OnMenuActionClick(object? sender, RoutedEventArgs e)
    {
        // Les pages, onglets, accordéons et résultats de recherche exécutent
        // leur propre commande native. Seules les actions du ruban peuvent
        // ouvrir un formulaire/choix/export sans changer Shell.Current.
        if (e.Handled || e.Source is not Button { DataContext: RibbonCommandVm } button
            || Shell is not { IsLoggedIn: true, IsLocked: false } shell
            || button.Command is not { } command) return;
        var parameter = button.CommandParameter;
        if (!command.CanExecute(parameter)) return;

        // Capturer et exécuter la commande exacte avant la disparition des
        // visuels. Marquer l'événement pour que Button.OnClick ne l'exécute
        // pas de nouveau. Il ne faut jamais remplacer une action par une page.
        e.Handled = true;
        command.Execute(parameter);
        if (ReferenceEquals(Shell, shell) && shell.PhoneMenuOpen)
            shell.PhoneMenuOpen = false;
    }

    private void OnMenuClick(object? sender, RoutedEventArgs e) => Shell?.TogglePhoneMenu();

    private void OnActionsClick(object? sender, RoutedEventArgs e) => Shell?.ShowPageSheet();

    private void OnPersonalAttendanceClick(object? sender, RoutedEventArgs e)
    {
        if (Shell is { StudentOnly: false } shell) _ = shell.OpenPointageAsync();
    }

    private void OnAccountClick(object? sender, RoutedEventArgs e)
    {
        if (Shell is not { } shell) return;
        shell.PhoneMenuOpen = false;
        shell.OpenBackstage();
    }

    private async void OnLogoutClick(object? sender, RoutedEventArgs e)
    {
        if (Shell is not { } shell) return;
        try { await shell.LogoutAsync(); }
        catch (Exception ex)
        {
            // Ne jamais laisser remonter une exception hors de l'événement Android.
            System.Diagnostics.Trace.WriteLine($"SCOLIA : déconnexion mobile ({ex.GetType().Name}) : {ex.Message}");
            shell.Notify("La déconnexion a rencontré une erreur. Réessayez.");
        }
    }

    private void OnScrimPressed(object? sender, PointerPressedEventArgs e) => Shell?.CloseSheet();

    private void OnSheetCancel(object? sender, RoutedEventArgs e) => Shell?.CloseSheet();
}
