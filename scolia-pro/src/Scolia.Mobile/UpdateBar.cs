using Android.Animation;
using Android.App;
using Android.Content.Res;
using Android.Graphics;
using Android.Graphics.Drawables;
using Android.Views;
using Android.Widget;
using AndroidX.Core.View;
#if SCOLIA_OWNER
using Resource = JPServices.Owner.Android.Resource;
#else
using Scolia.Bureau.ViewModels;
#endif

namespace Scolia.Mobile;

internal enum UpdateBarKind { Information, Ready, Error }

/// <summary>Surface Android non modale pour les décisions et le suivi de mise à jour.</summary>
internal sealed class UpdateBar : LinearLayout
{
    private readonly Activity activity;
    private readonly ProgressBar? progress;
    private readonly LinearLayout? actions;
    private readonly List<Button> buttons = [];
    private readonly Action? dismissed;
    private readonly Color foreground;
    private readonly Color muted;
    private readonly Color accent;
    private readonly Color accentText;
    private readonly Color outline;
    private readonly Color surface;
    private readonly Color pressedSurface;
    private readonly Color pressedAccent;
#if !SCOLIA_OWNER
    private readonly ShellViewModel? client;
    private readonly TextView? progressCaption;
    private readonly TextView? progressAmount;
    private View? insetContent;
    private int originalBottomMargin;
#endif
    private FrameLayout? host;
    private bool stackedActions;
    private bool closed;

    private UpdateBar(Activity activity, string title, string message, Action? dismissed,
        UpdateBarKind? kind) : base(activity)
    {
        this.activity = activity;
        this.dismissed = dismissed;
        var systemDark = (activity.Resources?.Configuration?.UiMode & Android.Content.Res.UiMode.NightMask) == Android.Content.Res.UiMode.NightYes;
#if !SCOLIA_OWNER
        client = (Avalonia.Application.Current?.ApplicationLifetime as Avalonia.Controls.ApplicationLifetimes.ISingleViewApplicationLifetime)
            ?.MainView?.DataContext as ShellViewModel;
        if (client is not null) client.PropertyChanged += ClientChanged;
        var theme = client?.Prefs.Theme ?? "system";
        var dark = theme == "dark" || theme == "system" && systemDark;
#else
        var dark = systemDark;
#endif
        surface = dark ? Color.Rgb(30, 40, 56) : Color.White;
        foreground = dark ? Color.Rgb(244, 247, 252) : Color.Rgb(24, 37, 58);
        muted = dark ? Color.Rgb(187, 200, 218) : Color.Rgb(73, 89, 112);
        outline = dark ? Color.Rgb(76, 95, 122) : Color.Rgb(207, 219, 235);
        accent = dark ? Color.Rgb(164, 199, 255) : Color.Rgb(22, 84, 180);
        accentText = dark ? Color.Rgb(10, 36, 77) : Color.White;
        pressedAccent = dark ? Color.Rgb(192, 217, 255) : Color.Rgb(14, 62, 139);
        pressedSurface = dark ? Color.Rgb(48, 63, 86) : Color.Rgb(229, 238, 251);

        Orientation = Android.Widget.Orientation.Vertical;
        if (kind is null)
        {
            // Pendant le transfert, aucun panneau ne recouvre l’application.
            ContentDescription = "Progression de la mise à jour SCOLIA";
#if !SCOLIA_OWNER
            // Légende de la ligne, sans fond de carte ni capture des gestes.
            var labels = new LinearLayout(activity)
            {
                Orientation = Android.Widget.Orientation.Horizontal,
                ImportantForAccessibility = ImportantForAccessibility.No,
            };
            labels.SetGravity(GravityFlags.Bottom);
            progressCaption = Text("Mise à jour", 12, foreground, strong: true);
            progressAmount = Text(string.Empty, 12, muted);
            progressAmount.Gravity = GravityFlags.End | GravityFlags.Bottom;
            labels.AddView(progressCaption, new LinearLayout.LayoutParams(0, LayoutParams.WrapContent, 1));
            labels.AddView(progressAmount, new LinearLayout.LayoutParams(LayoutParams.WrapContent, LayoutParams.WrapContent) { LeftMargin = Dp(8) });
            AddView(labels, new LinearLayout.LayoutParams(LayoutParams.MatchParent, LayoutParams.WrapContent) { BottomMargin = Dp(4) });
#endif
            progress = new ProgressBar(activity, null, Android.Resource.Attribute.ProgressBarStyleHorizontal)
            {
                Max = 100,
                ProgressTintList = ColorStateList.ValueOf(accent),
                IndeterminateTintList = ColorStateList.ValueOf(accent),
                ProgressBackgroundTintList = ColorStateList.ValueOf(outline),
            };
            AddView(progress, new LinearLayout.LayoutParams(LayoutParams.MatchParent, Dp(3)));
            return;
        }

        SetPadding(Dp(16), Dp(12), Dp(12), Dp(12));
        Elevation = Dp(6);
        ContentDescription = "Barre de mise à jour SCOLIA";
        Background = Shape(surface, 20, outline);

        var row = new LinearLayout(activity) { Orientation = Android.Widget.Orientation.Horizontal };
        row.SetGravity(GravityFlags.CenterVertical);
        var icon = new ImageView(activity) { ImportantForAccessibility = ImportantForAccessibility.No };
        icon.SetImageResource(kind switch
        {
            UpdateBarKind.Ready => Resource.Drawable.maj_ready,
            UpdateBarKind.Error => Resource.Drawable.maj_retry,
            _ => Resource.Drawable.maj_progress,
        });
        row.AddView(icon, new LinearLayout.LayoutParams(Dp(32), Dp(32)) { RightMargin = Dp(10) });

        var copy = new LinearLayout(activity) { Orientation = Android.Widget.Orientation.Vertical };
        var heading = Text(title, 17, foreground, strong: true);
        heading.AccessibilityLiveRegion = AccessibilityLiveRegion.Polite;
        if (OperatingSystem.IsAndroidVersionAtLeast(28)) heading.AccessibilityHeading = true;
        copy.AddView(heading);
        copy.AddView(Text(message, 13, muted),
            new LinearLayout.LayoutParams(LayoutParams.MatchParent, LayoutParams.WrapContent) { TopMargin = Dp(3) });
        row.AddView(copy, new LinearLayout.LayoutParams(0, LayoutParams.WrapContent, 1));

        var close = new ImageButton(activity) { ContentDescription = "Masquer la carte de mise à jour" };
        close.SetImageResource(Resource.Drawable.maj_close);
        close.ImageTintList = ColorStateList.ValueOf(muted);
        close.SetPadding(Dp(12), Dp(12), Dp(12), Dp(12));
        SetActionFeedback(close, primary: false, outlined: false);
        close.Click += (_, _) => Activate(close);
        row.AddView(close, new LinearLayout.LayoutParams(Dp(48), Dp(48)) { Gravity = GravityFlags.Top, LeftMargin = Dp(2) });
        AddView(row);

        actions = new LinearLayout(activity) { Orientation = Android.Widget.Orientation.Horizontal, Visibility = ViewStates.Gone };
        actions.SetGravity(GravityFlags.End);
        AddView(actions, new LinearLayout.LayoutParams(LayoutParams.MatchParent, LayoutParams.WrapContent) { TopMargin = Dp(10) });
    }

    public static UpdateBar Show(Activity activity, string title, string message,
        string? primary = null, Action? onPrimary = null, string? secondary = null, Action? onSecondary = null,
        Action? onDismiss = null, UpdateBarKind kind = UpdateBarKind.Information)
    {
        var parent = activity.FindViewById<FrameLayout>(Android.Resource.Id.Content)
            ?? throw new InvalidOperationException("Surface de l’application indisponible.");
        var bar = new UpdateBar(activity, title, message, onDismiss, kind);
        bar.AddAction(secondary, onSecondary, false);
        bar.AddAction(primary, onPrimary, true);
        bar.Attach(parent);
        return bar;
    }

    public static UpdateBar ShowProgress(Activity activity)
    {
        var parent = activity.FindViewById<FrameLayout>(Android.Resource.Id.Content)
            ?? throw new InvalidOperationException("Surface de l’application indisponible.");
        var strip = new UpdateBar(activity, string.Empty, string.Empty, null, kind: null);
        strip.Attach(parent);
        return strip;
    }

    private void Attach(FrameLayout parent)
    {
        host = parent;
#if !SCOLIA_OWNER
        if (progress is not null && parent.GetChildAt(0) is { } existing &&
            existing.LayoutParameters is FrameLayout.LayoutParams existingLayout)
        {
            insetContent = existing;
            originalBottomMargin = existingLayout.BottomMargin;
        }
#endif
        parent.AddView(this, new FrameLayout.LayoutParams(LayoutParams.MatchParent, LayoutParams.WrapContent)
        { Gravity = GravityFlags.Bottom | GravityFlags.CenterHorizontal, LeftMargin = Dp(12), RightMargin = Dp(12), BottomMargin = Dp(12) });
        parent.LayoutChange += HostChanged;
        Post(PlaceAboveSystemBars);
        var animate = !OperatingSystem.IsAndroidVersionAtLeast(26) || ValueAnimator.AreAnimatorsEnabled();
#if SCOLIA_OWNER
        animate &= JPServices.Owner.OwnerShell.SystemAnimationsEnabled();
#else
        animate &= client?.Prefs.Animations != false;
#endif
        if (animate)
        {
            Alpha = 0;
            Animate()?.Alpha(1f)?.SetDuration(150)?.Start();
        }
    }

    private TextView Text(string text, float size, Color color, bool strong = false)
    {
        var view = new TextView(activity) { Text = text, TextSize = size };
        view.SetTextColor(color);
        if (strong) view.Typeface = Typeface.Create("sans-serif-medium", TypefaceStyle.Normal);
        return view;
    }

    private GradientDrawable Shape(Color fill, int radius, Color? stroke = null)
    {
        var shape = new GradientDrawable();
        shape.SetColor(fill);
        shape.SetCornerRadius(Dp(radius));
        if (stroke is Color color) shape.SetStroke(Dp(1), color);
        return shape;
    }

    private void SetActionFeedback(View view, bool primary, bool outlined)
    {
        var states = new StateListDrawable();
        var fill = primary ? accent : Color.Transparent;
        Color? stroke = outlined ? outline : null;
        // Un appui suit le bouton natif. Le focus clavier garde son contour.
        // Un passage de pointeur n'a pas d'état visuel propre.
        states.AddState([Android.Resource.Attribute.StatePressed], Shape(primary ? pressedAccent : pressedSurface, 10, stroke));
        states.AddState([Android.Resource.Attribute.StateFocused], Shape(fill, 10, primary ? accentText : accent));
        states.AddState([], Shape(fill, 10, stroke));
        view.BackgroundTintList = null;
        view.Background = states;
        view.StateListAnimator = null;
        view.Focusable = true;
    }

    private void AddAction(string? label, Action? action, bool primary)
    {
        if (label is null || action is null || actions is null) return;
        var button = new Button(activity) { Text = label, TextSize = 14, Gravity = GravityFlags.Center };
        button.SetAllCaps(false);
        button.SetMinHeight(Dp(48));
        button.SetMinimumHeight(Dp(48));
        button.SetMinWidth(Dp(48));
        button.SetMinimumWidth(Dp(48));
        SetActionFeedback(button, primary, outlined: true);
        button.SetPadding(Dp(12), Dp(6), Dp(12), Dp(6));
        button.SetTextColor(primary ? accentText : foreground);
        button.Click += (_, _) => Activate(button, action);
        actions.AddView(button, ActionLayout(stacked: false, first: buttons.Count == 0));
        buttons.Add(button);
        actions.Visibility = ViewStates.Visible;
    }

    private void Activate(View view, Action? action = null)
    {
        if (closed) return;
        view.PerformHapticFeedback(FeedbackConstants.KeyboardTap);
        Close(notifyDismiss: action is null);
        action?.Invoke();
    }

    private LinearLayout.LayoutParams ActionLayout(bool stacked, bool first) =>
        new(stacked ? LayoutParams.MatchParent : LayoutParams.WrapContent, LayoutParams.WrapContent)
        {
            LeftMargin = !stacked && !first ? Dp(8) : 0,
            TopMargin = stacked && !first ? Dp(6) : 0,
        };

    protected override void OnMeasure(int widthMeasureSpec, int heightMeasureSpec)
    {
        var width = MeasureSpec.GetSize(widthMeasureSpec) - PaddingLeft - PaddingRight;
        var needed = Math.Max(0, buttons.Count - 1) * Dp(8);
        foreach (var button in buttons)
            needed += Math.Max(Dp(48), (int)Math.Ceiling(button.Paint?.MeasureText(button.Text ?? string.Empty) ?? 0)
                + button.PaddingLeft + button.PaddingRight + Dp(2));
        var stack = buttons.Count > 1 && MeasureSpec.GetMode(widthMeasureSpec) != MeasureSpecMode.Unspecified && needed > width;
        if (actions is not null && stack != stackedActions)
        {
            stackedActions = stack;
            actions.Orientation = stack ? Android.Widget.Orientation.Vertical : Android.Widget.Orientation.Horizontal;
            for (int i = 0; i < buttons.Count; i++)
                buttons[i].LayoutParameters = ActionLayout(stack, i == 0);
        }
        base.OnMeasure(widthMeasureSpec, heightMeasureSpec);
    }

    // La carte protège les commandes qu’elle recouvre. La ligne ne prend pas les touchers.
    public override bool OnTouchEvent(MotionEvent? e) => !closed && progress is null;

    public void SetProgress(string amount, string status, int? percent, string caption = "Mise à jour")
    {
        if (closed || progress is null) return;
        var value = percent is int p ? Math.Clamp(p, 0, 100) : (int?)null;
        var description = value is int number ? $"{amount}, {number} %. {status}" : $"{amount}. {status}";
        if (progress.ContentDescription != description) progress.ContentDescription = description;
#if !SCOLIA_OWNER
        if (progressCaption is not null && progressCaption.Text != caption)
            progressCaption.Text = caption;
        var indicator = value is int shown ? $"{shown} %" : amount;
        if (progressAmount is not null && progressAmount.Text != indicator)
            progressAmount.Text = indicator;
#endif
        if (progress.Indeterminate != (value is null))
            progress.Indeterminate = value is null;
        if (value is int position && progress.Progress != position) progress.Progress = position;
    }

    public override WindowInsets? OnApplyWindowInsets(WindowInsets? insets)
    {
        Post(PlaceAboveSystemBars);
        return base.OnApplyWindowInsets(insets);
    }

    private void HostChanged(object? sender, LayoutChangeEventArgs args) => PlaceAboveSystemBars();

#if !SCOLIA_OWNER
    protected override void OnSizeChanged(int width, int height, int oldWidth, int oldHeight)
    {
        base.OnSizeChanged(width, height, oldWidth, oldHeight);
        if (progress is not null && height != oldHeight)
            Post(PlaceAboveSystemBars);
    }

    private void SetContentInset(int addition)
    {
        if (insetContent is not { LayoutParameters: FrameLayout.LayoutParams layout } content) return;
        var bottom = originalBottomMargin + addition;
        if (layout.BottomMargin == bottom) return;
        layout.BottomMargin = bottom;
        content.LayoutParameters = layout;
    }
#endif

    private void PlaceAboveSystemBars()
    {
        if (closed || host is not { Width: > 0 } parent || LayoutParameters is not FrameLayout.LayoutParams layout) return;
        var insets = ViewCompat.GetRootWindowInsets(this)?.GetInsets(WindowInsetsCompat.Type.SystemBars());
        // Laisser les onglets de SCOLIA accessibles pendant le téléchargement.
#if !SCOLIA_OWNER
        // Les décisions restent au-dessus des onglets. La ligne possède une
        // petite zone sous l’application et ne recouvre aucun contrôle.
        var tabs = progress is null && client is { ShowApp: true, Phone: true }
            ? Dp((int)Math.Ceiling(68 * client.Prefs.Scale)) : 0;
        if (progress is not null && Height > 0) SetContentInset(Height + Dp(6));
#else
        var tabs = Dp(64);
#endif
        var left = Dp(12) + (insets?.Left ?? 0);
        var right = Dp(12) + (insets?.Right ?? 0);
        var bottom = Dp(progress is null ? 12 : 3) + (insets?.Bottom ?? 0) + tabs;
        var width = Math.Min(Dp(460), Math.Max(1, parent.Width - left - right));
        if (layout.BottomMargin == bottom && layout.Width == width && layout.LeftMargin == left && layout.RightMargin == right) return;
        layout.BottomMargin = bottom;
        layout.LeftMargin = left;
        layout.RightMargin = right;
        layout.Width = width;
        LayoutParameters = layout;
    }

    public void Close(bool notifyDismiss = true)
    {
        if (closed) return;
        closed = true;
        Animate()?.Cancel();
#if !SCOLIA_OWNER
        if (client is not null) client.PropertyChanged -= ClientChanged;
        SetContentInset(0);
        insetContent = null;
#endif
        if (host is { } parent)
        {
            parent.LayoutChange -= HostChanged;
            parent.RemoveView(this);
            host = null;
        }
        if (notifyDismiss) dismissed?.Invoke();
    }

#if !SCOLIA_OWNER
    private void ClientChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs args)
    {
        if (args.PropertyName is nameof(ShellViewModel.ShowApp) or nameof(ShellViewModel.Phone)) Post(PlaceAboveSystemBars);
    }
#endif

    private int Dp(int value) => (int)Math.Round(value * (Resources?.DisplayMetrics?.Density ?? 1));
}
