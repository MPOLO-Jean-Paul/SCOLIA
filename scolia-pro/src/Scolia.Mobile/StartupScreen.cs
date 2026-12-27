using Android.Animation;
using Android.App;
using Android.Graphics;
using Android.Graphics.Drawables;
using Android.Provider;
using Android.Views;
using Android.Widget;
using Scolia.Bureau.Infrastructure;
using Scolia.Bureau.ViewModels;
using AndroidView = Android.Views.View;

namespace Scolia.Mobile;

/// <summary>
/// Présente un seul écran de chargement habillé avant la première page Avalonia prête.
/// Les trois points ne changent que d'opacité : aucune mesure ni mise en page à chaque image.
/// </summary>
internal sealed class StartupScreen : FrameLayout
{
    private readonly Activity activity;
    private readonly CancellationTokenSource lifetime = new();
    private readonly List<ObjectAnimator> pulses = [];
    private readonly TextView status;
    private readonly LinearLayout dots;
    private readonly Button retry;
    private readonly float animationScale;
    private readonly LogoAssemblyView logo;
    private readonly List<AndroidView> intro = [];
    private readonly TaskCompletionSource introDone = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource firstFrame = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private TaskCompletionSource? destinationDraw;
    private bool introStarted;
    private ObjectAnimator? fade;
    private bool closed;
    private bool active = true;

    /// <summary>Apparition puis fondu courts, sans temporisation supplémentaire lorsque la page est prête.</summary>
    private const int IntroFade = 220;
    private const int FadeOut = 180;

    public StartupScreen(Activity activity) : base(activity)
    {
        this.activity = activity;
        animationScale = ReadAnimationScale(activity);
        // Palette claire inspirée des interfaces iOS récentes, sans supposer un moteur Liquid Glass natif.
        // Le contenu n'est jamais affiché avant la première image Avalonia prête.
        // Une surface totalement opaque peut suspendre le rendu Avalonia situé en dessous.
        // Le fond reste visuellement plein (alpha 254/255), sans empêcher la composition.
        SetBackgroundColor(Color.Argb(254, 246, 248, 252));
        Clickable = true;
        Focusable = true;

        // Le paysage et les grands caractères gardent le logo et les trois points visibles, sans débordement.
        var scroll = new ScrollView(activity) { FillViewport = true };
        AddView(scroll, new FrameLayout.LayoutParams(LayoutParams.MatchParent, LayoutParams.MatchParent));
        var content = new LinearLayout(activity) { Orientation = Orientation.Vertical };
        content.SetGravity(GravityFlags.Center);
        content.SetPadding(Dp(24), Dp(24), Dp(24), Dp(24));
        scroll.AddView(content, new ScrollView.LayoutParams(LayoutParams.MatchParent, LayoutParams.WrapContent));

        // Le dessin vectoriel reprend exactement le symbole SCOLIA utilisé dans Avalonia.
        // Il n'appartient à aucun établissement et ne remplace jamais son logo configuré.
        var markBackground = new GradientDrawable();
        markBackground.SetShape(ShapeType.Rectangle);
        markBackground.SetCornerRadius(Dp(24));
        markBackground.SetColor(Color.White);
        markBackground.SetStroke(Dp(1), Color.Rgb(219, 229, 243));
        // Un seul symbole, posé et net : aucun assemblage ni déplacement de carte.
        logo = new LogoAssemblyView(activity, dark: false) { Background = markBackground, Progress = 1f };
        logo.SetPadding(Dp(17), Dp(17), Dp(17), Dp(17));
        logo.Elevation = 0;
        content.AddView(logo, new LinearLayout.LayoutParams(Dp(88), Dp(88))
        {
            BottomMargin = Dp(22),
            Gravity = GravityFlags.CenterHorizontal,
        });

        var title = new TextView(activity) { Text = "SCOLIA Pro", TextSize = 26, Gravity = GravityFlags.Center };
        title.SetTextColor(Color.Rgb(15, 43, 107));
        title.Typeface = Typeface.Create("sans-serif-medium", TypefaceStyle.Normal);
        title.LetterSpacing = 0.015f;
        content.AddView(title, new LinearLayout.LayoutParams(LayoutParams.MatchParent, LayoutParams.WrapContent));
        intro.Add(title);

        status = new TextView(activity)
        {
            Text = string.Empty,
            Visibility = ViewStates.Gone,
            TextSize = 12,
            Gravity = GravityFlags.Center,
            AccessibilityLiveRegion = AccessibilityLiveRegion.Polite,
        };
        status.SetTextColor(Color.Rgb(91, 105, 126));
        content.AddView(status, new LinearLayout.LayoutParams(LayoutParams.MatchParent, LayoutParams.WrapContent)
        {
            TopMargin = Dp(15),
        });

        dots = new LinearLayout(activity) { Orientation = Orientation.Horizontal, ImportantForAccessibility = ImportantForAccessibility.No };
        dots.SetGravity(GravityFlags.Center);
        content.AddView(dots, new LinearLayout.LayoutParams(LayoutParams.WrapContent, Dp(24)) { TopMargin = Dp(18) });
        intro.Add(dots);
        for (var i = 0; i < 3; i++)
        {
            var shape = new GradientDrawable();
            shape.SetShape(ShapeType.Oval);
            shape.SetColor(i == 2 ? Color.Rgb(22, 157, 132) : Color.Rgb(36, 103, 220));
            var dot = new AndroidView(activity) { Background = shape, Alpha = animationScale > 0 ? 0.25f : 1f };
            dots.AddView(dot, new LinearLayout.LayoutParams(Dp(7), Dp(7)) { LeftMargin = Dp(5), RightMargin = Dp(5) });
            if (animationScale <= 0) continue;
            var pulse = ObjectAnimator.OfFloat(dot, "alpha", 0.25f, 1f, 0.25f)!;
            pulse.SetDuration(960);
            pulse.SetInterpolator(new Android.Views.Animations.AccelerateDecelerateInterpolator());
            pulse.StartDelay = i * 140;
            pulse.RepeatCount = ValueAnimator.Infinite;
            pulse.RepeatMode = ValueAnimatorRepeatMode.Restart;
            pulses.Add(pulse);
        }

        retry = new Button(activity) { Text = "Réessayer", Visibility = ViewStates.Gone };
        retry.SetMinHeight(Dp(52));
        retry.SetTextColor(Color.White);
        var retrySurface = new GradientDrawable();
        retrySurface.SetColor(Color.Rgb(23, 105, 230));
        retrySurface.SetCornerRadius(Dp(16));
        retry.Background = retrySurface;
        content.AddView(retry, new LinearLayout.LayoutParams(LayoutParams.WrapContent, LayoutParams.WrapContent) { TopMargin = Dp(16) });
        retry.Click += (_, _) =>
        {
            if (closed) return;
            var startup = Platform.StartupTask;
            // Si seule l'image attendue a expiré, ne pas recommencer le serveur ni le jumelage.
            // Si l'initialisation elle-même a échoué, sa relance reste explicite.
            if (startup is null || !startup.IsCompletedSuccessfully)
            {
                if (Platform.RetryStartup is not { } restart) { activity.Finish(); return; }
                startup = restart();
            }
            if (!firstFrame.Task.IsCompleted) Invalidate();
            retry.Visibility = ViewStates.Gone;
            dots.Visibility = ViewStates.Visible;
            status.Text = string.Empty;
            status.Visibility = ViewStates.Gone;
            Begin(startup, TimeSpan.Zero);
        };
    }

    // Émis uniquement après un démarrage natif réussi et le retrait effectif du splash.
    internal event Action? Ready;

    public void Begin(Task startup, TimeSpan minimum)
    {
        PlayIntro();
        _ = OpenAsync(startup, animationScale > 0 ? minimum : TimeSpan.Zero);
    }

    protected override void DispatchDraw(Canvas? canvas)
    {
        base.DispatchDraw(canvas);
        // Le dessin natif lui-même constitue le signal : un PostOnAnimation
        // supplémentaire peut se perdre pendant une reprise ou un changement de thème.
        if (!active || closed || canvas is null) return;
        var first = firstFrame.TrySetResult();
        if (first) StartupTrace.Mark("native-splash-first-draw");
        var destination = destinationDraw?.TrySetResult();
        if (destination == true) StartupTrace.Mark("avalonia-native-destination-draw");
        destinationDraw = null;
    }

    /// <summary>Un fondu bref révèle l'identité ; seuls les trois points restent animés.</summary>
    private void PlayIntro()
    {
        if (introStarted) { StartPulses(); return; }
        introStarted = true;
        logo.Progress = 1f;
        if (animationScale <= 0)
        {
            introDone.TrySetResult();
            return;
        }
        foreach (var view in intro.Prepend(logo))
        {
            view.Alpha = 0f;
            view.Animate()?.Alpha(1f)?.SetDuration(IntroFade)
                ?.SetInterpolator(new Android.Views.Animations.DecelerateInterpolator())?.Start();
        }
        StartPulses();
        PostDelayed(() => introDone.TrySetResult(), (long)(IntroFade * animationScale));
    }

    public void SetActive(bool value)
    {
        active = value;
        if (value && !closed) Invalidate();
        foreach (var pulse in pulses)
        {
            if (!pulse.IsStarted) continue;
            if (value) pulse.Resume();
            else pulse.Pause();
        }
    }

    private void StartPulses()
    {
        foreach (var pulse in pulses)
        {
            pulse.Start();
            if (!active) pulse.Pause();
        }
    }

    private async Task OpenAsync(Task startup, TimeSpan minimum)
    {
        var token = lifetime.Token;
        try
        {
            // Une préparation de serveur peut durer : aucun texte supplémentaire ne surcharge le logo.
            // Ce délai ne relance pas un second serveur pendant que le premier démarre.
            // La durée se compte après le premier dessin natif, pas pendant la préparation du moteur.
            var ready = StartupReadiness.WaitWithFrameRecoveryAsync(startup, minimum, WaitForPageFrameAsync,
                RecoverFrameAsync, token, firstFrame.Task);
            var patience = Task.Delay(TimeSpan.FromSeconds(12), token);
            if (await Task.WhenAny(ready, patience).ConfigureAwait(false) != ready)
                await OnUiAsync(() => { if (!closed) { status.Text = "La préparation continue. Merci de patienter…"; status.Visibility = ViewStates.Visible; } }).ConfigureAwait(false);
            await ready.ConfigureAwait(false);
            StartupTrace.Mark("startup-readiness-confirmed");
            // Terminer le fondu avant de révéler la page déjà dessinée.
            var introBudget = TimeSpan.FromMilliseconds(Math.Max(4000, (IntroFade + 1000) * Math.Max(1, animationScale)));
            await introDone.Task.WaitAsync(introBudget, token).ConfigureAwait(false);
            if (animationScale > 0)
            {
                await OnUiAsync(() =>
                {
                    fade = ObjectAnimator.OfFloat(this, "alpha", 1f, 0f);
                    fade!.SetDuration(FadeOut);
                    fade.SetInterpolator(new Android.Views.Animations.AccelerateDecelerateInterpolator());
                    fade.Start();
                }).ConfigureAwait(false);
                await Task.Delay(TimeSpan.FromMilliseconds(FadeOut * animationScale), token).ConfigureAwait(false);
            }
            await OnUiAsync(() =>
            {
                if (closed) return;
                Close();
                Ready?.Invoke();
            }).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            Android.Util.Log.Error("SCOLIA", $"Démarrage de l'application : {ex}");
            await OnUiAsync(() =>
            {
                if (closed) return;
                foreach (var pulse in pulses) pulse.Cancel();
                dots.Visibility = ViewStates.Gone;
                Alpha = 1;
                status.Visibility = ViewStates.Visible;
                var canRetry = startup.IsCompletedSuccessfully || Platform.RetryStartup is not null;
                status.Text = canRetry
                    ? "SCOLIA n'a pas pu ouvrir votre espace. Vous pouvez réessayer."
                    : "SCOLIA n'a pas pu démarrer. Fermez puis rouvrez l'application.";
                retry.Text = canRetry ? "Réessayer" : "Fermer";
                retry.Visibility = ViewStates.Visible;
            }).ConfigureAwait(false);
        }
    }

    private Task RecoverFrameAsync(CancellationToken token) => OnUiAsync(() =>
    {
        if (closed || token.IsCancellationRequested) return;
        Android.Util.Log.Warn("SCOLIA", "Première composition différée : nouvelle demande de dessin natif et Avalonia.");
        // Ne pas réduire l'opacité ni révéler une page non dessinée. Réinscrire la
        // composition de la fenêtre ET de l'écran d'attente, sans recréer l'activité.
        destinationDraw = null;
        activity.Window?.DecorView?.RequestLayout();
        activity.Window?.DecorView?.PostInvalidateOnAnimation();
        RequestLayout();
        Invalidate();
        PostInvalidateOnAnimation();
    });

    /// <summary>Attend la mise en page et une image Avalonia avant d'enlever le fond natif.</summary>
    private Task WaitForPageFrameAsync(CancellationToken token)
    {
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var registration = token.Register(() => ready.TrySetCanceled(token));
        void Request() => Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            if (closed || !active || token.IsCancellationRequested || ready.Task.IsCompleted) return;
            if (Avalonia.Application.Current?.ApplicationLifetime is Avalonia.Controls.ApplicationLifetimes.ISingleViewApplicationLifetime phone
                && phone.MainView is { } view && Avalonia.Controls.TopLevel.GetTopLevel(view) is { } top)
            {
                view.InvalidateVisual();
                top.InvalidateVisual();
                top.RequestAnimationFrame(_ => activity.RunOnUiThread(() =>
                {
                    if (closed || !active || token.IsCancellationRequested || ready.Task.IsCompleted) return;
                    // Il faut un vrai callback Avalonia, puis un dessin natif.
                    destinationDraw = ready;
                    PostInvalidateOnAnimation();
                }));
                PostInvalidateOnAnimation();
            }
            // Sans racine Avalonia attachée, attendre la prochaine demande plutôt que déclarer prêt.
        }, Avalonia.Threading.DispatcherPriority.Loaded);
        return DisposeRegistrationAsync(StartupReadiness.RequestFrameUntilReadyAsync(ready.Task,
            Request, TimeSpan.FromMilliseconds(350), token), registration);
    }

    private static async Task DisposeRegistrationAsync(Task task, CancellationTokenRegistration registration)
    {
        using (registration) await task.ConfigureAwait(false);
    }

    private Task OnUiAsync(Action action)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        activity.RunOnUiThread(() =>
        {
            try { action(); done.TrySetResult(); }
            catch (Exception ex) { done.TrySetException(ex); }
        });
        return done.Task;
    }

    private static float ReadAnimationScale(Activity activity)
    {
        if (OperatingSystem.IsAndroidVersionAtLeast(26) && !ValueAnimator.AreAnimatorsEnabled()) return 0;
        if (Avalonia.Application.Current?.ApplicationLifetime is Avalonia.Controls.ApplicationLifetimes.ISingleViewApplicationLifetime phone
            && phone.MainView?.DataContext is ShellViewModel { Prefs.Animations: false }) return 0;
        try { return Math.Clamp(Settings.Global.GetFloat(activity.ContentResolver, Settings.Global.AnimatorDurationScale, 1f), 0, 10); }
        catch (Java.Lang.SecurityException) { return 1; }
    }

    private int Dp(int value) => (int)Math.Round(value * (Resources?.DisplayMetrics?.Density ?? 1));

    public void Close()
    {
        if (closed) return;
        closed = true;
        destinationDraw = null;
        lifetime.Cancel();
        foreach (var pulse in pulses) { pulse.Cancel(); pulse.Dispose(); }
        pulses.Clear();
        fade?.Cancel();
        fade?.Dispose();
        fade = null;
        (Parent as ViewGroup)?.RemoveView(this);
        lifetime.Dispose();
    }
}
