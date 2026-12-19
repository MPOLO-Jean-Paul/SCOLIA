using System.Security.Cryptography;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Scolia.Bureau.Infrastructure;

internal static class ConfirmedClickCapture
{
    public static void Run(string output, Action<string, bool> check)
    {
        Platform.IsMobile = true;
        PhoneLayout.Set(true);
        var oldHaptic = Platform.Haptic;
        var oldSystemAnimations = Platform.SystemAnimationsEnabled;
        try
        {
            foreach (var dark in new[] { false, true })
            {
                Application.Current!.RequestedThemeVariant = dark ? ThemeVariant.Dark : ThemeVariant.Light;
                var enabled = true;
                var taps = 0;
                var clicks = 0;
                Platform.Haptic = _ => taps++;
                var button = new Button { Content = "Ouvrir une fonctionnalité", Width = 300, Height = 64 };
                button.Classes.Add("primary");
                var holder = new Border { Child = button };
                var root = new Grid { Children = { holder } };
                TouchFeedback.Attach(root, () => enabled && Platform.SystemAnimationsEnabled(),
                    () => Platform.Haptic?.Invoke(HapticKind.Tap), allButtons: true);
                var window = new Window { Width = 390, Height = 480, Content = root };
                window.Show();
                try
                {
                    Pump(window, 250);
                    var layer = AdornerLayer.GetAdornerLayer(button)!;
                    var bounds = Bounds(button, window);
                    var center = bounds.Center;
                    var feedbackBeforeAction = false;
                    button.Click += (_, _) =>
                    {
                        clicks++;
                        feedbackBeforeAction = Effects(layer) == 1;
                    };
                    var neutral = Pixels(window);
                    using (var contact = window.TouchBegin(center))
                    {
                        Pump(window, 60);
                        check("Un doigt maintenu ne lance aucune animation", Pixels(window) == neutral && Effects(layer) == 0 && clicks == 0 && taps == 0);
                        window.TouchEnd(contact, center);
                    }
                    Pump(window, 25);
                    check("La confirmation visuelle précède le traitement de la fonctionnalité", feedbackBeforeAction);
                    check("Le clic confirmé produit une impulsion visible sans déplacer le bouton", Pixels(window) != neutral && Bounds(button, window) == bounds);
                    check("Un clic confirmé exécute une seule action et un seul retour tactile", clicks == 1 && taps == 1);
                    Save(window, Path.Combine(output, $"clic-confirme-{(dark ? "sombre" : "clair")}.png"));
                    Pump(window, (int)TouchFeedback.RippleTime.TotalMilliseconds + 100);
                    check("L'impulsion s'efface sans laisser de couleur ni d'élément superposé", Pixels(window) == neutral && Effects(layer) == 0);

                    using (var contact = window.TouchBegin(center))
                    {
                        window.TouchMove(contact, new Point(4, 4));
                        Pump(window, 30);
                        check("Un glissement reste neutre à l'écran", Pixels(window) == neutral && Effects(layer) == 0);
                        window.TouchEnd(contact, new Point(4, 4));
                    }
                    Pump(window, 30);
                    check("Un glissement abandonné ne produit ni clic ni vibration", clicks == 1 && taps == 1 && Effects(layer) == 0);

                    TouchFeedback.Attach(root, () => enabled && Platform.SystemAnimationsEnabled(),
                        () => Platform.Haptic?.Invoke(HapticKind.Tap), allButtons: true);
                    for (var i = 0; i < 3; i++)
                    {
                        using var contact = window.TouchBegin(center);
                        window.TouchEnd(contact, center);
                        Pump(window, 15);
                    }
                    check("Des clics rapprochés n'empilent pas les effets ni les branchements", clicks == 4 && taps == 4 && Effects(layer) == 1);
                    Pump(window, (int)TouchFeedback.RippleTime.TotalMilliseconds + 100);
                    check("Les effets des clics rapprochés sont nettoyés", Effects(layer) == 0 && Pixels(window) == neutral);

                    enabled = false;
                    using (var contact = window.TouchBegin(center)) window.TouchEnd(contact, center);
                    Pump(window, 25);
                    check("Le réglage Animations est respecté sans empêcher l'action", clicks == 5 && taps == 5 && Effects(layer) == 0 && Pixels(window) == neutral);
                    enabled = true;
                    Platform.SystemAnimationsEnabled = () => false;
                    using (var contact = window.TouchBegin(center)) window.TouchEnd(contact, center);
                    Pump(window, 25);
                    check("Android peut désactiver le mouvement en gardant le clic et son retour tactile", clicks == 6 && taps == 6 && Effects(layer) == 0 && Pixels(window) == neutral);
                    Platform.SystemAnimationsEnabled = oldSystemAnimations;
                    // Les actions secondaires doivent bénéficier du même retour
                    // confirmé que les commandes principales.
                    button.Classes.Remove("primary");
                    Pump(window, 200);
                    var ordinaryNeutral = Pixels(window);
                    using (var contact = window.TouchBegin(center))
                    {
                        window.TouchEnd(contact, center);
                    }
                    Pump(window, 25);
                    check("Un bouton secondaire confirme aussi son clic", clicks == 7 && taps == 7 && Effects(layer) == 1);
                    Pump(window, (int)TouchFeedback.RippleTime.TotalMilliseconds + 100);
                    check("Le bouton secondaire retrouve son état initial", Effects(layer) == 0 && Pixels(window) == ordinaryNeutral);
                    button.Click += (_, args) =>
                    {
                        args.Handled = true;
                        holder.Child = new TextBlock { Text = "Fonctionnalité ouverte" };
                    };
                    using (var contact = window.TouchBegin(center)) window.TouchEnd(contact, center);
                    Pump(window, 30);
                    check("Une navigation immédiate reçoit aussi sa confirmation de clic", feedbackBeforeAction && clicks == 8 && taps == 8);
                    check("La navigation ne laisse pas d'onde sur la nouvelle page", Effects(layer) == 0);
                    Console.WriteLine($"OK clic confirmé {(dark ? "sombre" : "clair")} : impulsion visible, navigation immédiate, gestes neutres et nettoyage.");
                }
                finally { window.Close(); }
                VerifyNavigationFade(check);
            }
        }
        finally
        {
            Platform.Haptic = oldHaptic;
            Platform.SystemAnimationsEnabled = oldSystemAnimations;
        }
    }

    private static int Effects(AdornerLayer layer)
        => layer.Children.Count(control => control.GetType().Name == "RippleAdorner");

    private static void VerifyNavigationFade(Action<string, bool> check)
    {
        var previous = new Border { Width = 300, Height = 120, Child = new TextBlock { Text = "Précédent" } };
        var next = new Border { Width = 300, Height = 120, Child = new TextBlock { Text = "Fonctionnalité ouverte" } };
        var window = new Window { Width = 390, Height = 480, Content = new Grid { Children = { previous, next } } };
        var oldSystemAnimations = Platform.SystemAnimationsEnabled;
        window.Show();
        try
        {
            Pump(window, 50);
            var bounds = Bounds(next, window);
            next.IsVisible = false;
            var transition = new SharedAxisTransition(TimeSpan.FromMilliseconds(150), 0, lightweight: true, initialOpacity: 0.92);
            var animation = transition.Start(previous, next, true, CancellationToken.None);
            Pump(window, 25);
            check("La fonctionnalité s'ouvre avec un fondu court et reste lisible", next.IsVisible && !previous.IsVisible && next.Opacity >= 0.92 && next.Opacity < 1);
            check("Le fondu d'ouverture ne déplace pas le contenu", Bounds(next, window) == bounds);
            Pump(window, 220);
            check("Le fondu se termine sans retenir l'interface", animation.IsCompletedSuccessfully && Math.Abs(next.Opacity - 1) < 0.001 && Bounds(next, window) == bounds);
            Platform.SystemAnimationsEnabled = () => false;
            var instant = transition.Start(next, previous, false, CancellationToken.None);
            check("La navigation est immédiate si le système désactive les animations", instant.IsCompletedSuccessfully
                && previous.IsVisible && !next.IsVisible && previous.Opacity == 1);
        }
        finally
        {
            Platform.SystemAnimationsEnabled = oldSystemAnimations;
            window.Close();
        }
    }

    private static Rect Bounds(Control control, Window window)
        => new Rect(control.Bounds.Size).TransformToAABB(control.TransformToVisual(window)!.Value);

    private static string Pixels(Window window)
    {
        using var bitmap = new RenderTargetBitmap(new PixelSize((int)window.Width, (int)window.Height));
        bitmap.Render(window);
        using var buffer = new MemoryStream();
        bitmap.Save(buffer);
        return Convert.ToHexString(SHA256.HashData(buffer.ToArray()));
    }

    private static void Save(Window window, string path)
    {
        using var bitmap = new RenderTargetBitmap(new PixelSize((int)window.Width, (int)window.Height));
        bitmap.Render(window);
        bitmap.Save(path);
    }

    private static void Pump(Window window, int milliseconds)
    {
        var until = Environment.TickCount64 + milliseconds;
        do
        {
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Thread.Sleep(8);
        }
        while (Environment.TickCount64 < until);
    }
}
