using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Threading;
using Material.Icons;
using Scolia.Bureau.Controls;
using Scolia.Bureau.Infrastructure;
using Scolia.Bureau.ViewModels;

internal static class WindowsIconsCapture
{
    public static void Run(string output)
    {
        var checks = 0;
        var system = new List<MaterialIconKind>();
        var fallback = new List<MaterialIconKind>();
        var lines = new List<string> { $"OS={Environment.OSVersion}; Windows11={WindowsFluentGlyphs.UseSystemFont}" };
        void Check(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
            checks++;
        }
        Check(WindowsFluentGlyphs.OpticalSize(14) == 0 && WindowsFluentGlyphs.OpticalSize(18) == 16 &&
              WindowsFluentGlyphs.OpticalSize(22) == 20 && WindowsFluentGlyphs.OpticalSize(32) == 32, "Tailles optiques Microsoft incorrectes");
        var kinds = Enum.GetValues<MaterialIconKind>().Distinct().Where(k => WindowsFluentGlyphs.CodeFor(k).HasValue).ToArray();
        Check(kinds.Length >= 40 && kinds.All(FluentGlyphs.HasPath), "Catalogue ou secours Microsoft incomplet");
        Check(WindowsFluentGlyphs.CodeFor(MaterialIconKind.Home) == '\uE80F' &&
              WindowsFluentGlyphs.CodeFor(MaterialIconKind.Cog) == '\uE713' &&
              WindowsFluentGlyphs.CodeFor(MaterialIconKind.Magnify) == '\uE721', "Codes Microsoft incorrects");
        Check(WindowsFluentGlyphs.CodeFor(MaterialIconKind.HandCoin) is null &&
              WindowsFluentGlyphs.CodeFor(MaterialIconKind.CertificateOutline) is null, "Une fonction spécifique a perdu son dessin");

        // Comparaison réelle des pixels à 100%, 125% et 200%, dans des cases carrées ou rectangulaires.
        foreach (var kind in kinds)
        {
            Platform.IsMobile = false;
            var available = WindowsFluentGlyphs.TryGetSystemGlyph(kind, out var face, out var glyph);
            if (available)
            {
                Check(face?.FamilyName == WindowsFluentGlyphs.SystemFamily && glyph != 0, $"Police substituée : {kind}");
                system.Add(kind);
            }
            else fallback.Add(kind);
            foreach (var side in new[] { 16, 18, 20, 22, 24, 32 })
            foreach (var density in new[] { 1d, 1.25d, 2d })
            {
                var size = new Size(side + 8, side);
                var width = (int)Math.Ceiling(size.Width * density);
                var height = (int)Math.Ceiling(size.Height * density);
                Platform.IsMobile = false;
                var desktop = Render(new FluentIcon { Kind = kind, Foreground = Brushes.White }, size, width, height, density);
                var fromData = Render(new FluentIcon { Data = FluentGlyphs.For(kind), Foreground = Brushes.White }, size, width, height, density);
                Check(desktop.SequenceEqual(fromData), $"PathIcon et Kind divergents : {kind}");
                Platform.IsMobile = true;
                Check(!WindowsFluentGlyphs.TryGetSystemGlyph(kind, out _, out _), $"Police Windows active sur mobile : {kind}");
                var mobile = Render(new FluentIcon { Kind = kind, Foreground = Brushes.White }, size, width, height, density);
                Platform.IsMobile = false;
                if (!available)
                    Check(desktop.SequenceEqual(mobile), $"Fallback vectoriel altéré : {kind}");
                else
                {
                    var reference = new SystemReference(kind);
                    var expected = Render(reference, size, width, height, density);
                    Check(reference.Drawn && desktop.SequenceEqual(expected), $"Glyphe Segoe non utilisé : {kind}");
                }
                var ink = Enumerable.Range(0, desktop.Length / 4).Where(i => desktop[i * 4 + 3] > 40).ToArray();
                Check(ink.Length > 4 && ink.Min(i => i % width) > 0 && ink.Max(i => i % width) < width - 1,
                    $"Glyphe invisible/coupé : {kind} {side} x{density}");
            }
        }
        Platform.IsMobile = false;
        var installed = FontManager.Current.SystemFonts.Any(f => string.Equals(f.Name, WindowsFluentGlyphs.SystemFamily, StringComparison.OrdinalIgnoreCase));
        lines.Add($"Police système annoncée par Avalonia : {installed}");
        if (installed && WindowsFluentGlyphs.UseSystemFont)
            Check(system.Contains(MaterialIconKind.Home) && system.Contains(MaterialIconKind.Cog) && system.Contains(MaterialIconKind.Magnify),
                "La police système annonce Segoe Fluent Icons mais ses glyphes de base ne sont pas accessibles");
        // Le même premier plan hérité reste visible en contraste élevé. Aucun brush gris
        // n'est imposé par le moteur d'icônes Windows (ni par le fallback vectoriel).
        foreach (var dark in new[] { false, true })
        {
            Application.Current!.RequestedThemeVariant = dark ? ThemeVariant.Dark : ThemeVariant.Light;
            var foreground = dark ? Brushes.White : Brushes.Black;
            var background = new SolidColorBrush(Color.Parse(dark ? "#111A28" : "#F3F3F3"));
            var grid = new UniformGrid { Columns = 5 };
            foreach (var (page, kind) in FeatureVisuals.PageIcons)
            {
                var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
                row.Children.Add(new Image { Source = FluentGlyphs.ArtworkFor(kind), Width = 32, Height = 32 });
                foreach (var side in new[] { 16, 20, 24 })
                    row.Children.Add(new FluentIcon { Kind = kind, Width = side, Height = side, Foreground = foreground });
                var panel = new StackPanel { Spacing = 6 };
                panel.Children.Add(new TextBlock { Text = page == typeof(GuidedUsePage) ? "Aide et prise en main" : FluentIconCapture.Label(page), FontSize = 12, Foreground = foreground });
                panel.Children.Add(row);
                grid.Children.Add(new Border { Padding = new Thickness(10), Child = panel });
            }
            var panelRoot = new StackPanel { Spacing = 10, Margin = new Thickness(20) };
            panelRoot.Children.Add(new TextBlock { FontSize = 22, Foreground = foreground, Text = "SCOLIA Pro · Icônes du bureau" });
            panelRoot.Children.Add(new TextBlock { FontSize = 13, Foreground = foreground, Text = system.Count > 0
                ? $"Segoe Fluent Icons installé · {system.Count} glyphes disponibles · SVG Microsoft pour le reste"
                : "Aperçu de secours · SVG Microsoft Fluent MIT · police système indisponible" });
            panelRoot.Children.Add(grid);
            var window = new Window { Width = 1200, Height = 1020, Background = background, Content = panelRoot };
            window.Show();
            window.Width = 1200;
            window.Height = 1020;
            for (var i = 0; i < 4; i++) { Dispatcher.UIThread.RunJobs(); window.UpdateLayout(); AvaloniaHeadlessPlatform.ForceRenderTimerTick(); }
            using var bitmap = new RenderTargetBitmap(new PixelSize(1200, 1020));
            bitmap.Render(window);
            bitmap.Save(Path.Combine(output, dark ? "bureau-icones-sombre.png" : "bureau-icones-clair.png"));
            window.Close();
            foreach (var kind in new[] { MaterialIconKind.Home, MaterialIconKind.Cog, MaterialIconKind.Magnify })
            {
                // Sur Windows, ClearType peut produire des franges RVB et plusieurs pixels
                // partiellement couverts. Mesurer leur contraste une fois composités sur une
                // vraie surface opaque (noire ou blanche), pas exiger un canal alpha arbitraire.
                var canvasBrush = dark ? Brushes.Black : Brushes.White;
                var canvasColor = dark ? Colors.Black : Colors.White;
                var pixels = Render(new Border { Background = canvasBrush,
                    Child = new FluentIcon { Kind = kind, Foreground = foreground } }, new Size(24, 24), 24, 24, 1);
                var contrasts = Enumerable.Range(0, pixels.Length / 4).Select(i => ThemeContrast.Ratio(
                    Color.FromRgb(pixels[i * 4 + 2], pixels[i * 4 + 1], pixels[i * 4]), canvasColor)).ToArray();
                var visible = contrasts.Count(ratio => ratio >= 3);
                lines.Add($"Contraste {kind} {(dark ? "sombre" : "clair")} : {visible} pixels ≥ 3:1, max={contrasts.Max():F2}");
                Check(visible >= 5 && contrasts.Max() >= 4.5, $"Contraste du premier plan perdu : {kind} ({visible} pixels, max={contrasts.Max():F2})");
            }
        }
        lines.Add($"Segoe Fluent Icons réel : {system.Count} symboles : {string.Join(", ", system)}");
        lines.Add($"SVG de secours : {fallback.Count} symboles : {string.Join(", ", fallback)}");
        lines.Add($"OK {checks} contrôles, dont les pixels mobiles identiques au fallback desktop.");
        File.WriteAllLines(Path.Combine(output, "windows-icons.txt"), lines);
        foreach (var line in lines) Console.WriteLine(line);
    }

    private static byte[] Render(Control icon, Size size, int width, int height, double density)
    {
        icon.Measure(size);
        icon.Arrange(new Rect(size));
        return FluentIconCapture.Render(icon, width, height, density);
    }

    private sealed class SystemReference(MaterialIconKind kind) : Control
    {
        internal bool Drawn { get; private set; }
        public override void Render(DrawingContext context) =>
            Drawn = WindowsFluentGlyphs.TryDraw(context, kind, Brushes.White, new Rect(Bounds.Size));
    }
}
