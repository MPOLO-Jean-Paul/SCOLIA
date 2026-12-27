using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Material.Icons;
using Material.Icons.Avalonia;
using Scolia.Bureau.Infrastructure;
using Scolia.Bureau.Views;

internal static class MobileMotionCapture
{
    public static void Run(string output, bool scrollOnly = false)
    {
        var oldMobile = Platform.IsMobile;
        var oldPhone = PhoneLayout.Active;
        var oldHaptic = Platform.Haptic;
        var checks = 0;
        void Check(string label, bool ok)
        {
            if (!ok) throw new InvalidOperationException(label);
            checks++;
        }
        try
        {
            if (!scrollOnly)
            foreach (var (mobile, dark, width) in new[] { (true, false, 320), (true, true, 390), (true, false, 820), (true, true, 1024), (false, false, 1024) })
            foreach (var kinds in new[] { "cardbutton", "tooltile", "settingsentry", "workspacerow",
                "mobilemetriccard", "mobileactionrow", "phonerow", "phonecategory",
                "phoneicon", "phonetab", "sheetitem", "authprimary",
                "primary", "quiet", "outline", "danger", "stickyaction", "autheye", "row", "listrow" }.Chunk(4))
            {
                Platform.IsMobile = mobile;
                PhoneLayout.Set(mobile);
                Application.Current!.RequestedThemeVariant = dark ? ThemeVariant.Dark : ThemeVariant.Light;
                var taps = 0;
                Platform.Haptic = kind => { if (kind == HapticKind.Tap) taps++; };
                var view = new MainView();
                var scaler = view.FindControl<LayoutTransformControl>("Scaler")!;
                scaler.Classes.Set("anim", true);
                scaler.Classes.Set("phone", mobile);
                var stack = new StackPanel { Spacing = 12, Margin = new Thickness(18) };
                stack.Children.Add(new TextBlock { Text = "SCOLIA · Contact et navigation", FontSize = 18 });
                var samples = new List<(Button Button, Image Artwork, MaterialIcon Glyph)>();
                foreach (var kind in kinds)
                {
                    var image = new Image { Source = FluentGlyphs.ArtworkFor(MaterialIconKind.Home), Width = 24, Height = 24 };
                    image.Classes.Add("featureillustration");
                    var glyph = new MaterialIcon { Kind = MaterialIconKind.ArrowLeft, Width = 20, Height = 20, Foreground = Brushes.RoyalBlue };
                    var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, VerticalAlignment = VerticalAlignment.Center };
                    row.Children.Add(image); row.Children.Add(glyph); row.Children.Add(new TextBlock { Text = "Ouvrir une fonctionnalité", VerticalAlignment = VerticalAlignment.Center });
                    var frame = new Border { Child = row };
                    if (kind is "cardbutton" or "tooltile") frame.Classes.AddRange(["toolcard", "feature"]);
                    var button = new Button { Content = frame, Width = 280, Height = 72, HorizontalAlignment = HorizontalAlignment.Left };
                    ToolTip.SetTip(button, "Ouvrir une fonctionnalité");
                    button.Classes.Add(kind);
                    stack.Children.Add(button);
                    samples.Add((button, image, glyph));
                }
                var area = new Grid { Name = "DesktopArea" };
                area.Children.Add(stack);
                scaler.Child = area;
                var window = new Window { Width = width, Height = 640, Content = view };
                window.Show();
                Pump(window, 260);
                Check("Le contrôle conserve les animations actives", scaler.Classes.Contains("anim"));
                foreach (var (button, image, glyph) in samples)
                {
                    window.MouseMove(new Point(4, 4)); Pump(window, 220);
                    var before = new[] { Bounds(button, window), Bounds(image, window), Bounds(glyph, window) };
                    var appearance = Appearance(button);
                    var center = before[0].Center;
                    var clicks = 0;
                    button.Click += (_, _) => clicks++;
                    var initialTaps = taps;
                    window.MouseMove(center); Pump(window, 220);
                    if (!mobile)
                    {
                        if (button.Classes.Contains("cardbutton"))
                            Check("Le contrôle témoin desktop exerce bien le survol", !Same(before[1], Bounds(image, window)));
                        continue;
                    }
                    Check("Mobile : aucun mouvement au passage du pointeur", Stable());
                    Check("Mobile : aucune info-bulle automatique sur les commandes", !ToolTip.GetServiceEnabled(button));
                    Check("Mobile : couleurs et contours stables au passage du pointeur", appearance == Appearance(button));
                    Check("Mobile : le passage ne lance aucune action", clicks == 0 && taps == initialTaps);
                    window.MouseDown(center, MouseButton.Left); Pump(window, 180);
                    Check($"Mobile {string.Join(',', button.Classes)} ({string.Join(',', scaler.Classes)}) : positions au premier contact "
                        + $"{string.Join(';', before)} -> {Bounds(button, window)};{Bounds(image, window)};{Bounds(glyph, window)}", Stable());
                    Check("Mobile : aucune vibration avant le clic confirmé", taps == initialTaps && clicks == 0);
                    window.MouseMove(new Point(4, 4)); window.MouseUp(new Point(4, 4), MouseButton.Left); Pump(window, 220);
                    Check("Mobile : un geste abandonné ne déclenche rien", clicks == 0 && taps == initialTaps && Stable());
                    window.MouseMove(center); window.MouseDown(center, MouseButton.Left); window.MouseUp(center, MouseButton.Left); Pump(window, 60);
                    const int expectedHaptic = 1;
                    Check("Mobile : un appui confirmé exécute une seule action", clicks == 1 && taps == initialTaps + expectedHaptic);
                    Check("Mobile : le retour tactile ne déplace pas le contenu", Stable());
                    window.MouseMove(new Point(4, 4)); Pump(window, 260);
                    var beforeTouch = clicks;
                    var beforeContact = Appearance(button);
                    using (var contact = window.TouchBegin(center))
                    {
                        for (var frame = 0; frame < 6; frame++)
                        {
                            Pump(window, 16);
                            Check("Mobile : aucun effet visuel tant que le toucher n'est pas confirmé", Stable() && Appearance(button) == beforeContact);
                            Check("Mobile : aucun retour de confirmation au premier contact", clicks == beforeTouch && taps == initialTaps + expectedHaptic);
                        }
                        window.TouchMove(contact, new Point(4, 4));
                        Pump(window, 16);
                        window.TouchEnd(contact, new Point(4, 4));
                    }
                    Pump(window, 80);
                    Check("Mobile : un glissement tactile abandonné ne lance aucune action", clicks == beforeTouch);
                    using (var contact = window.TouchBegin(center)) window.TouchEnd(contact, center);
                    Pump(window, 80);
                    Check("Mobile : un toucher réel confirme une seule action", clicks == beforeTouch + 1);
                    Check("Mobile : les sous-éléments restent solidaires après le toucher", Stable());
                    Check("Mobile : le retour tactile suit le clic réel", taps == initialTaps + 2 * expectedHaptic);
                    var beforeCancel = clicks;
                    using (window.TouchBegin(center)) { }
                    Pump(window, 60);
                    Check("Mobile : un contact annulé ne déclenche pas la fonctionnalité", clicks == beforeCancel);
                    window.FocusManager?.Focus(null);
                    button.Focus(NavigationMethod.Tab);
                    Pump(window, 20);
                    Check($"Le focus clavier reste accessible ({string.Join(',', button.Classes)}, focusable={button.Focusable}, focused={button.IsFocused})", button.IsFocused && button.Classes.Contains(":focus-visible"));
                    bool Stable() => Same(before[0], Bounds(button, window)) && Same(before[1], Bounds(image, window)) && Same(before[2], Bounds(glyph, window));
                }
                using var bitmap = new RenderTargetBitmap(new PixelSize(width, 640));
                bitmap.Render(window);
                bitmap.Save(Path.Combine(output, $"contact-{(mobile ? "mobile" : "desktop")}-{width}-{(dark ? "sombre" : "clair")}-{kinds[0]}.png"));
                window.Close();
                Console.WriteLine($"OK {(mobile ? "Android" : "desktop")} {width} {(dark ? "sombre" : "clair")} : {string.Join(", ", kinds)}.");
            }
            VerifyScrolling(Check);
            VerifySelection(Check);
            ConfirmedClickCapture.Run(output, Check);
        }
        finally { Platform.IsMobile = oldMobile; PhoneLayout.Set(oldPhone); Platform.Haptic = oldHaptic; }
        Console.WriteLine($"OK {checks} contrôles : cartes stables, gestes annulés, clic confirmé et témoin desktop.");
    }

    private static void VerifyScrolling(Action<string, bool> check)
    {
        Platform.IsMobile = true;
        PhoneLayout.Set(true);
        var clicks = 0;
        var content = new StackPanel { Spacing = 8 };
        for (var i = 0; i < 24; i++)
        {
            var button = new Button { Content = $"Fonctionnalité {i + 1}", Height = 64,
                HorizontalAlignment = HorizontalAlignment.Stretch };
            button.Classes.Add("phonerow");
            button.Click += (_, _) => clicks++;
            content.Children.Add(button);
        }
        var scroll = new ScrollViewer { Content = content };
        var view = new MainView();
        view.FindControl<LayoutTransformControl>("Scaler")!.Child = scroll;
        var window = new Window { Width = 390, Height = 640, Content = view };
        window.Show();
        try
        {
            Pump(window, 100);
            var start = new Point(180, 480);
            var end = new Point(180, 240);
            var appearance = Appearance(content);
            using (var contact = window.TouchBegin(start))
            {
                Pump(window, 16);
                check("Le premier contact ne colore ni ne comprime une ligne avant le défilement", Appearance(content) == appearance);
                window.TouchMove(contact, new Point(180, 440)); Pump(window, 30);
                check("Les lignes restent visuellement neutres au début du défilement", Appearance(content) == appearance);
                window.TouchMove(contact, new Point(180, 340)); Pump(window, 30);
                check("Le passage du doigt sur les lignes ne crée aucun effet d'appui", Appearance(content) == appearance);
                window.TouchMove(contact, end); Pump(window, 30);
                window.TouchEnd(contact, end);
            }
            Pump(window, 100);
            check("Un glissement sur les lignes fait réellement défiler le contenu", scroll.Offset.Y > 0);
            check("Le défilement tactile n'ouvre aucune fonctionnalité", clicks == 0);
            check("La liste conserve son contenu après le geste", content.Children.Count == 24);
            Console.WriteLine($"OK défilement tactile natif : offset={scroll.Offset.Y:F1}, clics={clicks}.");
        }
        finally { window.Close(); }
    }

    private static void VerifySelection(Action<string, bool> check)
    {
        Platform.IsMobile = true;
        PhoneLayout.Set(true);
        var items = Enumerable.Range(1, 16).Select(i => new ListBoxItem
        {
            Content = $"Rubrique {i}", Height = 64,
            HorizontalContentAlignment = HorizontalAlignment.Stretch
        }).ToArray();
        var list = new ListBox { ItemsSource = items, SelectedIndex = 0 };
        var view = new MainView();
        view.FindControl<LayoutTransformControl>("Scaler")!.Child = list;
        var window = new Window { Width = 390, Height = 640, Content = view };
        window.Show();
        try
        {
            Pump(window, 100);
            var center = Bounds(items[1], window).Center;
            var appearance = Appearance(list);
            using (var contact = window.TouchBegin(center))
            {
                Pump(window, 16);
                check("Une rubrique reste neutre tant que le toucher n'est pas confirmé", Appearance(list) == appearance);
                check("Le premier contact ne change pas la rubrique sélectionnée", list.SelectedIndex == 0);
                window.TouchMove(contact, new Point(center.X, center.Y + 100));
                Pump(window, 30);
                window.TouchEnd(contact, new Point(center.X, center.Y + 100));
            }
            Pump(window, 100);
            check("Un glissement ne sélectionne aucune autre rubrique", list.SelectedIndex == 0);
            center = Bounds(items[1], window).Center;
            using (var contact = window.TouchBegin(center)) window.TouchEnd(contact, center);
            Pump(window, 80);
            check("Un toucher confirmé sélectionne la rubrique demandée", list.SelectedIndex == 1 && items[1].IsSelected);
            Console.WriteLine("OK rubriques tactiles : sélection au toucher confirmé, glissement neutre.");
        }
        finally { window.Close(); }
    }

    private static Rect Bounds(Control control, Window window)
        => new Rect(control.Bounds.Size).TransformToAABB(control.TransformToVisual(window) ?? throw new InvalidOperationException("Contrôle non attaché."));
    private static string Appearance(Control root)
        => string.Join(";", root.GetSelfAndVisualDescendants().OfType<Control>().Select(control => control switch
        {
            Border border => $"{border.Background}/{border.BorderBrush}/{border.BoxShadow}",
            Avalonia.Controls.Primitives.TemplatedControl templated => $"{templated.Background}/{templated.Foreground}/{templated.BorderBrush}",
            TextBlock text => $"{text.Foreground}",
            _ => ""
        }));
    private static bool Same(Rect a, Rect b) => Math.Abs(a.X - b.X) < .01 && Math.Abs(a.Y - b.Y) < .01 && Math.Abs(a.Width - b.Width) < .01 && Math.Abs(a.Height - b.Height) < .01;
    private static void Pump(Window window, int milliseconds)
    {
        var until = Environment.TickCount64 + milliseconds;
        do { Dispatcher.UIThread.RunJobs(); window.UpdateLayout(); AvaloniaHeadlessPlatform.ForceRenderTimerTick(); Thread.Sleep(8); }
        while (Environment.TickCount64 < until);
    }
}
