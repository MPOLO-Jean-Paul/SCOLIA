using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Scolia.Bureau.Api;
using Scolia.Bureau.Infrastructure;
using Scolia.Bureau.ViewModels;
using Scolia.Bureau.Views;

internal static class ReadingSpacingCapture
{
    public static void Run(string output)
    {
        var checks = new List<string>();
        void Check(string name, bool ok)
        {
            if (!ok) throw new InvalidOperationException(name);
            checks.Add(name);
        }
        var oldMobile = Platform.IsMobile;
        var oldPhone = PhoneLayout.Active;
        try
        {
            foreach (var (mobile, dark, width, scale) in new[]
            {
                (true, false, 320, 1d), (true, true, 390, 1.6),
                (false, false, 1280, 1d), (false, true, 820, 1.6),
            })
            {
                Platform.IsMobile = mobile;
                PhoneLayout.Set(mobile);
                var prefs = new Preferences { Theme = dark ? "dark" : "light", Scale = scale, Animations = false };
                using var api = new ScoliaClient(new Uri("http://127.0.0.1:1/"));
                var shell = new ShellViewModel(api, prefs) { Phone = mobile };
                var settings = new SettingsView { DataContext = new SettingsPage(shell, "texte") };
                var main = new MainView();
                var scaler = main.FindControl<LayoutTransformControl>("Scaler")!;
                scaler.Classes.Set("phone", mobile);
                var pageScroll = new ScrollViewer
                {
                    Content = new Border { Padding = new Thickness(mobile ? 12 : 20), Child = settings },
                    HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
                };
                scaler.Child = pageScroll;
                var window = new Window { Width = width, Height = 800, Content = main };
                window.Show();
                Pump(window);
                var prefix = $"{(mobile ? "mobile" : "bureau")}-{width}-{(dark ? "sombre" : "clair")}";
                var controls = settings.GetVisualDescendants().OfType<ReadingSpacingControls>().Single();
                var sliders = controls.GetVisualDescendants().OfType<Slider>().ToArray();
                Check(prefix + ": deux réglages accessibles", sliders.Length == 2);
                void Key(Key key)
                {
                    window.KeyPress(key, RawInputModifiers.None, default, null);
                    window.KeyRelease(key, RawInputModifiers.None, default, null);
                    Pump(window);
                }
                sliders[0].Focus();
                Key(Avalonia.Input.Key.Right);
                Check(prefix + ": flèche clavier, interligne par pas de 10 %", Math.Abs(prefs.LineSpacing - 1.1) < .001);
                Key(Avalonia.Input.Key.PageUp);
                Check(prefix + ": page clavier, interligne par pas de 20 %", Math.Abs(prefs.LineSpacing - 1.3) < .001);
                sliders[1].Focus();
                Key(Avalonia.Input.Key.Right);
                Check(prefix + ": flèche clavier, contenus par pas de 5 %", Math.Abs(prefs.ContentSpacing - 1.05) < .001);
                Key(Avalonia.Input.Key.PageUp);
                Check(prefix + ": page clavier, contenus par pas de 25 %", Math.Abs(prefs.ContentSpacing - 1.3) < .001);
                prefs.ResetReadingSpacing();
                pageScroll.Offset = default;
                Pump(window);
                var preview = settings.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Text?.StartsWith("Les informations restent", StringComparison.Ordinal) == true);
                var before = preview.TextLayout.Height;
                var icon = controls.GetVisualDescendants().OfType<Avalonia.Controls.Image>().FirstOrDefault();
                var iconBounds = icon?.Bounds;
                var normal = settings.GetVisualDescendants().OfType<StackPanel>().First(p => p.Spacing == 14);
                foreach (var expanded in new[] { false, true })
                {
                    sliders[0].Value = expanded ? 1.6 : 1;
                    sliders[1].Value = expanded ? 1.5 : 0.75;
                    Pump(window);
                    Check(prefix + ": curseurs appliqués " + expanded, Math.Abs(prefs.ContentSpacing - (expanded ? 1.5 : .75)) < .001 && Math.Abs(prefs.LineSpacing - (expanded ? 1.6 : 1)) < .001);
                    Check(prefix + ": espacement effectif " + expanded, Math.Abs(normal.Spacing - 14 * prefs.ContentSpacing) < .01);
                    Check(prefix + ": interligne effectif " + expanded, !expanded || preview.TextLayout.Height > before + 2);
                    Check(prefix + ": icônes stables " + expanded, icon is null || (icon.Bounds.Size == iconBounds!.Value.Size));
                    Check(prefix + ": curseurs contenus " + expanded, sliders.All(s => s.Bounds.Width > 0 && s.Bounds.Width <= width && s.Bounds.Height >= 44));
                    Check(prefix + ": aucun texte horizontal hors page " + expanded, settings.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible && t.Bounds.Width > 0).All(t =>
                    {
                        var point = t.TranslatePoint(default, window);
                        return point is null || (point.Value.X >= -1 && point.Value.X + t.Bounds.Width <= width + 1);
                    }));
                    using var bitmap = new RenderTargetBitmap(new PixelSize(width, 800));
                    bitmap.Render(window);
                    bitmap.Save(Path.Combine(output, $"lecture-{prefix}-{(expanded ? "aere" : "compact")}.png"));
                }
                prefs.Save();
                var restored = Preferences.Load();
                Check(prefix + ": réglages conservés après relecture", restored.LineSpacing == 1.6 && restored.ContentSpacing == 1.5 && restored.Scale == scale);
                var storedPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SCOLIA", "bureau.json");
                var saved = File.ReadAllText(storedPath);
                try
                {
                    var legacy = System.Text.Json.Nodes.JsonNode.Parse(saved)!;
                    legacy.AsObject().Remove("LineSpacing");
                    legacy.AsObject().Remove("ContentSpacing");
                    File.WriteAllText(storedPath, legacy.ToJsonString());
                    var upgraded = Preferences.Load();
                    Check(prefix + ": anciennes préférences compatibles", upgraded.LineSpacing == 1 && upgraded.ContentSpacing == 1 && upgraded.Scale == scale && upgraded.Theme == prefs.Theme);
                }
                finally { File.WriteAllText(storedPath, saved); }
                var reset = controls.FindControl<Button>("ResetSpacingButton")!;
                reset.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                Pump(window);
                Check(prefix + ": retour au défaut sans changer le texte", prefs.LineSpacing == 1 && prefs.ContentSpacing == 1 && prefs.Scale == scale && prefs.Theme == (dark ? "dark" : "light"));
                Check(prefix + ": curseurs synchronisés après rétablissement", sliders[0].Value == 1 && sliders[1].Value == 1);
                Check(prefix + ": aperçu rétabli", Math.Abs(preview.TextLayout.Height - before) < .01);
                pageScroll.ScrollToEnd();
                Pump(window);
                Check(prefix + ": bas de page accessible", pageScroll.Extent.Height <= pageScroll.Viewport.Height || (pageScroll.Offset.Y > 0 && pageScroll.Offset.Y <= pageScroll.Extent.Height - pageScroll.Viewport.Height + 1));
                var dialog = new TextSettingsView { DataContext = new TextSettingsViewModel(shell) };
                scaler.Child = new Border { Padding = new Thickness(12), Child = dialog };
                Pump(window);
                var dialogSliders = dialog.GetVisualDescendants().OfType<ReadingSpacingControls>().Single().GetVisualDescendants().OfType<Slider>().ToArray();
                Check(prefix + ": raccourci du ruban disponible", dialogSliders.Length == 2);
                Check(prefix + ": ouvrir le raccourci conserve la taille choisie", prefs.Scale == scale);
                dialogSliders[0].Value = 1.6;
                dialogSliders[1].Value = 1.5;
                Pump(window);
                Check(prefix + ": raccourci et paramètres partagent les réglages", prefs.LineSpacing == 1.6 && prefs.ContentSpacing == 1.5);
                Check(prefix + ": dialogue contenu dans la fenêtre", dialog.GetVisualDescendants().OfType<Border>().Where(b => b.Classes.Contains("dialogsurface")).All(b => b.Bounds.Width <= width));
                using (var bitmap = new RenderTargetBitmap(new PixelSize(width, 800)))
                {
                    bitmap.Render(window);
                    bitmap.Save(Path.Combine(output, $"lecture-{prefix}-dialogue.png"));
                }
                window.Close();
            }
            File.WriteAllText(Path.Combine(output, "verification-lecture.json"), JsonSerializer.Serialize(new { checks = checks.Count, failed = 0, details = checks }, new JsonSerializerOptions { WriteIndented = true }));
            Console.WriteLine($"Lecture et espacement : {checks.Count} vérifications réussies.");
        }
        finally
        {
            Platform.IsMobile = oldMobile;
            PhoneLayout.Set(oldPhone);
        }
    }

    private static void Pump(Window window)
    {
        for (var i = 0; i < 8; i++)
        {
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Thread.Sleep(20);
        }
    }
}
