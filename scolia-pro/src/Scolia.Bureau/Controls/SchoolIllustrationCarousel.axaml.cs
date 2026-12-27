using System.ComponentModel;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using Avalonia.Styling;
using Avalonia.VisualTree;
using Material.Icons;
using Scolia.Bureau.Infrastructure;
using Scolia.Bureau.ViewModels;

namespace Scolia.Bureau.Controls;

/// <summary>
/// Illustrations locales et facultatives. Aucun téléchargement, aucun chiffre ni photo d'établissement
/// prétendument réel. Les images ne sont décodées que lorsque la carte entre dans le viewport.
/// </summary>
public partial class SchoolIllustrationCarousel : UserControl
{
    private sealed record Slide(Uri Asset, string Caption);
    private IReadOnlyList<Slide> slides = [];
    private string? visualProfile;
    private Guid? visualSession;
    private static readonly IBrush ActiveLight = new SolidColorBrush(Color.Parse("#2D5BBD"));
    private static readonly IBrush IdleLight = new SolidColorBrush(Color.Parse("#91A8C8"));
    private static readonly IBrush ActiveDark = new SolidColorBrush(Color.Parse("#91C3FF"));
    private static readonly IBrush IdleDark = new SolidColorBrush(Color.Parse("#5D7488"));
    private readonly DispatcherTimer playback = new() { Interval = SchoolCarouselPolicy.Dwell };
    private readonly Dictionary<int, Bitmap> visibleImages = [];
    private readonly List<Border> indicators = [];
    private HomePage? home;
    private ShellViewModel? shell;
    private Rect visibleViewport;
    private bool attached;
    private bool paused;
    private bool pointerOver;
    private bool keyboardFocus;
    private bool presented = true;
    private bool windowActive = true;
    private int index;
    private bool slideLoaded;
    private Window? window;
    private IPointer? pointer;
    private Point start;
    private bool horizontal;
    private bool vertical;

    public SchoolIllustrationCarousel()
    {
        InitializeComponent();
        // La session authentifiée, et non une valeur de démonstration ou un
        // serveur détecté sur le réseau, détermine la famille d'illustrations.
        IsVisible = false;
        ActualThemeVariantChanged += (_, _) => UpdateIndicators();
        AddHandler(KeyDownEvent, OnCarouselKeyDown, RoutingStrategies.Tunnel);
        playback.Tick += (_, _) =>
        {
            if (ShouldPlay) Advance(1, animate: true);
            else playback.Stop();
        };
        DataContextChanged += (_, _) => { if (attached) ConnectHome(); };
        EffectiveViewportChanged += (_, e) =>
        {
            visibleViewport = e.EffectiveViewport;
            RefreshVisibility();
        };
        SizeChanged += (_, _) =>
        {
            if (ImageArea.Bounds.Width > 0)
                PhotoArea.Height = Math.Clamp(ImageArea.Bounds.Width * 428 / 870, 100, 240);
            RefreshVisibility();
        };
        ImageArea.PointerPressed += OnImagePressed;
        ImageArea.PointerMoved += OnImageMoved;
        ImageArea.PointerReleased += OnImageReleased;
        ImageArea.PointerCaptureLost += (_, _) => EndPointer();
        PointerEntered += (_, e) => { if (e.Pointer.Type == PointerType.Mouse) { pointerOver = true; RefreshPlayback(); } };
        PointerExited += (_, e) => { if (e.Pointer.Type == PointerType.Mouse) { pointerOver = false; RefreshPlayback(); } };
        // L'utilisateur qui manoeuvre le clavier garde le texte et l'illustration stables.
        GotFocus += (_, e) => { keyboardFocus = e.NavigationMethod is NavigationMethod.Tab or NavigationMethod.Directional; RefreshPlayback(); };
        LostFocus += (_, _) => Dispatcher.UIThread.Post(() =>
        {
            if (!IsKeyboardFocusWithin) keyboardFocus = false;
            RefreshPlayback();
        }, DispatcherPriority.Loaded);
    }

    /// <summary>False si le lot approuvé n'a pas été fourni à la compilation.</summary>
    public bool HasSlides => slides.Count > 0;
    internal string? VisualInstitutionType => visualProfile;
    internal Uri? ActiveAsset => HasSlides ? slides[index].Asset : null;
    internal bool IsAutoplayRunning => playback.IsEnabled;
    internal int ActiveSlideIndex => index;
    internal int SlideCount => slides.Count;
    internal int LoadedImageCount => visibleImages.Count;

    private bool OnScreen
    {
        get
        {
            if (!attached || !IsEffectivelyVisible || Bounds.Width <= 0 || Bounds.Height <= 0) return false;
            var overlap = visibleViewport.Intersect(new Rect(Bounds.Size));
            return overlap.Width > 0 && overlap.Height >= Math.Min(48, Bounds.Height);
        }
    }

    private bool IsActiveHome => home is not null && shell is not null && shell.IsLoggedIn
        && ReferenceEquals(shell.Current, home) && shell.Phone && !shell.IsLocked && !shell.Opening
        && !shell.HasDialog && !shell.HasSheet && !shell.PhoneMenuOpen && !shell.BackstageOpen;
    private bool IsPresented => presented && windowActive && Platform.IsInForeground?.Invoke() != false;
    private bool MotionAllowed => shell?.Prefs.EffectiveAnimations == true;
    private bool ShouldPlay => SchoolCarouselPolicy.CanAutoplay(slides.Count, OnScreen, IsPresented, IsActiveHome,
        MotionAllowed, paused, pointerOver || pointer is not null || keyboardFocus);

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        attached = true;
        presented = Platform.IsInForeground?.Invoke() != false;
        window = TopLevel.GetTopLevel(this) as Window;
        windowActive = window?.IsActive != false;
        if (window is not null)
        {
            window.Activated += OnWindowActivated;
            window.Deactivated += OnWindowDeactivated;
        }
        Platform.PresentationChanged += OnPresentationChanged;
        ConnectHome();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        attached = false;
        pointerOver = keyboardFocus = false;
        playback.Stop();
        EndPointer();
        Platform.PresentationChanged -= OnPresentationChanged;
        if (window is not null)
        {
            window.Activated -= OnWindowActivated;
            window.Deactivated -= OnWindowDeactivated;
            window = null;
        }
        DisconnectHome();
        ReleaseImages();
        visibleViewport = default;
        base.OnDetachedFromVisualTree(e);
    }

    private void ConnectHome()
    {
        DisconnectHome();
        home = DataContext as HomePage;
        shell = home?.CarouselShell;
        if (shell is not null)
        {
            shell.PropertyChanged += OnShellChanged;
            shell.Prefs.PropertyChanged += OnPrefsChanged;
        }
        RefreshProfile();
        RefreshVisibility();
    }

    private void RefreshProfile()
    {
        var session = shell?.Session;
        var nextProfile = session?.IllustrationInstitutionType;
        var nextSession = session?.Id;
        if (visualProfile == nextProfile && visualSession == nextSession) return;
        playback.Stop();
        ReleaseImages();
        visualProfile = nextProfile;
        visualSession = nextSession;
        paused = false;
        index = 0;
        // Ne retenir que les actifs de ce type : un ancien compte ou un profil
        // inconnu ne reçoit jamais les portraits d'un autre enseignement.
        slides = SchoolArtCatalog.For(nextProfile)
            .Select(s => new Slide(SchoolArtCatalog.AssetUri(s), s.Caption))
            .Where(s => AssetLoader.Exists(s.Asset)).ToArray();
        ProfileHeading.Text = SchoolArtCatalog.HeadingFor(nextProfile);
        SlideCaption.Text = HasSlides ? slides[0].Caption : string.Empty;
        IsVisible = HasSlides;
        BuildIndicators();
        UpdatePlayButton();
        RefreshVisibility();
    }

    private void DisconnectHome()
    {
        if (shell is not null)
        {
            shell.PropertyChanged -= OnShellChanged;
            shell.Prefs.PropertyChanged -= OnPrefsChanged;
        }
        shell = null;
        home = null;
    }

    private void OnShellChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(ShellViewModel.Current) or nameof(ShellViewModel.Session) or nameof(ShellViewModel.IsLoggedIn)
            or nameof(ShellViewModel.SchoolTitle) or nameof(ShellViewModel.SchoolLine)) RefreshProfile();
        if (e.PropertyName is nameof(ShellViewModel.Current) or nameof(ShellViewModel.Phone)
            or nameof(ShellViewModel.IsLoggedIn) or nameof(ShellViewModel.Opening) or nameof(ShellViewModel.IsLocked)
            or nameof(ShellViewModel.HasDialog) or nameof(ShellViewModel.HasSheet) or nameof(ShellViewModel.PhoneMenuOpen)
            or nameof(ShellViewModel.BackstageOpen))
            RefreshVisibility();
    }

    private void OnPrefsChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(Preferences.EffectiveAnimations) or nameof(Preferences.Animations))
        {
            if (!MotionAllowed) SlideHost.PageTransition = null;
            UpdatePlayButton();
            RefreshPlayback();
        }
    }

    private void OnWindowActivated(object? sender, EventArgs e) { windowActive = true; RefreshVisibility(); }
    private void OnWindowDeactivated(object? sender, EventArgs e) { windowActive = false; RefreshVisibility(); }

    private void OnPresentationChanged(bool foreground)
    {
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(() => OnPresentationChanged(foreground));
            return;
        }
        if (!attached) return;
        presented = foreground;
        RefreshVisibility();
    }

    private void RefreshVisibility()
    {
        if (!HasSlides) return;
        if (!OnScreen || !IsPresented || !IsActiveHome)
        {
            playback.Stop();
            pointer = null;
            horizontal = vertical = false;
            ReleaseImages();
            return;
        }
        if (!slideLoaded) ShowSlide(animate: false);
        UpdatePlayButton();
        RefreshPlayback();
    }

    private void RefreshPlayback()
    {
        if (ShouldPlay)
        {
            if (!playback.IsEnabled) playback.Start();
        }
        else playback.Stop();
    }

    private void BuildIndicators()
    {
        indicators.Clear();
        SlideButtons.Children.Clear();
        for (var i = 0; i < slides.Count; i++)
        {
            var mark = new Border
            {
                Width = 6, Height = 4, CornerRadius = new CornerRadius(2),
                HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center,
                VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
                IsHitTestVisible = false,
            };
            indicators.Add(mark);
            SlideButtons.Children.Add(mark);
        }
        UpdateIndicators();
    }

    private void UpdateIndicators()
    {
        ProgressButton.IsVisible = slides.Count > 1;
        if (slides.Count == 0) return;
        var dark = ActualThemeVariant == ThemeVariant.Dark;
        for (var i = 0; i < indicators.Count; i++)
        {
            var mark = indicators[i];
            var selected = i == index;
            mark.Width = selected ? 20 : 6;
            mark.Background = selected ? (dark ? ActiveDark : ActiveLight) : (dark ? IdleDark : IdleLight);
        }
        var label = $"Illustration {index + 1} sur {slides.Count} : {slides[index].Caption}. Afficher la suivante.";
        AutomationProperties.SetName(ProgressButton, label);
        ToolTip.SetTip(ProgressButton, label);
    }

    private void OnNext(object? sender, RoutedEventArgs e) => Advance(1, animate: MotionAllowed);

    private void OnCarouselKeyDown(object? sender, KeyEventArgs e)
    {
        if (slides.Count < 2 || e.Key is not (Key.Left or Key.Right)) return;
        e.Handled = true;
        Advance(e.Key == Key.Right ? 1 : -1, animate: MotionAllowed);
    }

    private void OnTogglePlayback(object? sender, RoutedEventArgs e)
    {
        if (!MotionAllowed || slides.Count < 2) return;
        paused = !paused;
        UpdatePlayButton();
        RefreshPlayback();
    }

    private void UpdatePlayButton()
    {
        PlayButton.IsVisible = slides.Count > 1;
        PlayButton.IsEnabled = MotionAllowed && slides.Count > 1;
        var action = !MotionAllowed ? "Défilement automatique désactivé avec les animations"
            : paused ? "Reprendre le carrousel" : "Mettre le carrousel en pause";
        PlayIcon.Kind = paused || !MotionAllowed ? MaterialIconKind.PlayOutline : MaterialIconKind.Pause;
        AutomationProperties.SetName(PlayButton, action);
        ToolTip.SetTip(PlayButton, action);
    }

    private void Advance(int direction, bool animate)
    {
        if (!OnScreen || !IsPresented || !IsActiveHome || slides.Count < 2) return;
        Select(SchoolCarouselPolicy.StepIndex(index, slides.Count, direction), animate);
    }

    private void Select(int target, bool animate)
    {
        if (!OnScreen || !IsPresented || !IsActiveHome || target < 0 || target >= slides.Count || target == index) return;
        index = target;
        playback.Stop();
        ShowSlide(animate && MotionAllowed);
        RefreshPlayback();
    }

    private void ShowSlide(bool animate)
    {
        if (!HasSlides) return;
        var slide = slides[index];
        if (!visibleImages.TryGetValue(index, out var next))
        {
            try
            {
                using var stream = AssetLoader.Open(slide.Asset);
                // Décodage paresseux, au plus trois images de 720 px de large pendant
                // la consultation (≈ 3,1 Mo pour des illustrations 2:1).
                // Le cache est libéré dès que la carte devient invisible.
                next = Bitmap.DecodeToWidth(stream, 720);
                visibleImages.Add(index, next);
            }
            catch (Exception ex) when (ex is IOException or ArgumentException or InvalidOperationException)
            {
                // Ne pas substituer une image fictive ni faire disparaître les KPI.
                SlideCaption.Text = "Illustration indisponible";
                return;
            }
        }
        SlideHost.PageTransition = animate && slideLoaded ? new CrossFade(SchoolCarouselPolicy.Fade) : null;
        SlideHost.Content = new Image { Source = next, Stretch = Stretch.Uniform, IsHitTestVisible = false };
        slideLoaded = true;
        SlideCaption.Text = slide.Caption;
        UpdateIndicators();
        AutomationProperties.SetName(ImageArea, $"{slide.Caption}, illustration {index + 1} sur {slides.Count}");
    }

    private void ReleaseImages()
    {
        if (!slideLoaded && visibleImages.Count == 0) return;
        SlideHost.PageTransition = null;
        SlideHost.Content = null;
        // L'ancien arbre de composition peut terminer un fondu en cours; attendre
        // son prochain passage UI avant de libérer les textures qu'il détenait.
        var images = visibleImages.Values.ToArray();
        visibleImages.Clear();
        slideLoaded = false;
        Dispatcher.UIThread.Post(() =>
        {
            foreach (var image in images) image.Dispose();
        }, DispatcherPriority.Background);
    }

    private void OnImagePressed(object? sender, PointerPressedEventArgs e)
    {
        if (slides.Count < 2 || e.Pointer.Type != PointerType.Touch || pointer is not null ||
            e.Source is Visual source && source.GetSelfAndVisualAncestors().Any(v => v is Button)) return;
        pointer = e.Pointer;
        start = e.GetPosition(ImageArea);
        horizontal = vertical = false;
        RefreshPlayback();
    }

    private void OnImageMoved(object? sender, PointerEventArgs e)
    {
        if (!ReferenceEquals(pointer, e.Pointer)) return;
        var delta = e.GetPosition(ImageArea) - start;
        if (!horizontal && Math.Abs(delta.Y) >= 18 && Math.Abs(delta.Y) >= Math.Abs(delta.X)) vertical = true;
        if (!horizontal && !vertical && SchoolCarouselPolicy.HasHorizontalIntent(delta.X, delta.Y))
        {
            horizontal = true;
            e.Pointer.Capture(ImageArea);
        }
        if (horizontal) e.Handled = true;
    }

    private void OnImageReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (!ReferenceEquals(pointer, e.Pointer)) return;
        var delta = e.GetPosition(ImageArea) - start;
        var direction = horizontal ? SchoolCarouselPolicy.SwipeDirection(delta.X, delta.Y) : 0;
        if (horizontal)
        {
            e.Handled = true;
            e.Pointer.Capture(null);
        }
        EndPointer();
        if (direction != 0) Advance(direction, animate: MotionAllowed);
    }

    private void EndPointer()
    {
        pointer = null;
        horizontal = vertical = false;
        RefreshPlayback();
    }
}
