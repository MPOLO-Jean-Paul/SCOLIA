using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.VisualTree;

namespace Scolia.Bureau.Infrastructure;

/// <summary>Retour tactile du téléphone : léger au toucher, net pour une réussite, distinct pour un refus.</summary>
public enum HapticKind { Tap, Success, Error }

/// <summary>
/// Retour au clic confirmé : une onde part du point de contact sur le bouton, puis s'efface.
/// Chaque bouton mobile éligible donne aussi une légère vibration selon les réglages système. L'onde ne gêne jamais le clic :
/// elle est dessinée au-dessus, sans capter le pointeur, et disparaît seule.
/// </summary>
public static class TouchFeedback
{
    /// <summary>Durée de l'onde : assez longue pour être vue, assez courte pour ne jamais retenir l'œil.</summary>
    public static readonly TimeSpan RippleTime = TimeSpan.FromMilliseconds(160);

    /// <summary>Branche l'onde sur tout l'écran ; <paramref name="enabled"/> suit le réglage « Animations ».</summary>
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Control, RippleAdorner> Active = new();
    private sealed record Contact(Point Origin);
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Control, Contact> Contacts = new();
    private sealed class FeedbackSettings(Func<bool> enabled, Action? haptic, bool allButtons)
    {
        public Func<bool> Enabled { get; set; } = enabled;
        public Action? Haptic { get; set; } = haptic;
        public bool AllButtons { get; set; } = allButtons;
    }
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Control, FeedbackSettings> Roots = new();
    private static bool installed;

    public static void Attach(Control root, Func<bool> enabled, Action? haptic = null, bool allButtons = false)
    {
        if (Roots.TryGetValue(root, out var settings))
        {
            settings.Enabled = enabled;
            settings.Haptic = haptic;
            settings.AllButtons = allButtons;
            return;
        }
        Roots.Add(root, new FeedbackSettings(enabled, haptic, allButtons));
        if (!installed)
        {
            installed = true;
            // Au clic confirmé, avant les gestionnaires du bouton et sa commande :
            // une navigation immédiate ne doit pas perdre la confirmation tactile.
            Button.ClickEvent.AddClassHandler<Button>(OnConfirmedClick, RoutingStrategies.Bubble, handledEventsToo: true);
        }
        root.AddHandler(InputElement.PointerPressedEvent, (_, e) =>
        {
            if (e.Source is not Visual source) return;
            if (Target(source) is not Button target || !target.IsEffectivelyEnabled) return;
            Contacts.Remove(target);
            Contacts.Add(target, new Contact(e.GetPosition(target)));
        }, RoutingStrategies.Tunnel, handledEventsToo: true);
        // Le premier contact peut devenir un défilement : aucune onde, vibration ou
        // animation avant que le bouton ait effectivement confirmé son clic.
    }

    private static void OnConfirmedClick(Button button, RoutedEventArgs args)
    {
        if (args.Source is not Visual source || Target(source) is not Button target || target != button || !target.IsEffectivelyEnabled) return;
        var settings = target.GetSelfAndVisualAncestors().OfType<Control>()
            .Select(control => Roots.TryGetValue(control, out var value) ? value : null)
            .FirstOrDefault(value => value is not null);
        if (settings is null) return;
        var origin = Contacts.TryGetValue(target, out var contact) ? contact.Origin
            : new Point(target.Bounds.Width / 2, target.Bounds.Height / 2);
        Contacts.Remove(target);
        // La vibration suit les réglages du téléphone, pas ceux des animations ; l'onde suit les animations.
        if (settings.AllButtons || target.Classes.Contains("primary") ||
            target.Classes.Contains("stickyaction") || target.Classes.Contains("ownerprimary"))
            settings.Haptic?.Invoke();
        if (settings.Enabled()) Ripple(target, origin);
    }

    /// <summary>Le bouton sous le doigt ; jamais un champ de saisie.</summary>
    private static Control? Target(Visual source)
    {
        foreach (var visual in source.GetSelfAndVisualAncestors())
        {
            if (visual is TextBox or ScrollBar or Slider) return null;
            if (visual is Control control && control.Classes.Contains("noripple")) return null;
            if (visual is Button) return (Control)visual;
        }
        return null;
    }

    private static void Ripple(Control target, Point origin)
    {
        if (AdornerLayer.GetAdornerLayer(target) is not { } layer) return;
        var light = target.Classes.Contains("primary") || target.Classes.Contains("stickyaction") || target.Classes.Contains("danger") || target.Classes.Contains("ownerprimary");
        var color = light ? Color.FromArgb(70, 255, 255, 255)
            : target.TryFindResource("AccentBrush", target.ActualThemeVariant, out var res) && res is ISolidColorBrush brush
                ? Color.FromArgb(44, brush.Color.R, brush.Color.G, brush.Color.B)
                : Color.FromArgb(44, 31, 77, 216);
        var radius = target is TemplatedControl templated ? templated.CornerRadius : default;
        var ripple = new RippleAdorner(origin, color, radius) { IsHitTestVisible = false };
        AdornerLayer.SetAdornedElement(ripple, target);
        AdornerLayer.SetIsClipEnabled(ripple, false);
        // Au maximum une onde par cible ; les appuis répétés ne multiplient pas les timers.
        if (Active.TryGetValue(target, out var previous)) previous.Stop();
        Active.Add(target, ripple);
        layer.Children.Add(ripple);
        void TargetDetached(object? sender, VisualTreeAttachmentEventArgs args) => ripple.Stop();
        target.DetachedFromVisualTree += TargetDetached;
        ripple.Play(() =>
        {
            target.DetachedFromVisualTree -= TargetDetached;
            layer.Children.Remove(ripple);
            if (Active.TryGetValue(target, out var current) && ReferenceEquals(current, ripple))
                Active.Remove(target);
        });
    }

    private sealed class RippleAdorner(Point origin, Color color, CornerRadius corner) : Control
    {
        private readonly Stopwatch watch = new();
        private Action? completed;

        public void Play(Action done)
        {
            completed = done;
            DetachedFromVisualTree += OnDetached;
            watch.Start();
            if (TopLevel.GetTopLevel(this) is { } top)
                top.RequestAnimationFrame(_ => Tick(top));
            else Stop();
        }

        private void OnDetached(object? sender, VisualTreeAttachmentEventArgs e) => Stop();

        private void Tick(TopLevel top)
        {
            if (completed is null) return;
            if (!IsEffectivelyVisible || TopLevel.GetTopLevel(this) != top || watch.Elapsed >= RippleTime)
            {
                Stop();
                return;
            }
            InvalidateVisual();
            top.RequestAnimationFrame(_ => Tick(top));
        }

        public void Stop()
        {
            var done = completed;
            completed = null;
            DetachedFromVisualTree -= OnDetached;
            done?.Invoke();
        }

        public override void Render(DrawingContext context)
        {
            var bounds = new Rect(Bounds.Size);
            if (bounds.Width <= 0 || bounds.Height <= 0) return;
            var t = Math.Clamp(watch.Elapsed / RippleTime, 0, 1);
            // L'onde grandit vite puis ralentit ; elle s'efface pendant la seconde moitié.
            var grow = 0.12 + 0.88 * (1 - Math.Pow(1 - t, 3));
            var dx = Math.Max(Math.Abs(origin.X), Math.Abs(bounds.Width - origin.X));
            var dy = Math.Max(Math.Abs(origin.Y), Math.Abs(bounds.Height - origin.Y));
            var far = Math.Sqrt(dx * dx + dy * dy);
            var alpha = t < 0.5 ? 1 : 1 - (t - 0.5) / 0.5;
            var brush = new SolidColorBrush(color, alpha);
            using var clip = context.PushClip(new RoundedRect(bounds, corner));
            // Impulsion légère visible dès la première image du clic confirmé.
            // Elle reste dans la carte et ne transforme ni son texte ni son icône.
            context.DrawRectangle(new SolidColorBrush(color, 0.28 * (1 - t)), null, bounds, corner.TopLeft, corner.TopLeft);
            context.DrawEllipse(brush, null, origin, far * grow, far * grow);
        }
    }
}
