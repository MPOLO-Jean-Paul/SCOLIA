using Android.Animation;
using Android.App;
using Android.Content.Res;
using Android.Graphics;
using Android.Graphics.Drawables;
using Android.Text;
using Android.Views;
using Android.Widget;
using AndroidX.Core.View;
#if SCOLIA_OWNER
using Resource = JPServices.Owner.Android.Resource;
#else
using Scolia.Bureau.ViewModels;
#endif

namespace Scolia.Mobile;

/// <summary>Barre native non modale : seul son rectangle reçoit les touchers, sans fenêtre ni fond obscurci.</summary>
internal sealed class UpdateBar : LinearLayout
{
    private readonly Activity activity;
    private readonly TextView heading;
    private readonly TextView detail;
    private readonly ProgressBar progress;
    private readonly LinearLayout actions;
    private readonly Action? dismissed;
    private readonly Color blue;
#if !SCOLIA_OWNER
    private readonly ShellViewModel? client;
#endif
    private FrameLayout? host;
    private bool closed;

    private UpdateBar(Activity activity, string title, string message, Action? dismissed) : base(activity)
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
        blue = dark ? Color.Rgb(137, 187, 255) : Color.Rgb(0, 88, 184);
        Orientation = Android.Widget.Orientation.Vertical;
        SetPadding(Dp(14), Dp(10), Dp(10), Dp(10));
        Elevation = Dp(5);
        Clickable = true;
        ContentDescription = "Barre de mise à jour SCOLIA";
        var surface = new GradientDrawable();
        surface.SetColor(dark ? Color.Rgb(31, 39, 52) : Color.White);
        surface.SetCornerRadius(Dp(16));
        surface.SetStroke(Dp(1), dark ? Color.Rgb(67, 82, 104) : Color.Rgb(220, 229, 242));
        Background = surface;
        var row = new LinearLayout(activity) { Orientation = Android.Widget.Orientation.Horizontal };
        row.SetGravity(GravityFlags.CenterVertical);
        var icon = new ImageView(activity) { ImportantForAccessibility = ImportantForAccessibility.No };
        icon.SetImageResource(Resource.Drawable.maj_progress);
        row.AddView(icon, new LinearLayout.LayoutParams(Dp(28), Dp(28)) { RightMargin = Dp(12) });
        var copy = new LinearLayout(activity) { Orientation = Android.Widget.Orientation.Vertical };
        heading = new TextView(activity) { Text = title, TextSize = 15, AccessibilityLiveRegion = AccessibilityLiveRegion.Polite };
        heading.Typeface = Typeface.Create("sans-serif-medium", TypefaceStyle.Normal);
        heading.SetTextColor(dark ? Color.White : Color.Rgb(23, 39, 62));
        heading.SetMaxLines(2);
        detail = new TextView(activity) { Text = message, TextSize = 12, Ellipsize = TextUtils.TruncateAt.End };
        detail.SetTextColor(dark ? Color.Rgb(200, 211, 228) : Color.Rgb(83, 101, 126));
        detail.SetMaxLines(3);
        copy.AddView(heading);
        copy.AddView(detail, new LinearLayout.LayoutParams(LayoutParams.MatchParent, LayoutParams.WrapContent) { TopMargin = Dp(4) });
        row.AddView(copy, new LinearLayout.LayoutParams(0, LayoutParams.WrapContent, 1));
        var close = new ImageButton(activity) { ContentDescription = "Masquer la mise à jour", Background = new ColorDrawable(Color.Transparent) };
        close.SetImageResource(Resource.Drawable.maj_close);
        close.SetPadding(Dp(12), Dp(12), Dp(12), Dp(12));
        close.Click += (_, _) => Close();
        row.AddView(close, new LinearLayout.LayoutParams(Dp(48), Dp(48)) { Gravity = GravityFlags.Top });
        AddView(row);
        progress = new ProgressBar(activity, null, Android.Resource.Attribute.ProgressBarStyleHorizontal)
        {
            Max = 100, Visibility = ViewStates.Gone,
            ProgressTintList = ColorStateList.ValueOf(blue), IndeterminateTintList = ColorStateList.ValueOf(blue),
        };
        AddView(progress, new LinearLayout.LayoutParams(LayoutParams.MatchParent, Dp(4)) { TopMargin = Dp(10), BottomMargin = Dp(4) });
        actions = new LinearLayout(activity) { Orientation = Android.Widget.Orientation.Horizontal };
        actions.SetGravity(GravityFlags.End);
        AddView(actions, new LinearLayout.LayoutParams(LayoutParams.MatchParent, LayoutParams.WrapContent) { TopMargin = Dp(6) });
    }

    public static UpdateBar Show(Activity activity, string title, string message,
        string? primary = null, Action? onPrimary = null, string? secondary = null, Action? onSecondary = null,
        string? third = null, Action? onThird = null, Action? onDismiss = null)
    {
        var bar = new UpdateBar(activity, title, message, onDismiss);
        bar.AddAction(third, onThird, false);
        bar.AddAction(secondary, onSecondary, false);
        bar.AddAction(primary, onPrimary, true);
        bar.host = activity.FindViewById<FrameLayout>(Android.Resource.Id.Content)
            ?? throw new InvalidOperationException("Surface de l’application indisponible.");
        bar.host.AddView(bar, new FrameLayout.LayoutParams(LayoutParams.MatchParent, LayoutParams.WrapContent)
        { Gravity = GravityFlags.Bottom | GravityFlags.CenterHorizontal, LeftMargin = bar.Dp(12), RightMargin = bar.Dp(12), BottomMargin = bar.Dp(12) });
        bar.Post(bar.PlaceAboveSystemBars);
        var animate = !OperatingSystem.IsAndroidVersionAtLeast(26) || ValueAnimator.AreAnimatorsEnabled();
#if SCOLIA_OWNER
        animate &= JPServices.Owner.OwnerShell.SystemAnimationsEnabled();
#else
        animate &= bar.client?.Prefs.Animations != false;
#endif
        if (animate)
        {
            bar.Alpha = 0;
            bar.Animate()?.Alpha(1f)?.SetDuration(150)?.Start();
        }
        return bar;
    }

    private void AddAction(string? label, Action? action, bool primary)
    {
        if (label is null || action is null) return;
        var button = new Button(activity) { Text = label, TextSize = 13, StateListAnimator = null };
        button.SetAllCaps(false);
        button.SetMinHeight(Dp(48)); button.SetMinimumHeight(Dp(48)); button.SetMinWidth(0);
        button.SetPadding(Dp(4), Dp(5), Dp(4), Dp(5));
        var background = new GradientDrawable();
        background.SetCornerRadius(Dp(9));
        background.SetColor(primary ? Color.Rgb(15, 85, 210) : Color.Transparent);
        button.Background = background;
        button.SetTextColor(primary ? Color.White : blue);
        button.Click += (_, _) => { if (closed) return; Close(notifyDismiss: false); action(); };
        // Répartir la largeur selon les libellés réels, y compris le zoom de texte Android.
        var weight = Math.Max(1, (button.Paint?.MeasureText(label) ?? 1) + button.PaddingLeft + button.PaddingRight);
        actions.AddView(button, new LinearLayout.LayoutParams(0, LayoutParams.WrapContent, weight) { LeftMargin = Dp(3) });
    }

    public void SetProgress(string message, int? percent)
    {
        if (closed) return;
        if (detail.Text != message) detail.Text = message;
        progress.Visibility = ViewStates.Visible;
        progress.Indeterminate = percent is null;
        if (percent is int value) progress.Progress = Math.Clamp(value, 0, 100);
    }

    protected override void OnSizeChanged(int w, int h, int oldw, int oldh)
    {
        base.OnSizeChanged(w, h, oldw, oldh);
        Post(PlaceAboveSystemBars);
    }

    public override WindowInsets? OnApplyWindowInsets(WindowInsets? insets)
    {
        Post(PlaceAboveSystemBars);
        return base.OnApplyWindowInsets(insets);
    }

    private void PlaceAboveSystemBars()
    {
        if (closed || host is null || LayoutParameters is not FrameLayout.LayoutParams layout) return;
        var insets = ViewCompat.GetRootWindowInsets(this)?.GetInsets(WindowInsetsCompat.Type.SystemBars());
        // Laisser les onglets de SCOLIA accessibles pendant le téléchargement.
#if !SCOLIA_OWNER
        var tabs = client is { ShowApp: true, Phone: true } ? Dp((int)Math.Ceiling(68 * client.Prefs.Scale)) : 0;
#else
        var tabs = Dp(64);
#endif
        var bottom = Dp(12) + (insets?.Bottom ?? 0) + tabs;
        var width = Math.Min(Dp(600), Math.Max(Dp(120), host.Width - Dp(24) - (insets?.Left ?? 0) - (insets?.Right ?? 0)));
        if (layout.BottomMargin == bottom && layout.Width == width) return;
        layout.BottomMargin = bottom; layout.Width = width;
        LayoutParameters = layout;
    }

    public void Close(bool notifyDismiss = true)
    {
        if (closed) return;
        closed = true;
#if !SCOLIA_OWNER
        if (client is not null) client.PropertyChanged -= ClientChanged;
#endif
        host?.RemoveView(this); host = null;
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
