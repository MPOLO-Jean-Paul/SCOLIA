using System.Net.Http.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Scolia.Bureau;
using Scolia.Bureau.Api;
using Scolia.Bureau.Infrastructure;
using Scolia.Bureau.Ribbon;
using Scolia.Bureau.ViewModels;
using Scolia.Bureau.Views;

// Usage : dotnet run -- <dossier_de_sortie> <adresse_du_serveur> <mot_de_passe> [sombre]
// Ouvre la fenêtre native sans écran, parcourt chaque écran sur les données réelles du serveur et enregistre une image par écran.
var output = args.Length > 0 ? args[0] : Directory.GetCurrentDirectory();
var server = new Uri(args.Length > 1 ? args[1] : "http://localhost:5293/");
var password = args.Length > 2 ? args[2] : "Scolia2026!";
var dark = (args.Length > 3 && args[3] == "sombre") || Environment.GetEnvironmentVariable("SCOLIA_CAPTURE_DARK") == "1";
Directory.CreateDirectory(output);

Scolia.Bureau.Program.BuildAvaloniaApp()
    .WithInterFont()
    .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
    .SetupWithoutStarting();

if (args.Length > 3 && args[3] == "icones-windows")
{
    WindowsIconsCapture.Run(output);
    return;
}

if (args.Length > 3 && args[3] == "icones-scolia")
{
    FluentIconCapture.Run(output);
    return;
}

if (args.Length > 3 && args[3] == "contact-mobile")
{
    MobileMotionCapture.Run(output, args.Length > 4 && args[4] == "defilement");
    return;
}

if (args.Length > 3 && args[3] == "icones-mobiles")
{
    MobileArtworkCapture.Run(output);
    return;
}

if (args.Length > 3 && args[3] == "latence-recherche")
{
    using var client = new ScoliaClient(new Uri("http://127.0.0.1:1/"));
    var model = new ShellViewModel(client, new Preferences { Animations = false });
    var samples = new List<double>();
    using var stop = new CancellationTokenSource();
    Exception? failure = null;
    Dispatcher.UIThread.Post(async () =>
    {
        try
        {
            for (var i = 0; i < 21; i++)
            {
                var finder = new SearchViewModel(model, settingsOnly: true);
                var watch = System.Diagnostics.Stopwatch.StartNew();
                finder.Query = "police";
                while (finder.Results.Count == 0 && watch.Elapsed < TimeSpan.FromSeconds(2)) await Task.Delay(1);
                if (finder.Results.Count == 0) throw new InvalidOperationException("Aucun résultat local reçu.");
                if (i > 0) samples.Add(watch.Elapsed.TotalMilliseconds);
            }
        }
        catch (Exception ex) { failure = ex; }
        finally { stop.Cancel(); }
    });
    Dispatcher.UIThread.MainLoop(stop.Token);
    if (failure is not null) throw failure;
    samples.Sort();
    Console.WriteLine(FormattableString.Invariant($"20 saisies | médiane {(samples[9] + samples[10]) / 2:F2} ms | p95 {samples[18]:F2} ms"));
    return;
}

if (args.Length > 3 && args[3] == "illustrations-profils")
{
    Scolia.Bureau.Captures.SchoolProfileCapture.Run(output, Environment.GetEnvironmentVariable("SCOLIA_MOBILE") != "0");
    return;
}

if (args.Length > 3 && args[3] == "routes-actions")
{
    PhoneActionRouteChecks.Run(output, server, password);
    return;
}

if (args.Length > 3 && args[3] == "fonctionnement")
{
    FunctionalClientChecks.Run(output);
    return;
}

if (args.Length > 3 && args[3] == "lecture-espacement")
{
    ReadingSpacingCapture.Run(output);
    return;
}

// Attend une tâche tout en faisant tourner la boucle d'affichage de l'interface.
static T Result<T>(Task<T> task)
{
    while (!task.IsCompleted)
    {
        Dispatcher.UIThread.RunJobs();
        Thread.Sleep(10);
    }
    return task.Result;
}

static void Wait(Task task)
{
    // Garde-fou : une attente qui ne se termine pas échoue clairement, au lieu de bloquer l'outil.
    var limit = DateTime.UtcNow.AddSeconds(30);
    while (!task.IsCompleted)
    {
        if (DateTime.UtcNow > limit) throw new TimeoutException("Attente trop longue : l'action ne se termine pas.");
        Dispatcher.UIThread.RunJobs();
        Thread.Sleep(10);
    }
    task.GetAwaiter().GetResult();
}

void Save(Window window, string name)
{
    // Plusieurs cycles de rendu : la mise en page des listes se termine après le premier, et celle du
    // téléphone après le changement de taille.
    for (var i = 0; i < 12; i++)
    {
        Dispatcher.UIThread.RunJobs();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        Thread.Sleep(30);
    }
    // Échelle facultative (SCOLIA_ECHELLE=3) : la même mise en page, dessinée avec trois fois plus de points,
    // comme sur un écran de téléphone à haute densité. Le texte reste net une fois agrandi dans une vidéo.
    var scale = double.TryParse(Environment.GetEnvironmentVariable("SCOLIA_ECHELLE"), System.Globalization.CultureInfo.InvariantCulture, out var e) && e > 1 ? e : 1;
    // Le rendu direct utilise l'état final de l'arbre visuel, même après plusieurs ouvertures de session.
    // La capture du tampon de composition peut encore contenir une image de transition sur le moteur headless.
    var sharp = new Avalonia.Media.Imaging.RenderTargetBitmap(
        new PixelSize((int)Math.Round(window.Bounds.Width * scale), (int)Math.Round(window.Bounds.Height * scale)), new Vector(96 * scale, 96 * scale));
    // Le rendu à haute densité dessine trois fois trop grand le contenu d'un cadre à ombre portée (fenêtres, feuilles,
    // bulles) : ombres et transformations sans effet sont retirées le temps du dessin, puis remises.
    var neutral = window.GetVisualDescendants().OfType<Visual>()
        .Where(v => v.RenderTransform is { } rt && rt.Value.IsIdentity).Select(v => (v, v.RenderTransform)).ToList();
    foreach (var (v, _) in neutral) v.RenderTransform = null;
    var shadowed = window.GetVisualDescendants().OfType<Border>().Where(b => b.BoxShadow.Count > 0).Select(b => (b, b.BoxShadow)).ToList();
    foreach (var (b, _) in shadowed) b.BoxShadow = default;
    sharp.Render(window);
    foreach (var (v, rt) in neutral) v.RenderTransform = rt;
    foreach (var (b, sh) in shadowed) b.BoxShadow = sh;
    using var frame = sharp;
    var stride = frame.PixelSize.Width * 4;
    var size = stride * frame.PixelSize.Height;
    var pixels = System.Runtime.InteropServices.Marshal.AllocHGlobal(size);
    try
    {
        frame.CopyPixels(new PixelRect(frame.PixelSize), pixels, size, stride);
        var first = System.Runtime.InteropServices.Marshal.ReadInt32(pixels);
        var varied = false;
        for (var y = 0; y < frame.PixelSize.Height && !varied; y += 8)
            for (var x = 0; x < frame.PixelSize.Width && !varied; x += 8)
                varied = System.Runtime.InteropServices.Marshal.ReadInt32(pixels, y * stride + x * 4) != first;
        if (!varied) throw new InvalidOperationException($"Capture uniforme ou blanche : {name}.");
    }
    finally { System.Runtime.InteropServices.Marshal.FreeHGlobal(pixels); }
    frame.Save(Path.Combine(output, name));
    Console.WriteLine($"capturé : {name} ({frame.PixelSize.Width}x{frame.PixelSize.Height})");
    if (Preferences.MobileLayout) Overflow(window, name);
}

static void VerifyFluentArtwork(Window window)
{
    foreach (var icon in window.GetVisualDescendants().OfType<Material.Icons.Avalonia.MaterialIcon>()
                 .Where(i => i.IsEffectivelyVisible && i.Bounds.Width > 0 && i.Kind is not null))
    {
        var kind = icon.Kind!.Value;
        if (!FluentGlyphs.HasPath(kind) && kind is not Material.Icons.MaterialIconKind.MicrosoftExcel
            and not Material.Icons.MaterialIconKind.Whatsapp)
            throw new InvalidOperationException($"Pictogramme hors catalogue Fluent : {kind}.");
        if (icon.Drawing.Geometry is not { Bounds.Width: > 0, Bounds.Height: > 0 })
            throw new InvalidOperationException($"Pictogramme vide : {kind}.");
        if (!icon.GetVisualAncestors().OfType<Border>().Any(b => b.Classes.Contains("appicon"))) continue;
        var image = icon.GetVisualDescendants().OfType<Image>().FirstOrDefault();
        if (image?.Source is not { Size.Width: > 0, Size.Height: > 0 })
            throw new InvalidOperationException($"Illustration Fluent absente : {kind}.");
        if (Platform.IsMobile || PhoneLayout.Active)
        {
            if (!ReferenceEquals(image.Source, MobileArtwork.For(kind)))
                throw new InvalidOperationException($"Illustration mobile remplacée par un secours : {kind}.");
        }
        else if (FluentGlyphs.ArtworkKey(kind) is { } key &&
            (!Avalonia.Application.Current!.Resources.TryGetResource(key, Avalonia.Application.Current.ActualThemeVariant, out var artwork)
             || !ReferenceEquals(artwork, image.Source)))
            throw new InvalidOperationException($"Illustration Fluent remplacée par un secours : {kind}.");
    }
    foreach (var image in window.GetVisualDescendants().OfType<Image>().Where(i => i.IsEffectivelyVisible &&
                 i.GetVisualAncestors().OfType<Border>().Any(b => b.Classes.Contains("mobilemetricicon") || b.Classes.Contains("mobileicon") || b.Classes.Contains("metricicon"))))
        if (image.Source is not { Size.Width: > 0, Size.Height: > 0 })
            throw new InvalidOperationException("Illustration de carte absente.");
}

// Téléphone : relève ce qui sort de l'écran sur le côté et les textes coupés sans points de suspension.
// Un tableau ou une zone qui défile en largeur compte aussi : sur un téléphone, rien ne doit défiler de côté.
void Overflow(Window window, string name)
{
    var width = window.Bounds.Width;
    var found = new List<string>();
    foreach (var visual in window.GetVisualDescendants().OfType<Control>())
    {
        if (!visual.IsEffectivelyVisible || visual.Bounds.Width <= 0) continue;
        if (visual is Avalonia.Controls.Primitives.Popup || visual.GetVisualAncestors().OfType<Avalonia.Controls.Primitives.Popup>().Any()) continue;
        // L'intérieur d'un champ défile seul avec le texte saisi : ce n'est pas un débordement de la page.
        if (visual.GetVisualAncestors().Any(a => a is TextBox)) continue;
        if (visual.TransformToVisual(window) is not { } m) continue;
        var rect = new Rect(visual.Bounds.Size).TransformToAABB(m);
        // Les deux segments indéterminés Fluent se déplacent volontairement hors de
        // leur piste. Mesurer l'encre réellement visible dans le clip de leur template
        // (Avalonia 12.1.4 ProgressBarRoot), sans exclure la piste, un texte ou une carte.
        if (visual is Border { Name: "IndeterminateProgressBarIndicator" or "IndeterminateProgressBarIndicator2" }
            && visual.GetVisualAncestors().OfType<ProgressBar>().Any(p => p.IsIndeterminate)
            && visual.GetVisualAncestors().OfType<Border>().FirstOrDefault(b => b.Name == "ProgressBarRoot" && b.ClipToBounds) is { } track
            && track.TransformToVisual(window) is { } trackTransform)
        {
            rect = rect.Intersect(new Rect(track.Bounds.Size).TransformToAABB(trackTransform));
            if (rect.Width <= 0 || rect.Height <= 0) continue;
        }
        var outside = rect.Right > width + 1 || rect.X < -1;
        var parentOutside = visual.GetVisualParent() is Control parent && parent.TransformToVisual(window) is { } pm
            && new Rect(parent.Bounds.Size).TransformToAABB(pm) is var pr && (pr.Right > width + 1 || pr.X < -1);
        if (outside && !parentOutside) found.Add($"sort de l'écran : {Describe(visual)} de {rect.X:0} à {rect.Right:0}");
        if (visual is ScrollViewer { HorizontalScrollBarVisibility: not Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled } sv
            && sv.Extent.Width > sv.Viewport.Width + 1)
            found.Add($"défile en largeur : {Describe(visual)} ({sv.Extent.Width:0} pour {sv.Viewport.Width:0})");
        if (visual is TextBlock { TextTrimming: var trim, TextWrapping: Avalonia.Media.TextWrapping.NoWrap } tb
            && trim == Avalonia.Media.TextTrimming.None && !string.IsNullOrEmpty(tb.Text)
            && tb.TextLayout.WidthIncludingTrailingWhitespace > tb.Bounds.Width + 1.5)
            found.Add($"texte coupé : « {tb.Text} » ({tb.TextLayout.WidthIncludingTrailingWhitespace:0} pour {tb.Bounds.Width:0})");
        if (visual is TextBlock { TextTrimming: var cut } trimmed && cut != Avalonia.Media.TextTrimming.None
            && !string.IsNullOrEmpty(trimmed.Text) && trimmed.TextLayout.TextLines.Any(l => l.HasCollapsed))
            found.Add($"texte tronqué : « {trimmed.Text} » ({trimmed.Bounds.Width:0} de large)");
    }
    var report = Path.Combine(output, "debordements.txt");
    File.AppendAllLines(report, found.Count == 0 ? [$"{name} : aucun débordement"] : [$"{name} : {found.Count} débordement(s)", .. found.Distinct().Select(f => "  " + f)]);
    if (found.Count > 0) Console.WriteLine($"  {found.Count} débordement(s)");
}

static string Describe(Control c)
{
    var text = c as TextBlock is { Text: { Length: > 0 } t } ? $" « {(t.Length > 40 ? t[..40] + "…" : t)} »" : string.Empty;
    var classes = c.Classes.Count > 0 ? "." + string.Join(".", c.Classes.Where(k => !k.StartsWith(':'))) : string.Empty;
    var named = string.IsNullOrEmpty(c.Name) ? string.Empty : "#" + c.Name;
    var owner = c.GetVisualAncestors().OfType<UserControl>().FirstOrDefault()?.GetType().Name ?? "";
    return $"{owner} {c.GetType().Name}{named}{classes}{text}".Trim();
}

// Même culture que l'application : dates et montants en français.
var fr = System.Globalization.CultureInfo.GetCultureInfo("fr-FR");
System.Globalization.CultureInfo.DefaultThreadCurrentCulture = fr;
System.Globalization.CultureInfo.DefaultThreadCurrentUICulture = fr;
System.Globalization.CultureInfo.CurrentCulture = fr;
System.Globalization.CultureInfo.CurrentUICulture = fr;
Application.Current!.DataTemplates.Add(new ViewLocator());
var api = new ScoliaClient(server);
var prefs = Preferences.Load();
prefs.Theme = dark ? "dark" : "light";
// Les parcours durent plusieurs minutes sans toucher simulé : la mise en veille ne doit pas les interrompre.
prefs.LockMinutes = 0;
// Captures figées : les animations se rejouent à l'écran, une image doit montrer l'état final.
prefs.Animations = Environment.GetEnvironmentVariable("SCOLIA_ANIMATIONS") == "1";
prefs.Accent = Environment.GetEnvironmentVariable("SCOLIA_ACCENT") ?? "bleu";
// Sans les bulles d'astuce (SCOLIA_ASTUCES=0) : des écrans dégagés, pour une présentation.
if (Environment.GetEnvironmentVariable("SCOLIA_ASTUCES") == "0") prefs.Tips = false;
// Le mobile est connu avant le shell, comme sur Android : ses menus et ses réglages en dépendent.
if (Environment.GetEnvironmentVariable("SCOLIA_MOBILE") == "1")
{
    Preferences.MobileLayout = true;
    Scolia.Bureau.Infrastructure.PlatformTheme.Apply(true);
    Platform.IsMobile = true;
    // Comme sur Android : le téléphone peut être le serveur de l'établissement (sans le démarrer ici).
    Platform.LocalServer = new CaptureServer();
}
var shell = new ShellViewModel(api, prefs);
// Les tests visuels de connexion représentent un établissement déjà configuré.
// Le démarrage réel ne montre plus la connexion avant la réponse du serveur.
shell.ApplyInstallationStatus(configured: true);
// Taille de fenêtre optionnelle (SCOLIA_TAILLE=1024x700) pour vérifier l'adaptation du texte à chaque format d'écran.
var taille = (Environment.GetEnvironmentVariable("SCOLIA_TAILLE") ?? "1280x820").Split('x');
// Aperçu du téléphone (SCOLIA_MOBILE=1, avec SCOLIA_TAILLE=412x892) : l'interface garde sa taille réelle et se range.
var window = new MainWindow { DataContext = shell, Width = int.Parse(taille[0]), Height = int.Parse(taille[1]) };
if (Preferences.MobileLayout) { window.MinWidth = 0; window.MinHeight = 0; window.Width = int.Parse(taille[0]); window.Height = int.Parse(taille[1]); }
window.Show();
// Simulation du fond Mica de Windows 11 (SCOLIA_MICA=1) : un bureau teinté derrière une fenêtre translucide,
// pour vérifier la lisibilité du bandeau et du fond de page. Les cartes restent opaques.
if (Environment.GetEnvironmentVariable("SCOLIA_MICA") == "1" && window.Content is Scolia.Bureau.Views.MainView micaView)
{
    window.Background = new Avalonia.Media.LinearGradientBrush
    {
        StartPoint = new Avalonia.RelativePoint(0, 0, Avalonia.RelativeUnit.Relative),
        EndPoint = new Avalonia.RelativePoint(1, 1, Avalonia.RelativeUnit.Relative),
        GradientStops = { new Avalonia.Media.GradientStop(Avalonia.Media.Color.Parse("#7FA3C7"), 0),
                          new Avalonia.Media.GradientStop(Avalonia.Media.Color.Parse("#C9A27A"), 1) }
    };
    micaView.Classes.Add("mica");
}
// Barre de titre de Windows dessinée par SCOLIA : simulée ici, la fenêtre sans écran n'a pas celle du système.
if (!Preferences.MobileLayout && Environment.GetEnvironmentVariable("SCOLIA_BARRE_TITRE") != "0" && window.Content is Scolia.Bureau.Views.MainView main) main.ShowTitleBar(32);
// Emblème de connexion : compte de démonstration, aucune authentification ni appel à un établissement.
if (args.Length > 3 && args[3] == "connectivite")
{
    using var fixture = new LayoutServer();
    api.Retarget(fixture.Address);
    ShellViewModel.MinimumOpening = TimeSpan.Zero;
    Wait(shell.OpenSessionAsync(new SessionDto(Guid.NewGuid(), "connectivity-preview", "Compte de démonstration",
        "Secretaire", "Secrétariat", [Perm.SettingsWrite], false, "Institut de démonstration", "TEST", "2026-2027", "FC", "+243")));
    shell.Sync.Stop();
    Wait(shell.Open(() => new ConnectivityPage(shell)));
    foreach (var (width, height, scale) in Preferences.MobileLayout
        ? new[] { (390, 844, 1d), (320, 640, 1d), (320, 640, 1.3d) }
        : new[] { (1280, 900, 1d), (820, 768, 1.2d) })
    {
        window.Width = width; window.Height = height; prefs.Scale = scale;
        Save(window, $"connectivite-{width}x{height}-{scale:0.0}.png");
        var view = window.GetVisualDescendants().OfType<ConnectivityView>().Single();
        var network = view.FindControl<Button>("ConnectivityNetwork")!;
        var console = view.FindControl<Button>("ConnectivityConsole")!;
        if (network.Bounds.Height < 44 || console.Bounds.Height < 44)
            throw new InvalidOperationException("Les deux destinations doivent rester faciles à toucher.");
        foreach (var image in view.GetVisualDescendants().OfType<Image>())
            if (image.Source is null || image.Bounds.Width < 24 || image.Bounds.Height < 24)
                throw new InvalidOperationException("L’illustration Connectivité doit rester nette et visible.");
        var opened = "";
        Platform.OpenUri = uri => opened = uri;
        Wait(((ConnectivityPage)shell.Current!).OpenConsole.ExecuteAsync());
        Platform.OpenUri = null;
        if (opened.Length != 0 || shell.Current is not ClientAccessPage)
            throw new InvalidOperationException("L’accès doit ouvrir les paramètres du client dans SCOLIA.");
        Save(window, $"invitation-client-{width}x{height}-{scale:0.0}.png");
        if (!window.GetVisualDescendants().OfType<TextBox>().Any(t => t.Name == "ClientInvitation" && t.IsEffectivelyVisible))
            throw new InvalidOperationException("Le champ d’invitation doit être visible dans les paramètres client.");
        Wait(shell.Open(() => new ConnectivityPage(shell)));
        Console.WriteLine($"OK Connectivité {width}×{height} texte {scale:P0} : Réseau et invitation client accessibles dans SCOLIA.");
    }
    window.Close();
    return;
}
if (args.Length > 3 && args[3] == "a-propos")
{
    using var fixture = new LayoutServer();
    api.Retarget(fixture.Address);
    ShellViewModel.MinimumOpening = TimeSpan.Zero;
    Wait(shell.OpenSessionAsync(new SessionDto(Guid.NewGuid(), "about-preview", "Compte de démonstration",
        "Secretaire", "Secrétariat", [], false, "Institut de démonstration", "TEST", "2026-2027", "FC", "+243")));
    shell.Sync.Stop();
    Platform.CheckAppUpdatesAsync = () => Task.CompletedTask;
    Platform.AppUpdateStatus = () => "Aucune version plus récente trouvée sur GitHub.";
    shell.ShowAbout();
    foreach (var (width, height, scale) in Preferences.MobileLayout
                 ? new[] { (390, 844, 1d), (320, 640, 1d), (360, 740, 1.3d), (320, 640, 1.3d) }
                 : new[] { (1280, 900, 1d), (1024, 768, 1.2d) })
    {
        window.Width = width;
        window.Height = height;
        prefs.Scale = scale;
        Save(window, $"a-propos-{width}x{height}-{scale:0.0}.png");
        var about = window.GetVisualDescendants().OfType<AboutView>().Single();
        var scroll = about.GetVisualDescendants().OfType<ScrollViewer>().Single();
        var frames = about.GetVisualDescendants().OfType<Border>().Where(b => b.Classes.Contains("aboutcontacticon")).ToArray();
        if (frames.Length != 5) throw new InvalidOperationException("Les cinq cadres de contact sont attendus.");
        foreach (var frame in frames)
        {
            if (frame.Child is not Control icon || icon.TranslatePoint(default, frame) is not { } p)
                throw new InvalidOperationException("Pictogramme de contact absent.");
            var iconBounds = new Rect(p, icon.Bounds.Size);
            if (Math.Abs(frame.Bounds.Width - 40) > .5 || Math.Abs(frame.Bounds.Height - 40) > .5 ||
                iconBounds.Left < 7.5 || iconBounds.Top < 7.5 || iconBounds.Right > frame.Bounds.Width - 7.5 || iconBounds.Bottom > frame.Bounds.Height - 7.5 ||
                Math.Abs(iconBounds.Center.X - frame.Bounds.Width / 2) > .5 || Math.Abs(iconBounds.Center.Y - frame.Bounds.Height / 2) > .5)
                throw new InvalidOperationException($"Pictogramme hors cadre ou décentré : {frame.Name} ({iconBounds}).");
        }
        foreach (var action in about.GetVisualDescendants().OfType<Button>().Where(b => b.Classes.Contains("aboutcontactaction")))
        {
            var icons = action.GetVisualDescendants().OfType<Scolia.Bureau.Controls.FluentIcon>().ToArray();
            if (action.Bounds.Width < 43.5 || action.Bounds.Height < 43.5 || icons.Length != 1)
                throw new InvalidOperationException("Action de contact dédoublée ou trop petite.");
            if (icons[0].TranslatePoint(default, action) is not { } p)
                throw new InvalidOperationException("Pictogramme d'action absent.");
            var bounds = new Rect(p, icons[0].Bounds.Size);
            if (bounds.Left < 11.5 || bounds.Top < 11.5 || bounds.Right > action.Bounds.Width - 11.5 || bounds.Bottom > action.Bounds.Height - 11.5 ||
                Math.Abs(bounds.Center.X - action.Bounds.Width / 2) > .5 || Math.Abs(bounds.Center.Y - action.Bounds.Height / 2) > .5)
                throw new InvalidOperationException("Pictogramme d'action hors cadre ou décentré.");
        }
        Console.WriteLine($"OK À propos {width}×{height} texte {scale:P0} : cinq icônes centrées et contenues, trois actions alignées.");
        scroll.Offset = new Vector(0, Math.Max(0, scroll.Extent.Height - scroll.Viewport.Height));
        Save(window, $"a-propos-contacts-{width}x{height}-{scale:0.0}.png");
        scroll.Offset = default;
    }
    shell.CloseDialog();
    window.Close();
    return;
}

if (args.Length > 3 && args[3] == "identite-connexion")
{
    // Le format bureau doit rester celui demandé même si l'hôte headless
    // applique initialement la fenêtre compacte réservée aux autres systèmes.
    if (!Preferences.MobileLayout)
    {
        window.Width = int.Parse(taille[0]);
        window.Height = int.Parse(taille[1]);
    }
    shell.Login.SchoolName = "Institut technique médical de démonstration";
    shell.Login.RememberAccount("secretariat");
    Save(window, "01-connexion-compte-reconnu.png");
    VerifyAuthFieldGeometry("compte reconnu");
    Control NamedIdentity(string name) => window.GetVisualDescendants().OfType<Control>()
        .Single(c => c.Name == name);
    var combined = NamedIdentity("CombinedIdentity");
    var standalone = NamedIdentity("StandaloneBrand");
    if (!combined.IsEffectivelyVisible || standalone.IsEffectivelyVisible)
        throw new InvalidOperationException("Le compte reconnu doit afficher seulement l'emblème combiné.");
    var brand = NamedIdentity("IdentityBrandCircle");
    var account = NamedIdentity("IdentityAccountCircle");
    if (brand.IsEffectivelyVisible && account.IsEffectivelyVisible)
    {
        Rect BoundsInWindow(Control control) => control.TransformToVisual(window) is { } matrix
            ? new Rect(control.Bounds.Size).TransformToAABB(matrix) : default;
        var a = BoundsInWindow(brand);
        var b = BoundsInWindow(account);
        var overlap = Math.Min(a.Right, b.Right) - Math.Max(a.Left, b.Left);
        Console.WriteLine($"Emblème : marque {a}, compte {b}, intersection horizontale {overlap:0.##} px");
        if (overlap <= 0 || overlap > 30 || b.Left <= a.Left ||
            Math.Abs(a.Width - a.Height) > 1 || Math.Abs(b.Width - b.Height) > 1 ||
            a.Left < -1 || b.Right > window.Bounds.Width + 1)
            throw new InvalidOperationException("Les deux cercles doivent rester distincts, superposés et dans la fenêtre.");
    }
    else if (Preferences.MobileLayout && window.Bounds.Height >= AuthLayout.MicroHeight + 40)
        throw new InvalidOperationException("Emblème invisible sur un téléphone de hauteur suffisante.");
    shell.Login.ToggleRecoveryHelp.Execute(null);
    Save(window, "02-recuperation.png");
    VerifyAuthFieldGeometry("récupération");
    if (combined.IsEffectivelyVisible || !standalone.IsEffectivelyVisible)
        throw new InvalidOperationException("La récupération doit afficher le logo seul.");
    shell.Login.ToggleRecoveryHelp.Execute(null);
    shell.Login.ChangeAccount.Execute(null);
    Save(window, "03-nouveau-compte.png");
    VerifyAuthFieldGeometry("nouveau compte");
    if (combined.IsEffectivelyVisible || !standalone.IsEffectivelyVisible)
        throw new InvalidOperationException("Le nouveau compte doit afficher le logo seul.");

    using var fixture = new LayoutServer();
    api.Retarget(fixture.Address);
    ShellViewModel.MinimumOpening = TimeSpan.Zero;
    Wait(shell.OpenSessionAsync(new SessionDto(Guid.NewGuid(), "secretariat", "Amina Kabeya",
        "Secretaire", "Secrétariat", [], false,
        "Institut technique médical de démonstration", "ITM Demo", "2026-2027", "FC", "+243")));
    shell.Sync.Stop();
    shell.LockNow();
    Save(window, "04-session-verrouillee.png");
    VerifyAuthFieldGeometry("verrouillage");
    var lockCode = (TextBox)NamedIdentity("IosLockCode");
    if (!shell.ShowLockScreen || !lockCode.IsEffectivelyVisible || lockCode.RevealPassword)
        throw new InvalidOperationException("La session verrouillée doit afficher le champ masqué.");
    shell.LockScreen.ToggleCode.Execute(null);
    Dispatcher.UIThread.RunJobs();
    if (!lockCode.RevealPassword)
        throw new InvalidOperationException("La commande de visibilité du code doit mettre à jour le champ.");
    shell.LockScreen.ToggleCode.Execute(null);
    Dispatcher.UIThread.RunJobs();
    if (lockCode.RevealPassword)
        throw new InvalidOperationException("Le code doit pouvoir être masqué de nouveau.");

    void VerifyAuthFieldGeometry(string stage)
    {
        var access = window.GetVisualDescendants().OfType<ScrollViewer>()
            .Single(s => s.IsEffectivelyVisible && s.Classes.Contains("fluentaccess"));
        if (access.Extent.Width > access.Viewport.Width + 1)
            throw new InvalidOperationException($"Défilement horizontal de l'écran d'accès : {stage}.");
        var rail = access.GetVisualDescendants().OfType<Border>().FirstOrDefault(b => b.Classes.Contains("authrail"));
        if (rail is not null && rail.IsEffectivelyVisible != (access.Bounds.Width >= AuthLayout.ExpandedWidth))
            throw new InvalidOperationException($"Le volet d'aide doit laisser assez de place au formulaire : {stage}.");
        foreach (var image in access.GetVisualDescendants().OfType<Image>().Where(i => i.IsEffectivelyVisible))
            if (image.Source is not { Size.Width: > 0, Size.Height: > 0 })
                throw new InvalidOperationException($"Illustration d'accès absente : {stage}.");
        var fields = window.GetVisualDescendants().OfType<Grid>()
            .Where(g => g.IsEffectivelyVisible && g.Classes.Contains("authinput")).ToArray();
        if (fields.Length == 0) throw new InvalidOperationException($"Aucun champ d'accès visible : {stage}.");
        foreach (var grid in fields)
        {
            var field = grid.Children.OfType<TextBox>().Single();
            var icon = grid.Children.OfType<Control>().Single(c => c.Classes.Contains("authinputicon"));
            Rect InGrid(Control c) => c.TransformToVisual(grid) is { } m
                ? new Rect(c.Bounds.Size).TransformToAABB(m) : default;
            var box = InGrid(field);
            var pictogram = InGrid(icon);
            var textStart = box.Left + field.Padding.Left;
            var textEnd = box.Right - field.Padding.Right;
            if (pictogram.Width <= 0 || textStart < pictogram.Right + 4 || textEnd <= textStart)
                throw new InvalidOperationException($"Chevauchement icône/texte : {stage}, {field.Name}.");
            var eye = grid.Children.OfType<Button>().FirstOrDefault(b => b.Classes.Contains("autheye"));
            if (eye is not null && textEnd > InGrid(eye).Left - 2)
                throw new InvalidOperationException($"Chevauchement texte/œil : {stage}, {field.Name}.");
            if (field.Bounds.Height < 44 || eye is not null && (eye.Bounds.Width < 44 || eye.Bounds.Height < 44))
                throw new InvalidOperationException($"Cible tactile trop petite : {stage}, {field.Name}.");
            var underline = grid.Children.OfType<Border>().Single(b => b.Classes.Contains("authfocusline"));
            if (underline.IsHitTestVisible || field.IsFocused && Math.Abs(underline.Bounds.Height - 2) > 0.1)
                throw new InvalidOperationException($"Le filet de focus doit rester visible sans intercepter la saisie : {stage}, {field.Name}.");
            var placeholder = field.GetVisualDescendants().OfType<TextBlock>()
                .FirstOrDefault(t => t.Name == "PART_Placeholder" && t.IsEffectivelyVisible);
            if (placeholder is not null && InGrid(placeholder).Left < pictogram.Right + 4)
                throw new InvalidOperationException($"Placeholder recouvert : {stage}, {field.Name}.");
            var presenter = field.GetVisualDescendants().OfType<Control>()
                .FirstOrDefault(c => c.Name == "PART_TextPresenter" && c.IsEffectivelyVisible);
            if (presenter is not null && InGrid(presenter).Left < pictogram.Right + 4)
                throw new InvalidOperationException($"Zone de saisie recouverte : {stage}, {field.Name}.");
            Console.WriteLine($"OK : {stage}, {field.Name}, réserve gauche {field.Padding.Left:0}, droite {field.Padding.Right:0}");
        }
    }
    window.Close();
    return;
}

// Premier accueil et assistant : captures autonomes, sans établissement ni réseau.
if (args.Length > 3 && args[3] == "premiere-configuration")
{
    shell.ApplyInstallationStatus(configured: false);
    shell.Setup.YearLabel = "2026 - 2027";
    Save(window, "01-accueil-types.png");
    var choices = window.GetVisualDescendants().OfType<Button>()
        .Where(b => b.IsEffectivelyVisible && b.Classes.Contains("profileChoice")).ToArray();
    if (choices.Length != 6) throw new InvalidOperationException($"Six profils attendus, {choices.Length} trouvés.");
    if (!Preferences.MobileLayout && choices.Any(b => Math.Abs(b.Bounds.Width - choices[0].Bounds.Width) > 2 ||
        Math.Abs(b.Bounds.Height - choices[0].Bounds.Height) > 2))
        throw new InvalidOperationException("Première configuration : les six cartes doivent avoir le même gabarit.");
    var typeScroll = SetupScroller(Preferences.MobileLayout ? "SetupBodyScroll" : "SetupTypeScroll");
    VerifySetupScroll(typeScroll, "choix du type");
    if (Preferences.MobileLayout) VerifySetupFooter("SetupJoinButton");
    typeScroll.Offset = new Vector(0, Math.Max(0, typeScroll.Extent.Height - typeScroll.Viewport.Height));
    shell.Setup.SelectInstitution.Execute("ComplexeScolaire");
    shell.Setup.IncludeMaternelle = true;
    shell.Setup.IncludePrimaire = true;
    shell.Setup.SchoolName = "Complexe scolaire de démonstration";
    shell.Setup.ShortName = "CSD";
    Save(window, "02-configuration-complexe.png");
    var body = SetupScroller("SetupBodyScroll");
    VerifySetupScroll(body, "établissement");
    VerifySetupFooter("SetupNextButton");
    if (Preferences.MobileLayout) VerifySetupFooter("SetupBackButton");
    if (!shell.Setup.IsStepOne || shell.Setup.ValidateStepOne() is not null)
        throw new InvalidOperationException("Le complexe choisi ne peut pas être configuré.");
    body.Offset = new Vector(0, Math.Max(0, body.Extent.Height - body.Viewport.Height));
    shell.Setup.Step = 2;
    Save(window, "03-comptes-securite.png");
    VerifySetupScroll(body, "comptes et sécurité");
    VerifySetupFooter("SetupFinishButton");
    if (Preferences.MobileLayout) VerifySetupFooter("SetupBackButton");
    shell.Setup.Back.Execute(null);
    shell.Setup.Back.Execute(null);
    Save(window, "04-retour-accueil.png");
    if (!shell.Setup.IsChoosingInstitution)
        throw new InvalidOperationException("Le retour au choix du type a échoué.");
    VerifySetupScroll(SetupScroller(Preferences.MobileLayout ? "SetupBodyScroll" : "SetupTypeScroll"), "retour au choix du type");
    // Essai de la configuration ITM à travers les vrais sélecteurs natifs :
    // deux promotions de même section/niveau, mais une approche différente.
    shell.Setup.SelectInstitution.Execute("ItmIm");
    shell.Setup.SchoolName = "Institut de test";
    shell.Setup.ShortName = "IT";
    var first = shell.Setup.Promotions[0];
    Save(window, "05-itm-configuration-vide.png");
    VerifySetupScroll(SetupScroller("SetupBodyScroll"), "configuration ITM");
    VerifySetupFooter("SetupNextButton");
    SelectItm(first, "APC");
    first.Fee = "55000";
    shell.Setup.AddPromotion.Execute(null);
    Save(window, "06-itm-configuration-apc.png");
    var second = shell.Setup.Promotions[1];
    SelectItm(second, "APO");
    second.Fee = "55000";
    Save(window, "07-itm-configuration-apc-apo.png");
    if (first.Code == second.Code || !first.Name.EndsWith("(APC)", StringComparison.Ordinal) ||
        !second.Name.EndsWith("(APO)", StringComparison.Ordinal) ||
        shell.Setup.ValidateStepOne() is not null)
        throw new InvalidOperationException("Les deux approches ITM ne sont pas distinguées dans l'interface.");
    VerifySetupFooter("SetupNextButton");
    Console.WriteLine($"OK : sélecteurs ITM natifs, {first.Code} / {second.Code}, deux promotions distinctes.");
    void SelectItm(PromotionDraftVm row, string approach)
    {
        var selectors = window.GetVisualDescendants().OfType<ComboBox>()
            .Where(c => c.IsEffectivelyVisible && ReferenceEquals(c.DataContext, row)).ToArray();
        ComboBox Selector(string name) => selectors.Single(c => Avalonia.Automation.AutomationProperties.GetName(c) == name);
        var section = Selector("Section ITM IEM");
        var method = Selector("Approche APC ou APO");
        var level = Selector("Niveau ITM IEM");
        section.SelectedItem = row.ItmSections.Single(x => x.Value == "ACC");
        method.SelectedItem = row.ItmApproaches.Single(x => x.Value == approach);
        level.SelectedItem = row.ItmLevels.Single(x => x.Value == "1");
        method.BringIntoView();
        Dispatcher.UIThread.RunJobs();
        foreach (var selector in new[] { section, method, level })
        {
            if (selector.TransformToVisual(window) is not { } transform || selector.Bounds.Width <= 0)
                throw new InvalidOperationException("Sélecteur ITM sans zone de lecture.");
            var bounds = new Rect(selector.Bounds.Size).TransformToAABB(transform);
            if (bounds.Left < -1 || bounds.Right > window.Bounds.Width + 1)
                throw new InvalidOperationException("Sélecteur ITM débordant horizontalement.");
        }
        if (row.ItmSection?.Value != "ACC" || row.ItmApproach?.Value != approach || row.ItmLevel?.Value != "1")
            throw new InvalidOperationException("La sélection ITM native n'a pas mis à jour la promotion.");
    }
    ScrollViewer SetupScroller(string name) => window.GetVisualDescendants().OfType<ScrollViewer>()
        .Single(v => v.Name == name && v.IsEffectivelyVisible);
    void VerifySetupScroll(ScrollViewer scroll, string step)
    {
        if (!scroll.ClipToBounds || scroll.Extent.Width > scroll.Viewport.Width + 1)
            throw new InvalidOperationException($"Configuration : débordement du contenu à l'étape {step}.");
        if (Math.Abs(scroll.Offset.Y) > 1)
            throw new InvalidOperationException($"Configuration : l'étape {step} a conservé le défilement précédent.");
        if (scroll.Viewport.Height <= 0)
            throw new InvalidOperationException($"Configuration : aucune zone de lecture à l'étape {step}.");
        Console.WriteLine($"OK : {step}, contenu borné, début visible, zone utile {scroll.Viewport.Width:0} × {scroll.Viewport.Height:0}.");
    }
    void VerifySetupFooter(string name)
    {
        var button = window.GetVisualDescendants().OfType<Button>().Single(b => b.Name == name && b.IsEffectivelyVisible);
        if (button.TransformToVisual(window) is not { } matrix)
            throw new InvalidOperationException($"Commande de configuration non visible : {name}.");
        var bounds = new Rect(button.Bounds.Size).TransformToAABB(matrix);
        if (bounds.Width <= 0 || bounds.Height < 44 || bounds.Left < -1 || bounds.Right > window.Bounds.Width + 1 ||
            bounds.Top < 0 || bounds.Bottom > window.Bounds.Height + 1)
            throw new InvalidOperationException($"Commande de configuration inaccessible ou trop petite : {name}.");
    }
    window.Close();
    return;
}
// Parcours de caisse autonome : aucune écriture sur les données d'un établissement.
int VerifyPayments(LayoutServer fixture, bool mobile)
{
    var failures = 0;
    void Check(string label, bool ok)
    {
        Console.WriteLine($"{(ok ? "OK  " : "ECHEC")} {label}");
        if (!ok) failures++;
    }
    void Render()
    {
        for (var pass = 0; pass < 4; pass++)
        {
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        }
    }
    Rect Bounds(Control control) => control.TransformToVisual(window) is { } transform
        ? new Rect(control.Bounds.Size).TransformToAABB(transform) : default;
    Control Named(string name) => window.GetVisualDescendants().OfType<Control>().First(control => control.Name == name && control.IsEffectivelyVisible);
    void Reveal(Control control)
    {
        foreach (var scroll in control.GetVisualAncestors().OfType<ScrollViewer>())
        {
            if (control.TransformToVisual(scroll) is not { } transform) continue;
            var rect = new Rect(control.Bounds.Size).TransformToAABB(transform);
            scroll.Offset += new Vector(0, rect.Top - Math.Max(0, (scroll.Viewport.Height - rect.Height) / 2));
            Render();
        }
    }
    bool Reachable(Control control)
    {
        var rect = Bounds(control);
        if (!control.IsEffectivelyVisible || rect.Width <= 0 || rect.Left < -1 || rect.Right > window.Bounds.Width + 1
            || rect.Top < -1 || rect.Bottom > window.Bounds.Height + 1) return false;
        return control.GetVisualAncestors().OfType<ScrollViewer>().All(scroll =>
        {
            var viewport = Bounds(scroll);
            return rect.Top >= viewport.Top - 1 && rect.Bottom <= viewport.Bottom + 1;
        });
    }
    var originalAnimations = prefs.Animations;
    prefs.Animations = false;
    var minimum = ShellViewModel.MinimumOpening;
    ShellViewModel.MinimumOpening = TimeSpan.Zero;
    Wait(shell.OpenSessionAsync(new SessionDto(Guid.NewGuid(), "caisse-test", "Amina Kabeya", "Caissier", "Caisse",
        [Scolia.Bureau.Ribbon.Perm.PaymentsCreate, Scolia.Bureau.Ribbon.Perm.StudentsRead, Scolia.Bureau.Ribbon.Perm.PaymentsRead], false,
        "Institut de test", "Test", "2026-2027", "FC", "+243")));
    ShellViewModel.MinimumOpening = minimum;
    shell.Sync.Stop();
    var studentId = Guid.NewGuid();
    var enrollmentId = Guid.NewGuid();
    var lines = Enumerable.Range(1, 12).Select(i => new AccountLineDto(Guid.NewGuid(),
        $"Mensualité de septembre — période de rattrapage {i}", new DateOnly(2026, 1, 1), 125000, 0, 125000, 0, 125000,
        "En retard", true, "Mensualite")).ToList();
    var account = new AccountDto(studentId, enrollmentId, "SC-2026-00001", "Kabeya Mbuyi Amina du secrétariat des sciences de la santé",
        "INF1", "2026-2027", "Actif", lines, 1500000, 0, 1500000, 0, 1500000, 1500000, 12, "90+", [], "0812345678", null);
    foreach (var (width, height) in mobile ? new[] { (320, 300), (320, 568), (360, 640), (412, 892), (640, 360), (1024, 600) }
        : new[] { (760, 520), (1024, 600), (1366, 768) })
    {
        window.Width = width;
        window.Height = height;
        foreach (var textScale in new[] { 1d, 1.3 })
        {
            prefs.Scale = textScale;
            fixture.PaymentAccount = account;
            // Une fiche réellement alimentée après ouverture : les quatre indicateurs
            // doivent se mesurer sur la largeur utile, pas rester sur une seule rangée.
            Wait(shell.Open(() => new StudentDetailPage(shell, studentId)));
            Render();
            var tiles = window.GetVisualDescendants().OfType<AdaptiveTiles>().FirstOrDefault(v => v.IsEffectivelyVisible);
            var expectedColumns = tiles is null ? 0 : AdaptiveTiles.ColumnsFor(tiles.Bounds.Width, 4, tiles.MinItemWidth, tiles.MaxColumns, PhoneLayout.Active);
            var cells = tiles?.Children.Select(Bounds).ToList() ?? [];
            var columns = cells.Select(b => Math.Round(b.Left, 1)).Distinct().Count();
            Check($"Fiche apprenant {width}×{height} texte {textScale:P0} : quatre indicateurs, {expectedColumns} colonne(s)",
                cells.Count == 4 && columns == expectedColumns && cells.All(b => b.Width > 0 && b.Left >= -1 && b.Right <= window.Bounds.Width + 1));
            if (mobile && width <= 412)
                Check("Fiche apprenant : jamais quatre montants comprimés en une seule rangée", columns is 1 or 2);
            Save(window, $"fiche-apprenant-{(mobile ? "mobile" : "bureau")}-{width}x{height}-{textScale:0.0}.png");
            Wait(shell.Open(() => new CashierPage(shell, studentId)));
            Render();
            var page = (CashierPage)shell.Current!;
            Check("Caisse : la coque reste opaque après un changement de session", Named("AppArea").Opacity >= 0.99);
            Check($"Caisse {width}×{height} texte {textScale:P0} : apprenant en retard chargé", page.HasStudent && page.Months.Count == 12);
            foreach (var month in page.Months.Take(6)) month.IsSelected = true;
            Wait(page.PreviewAsync());
            Render();
            var cashier = window.GetVisualDescendants().OfType<CashierView>().First(view => view.IsEffectivelyVisible);
            Check("Caisse : champs contenus en largeur", cashier.GetVisualDescendants().OfType<Control>()
                .Where(control => control is TextBox or ComboBox or CalendarDatePicker or CheckBox).Where(control => control.IsEffectivelyVisible)
                .All(control => Bounds(control).Left >= -1 && Bounds(control).Right <= window.Bounds.Width + 1));
            // Le bouton Encaisser vit dans la barre fixe en bas de l'écran, toujours visible.
            var pay = Named(mobile ? "StickyAction" : "DesktopStickyAction");
            Reveal(pay);
            Check("Caisse : bouton Encaisser entièrement accessible", Reachable(pay));
            Check("Caisse : cible tactile et validation disponible", pay.Bounds.Height >= 44 && pay.IsEnabled && page.CanPay);
            var presenter = pay.GetVisualDescendants().OfType<Avalonia.Controls.Presenters.ContentPresenter>().First(control => control.Name == "PART_ContentPresenter");
            var beforeHover = (presenter.Background as Avalonia.Media.ISolidColorBrush)?.Color;
            window.MouseMove(Bounds(pay).Center);
            Render();
            var touchLayout = mobile || shell.Phone;
            Check("Caisse : le bouton actif garde sa couleur au survol",
                presenter.Background is Avalonia.Media.ISolidColorBrush actual
                && ThemeBrush.Get(touchLayout ? "AccentBrush" : "AccentHoverBrush") is Avalonia.Media.ISolidColorBrush expected
                && actual.Color == expected.Color && (!touchLayout || actual.Color == beforeHover));
            Check("Caisse : le libellé du bouton reste lisible",
                presenter.Foreground is Avalonia.Media.ISolidColorBrush foreground
                && presenter.Background is Avalonia.Media.ISolidColorBrush background
                && ThemeContrast.Ratio(foreground.Color, background.Color) >= 4.5);
            Save(window, $"paiement-{(mobile ? "mobile" : "bureau")}-{width}x{height}-{textScale:0.0}.png");
            var before = fixture.PaymentCount;
            fixture.HoldPayment = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var tap = Bounds(pay).Center;
            window.MouseDown(tap, Avalonia.Input.MouseButton.Left);
            window.MouseUp(tap, Avalonia.Input.MouseButton.Left);
            Check("Caisse : le bouton reçoit réellement l'appui", !page.Pay.CanExecute(null));
            // Le récapitulatif s'affiche avant tout envoi ; un second appui pendant la confirmation ne fait rien.
            for (var i = 0; i < 200 && shell.Dialog is not FormViewModel; i++) Wait(Task.Delay(10));
            Check("Caisse : récapitulatif avant l'encaissement", shell.Dialog is FormViewModel { Title: "Confirmer l'encaissement" } && fixture.PaymentCount == before);
            if (shell.Dialog is FormViewModel confirmation)
            {
                confirmation.Submit.Execute(null);
                confirmation.Submit.Execute(null);
            }
            for (var i = 0; i < 200 && fixture.PaymentCount == before; i++) Wait(Task.Delay(10));
            window.MouseDown(tap, Avalonia.Input.MouseButton.Left);
            window.MouseUp(tap, Avalonia.Input.MouseButton.Left);
            fixture.HoldPayment.SetResult();
            for (var i = 0; i < 200 && !page.HasReceipt; i++) Wait(Task.Delay(10));
            fixture.HoldPayment = null;
            Render();
            Check("Caisse : un seul reçu malgré un double appui", fixture.PaymentCount == before + 1 && page.HasReceipt);
            foreach (var name in new[] { "PrintReceiptButton", "OpenReceiptButton", "NewPaymentButton" })
            {
                var action = Named(name);
                Reveal(action);
                Check($"Caisse : {name} accessible après paiement", Reachable(action));
            }
            Check("Caisse : aucune confirmation redondante ne couvre les boutons du reçu", !shell.HasNotice);
            if (width is 320 or 360 or 760)
                Save(window, $"recu-{(mobile ? "mobile" : "bureau")}-{width}x{height}-{textScale:0.0}.png");
        }
    }
    if (mobile)
    {
        window.Width = 360;
        window.Height = 640;
        prefs.Scale = 1;
        fixture.PaymentAccount = account;
        Wait(shell.Open(() => new StudentsPage(shell)));
        Render();
        var students = (StudentsPage)shell.Current!;
        students.Selected = students.Items[5];
        var scroll = (ScrollViewer)Named("PhoneScroll");
        scroll.Offset = new Vector(0, 300);
        Render();
        var anchor = scroll.GetVisualDescendants().OfType<Button>().First(card => card.Classes.Contains("studentcard") && Bounds(card).Top >= Bounds(scroll).Top);
        var anchorY = Bounds(anchor).Top;
        var quietBusy = 0;
        students.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(PageViewModel.Busy)) quietBusy++; };
        Wait(shell.RefreshQuietlyAsync());
        Render();
        Check("Actualisation : aucun indicateur bloquant", quietBusy == 0 && !shell.Working);
        Check("Actualisation : la même carte et la sélection restent en place", anchor.GetVisualAncestors().Contains(window) && Math.Abs(Bounds(anchor).Top - anchorY) < 1
            && students.Selected == students.Items[5]);
        // Le lecteur continue de défiler pendant la réponse réseau.
        fixture.HoldStudents = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var readsBefore = fixture.StudentReads;
        var refresh = shell.RefreshQuietlyAsync();
        Wait(shell.RefreshQuietlyAsync());
        Wait(shell.RefreshQuietlyAsync());
        scroll.Offset = new Vector(0, 500);
        Render();
        var readerOffset = scroll.Offset;
        fixture.HoldStudents.SetResult();
        Wait(refresh);
        fixture.HoldStudents = null;
        Render();
        Check("Actualisation : le défilement pendant le réseau n'est jamais annulé", Math.Abs(scroll.Offset.Y - readerOffset.Y) < 1);
        Check("Actualisation : les événements simultanés sont regroupés sans perdre la dernière mise à jour", fixture.StudentReads == readsBefore + 2);
        var viewportBefore = Bounds(scroll);
        // Le même événement que celui reçu du serveur, avec un bandeau temporaire.
        var show = typeof(SyncCenter).GetMethod("Show", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        show.Invoke(shell.Sync, ["Secrétariat · paiement enregistré sur un autre poste"]);
        Render();
        Check("Activité : une écriture distante ne déplace ni la page ni sa fenêtre de lecture", Bounds(scroll) == viewportBefore && Math.Abs(scroll.Offset.Y - readerOffset.Y) < 1);
        Save(window, "actualisation-mobile-stable.png");
        // Tester un vrai changement de page. Retoucher l’onglet actif conserve la liste.
        Wait(shell.Open(() => new HomePage(shell)));
        Render();
        var navigation = shell.Navigation;
        var tabs = shell.PhoneTabs;
        var tools = shell.PhoneTools;
        shell.PhoneMenuOpen = true;
        fixture.HoldStudents = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var target = navigation.SelectMany(group => group.Items).First(item => item.PageType == typeof(StudentsPage));
        var response = System.Diagnostics.Stopwatch.StartNew();
        target.Open.Execute(null);
        Render();
        Check($"Menu : la page et le retour tactile précèdent la réponse réseau (menu {(shell.PhoneMenuOpen ? "ouvert" : "fermé")}, page {shell.Current?.GetType().Name}, occupé {shell.Current?.Busy}, {response.ElapsedMilliseconds} ms)",
            !shell.PhoneMenuOpen && shell.Current is StudentsPage { Busy: true } && response.ElapsedMilliseconds < 500);
        Wait(Task.Delay(450));
        Check("Menu : un chargement de page ne bloque pas toute l'interface", !shell.Working);
        shell.TogglePhoneMenu();
        Check("Menu : reste utilisable pendant le chargement", shell.PhoneMenuOpen);
        Check("Menu : les boutons existants sont réutilisés", ReferenceEquals(navigation, shell.Navigation) && ReferenceEquals(tabs, shell.PhoneTabs) && ReferenceEquals(tools, shell.PhoneTools));
        fixture.HoldStudents.SetResult();
        for (var i = 0; i < 100 && shell.Current?.Busy == true; i++) Wait(Task.Delay(10));
        fixture.HoldStudents = null;
        Check("Menu : le chargement se termine sans fermer le menu rouvert", shell.Current?.Busy == false && shell.PhoneMenuOpen);
        shell.PhoneMenuOpen = false;

        // Vérifier la vraie commande liée aux boutons de la barre du bas,
        // et non une ouverture directe de modèle qui contournerait le problème.
        prefs.Animations = true;
        Button Tab(Type type) => window.GetVisualDescendants().OfType<Button>().First(b =>
            b.IsEffectivelyVisible && b.Classes.Contains("phonetab") && b.DataContext is NavItemVm item && item.PageType == type);
        void Tap(Type type)
        {
            var button = Tab(type);
            if (button.Command?.CanExecute(button.CommandParameter) != true)
                throw new InvalidOperationException("Un onglet est désactivé pendant une lecture.");
            button.Command.Execute(button.CommandParameter);
        }
        Tap(typeof(HomePage));
        Render();
        fixture.HoldStudents = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var beforeTabReads = fixture.StudentReads;
        var tabWatch = System.Diagnostics.Stopwatch.StartNew();
        Tap(typeof(StudentsPage));
        Check($"Onglets : sélection Dossiers immédiate ({tabWatch.ElapsedMilliseconds} ms)", shell.Current is StudentsPage &&
            tabs.Single(t => t.PageType == typeof(StudentsPage)).IsSelected && tabWatch.ElapsedMilliseconds < 500);
        Render();
        for (var i = 0; i < 100 && fixture.StudentReads == beforeTabReads; i++) Wait(Task.Delay(10));
        var loadingStudents = shell.Current;
        Check("Onglets : le serveur est volontairement retenu, la liste s'affiche en chargement",
            loadingStudents is StudentsPage { Busy: true } && fixture.StudentReads == beforeTabReads + 1);
        Check("Onglets : aucune transition de contenu sur un toucher direct", ((TransitioningContentControl)Named("PhoneHost")).PageTransition is null);
        Tap(typeof(HomePage));
        Render();
        Check("Onglets : accueil accessible alors que Dossiers attend le réseau",
            shell.Current is HomePage && Tab(typeof(StudentsPage)).Command?.CanExecute(null) == true && !shell.Working);
        Tap(typeof(StudentsPage));
        Render();
        Check("Onglets : retour rapide réutilise le modèle et la lecture en cours",
            ReferenceEquals(loadingStudents, shell.Current) && fixture.StudentReads == beforeTabReads + 1);
        var latencies = new List<double>();
        for (var i = 0; i < 3; i++)
        {
            foreach (var targetType in new[] { typeof(HomePage), typeof(StudentsPage) })
            {
                var touch = System.Diagnostics.Stopwatch.StartNew();
                Tap(targetType);
                latencies.Add(touch.Elapsed.TotalMilliseconds);
                Check("Onglets : sélection cohérente après chaque touche rapide",
                    shell.Current?.GetType() == targetType && tabs.Single(t => t.PageType == targetType).IsSelected);
                Render();
            }
        }
        Console.WriteLine(FormattableString.Invariant($"Onglets : 6 touches à chaud, maximum {latencies.Max():F2} ms pour changement du modèle (headless)."));
        Check("Onglets : 6 touches sans accumulation de lectures, sélection immédiate",
            latencies.Max() < 500 && fixture.StudentReads == beforeTabReads + 1);
        fixture.HoldStudents.SetResult();
        for (var i = 0; i < 100 && shell.Current?.Busy == true; i++) Wait(Task.Delay(10));
        fixture.HoldStudents = null;
        Render();
        Check("Onglets : lecture terminée une seule fois, liste correcte",
            shell.Current is StudentsPage { Busy: false } restoredStudents && restoredStudents.Items.Count == 40 &&
            fixture.StudentReads == beforeTabReads + 1);
        Tap(typeof(HomePage));
        Render();
        Tap(typeof(ReceiptsPage));
        Render();
        Check("Onglets : Paiement sélectionné sans attendre le réseau", shell.Current is ReceiptsPage &&
            tabs.Single(t => t.PageType == typeof(ReceiptsPage)).IsSelected);
        prefs.Animations = false;
    }
    prefs.Scale = 1;
    prefs.Animations = originalAnimations;
    return failures;
}

// Contrastes autonomes : basculement de thème, six accents, contrôles réels et parcours de paiement.
if (args.Length > 3 && args[3] == "contraste")
{
    using var contrastServer = new LayoutServer();
    api.Retarget(contrastServer.Address);
    var failures = ThemeChecks.Run(prefs, Preferences.MobileLayout, Save);
    window.Width = Preferences.MobileLayout ? 360 : 1280;
    window.Height = Preferences.MobileLayout ? 760 : 820;
    Save(window, "contraste-connexion.png");

    // Tester la vraie vue « Rejoindre un établissement », sans effectuer de connexion ni de recherche réseau.
    var pairing = new ConnectionView { DataContext = new ConnectionViewModel(shell) };
    var pairingWindow = new Window { Content = pairing, Width = Preferences.MobileLayout ? 360 : 1024,
        Height = Preferences.MobileLayout ? 760 : 740 };
    pairingWindow.Show();
    foreach (var theme in new[] { "light", "dark" })
    {
        prefs.Theme = theme;
        prefs.Apply();
        for (var i = 0; i < 6; i++)
        {
            Dispatcher.UIThread.RunJobs();
            pairingWindow.UpdateLayout();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        }
        var visible = pairing.GetVisualDescendants().OfType<TextBlock>()
            .Where(t => t.IsEffectivelyVisible && !string.IsNullOrWhiteSpace(t.Text)).ToArray();
        void CheckPair(string label, Avalonia.Media.IBrush? foreground, Avalonia.Media.IBrush? background)
        {
            var ratio = foreground is Avalonia.Media.ISolidColorBrush fg && background is Avalonia.Media.ISolidColorBrush bg
                ? ThemeContrast.Ratio(fg.Color, bg.Color) : 0;
            Console.WriteLine($"Jumelage {theme} · {label} : {ratio:0.00}:1");
            if (ratio < 4.5) failures++;
        }
        var title = visible.FirstOrDefault(t => t.Text == (Preferences.MobileLayout ? "Relier mon appareil" : "Bienvenue sur SCOLIA"));
        var primary = visible.FirstOrDefault(t => t.Text == ((ConnectionViewModel)pairing.DataContext!).ScanLabel);
        if (title is null || primary is null)
        {
            Console.WriteLine($"ECHEC : titre ou action QR absente du jumelage {theme}.");
            failures++;
        }
        else
        {
            CheckPair("titre", title.Foreground, ThemeBrush.Get("BgBrush"));
            CheckPair("action QR", primary.Foreground, ThemeBrush.Get("AccentBrush"));
        }
        if (!Preferences.MobileLayout)
        {
            foreach (var label in new[] { "Reliez cet appareil au serveur de votre établissement.", "ou via le Wi-Fi", "Rechercher le serveur" })
            {
                var item = visible.FirstOrDefault(t => t.Text == label);
                if (item is null) { failures++; Console.WriteLine($"ECHEC : libellé absent : {label}"); }
                else CheckPair(label, item.Foreground, ThemeBrush.Get("BgBrush"));
            }
            foreach (var name in new[] { "IosQrOptions", "IosWifiOptions" })
            {
                var expander = pairing.FindControl<Expander>(name);
                if (expander is null || !expander.IsEffectivelyVisible) { failures++; continue; }
                CheckPair(name, expander.Foreground, expander.Background);
            }
        }
        Save(pairingWindow, $"contraste-jumelage-{(Preferences.MobileLayout ? "android" : "windows")}-{theme}.png");
    }
    pairingWindow.Close();
    failures += VerifyPayments(contrastServer, Preferences.MobileLayout);
    if (Preferences.MobileLayout)
    {
        shell.PhoneMenuOpen = true;
        Save(window, "contraste-menu-mobile.png");
        shell.PhoneMenuOpen = false;
    }
    Wait(shell.Open(() => new HomePage(shell)));
    Save(window, "contraste-accueil.png");
    shell.ShowTextSettings();
    Save(window, "contraste-preferences.png");
    shell.CloseDialog();
    shell.ShowSearch();
    Save(window, "contraste-recherche.png");
    shell.CloseDialog();
    shell.ShowAbout();
    Save(window, "contraste-a-propos.png");
    shell.CloseDialog();
    shell.Sync.Stop();
    window.Close();
    Environment.ExitCode = failures == 0 ? 0 : 1;
    return;
}

// Élégance (argument « elegance ») : silhouettes de chargement, onde au toucher et vibration, transition en cours.
if (args.Length > 3 && args[3] == "elegance")
{
    window.Width = 360;
    window.Height = 760;
    var eleganceFailures = 0;
    void ElegantCheck(string label, bool ok)
    {
        Console.WriteLine($"{(ok ? "OK  " : "ECHEC")} {label}");
        if (!ok) eleganceFailures++;
    }
    void Pump(int ms)
    {
        var until = DateTime.UtcNow.AddMilliseconds(ms);
        while (DateTime.UtcNow < until) { Dispatcher.UIThread.RunJobs(); AvaloniaHeadlessPlatform.ForceRenderTimerTick(); Thread.Sleep(10); }
    }
    Wait(shell.OpenSessionAsync(Result(api.LoginAsync("admin", password))));

    // 1. Silhouettes : une page dont le chargement est retenu.
    var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var opening = shell.Open(() => new SlowPage(shell, gate.Task));
    Pump(400);
    var skeleton = window.GetVisualDescendants().OfType<SkeletonView>().FirstOrDefault(v => v.IsEffectivelyVisible);
    ElegantCheck("Chargement long : silhouettes affichées", skeleton is not null);
    Save(window, "elegance-silhouettes.png");
    gate.SetResult();
    Wait(opening);
    Pump(100);
    ElegantCheck("Chargement fini : silhouettes retirées", !window.GetVisualDescendants().OfType<SkeletonView>().Any(v => v.IsEffectivelyVisible));

    // Une page rapide n'en montre jamais (pas de clignotement).
    var quick = shell.Open(() => new StudentsPage(shell));
    var flashed = false;
    for (var i = 0; i < 40 && !quick.IsCompleted; i++)
    {
        Pump(10);
        flashed |= window.GetVisualDescendants().OfType<SkeletonView>().Any(v => v.IsEffectivelyVisible) && (shell.Current?.Busy ?? false) && i < 10;
    }
    Wait(quick);
    ElegantCheck("Page rapide : pas de silhouettes avant 150 ms", !flashed);

    // 2. Le doigt et le défilement restent neutres ; seul un clic confirmé est animé.
    ConfirmedClickCapture.Run(output, ElegantCheck);
    var haptics = new List<HapticKind>();
    Platform.Haptic = kind => haptics.Add(kind);
    Sounds.Play(prefs, SoundKind.Success);
    ElegantCheck("Réussite : vibration de confirmation", haptics.Contains(HapticKind.Success));

    // 3. Transition : à mi-parcours, la nouvelle page arrive en glissant et en apparaissant.
    prefs.Animations = true;
    prefs.PageTransitions = true;
    var next = shell.Open(() => new ReceiptsPage(shell));
    Pump(90);
    Save(window, "elegance-transition.png");
    Wait(next);
    Pump(400);
    shell.GoBack();
    Pump(60);
    ElegantCheck("Retour : la page repart dans l'autre sens", shell.NavigatingBack == false);
    Pump(400);

    Platform.Haptic = null;
    shell.Sync.Stop();
    window.Close();
    Console.WriteLine(eleganceFailures == 0 ? "Élégance : tout est en place." : $"Élégance : {eleganceFailures} échec(s).");
    Environment.ExitCode = eleganceFailures == 0 ? 0 : 1;
    return;
}

// Biométrie (argument « biometrie ») : activée depuis Sécurité du compte, elle doit ouvrir la session à la connexion
// suivante, même après une déconnexion, puis suivre un changement de code fait ici ou ailleurs.
if (args.Length > 3 && args[3] == "biometrie")
{
    window.Width = 360;
    window.Height = 760;
    var bioFailures = 0;
    void BioCheck(string label, bool ok)
    {
        Console.WriteLine($"{(ok ? "OK  " : "ECHEC")} {label}");
        if (!ok) bioFailures++;
    }
    void Until(Func<bool> done, int ms = 15000)
    {
        var limit = DateTime.UtcNow.AddMilliseconds(ms);
        while (!done() && DateTime.UtcNow < limit) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(10); }
    }
    // Téléphone simulé : la puce de sécurité garde ce qu'on lui confie et ne le rend qu'après « l'empreinte ».
    string? chip = null;
    var prompts = 0;
    Platform.IsMobile = true;
    Platform.IsBiometricAvailable = () => true;
    Platform.HasBiometricProof = () => chip is not null;
    Platform.EnrollBiometricAsync = sealedAccess => { prompts++; chip = sealedAccess; return Task.FromResult(true); };
    Platform.UnlockBiometricAsync = () => { prompts++; return Task.FromResult(chip); };
    Platform.DisableBiometricAccess = () => chip = null;
    BiometricAccess.Disable();

    var admin = new ScoliaClient(server);
    Result(admin.LoginAsync("admin", password));
    var bioUser = "bio" + Guid.NewGuid().ToString("N")[..6];
    var firstCode = "Bio2026!kz";
    var created = Result(admin.SendAsync<UserDto>(HttpMethod.Post, "api/utilisateurs", new { userName = bioUser, displayName = "Test biométrie", role = "Comptabilite", password = firstCode }));

    // 1. Connexion au clavier, puis activation depuis Sécurité du compte.
    shell.Login.UserName = bioUser;
    shell.Login.Password = firstCode;
    shell.Login.Submit.Execute(null);
    Until(() => shell.IsLoggedIn && !shell.Opening);
    BioCheck("Connexion au clavier", shell.IsLoggedIn);
    var backstage = shell.Backstage;
    backstage.Section = backstage.Items.First(i => i.Value == "mot-de-passe");
    backstage.SecurityPassword = firstCode;
    backstage.ManageBiometrics.Execute(null);
    Until(() => backstage.BiometricsEnabled);
    BioCheck("Sécurité du compte : empreinte activée", backstage.BiometricsEnabled);
    BioCheck($"Message clair : « {backstage.SecurityNotice} »", backstage.SecurityNotice.Contains("Déverrouiller"));

    // 2. Déconnexion, puis l'empreinte à la page de connexion.
    Wait(shell.LogoutAsync());
    shell.Login.RefreshBiometrics();
    BioCheck("Page de connexion : bouton Déverrouiller proposé", shell.Login.CanUseBiometricSignIn);
    shell.Login.UserName = string.Empty;
    shell.Login.SignInWithBiometrics.Execute(null);
    Until(() => shell.IsLoggedIn && !shell.Opening);
    BioCheck($"Empreinte après déconnexion : session ouverte {(shell.Login.Error is { } e1 ? "(" + e1 + ")" : "")}",
        shell.IsLoggedIn && BiometricAccess.AccountMatches(shell.Session!.UserName, bioUser));

    // 3. Nouveau code depuis Sécurité du compte : l'empreinte suit.
    backstage = shell.Backstage;
    backstage.Section = backstage.Items.First(i => i.Value == "mot-de-passe");
    backstage.CurrentCode = firstCode;
    backstage.UsePin = true;
    backstage.NewCode = "482915";
    backstage.ConfirmCode = "482915";
    BioCheck("Nouveau code PIN accepté par le formulaire", backstage.CanSaveCode);
    backstage.SaveCode.Execute(null);
    Until(() => BiometricAccess.Open(chip)?.Secret == "482915");
    BioCheck($"Code changé : l'empreinte garde le nouveau ({backstage.CodeNotice})", BiometricAccess.Open(chip)?.Secret == "482915");
    Wait(shell.LogoutAsync());
    shell.Login.RefreshBiometrics();
    shell.Login.SignInWithBiometrics.Execute(null);
    Until(() => shell.IsLoggedIn && !shell.Opening);
    BioCheck("Empreinte avec le nouveau code : session ouverte", shell.IsLoggedIn);

    // Page Sécurité façon Android 16 : fermée, code ouvert, empreinte ouverte, puis en sombre.
    Until(() => !shell.Opening);
    var hub = shell.Backstage;
    shell.OpenBackstage();
    hub.Section = hub.Items.First(i => i.Value == "mot-de-passe");
    BioCheck("Sécurité : en-tête « protégé » avec l'empreinte active", hub.SecurityHealthy && hub.BiometricStateLabel == "Activée");
    Save(window, "securite-telephone.png");
    hub.CodeEditorOpen = true;
    Save(window, "securite-code.png");
    hub.BiometricPanelOpen = true;
    BioCheck("Sécurité : une seule ligne ouverte à la fois", hub.BiometricPanelOpen && !hub.CodeEditorOpen);
    Save(window, "securite-empreinte.png");
    hub.BiometricPanelOpen = false;
    prefs.Theme = "dark";
    Save(window, "securite-sombre.png");
    prefs.Theme = "light";
    shell.CloseBackstage();

    // 4. Code remplacé ailleurs (par l'administrateur) : un message clair, une saisie, et l'empreinte est à jour.
    Wait(shell.LogoutAsync());
    Wait(admin.SendAsync(HttpMethod.Post, $"api/utilisateurs/{created.Id}/mot-de-passe", new { newPassword = "Autre2026!qz" }));
    shell.Login.RefreshBiometrics();
    shell.Login.SignInWithBiometrics.Execute(null);
    Until(() => shell.Login.HasError);
    BioCheck($"Code changé ailleurs : « {shell.Login.Error} »", !shell.IsLoggedIn && shell.Login.Error?.Contains("a changé") == true);
    BioCheck("Code changé ailleurs : mise à jour de l'empreinte prévue", shell.Login.ResealPending);
    Save(window, "biometrie-code-change.png");
    shell.Login.Password = "Autre2026!qz";
    shell.Login.Submit.Execute(null);
    Until(() => shell.IsLoggedIn && !shell.Opening);
    BioCheck($"Après une saisie : l'empreinte garde le code du serveur (session {shell.IsLoggedIn}{shell.Login.Error})",
        shell.IsLoggedIn && BiometricAccess.Open(chip)?.Secret == "Autre2026!qz");

    // 5. Empreinte annulée : rien ne s'ouvre, le code reste proposé.
    Wait(shell.LogoutAsync());
    var kept = chip;
    Platform.UnlockBiometricAsync = () => Task.FromResult<string?>(null);
    shell.Login.RefreshBiometrics();
    shell.Login.SignInWithBiometrics.Execute(null);
    Until(() => !shell.Login.Busy, 3000);
    BioCheck("Empreinte annulée : aucune session ouverte", !shell.IsLoggedIn);
    Save(window, "biometrie-connexion.png");

    Platform.UnlockBiometricAsync = null;
    chip = null;
    BiometricAccess.Disable();
    Platform.IsMobile = false;
    shell.Sync.Stop();
    window.Close();
    Console.WriteLine(bioFailures == 0 ? $"Biométrie : tout est en place ({prompts} demandes d'empreinte)." : $"Biométrie : {bioFailures} échec(s).");
    Environment.ExitCode = bioFailures == 0 ? 0 : 1;
    return;
}

// Recherche du téléphone (argument « recherche ») : plein écran comme le Play Store, récents et accès rapides, résultats.
if (args.Length > 3 && args[3] == "recherche")
{
    window.Width = 360;
    window.Height = 760;
    var searchFailures = 0;
    void SearchCheck(string label, bool ok)
    {
        Console.WriteLine($"{(ok ? "OK  " : "ECHEC")} {label}");
        if (!ok) searchFailures++;
    }
    Wait(shell.OpenSessionAsync(Result(api.LoginAsync("admin", password))));
    // Partir d'un historique vide : une recherche laissée par un autre parcours fausserait le compte.
    foreach (var old in prefs.RecentSearches.ToList()) prefs.ForgetSearch(old);
    prefs.RememberSearch("Kabeya");
    prefs.RememberSearch("frais scolaires");
    shell.ShowSearch();
    var limit = DateTime.UtcNow.AddSeconds(3);
    while (DateTime.UtcNow < limit) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(10); }
    SearchCheck("Téléphone : la recherche couvre tout l'écran", shell.FullScreenDialog && !shell.CenteredDialog);
    var finder = (SearchViewModel)shell.Dialog!;
    SearchCheck($"Recherches récentes : {finder.Recent.Count}", finder.Recent.Count == 2 && finder.Recent[0].Text == "frais scolaires");
    SearchCheck($"Accès rapides : {finder.Shortcuts.Count}", finder.Shortcuts.Count >= 4);
    var box = window.GetVisualDescendants().OfType<TextBox>().FirstOrDefault(t => t.Name == "QueryBox" && t.IsEffectivelyVisible);
    SearchCheck("Le champ reçoit le clavier aussitôt", box?.IsFocused == true);
    Save(window, "recherche-accueil.png");
    finder.Query = "ACC";
    Wait(finder.SearchAsync());
    SearchCheck($"Résultats : {finder.Results.Count}", finder.Results.Count > 0 && finder.HasResults);
    Save(window, "recherche-resultats.png");
    finder.Results[0].Open.Execute(null);
    limit = DateTime.UtcNow.AddSeconds(3);
    while (DateTime.UtcNow < limit && shell.HasDialog) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(10); }
    SearchCheck("Ouvrir un résultat ferme la recherche", !shell.HasDialog);
    SearchCheck("La saisie rejoint les récentes", prefs.RecentSearches.FirstOrDefault() == "ACC");
    foreach (var q in prefs.RecentSearches.ToList()) prefs.ForgetSearch(q);

    // Info sur l'application : le catalogue, plein écran sur le téléphone, avec sa recherche.
    shell.ShowAppInfo();
    for (var i = 0; i < 20; i++) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(10); }
    var info = (AppInfoViewModel)shell.Dialog!;
    SearchCheck($"Info sur l'application : {info.Totals}", shell.FullScreenDialog && info.Modules.Count >= 10);
    Save(window, "info-application.png");
    info.Query = "empreinte";
    SearchCheck($"Catalogue : « empreinte » trouvée dans {info.Modules.Count} module(s)", info.Modules.Count >= 1 && info.Modules.All(m => m.IsExpanded));
    Save(window, "info-application-recherche.png");
    shell.CloseDialog();
    var aide = shell.Tabs.FirstOrDefault(t => t.Id == "aide");
    SearchCheck("Aide : « Info sur l'application » juste après « À propos »",
        aide?.Groups.SelectMany(g => g.Commands).Select(c => c.Label).SkipWhile(l => l != "À propos").Skip(1).FirstOrDefault() == "Info sur l'application");
    shell.Sync.Stop();
    window.Close();
    Console.WriteLine(searchFailures == 0 ? "Recherche : tout est en place." : $"Recherche : {searchFailures} échec(s).");
    Environment.ExitCode = searchFailures == 0 ? 0 : 1;
    return;
}

// Bannières (argument « alertes ») : un autre poste fait une sauvegarde, ce poste l'affiche en haut de l'écran.
if (args.Length > 3 && args[3] == "alertes")
{
    window.Width = 360;
    window.Height = 760;
    var alertFailures = 0;
    void AlertCheck(string label, bool ok)
    {
        Console.WriteLine($"{(ok ? "OK  " : "ECHEC")} {label}");
        if (!ok) alertFailures++;
    }
    Wait(shell.OpenSessionAsync(Result(api.LoginAsync("admin", password))));
    var system = new List<AppAlert>();
    Platform.IsInForeground = () => false;
    Platform.ShowSystemNotification = system.Add;
    // Laisser le direct se brancher avant d'agir sur l'autre poste.
    var until = DateTime.UtcNow.AddSeconds(3);
    while (DateTime.UtcNow < until) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(10); }

    // L'autre poste : un client distinct, avec son propre identifiant de poste.
    using var other = new HttpClient(new HttpClientHandler { CookieContainer = new System.Net.CookieContainer() }) { BaseAddress = server };
    other.DefaultRequestHeaders.Add("X-Scolia", "1");
    other.DefaultRequestHeaders.Add("X-Scolia-Poste", "poste-test-alertes");
    other.DefaultRequestHeaders.Add("X-Scolia-Appareil", "PC-COMPTABILITE");
    Result(other.PostAsJsonAsync("api/session", new { userName = "admin", password })).EnsureSuccessStatusCode();
    Result(other.PostAsync("api/sauvegardes", null)).EnsureSuccessStatusCode();
    until = DateTime.UtcNow.AddSeconds(15);
    while (DateTime.UtcNow < until && !shell.HasBanner) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(20); }
    AlertCheck($"Bannière reçue : « {shell.Banner?.Title} · {shell.Banner?.Text} »", shell.Banner?.Kind == AlertKind.Backup);
    AlertCheck($"Origine indiquée : {shell.Banner?.Origin}", shell.Banner?.Origin.Contains("PC-COMPTABILITE") == true);
    AlertCheck("Arrière-plan : notification du téléphone envoyée", system.Count == 1 && system[0].Kind == AlertKind.Backup);
    for (var i = 0; i < 20; i++) { Dispatcher.UIThread.RunJobs(); AvaloniaHeadlessPlatform.ForceRenderTimerTick(); Thread.Sleep(20); }
    Save(window, "alerte-sauvegarde.png");
    shell.OpenBanner.Execute(null);
    until = DateTime.UtcNow.AddSeconds(5);
    while (DateTime.UtcNow < until && shell.Current is not DataPage) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(20); }
    AlertCheck("Toucher la bannière ouvre les sauvegardes", shell.Current is DataPage && !shell.HasBanner);

    // Exemple depuis les réglages, et réglage coupé.
    shell.ShowAlert(new AppAlert(AlertKind.Payment, "Nouvel encaissement", "Reçu R-000123 : 50 000 FC pour ACC101 (Espèces).", "Secrétariat · PC-ACCUEIL"));
    for (var i = 0; i < 20; i++) { Dispatcher.UIThread.RunJobs(); AvaloniaHeadlessPlatform.ForceRenderTimerTick(); Thread.Sleep(20); }
    Save(window, "alerte-encaissement.png");
    prefs.Alerts = false;
    Result(other.PostAsync("api/sauvegardes", null)).EnsureSuccessStatusCode();
    shell.DismissBanner.Execute(null);
    until = DateTime.UtcNow.AddSeconds(4);
    while (DateTime.UtcNow < until) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(20); }
    // L'exemple ci-dessus compte aussi : deux notifications, aucune de plus une fois les alertes coupées.
    AlertCheck("Notifications coupées : plus de bannière", !shell.HasBanner && system.Count == 2);
    prefs.Alerts = true;

    // Rapport journalier : programmé sans compte WhatsApp, envoyé depuis l'autre poste, puis la bannière l'annonce ici.
    Result(other.PutAsJsonAsync("api/rapports/journalier/reglages", new { enabled = false, time = "18:00", recipients = new[] { "0812345678" } })).EnsureSuccessStatusCode();
    var sent = Result(Result(other.PostAsync("api/rapports/journalier/envoyer", null)).Content.ReadAsStringAsync());
    AlertCheck($"Envoi sans compte WhatsApp : {sent}", sent.Contains("non configuré"));
    until = DateTime.UtcNow.AddSeconds(15);
    while (DateTime.UtcNow < until && shell.Banner?.Kind != AlertKind.DailyReport) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(20); }
    AlertCheck($"Bannière « {shell.Banner?.Title} » : {shell.Banner?.Text}", shell.Banner?.Kind == AlertKind.DailyReport && shell.Banner.Data is { Length: 10 });
    for (var i = 0; i < 20; i++) { Dispatcher.UIThread.RunJobs(); AvaloniaHeadlessPlatform.ForceRenderTimerTick(); Thread.Sleep(20); }
    Save(window, "alerte-rapport.png");
    shell.DismissBanner.Execute(null);
    var reportsPage = new ReportsPage(shell);
    Wait(shell.Open(() => reportsPage));
    var daily = reportsPage.Sections.SelectMany(x => x.Reports).FirstOrDefault(r => r.Title == "Rapport journalier");
    AlertCheck($"Rapports et exports : carte « Rapport journalier » ({string.Join(", ", daily?.Formats.Select(f => f.Label) ?? [])})",
        daily?.Formats.Select(f => f.Label).SequenceEqual(["PDF", "Planifier", "Envoyer"]) == true);
    Save(window, "rapport-carte.png");
    daily!.Formats[1].Run.Execute(null);
    until = DateTime.UtcNow.AddSeconds(8);
    while (DateTime.UtcNow < until && shell.Dialog is not FormViewModel) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(20); }
    var scheduleForm = shell.Dialog as FormViewModel;
    AlertCheck("Programmer : le formulaire s'ouvre avec les numéros enregistrés", scheduleForm?.Find("numeros").Text == "0812345678");
    Save(window, "rapport-programmer.png");
    scheduleForm?.Cancel.Execute(null);

    Platform.IsInForeground = null;
    Platform.ShowSystemNotification = null;
    shell.Sync.Stop();
    window.Close();
    Console.WriteLine(alertFailures == 0 ? "Alertes : tout est en place." : $"Alertes : {alertFailures} échec(s).");
    Environment.ExitCode = alertFailures == 0 ? 0 : 1;
    return;
}

// Mise en veille (argument « veille ») : délai écoulé, écran verrouillé, mauvais code refusé, bon code, empreinte, retour.
if (args.Length > 3 && args[3] == "veille")
{
    if (Preferences.MobileLayout)
    {
        window.Width = 360;
        window.Height = 760;
    }
    var lockFailures = 0;
    void LockCheck(string label, bool ok)
    {
        Console.WriteLine($"{(ok ? "OK  " : "ECHEC")} {label}");
        if (!ok) lockFailures++;
    }
    void Settle(int ms)
    {
        var until = DateTime.UtcNow.AddMilliseconds(ms);
        while (DateTime.UtcNow < until) { Dispatcher.UIThread.RunJobs(); AvaloniaHeadlessPlatform.ForceRenderTimerTick(); Thread.Sleep(10); }
    }
    Wait(shell.OpenSessionAsync(Result(api.LoginAsync("admin", password))));
    var receiptsPage = new ReceiptsPage(shell);
    Wait(shell.Open(() => receiptsPage));
    prefs.LockMinutes = 2;
    shell.NoteActivity();
    shell.CheckIdle(DateTime.UtcNow.AddSeconds(90));
    LockCheck("Avant le délai : pas de veille", !shell.IsLocked);
    shell.CheckIdle(DateTime.UtcNow.AddMinutes(3));
    LockCheck("Délai écoulé : SCOLIA se met en veille", shell.IsLocked && shell.ShowLockScreen);
    shell.ShowAlert(new AppAlert(AlertKind.Payment, "Nouvel encaissement", "Reçu R-1", "Secrétariat"));
    LockCheck("En veille : aucune bannière sur l'écran verrouillé", !shell.HasBanner);
    Settle(300);
    Save(window, "veille-ecran.png");

    shell.LockScreen.Code = "mauvais-code";
    shell.LockScreen.Unlock.Execute(null);
    var limit = DateTime.UtcNow.AddSeconds(10);
    while (DateTime.UtcNow < limit && !shell.LockScreen.HasError) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(10); }
    LockCheck($"Mauvais code refusé : « {shell.LockScreen.Error} »", shell.IsLocked && shell.LockScreen.HasError);
    Settle(200);
    Save(window, "veille-erreur.png");

    shell.LockScreen.Code = password;
    shell.LockScreen.Unlock.Execute(null);
    limit = DateTime.UtcNow.AddSeconds(10);
    while (DateTime.UtcNow < limit && shell.IsLocked) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(10); }
    LockCheck("Bon code : retour exact sur la même page", !shell.IsLocked && shell.Current == receiptsPage);

    // Retour d'arrière-plan après le délai : le temps passé hors de SCOLIA compte.
    shell.CheckIdle(DateTime.UtcNow.AddMinutes(5));
    LockCheck("Retour après 5 minutes en arrière-plan : en veille", shell.IsLocked);

    // Empreinte : le téléphone rend l'accès scellé pour ce compte.
    string? chip = BiometricAccess.Seal("admin", password);
    Platform.IsMobile = true;
    Platform.IsBiometricAvailable = () => true;
    Platform.UnlockBiometricAsync = () => Task.FromResult(chip);
    BiometricAccess.Enable(server, "admin");
    shell.LockScreen.Shown();
    LockCheck("Empreinte proposée sur l'écran de veille", shell.LockScreen.CanUseBiometrics);
    Settle(200);
    Save(window, "veille-empreinte.png");
    shell.LockScreen.UnlockWithBiometrics.Execute(null);
    limit = DateTime.UtcNow.AddSeconds(10);
    while (DateTime.UtcNow < limit && shell.IsLocked) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(10); }
    LockCheck("Empreinte : déverrouillé", !shell.IsLocked);
    BiometricAccess.Disable();
    Platform.UnlockBiometricAsync = null;
    Platform.IsMobile = false;

    // Réglage dans Sécurité du compte, puis « Verrouiller maintenant ».
    shell.OpenBackstage();
    shell.Backstage.Section = shell.Backstage.Items.First(i => i.Value == "mot-de-passe");
    shell.Backstage.LockChoice = shell.Backstage.LockChoices.First(c => c.Value == "10");
    LockCheck($"Réglage : {shell.Backstage.LockSummary}", prefs.LockMinutes == 10);
    Settle(300);
    shell.Backstage.LockPanelOpen = true;
    Settle(300);
    LockCheck($"Délais en lignes à cocher : {shell.Backstage.LockOptions.Count} choix, « {shell.Backstage.LockOptions.Single(o => o.IsSelected).Label} » coché",
        shell.Backstage.LockOptions.Count == 7 && shell.Backstage.LockOptions.Single(o => o.IsSelected).Label == "Après 10 minutes");
    var hubScroll = window.GetVisualDescendants().OfType<ItemsControl>().FirstOrDefault(c => c.Name == "LockDelays");
    hubScroll?.BringIntoView();
    Settle(300);
    Save(window, "veille-reglage.png");
    shell.Backstage.LockNow.Execute(null);
    LockCheck("Verrouiller maintenant", shell.IsLocked && !shell.BackstageOpen);
    shell.CheckIdle();

    // Jamais : plus de mise en veille.
    shell.LockScreen.Code = password;
    shell.LockScreen.Unlock.Execute(null);
    limit = DateTime.UtcNow.AddSeconds(10);
    while (DateTime.UtcNow < limit && shell.IsLocked) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(10); }
    prefs.LockMinutes = 0;
    shell.CheckIdle(DateTime.UtcNow.AddHours(3));
    LockCheck("Réglé sur « Jamais » : pas de veille", !shell.IsLocked);

    // Changer de compte : la page de connexion s'affiche, la session verrouillée attend derrière.
    shell.LockNow();
    Settle(200);
    Save(window, "veille-ecran-manuel.png");
    shell.LockScreen.SwitchAccount.Execute(null);
    Settle(300);
    LockCheck("Changer de compte : page de connexion, session gardée",
        shell.ShowLogin && shell.IsLoggedIn && !shell.ShowLockScreen && !shell.ShowApp && shell.Login.CanResume);
    LockCheck($"Retour proposé : « {shell.Login.ResumeText} »", shell.Login.ResumeText.Contains(shell.Session!.DisplayName, StringComparison.Ordinal));
    Save(window, "veille-connexion-retour.png");
    shell.Login.Resume.Execute(null);
    Settle(300);
    LockCheck("Revenir : écran de veille, même page derrière", shell.ShowLockScreen && shell.IsLocked && !shell.ShowLogin && shell.Current == receiptsPage);

    // Une autre connexion réussie depuis la page de connexion ferme la session verrouillée.
    shell.LockScreen.SwitchAccount.Execute(null);
    Settle(200);
    shell.Login.UserName = "admin";
    shell.Login.Password = password;
    shell.Login.Submit.Execute(null);
    limit = DateTime.UtcNow.AddSeconds(15);
    while (DateTime.UtcNow < limit && (shell.SwitchingAccount || shell.Opening || !shell.ShowApp)) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(10); }
    LockCheck("Nouvelle connexion : session ouverte, plus de verrou ni de retour", shell.ShowApp && !shell.IsLocked && !shell.Login.CanResume);

    // Se déconnecter depuis l'application ne propose aucun retour.
    Wait(shell.LogoutAsync());
    Settle(200);
    LockCheck("Déconnexion : connexion simple, sans retour", shell.ShowLogin && !shell.IsLoggedIn && !shell.Login.CanResume);
    Save(window, "veille-connexion.png");

    // Ordinateur principal injoignable : la connexion propose d'en changer, et le choix propose de revenir.
    shell.Login.Notice = "L'ordinateur principal ne répond pas. Connectez-vous avec le dernier compte utilisé sur cet appareil pour travailler hors ligne : tout sera envoyé à son retour.";
    Settle(200);
    Save(window, "veille-connexion-injoignable.png");
    shell.Login.ChangeServer.Execute(null);
    Settle(300);
    LockCheck("Changer d'ordinateur principal : le choix s'ouvre, avec un retour", shell.ChoosingServer && shell.Connection.CanGoBack && !shell.ShowLogin);
    Save(window, "veille-choix-serveur.png");
    shell.Connection.Back.Execute(null);
    Settle(300);
    LockCheck("Retour : la page de connexion revient, rien n'a changé", !shell.ChoosingServer && shell.ShowLogin);

    shell.Sync.Stop();
    window.Close();
    Console.WriteLine(lockFailures == 0 ? "Veille : tout est en place." : $"Veille : {lockFailures} échec(s).");
    Environment.ExitCode = lockFailures == 0 ? 0 : 1;
    return;
}

// Prédiction (argument « prediction ») : fiche promotion et nouvelle année, propositions sous les champs.
if (args.Length > 3 && args[3] == "prediction")
{
    var failures = 0;
    void PCheck(string label, bool ok) { Console.WriteLine($"{(ok ? "OK  " : "ECHEC")} {label}"); if (!ok) failures++; }
    void PPump(int ms) { var until = DateTime.UtcNow.AddMilliseconds(ms); while (DateTime.UtcNow < until) { Dispatcher.UIThread.RunJobs(); AvaloniaHeadlessPlatform.ForceRenderTimerTick(); Thread.Sleep(10); } }
    var phoneMode = Preferences.MobileLayout;
    Wait(shell.OpenSessionAsync(Result(api.LoginAsync("admin", password))));
    Wait(shell.Open(() => new SettingsPage(shell, "promotions")));

    var promoOpening = SettingsPage.NewPromotionAsync(shell);
    var promoForm = AwaitForm(shell, promoOpening);
    promoForm.Find("code").Text = "inf 1";
    PPump(300);
    var designation = promoForm.Find("nom");
    PCheck($"Code « inf 1 » : {string.Join(", ", designation.Suggestions)}", designation.Suggestions.FirstOrDefault() == "Première Infirmière" && designation.Suggestions.Count >= 4);
    PCheck($"Niveau suivi du code : {promoForm.Find("niveau").Text}", promoForm.Find("niveau").Text == "1");
    Save(window, phoneMode ? "prediction-1-code.png" : "prediction-1-ordinateur-code.png");
    promoForm.Find("code").Text = "";
    designation.Text = "Deu";
    PPump(300);
    PCheck($"Désignation « Deu », sans code : {string.Join(", ", designation.Suggestions)}", designation.Suggestions.Count == 0 || designation.Suggestions.All(n => n.StartsWith("Deuxième", StringComparison.Ordinal)));
    designation.Text = "deuxième acc";
    PPump(300);
    PCheck($"« deuxième acc » : {string.Join(", ", designation.Suggestions)}", designation.Suggestions.FirstOrDefault() == "Deuxième Accoucheuse");
    Save(window, phoneMode ? "prediction-2-designation.png" : "prediction-2-ordinateur-designation.png");
    designation.PickSuggestion.Execute("Deuxième Accoucheuse");
    PPump(300);
    PCheck($"Choix rempli : code {promoForm.Text("code")}, niveau {promoForm.Text("niveau")}, suivante {promoForm.Text("suivante")}",
        promoForm.Text("code") == "ACC2" && promoForm.Text("niveau") == "2" && promoForm.Text("suivante") == "ACC3");
    Save(window, phoneMode ? "prediction-3-rempli.png" : "prediction-3-ordinateur-rempli.png");
    promoForm.Cancel.Execute(null);
    PPump(200);

    var year = SettingsPage.NewYearAsync(shell);
    var yearForm = AwaitForm(shell, year);
    yearForm.Find("libelle").Text = "2027";
    PPump(200);
    PCheck($"Année « 2027 » : {string.Join(", ", yearForm.Find("libelle").Suggestions)}", yearForm.Find("libelle").Suggestions.SequenceEqual(["2027-2028"]));
    yearForm.Find("debut").Choice = SettingsPage.CalendarMonths[9];
    PPump(200);
    PCheck($"Octobre en premier mois : dernier mois {yearForm.Find("fin").Choice?.Label}", yearForm.ChoiceValue("fin") == "7");
    Save(window, phoneMode ? "prediction-4-annee.png" : "prediction-4-ordinateur-annee.png");
    yearForm.Cancel.Execute(null);
    PPump(200);

    shell.Sync.Stop();
    window.Close();
    Console.WriteLine(failures == 0 ? "Prédiction : tout est en place." : $"Prédiction : {failures} échec(s).");
    Environment.ExitCode = failures == 0 ? 0 : 1;
    return;
}

// Mesures (argument « mesures ») : chaque page du volet, temps de chargement, de mise en page et nombre d'éléments.
if (args.Length > 3 && args[3] == "mesures")
{
    Wait(shell.OpenSessionAsync(Result(api.LoginAsync("admin", password))));
    foreach (var endpoint in new[] { "api/paiements/lot/candidats", "api/apprenants?taille=50", "api/apprenants?taille=200" })
    {
        Result(shell.Api.GetAsync<System.Text.Json.JsonElement>(endpoint));
        var timer = System.Diagnostics.Stopwatch.StartNew();
        var body = Result(shell.Api.GetAsync<System.Text.Json.JsonElement>(endpoint));
        Console.WriteLine($"API {endpoint,-34} {timer.Elapsed.TotalMilliseconds,6:0} ms · {body.GetRawText().Length / 1024,5} Ko");
    }
    // Données seules, sans écran : la différence avec l'ouverture complète est le coût de l'affichage.
    foreach (var make in new Func<PageViewModel>[] { () => new BatchPaymentPage(shell), () => new StudentsPage(shell), () => new StaffAttendancePage(shell) })
    {
        Wait(make().LoadAsync());
        var page = make();
        var timer = System.Diagnostics.Stopwatch.StartNew();
        Wait(page.LoadAsync());
        Console.WriteLine($"DONNEES {page.Title,-26} {timer.Elapsed.TotalMilliseconds,6:0} ms");
    }
    // Découpage d'une ouverture : partie immédiate, construction de l'écran vide, puis données et cartes.
    foreach (var make in new Func<PageViewModel>[] { () => new StudentsPage(shell), () => new HomePage(shell) })
    {
        for (var pass = 0; pass < 2; pass++)
        {
            var timer = System.Diagnostics.Stopwatch.StartNew();
            var opening = shell.Open(make);
            var sync = timer.Elapsed.TotalMilliseconds;
            window.UpdateLayout();
            var view = timer.Elapsed.TotalMilliseconds - sync;
            Wait(opening);
            var data = timer.Elapsed.TotalMilliseconds - sync - view;
            window.UpdateLayout();
            var cards = timer.Elapsed.TotalMilliseconds - sync - view - data;
            if (pass == 1) Console.WriteLine($"DECOUPE {shell.Current?.Title,-20} immédiat {sync,5:0} · écran {view,5:0} · données {data,5:0} · cartes {cards,5:0} ms");
        }
    }
    var rows = new List<(string Page, double Load, double Layout, int Visuals)>();
    foreach (var item in shell.Navigation.SelectMany(g => g.Items).ToList())
    {
        for (var pass = 0; pass < 2; pass++)
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            Wait(item.Open.ExecuteAsync());
            var load = watch.Elapsed.TotalMilliseconds;
            watch.Restart();
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();
            var layout = watch.Elapsed.TotalMilliseconds;
            // Deuxième passage seulement : le premier compte aussi la compilation des vues.
            if (pass == 1) rows.Add((item.Label, load, layout, window.GetVisualDescendants().Count()));
        }
    }
    foreach (var r in rows.OrderByDescending(r => r.Load + r.Layout))
        Console.WriteLine($"{r.Page,-28} chargement {r.Load,7:0} ms · affichage {r.Layout,6:0} ms · {r.Visuals,5} éléments");
    shell.Sync.Stop();
    window.Close();
    return;
}

// Toutes les recherches (argument « recherches ») : menu, accueil, paramètres, listes ; même champ, mêmes blocs.
if (args.Length > 3 && args[3] == "recherches")
{
    var phoneMode = Preferences.MobileLayout;
    var allFailures = 0;
    void AllCheck(string label, bool ok)
    {
        Console.WriteLine($"{(ok ? "OK  " : "ECHEC")} {label}");
        if (!ok) allFailures++;
    }
    void Pump(int ms)
    {
        var until = DateTime.UtcNow.AddMilliseconds(ms);
        while (DateTime.UtcNow < until) { Dispatcher.UIThread.RunJobs(); AvaloniaHeadlessPlatform.ForceRenderTimerTick(); Thread.Sleep(10); }
    }
    // Recherche de l'accueil façon Google partout : champ sans cadre dans la barre, micro à droite.
    bool SearchStyled(string name) => window.GetVisualDescendants().OfType<TextBox>()
        .Any(t => t.Name == name && t.IsEffectivelyVisible && t.Classes.Contains("searchfield"));
    bool MicShown() => window.GetVisualDescendants().OfType<Button>()
        .Any(b => b.IsEffectivelyVisible && b.Classes.Contains("mic"));
    // Voix simulée : la vraie reconnaissance est celle du téléphone. Ici, on garde la main sur la fin de l'écoute.
    TaskCompletionSource<string?>? speaking = null;
    Scolia.Bureau.Infrastructure.Platform.RecognizeSpeechAsync = () =>
    {
        speaking = new TaskCompletionSource<string?>();
        return speaking.Task;
    };
    Scolia.Bureau.Infrastructure.Platform.CanRecognizeSpeech = () => true;
    string Dictate(Func<Task> listen, Func<string> query, string words, string? capture)
    {
        var running = listen();
        Pump(250);
        if (capture is not null) Save(window, capture);
        speaking!.TrySetResult(words);
        Wait(running);
        Pump(400);
        return query();
    }
    Wait(shell.OpenSessionAsync(Result(api.LoginAsync("admin", password))));
    foreach (var old in prefs.RecentSearches.ToList()) prefs.ForgetSearch(old);
    prefs.RememberSearch("Kabeya");

    if (phoneMode)
    {
        // 1. Menu : la référence.
        shell.SettingsSearch.Activate.Execute(null);
        shell.SettingsSearch.Query = "recu";
        Pump(300);
        AllCheck("Menu : barre façon Google", SearchStyled("MenuSearchBox"));
        AllCheck("Menu : micro présent", MicShown());
        Save(window, "recherches-1-menu.png");
        AllCheck("Menu : la voix remplit la recherche",
            Dictate(() => shell.SettingsSearch.Listen.ExecuteAsync(), () => shell.SettingsSearch.Query, "sauvegarde", null) == "sauvegarde");
        shell.SettingsSearch.Reset();
        shell.PhoneMenuOpen = false;
        Pump(200);
    }

    // 2. Recherche générale (accueil).
    Wait(shell.Open(() => new HomePage(shell)));
    if (!phoneMode)
    {
        // Ordinateur : Ctrl+K place le curseur dans la barre du haut ; les résultats se déroulent dessous, sans autre fenêtre.
        shell.FindInHeader();
        Pump(300);
        var bar = shell.HeaderFinder;
        AllCheck("Barre du haut : la recherche s'y fait, sans fenêtre", shell.HeaderFinderOpen && !shell.HasDialog);
        AllCheck("Barre du haut : champ façon Google, curseur dedans",
            SearchStyled("HeaderFinderBox") && window.GetVisualDescendants().OfType<TextBox>().Any(t => t.Name == "HeaderFinderBox" && t.IsFocused));
        AllCheck("Barre du haut : micro présent", window.GetVisualDescendants().OfType<Button>()
            .Any(b => b.Name == "HeaderFinderMic" && b.IsEffectivelyVisible));
        Save(window, "recherches-0-ordinateur-barre-vide.png");
        AllCheck("Barre du haut : la voix remplit la recherche",
            Dictate(() => bar.Listen.ExecuteAsync(), () => bar.Query, "Kabeya", "recherches-0b-ordinateur-barre-ecoute.png") == "Kabeya");
        Wait(bar.SearchAsync());
        Pump(300);
        AllCheck($"Barre du haut : résultats sous la barre ({bar.Results.Count})", bar.Results.Count >= 1 && shell.HeaderFinderOpen);
        Save(window, "recherches-0c-ordinateur-barre-resultats.png");
        var before = shell.Current;
        bar.Open.Execute(null);
        Pump(600);
        AllCheck("Barre du haut : le résultat s'ouvre et la liste se referme",
            (!ReferenceEquals(shell.Current, before) || shell.HasDialog) && !shell.HeaderFinderOpen && !bar.HasQuery);
        shell.CloseDialog();
        Wait(shell.Open(() => new HomePage(shell)));
        Pump(200);
    }
    shell.ShowSearch();
    Pump(300);
    var general = (SearchViewModel)shell.Dialog!;
    AllCheck("Accueil : barre façon Google", SearchStyled("QueryBox"));
    AllCheck("Accueil : micro présent", MicShown());
    Save(window, phoneMode ? "recherches-2-accueil-vide.png" : "recherches-2-ordinateur-vide.png");
    AllCheck("Accueil : « Parlez maintenant », puis le texte dicté",
        Dictate(() => general.Listen.ExecuteAsync(), () => general.Query, "Kabeya",
            phoneMode ? "recherches-2b-accueil-ecoute.png" : "recherches-2b-ordinateur-ecoute.png") == "Kabeya");
    general.Query = "ACC";
    Wait(general.SearchAsync());
    Pump(300);
    AllCheck($"Accueil : résultats en lignes ({general.Results.Count}, {string.Join(", ", general.Groups.Select(g => $"{g.Title} {g.Items.Count}"))})",
        general.Results.Count >= 2 && general.Groups.Any(g => g.Title == "APPRENANTS"));
    Save(window, phoneMode ? "recherches-3-accueil-resultats.png" : "recherches-3-ordinateur-resultats.png");
    general.Query = "zzzqqq";
    Wait(general.SearchAsync());
    Pump(200);
    AllCheck("Accueil : « Aucun résultat »", general.IsEmptyResult);
    Save(window, phoneMode ? "recherches-4-aucun.png" : "recherches-4-ordinateur-aucun.png");
    shell.CloseDialog();

    // 3. Recherche des réglages (page Paramètres).
    Wait(shell.Open(() => new SettingsPage(shell, "apparence")));
    shell.ShowSettingsSearch();
    var settingsFinder = (SearchViewModel)shell.Dialog!;
    settingsFinder.Query = "police";
    Wait(settingsFinder.SearchAsync());
    Pump(300);
    AllCheck($"Paramètres : même barre ({settingsFinder.Results.Count} réglage(s))", SearchStyled("QueryBox") && settingsFinder.Results.Count >= 1);
    Save(window, phoneMode ? "recherches-5-parametres.png" : "recherches-5-ordinateur-parametres.png");
    shell.CloseDialog();

    // 4. Filtre d'une liste (Apprenants).
    Wait(shell.Open(() => new StudentsPage(shell)));
    shell.HeaderSearch.Open();
    shell.HeaderSearch.Query = "Kabeya";
    Pump(600);
    AllCheck("Liste : filtre en barre façon Google", SearchStyled(phoneMode ? "ContextSearchBox" : "DesktopContextSearchBox"));
    AllCheck("Liste : micro présent", MicShown());
    Save(window, phoneMode ? "recherches-6-liste.png" : "recherches-6-ordinateur-liste.png");
    AllCheck("Liste : la voix remplit le filtre",
        Dictate(() => shell.HeaderSearch.Listen.ExecuteAsync(), () => shell.HeaderSearch.Query, "Mukendi", null) == "Mukendi");
    if (!phoneMode)
    {
        // Une seule recherche par liste : le filtre du bandeau, ouvert d'office ; plus de second champ dans la page.
        AllCheck("Ordinateur : filtre du bandeau ouvert d'office sur Apprenants", shell.HeaderSearch.IsOpen);
        AllCheck("Ordinateur : pas de second champ de recherche dans la page",
            !window.GetVisualDescendants().OfType<TextBox>().Any(t => t.IsEffectivelyVisible && t.Classes.Contains("search")
                && t.PlaceholderText == "Rechercher un nom ou un matricule"));
    }
    shell.HeaderSearch.Close.Execute(null);

    // 5. Catalogue « Info sur l'application ».
    shell.ShowAppInfo();
    Pump(300);
    AllCheck("Catalogue : barre façon Google et micro", SearchStyled("CatalogQuery") && MicShown());
    Save(window, phoneMode ? "recherches-7-catalogue.png" : "recherches-7-ordinateur-catalogue.png");
    shell.CloseDialog();

    shell.Sync.Stop();
    window.Close();
    Console.WriteLine(allFailures == 0 ? "Recherches : toutes harmonisées." : $"Recherches : {allFailures} échec(s).");
    Environment.ExitCode = allFailures == 0 ? 0 : 1;
    return;
}

// Logo animé (argument « logo ») : huit instants de l'assemblage puis de la descente, clair et sombre.
if (args.Length > 3 && args[3] == "logo")
{
    window.Width = 1040;
    window.Height = 300;
    var row = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 10, Margin = new Thickness(10) };
    var frames = new[] { 0.0, 0.15, 0.3, 0.45, 0.6, 0.8, 1.0, 1.35 };
    var logos = new List<Scolia.Bureau.Controls.LogoAssembly>();
    foreach (var value in frames)
    {
        var logo = new Scolia.Bureau.Controls.LogoAssembly
        {
            Width = 110, Height = 110, Progress = value,
            Primary = new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse("#0B2A6F")),
            Secondary = new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse("#16A34A")),
        };
        logos.Add(logo);
        row.Children.Add(new StackPanel
        {
            Spacing = 4,
            Children =
            {
                new Border { Width = 118, Height = 200, Background = Avalonia.Media.Brushes.White, CornerRadius = new CornerRadius(14), Child = logo },
                new TextBlock { Text = value.ToString("0.00"), HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center },
            },
        });
    }
    window.Content = row;
    Save(window, "logo-etapes.png");
    window.Close();
    return;
}

// Clavier du téléphone (argument « clavier ») : un clavier simulé couvre le bas de l'écran ; le champ actif doit rester
// visible juste au-dessus de lui, sur la page Configuration comme dans une fenêtre de saisie.
if (args.Length > 3 && args[3] == "clavier")
{
    window.Width = 360;
    window.Height = 760;
    var keyFailures = 0;
    void KeyCheck(string label, bool ok)
    {
        Console.WriteLine($"{(ok ? "OK  " : "ECHEC")} {label}");
        if (!ok) keyFailures++;
    }
    Wait(shell.OpenSessionAsync(Result(api.LoginAsync("admin", password))));
    var mainView = window.GetVisualDescendants().OfType<MainView>().First();
    // Comme Avalonia sur un iPhone à encoche ou un Android bord à bord : marges du système posées au niveau Style.
    var safeArea = new Thickness(0, 24, 0, 20);
    mainView.SetValue(Avalonia.Controls.Primitives.TemplatedControl.PaddingProperty, safeArea, Avalonia.Data.BindingPriority.Style);
    var fake = new FakeKeyboard();
    KeyboardAvoidance.PaneOverride = fake;
    mainView.Keyboard.Attach();
    const double keyboardHeight = 300;

    // Vérifie le champ actif : entièrement visible, au-dessus du clavier, sous l'en-tête.
    void Probe(string where, TextBox box)
    {
        box.Focus();
        fake.Open(new Rect(0, window.Bounds.Height - keyboardHeight, window.Bounds.Width, keyboardHeight));
        for (var i = 0; i < 8; i++) { Dispatcher.UIThread.RunJobs(); window.UpdateLayout(); AvaloniaHeadlessPlatform.ForceRenderTimerTick(); Thread.Sleep(20); }
        var bounds = box.TransformToVisual(window) is { } m ? new Rect(box.Bounds.Size).TransformToAABB(m) : default;
        var keyboardTop = window.Bounds.Height - keyboardHeight;
        // Le contenu s'arrête déjà au-dessus de la zone sûre du bas : seule la différence est à réserver.
        KeyCheck($"{where} : place du clavier réservée ({mainView.Keyboard.Reserved:0} px)", Math.Abs(mainView.Keyboard.Reserved - (keyboardHeight - safeArea.Bottom)) < 2);
        KeyCheck($"{where} : champ au-dessus du clavier (bas {bounds.Bottom:0} ≤ {keyboardTop:0})", bounds.Height > 0 && bounds.Bottom <= keyboardTop + 1);
        KeyCheck($"{where} : champ sous l'en-tête (haut {bounds.Top:0})", bounds.Top >= 40);
        var tabs = window.GetVisualDescendants().OfType<Border>().FirstOrDefault(b => b.Classes.Contains("phonetabs"));
        KeyCheck($"{where} : barre d'onglets retirée pendant la saisie", tabs is null || !tabs.IsEffectivelyVisible || tabs.Bounds.Height < 1);
    }
    void CloseKeyboard()
    {
        fake.Close();
        for (var i = 0; i < 4; i++) { Dispatcher.UIThread.RunJobs(); window.UpdateLayout(); }
        var rootContent = mainView.GetVisualDescendants().OfType<Grid>().First(g => g.Name == "RootContent");
        KeyCheck("Clavier fermé : l'écran reprend toute sa hauteur", mainView.Keyboard.Reserved == 0 && rootContent.Margin.Bottom == 0);
        KeyCheck($"Zone sûre du système gardée (haut {mainView.Padding.Top:0}, bas {mainView.Padding.Bottom:0})", mainView.Padding == safeArea);
    }

    // 1. Configuration de l'établissement : le dernier champ du formulaire, tout en bas de la page.
    Wait(shell.Open(() => new SettingsPage(shell, "etablissement")));
    Wait(Task.Delay(400));
    window.UpdateLayout();
    var fields = window.GetVisualDescendants().OfType<TextBox>().Where(t => t.IsEffectivelyVisible && t.IsEnabled).ToList();
    KeyCheck($"Configuration : {fields.Count} champs de saisie trouvés", fields.Count >= 3);
    if (fields.Count > 0)
    {
        Probe("Configuration, dernier champ", fields[^1]);
        Save(window, "clavier-configuration-dernier.png");
        Probe("Configuration, champ du milieu", fields[fields.Count / 2]);
        Save(window, "clavier-configuration-milieu.png");
        CloseKeyboard();
        Save(window, "clavier-configuration-ferme.png");
    }

    // 2. Fenêtre de saisie : un long formulaire, le dernier champ.
    var longForm = new FormViewModel("Saisie longue", "Vérification du clavier", _ => Task.FromResult(true));
    for (var i = 1; i <= 9; i++) longForm.Add($"champ{i}", $"Champ {i}");
    _ = shell.Ask(longForm);
    Wait(Task.Delay(400));
    window.UpdateLayout();
    var dialogFields = window.GetVisualDescendants().OfType<TextBox>().Where(t => t.IsEffectivelyVisible && t.DataContext is FormField).ToList();
    KeyCheck($"Fenêtre : {dialogFields.Count} champs", dialogFields.Count >= 9);
    if (dialogFields.Count > 0)
    {
        Probe("Fenêtre de saisie, dernier champ", dialogFields[^1]);
        Save(window, "clavier-fenetre-dernier.png");
        CloseKeyboard();
    }
    shell.CloseDialog();
    KeyboardAvoidance.PaneOverride = null;
    shell.Sync.Stop();
    window.Close();
    Console.WriteLine(keyFailures == 0 ? "Clavier : tout est visible." : $"Clavier : {keyFailures} échec(s).");
    Environment.ExitCode = keyFailures == 0 ? 0 : 1;
    return;
}

// Espace Promoteur (argument « promoteur », compte SCOLIA_COMPTE) : vue d'ensemble, puis le bas de la page.
if (args.Length > 3 && args[3] == "promoteur")
{
    window.Width = Preferences.MobileLayout ? 360 : 1280;
    window.Height = Preferences.MobileLayout ? 760 : 820;
    var suffix = Preferences.MobileLayout ? "mobile" : "bureau";
    Wait(shell.OpenSessionAsync(Result(api.LoginAsync(Environment.GetEnvironmentVariable("SCOLIA_COMPTE") ?? "promoteur", password))));
    Wait(Task.Delay(600));
    Save(window, $"promoteur-1-{suffix}.png");
    foreach (var expander in window.GetVisualDescendants().OfType<Expander>().Take(2)) expander.IsExpanded = true;
    Wait(Task.Delay(300));
    var scrollers = window.GetVisualDescendants().OfType<ScrollViewer>().Where(v => v.IsEffectivelyVisible && v.Extent.Height > v.Viewport.Height + 4).ToList();
    var step = 1;
    foreach (var offset in new[] { 0.33, 0.66, 1.0 })
    {
        foreach (var scroller in scrollers) scroller.Offset = new Vector(0, (scroller.Extent.Height - scroller.Viewport.Height) * offset);
        Save(window, $"promoteur-{++step}-{suffix}.png");
    }
    Console.WriteLine($"Page : {shell.Current?.GetType().Name} · {shell.Current?.Title} · {shell.Current?.Subtitle}");
    Console.WriteLine("Menu : " + string.Join(", ", shell.Navigation.SelectMany(g => g.Items).Select(i => i.Label)));
    shell.Sync.Stop();
    window.Close();
    return;
}

// Sections : liste, création, modification, choix dans une promotion, sur l'ordinateur et le téléphone.
if (args.Length > 3 && args[3] == "sections")
{
    window.Width = Preferences.MobileLayout ? 360 : 1280;
    window.Height = Preferences.MobileLayout ? 760 : 820;
    var suffix = Preferences.MobileLayout ? "mobile" : "bureau";
    Wait(shell.OpenSessionAsync(Result(api.LoginAsync("admin", password))));
    var page = new SettingsPage(shell, "sections");
    Wait(shell.Open(() => page));
    Wait(Task.Delay(600));
    Save(window, $"sections-1-liste-{suffix}.png");
    Console.WriteLine($"Rubrique : {page.Section?.Value} · lignes {page.SectionRows.Count} · actions {string.Join(", ", page.Actions.Select(a => a.Label))}");
    var create = page.Actions.FirstOrDefault(a => a.Label == "Nouvelle section");
    Console.WriteLine($"Action Nouvelle section : {(create is null ? "absente" : "présente")}");
    if (create is not null)
    {
        create.Command.Execute(null);
        for (var i = 0; i < 100 && shell.Dialog is not FormViewModel; i++) Wait(Task.Delay(20));
        Save(window, $"sections-2-formulaire-{suffix}.png");
        if (shell.Dialog is FormViewModel secForm)
        {
            secForm.Find("code").Text = "SAN" + DateTime.Now.ToString("ss");
            secForm.Find("nom").Text = "Santé publique " + DateTime.Now.ToString("HHmmss");
            secForm.Submit.Execute(null);
            Wait(Task.Delay(800));
            Console.WriteLine($"Après création : dialogue {(shell.Dialog is null ? "fermé" : "ouvert : " + (shell.Dialog as FormViewModel)?.Error)} · lignes {page.SectionRows.Count}");
        }
    }
    Save(window, $"sections-3-apres-{suffix}.png");
    if (page.SectionRows.Count > 0)
    {
        page.SelectedSection = page.SectionRows[^1];
        var edit = page.Actions.FirstOrDefault(a => a.Label == "Modifier");
        edit?.Command.Execute(null);
        for (var i = 0; i < 100 && shell.Dialog is not FormViewModel; i++) Wait(Task.Delay(20));
        Console.WriteLine($"Modifier : {(shell.Dialog is FormViewModel f2 ? f2.Title : "aucun dialogue")}");
        Save(window, $"sections-4-modifier-{suffix}.png");
        if (shell.Dialog is FormViewModel f3) f3.Cancel.Execute(null);
    }
    shell.Sync.Stop();
    window.Close();
    return;
}

// Paramètres de partage : Réseau et postes (défilé), fenêtre Réseau et activité, puis le code QR « Relier un appareil ».
if (args.Length > 3 && args[3] == "partage")
{
    window.Width = Preferences.MobileLayout ? 360 : 1280;
    window.Height = Preferences.MobileLayout ? 760 : 820;
    var suffix = Preferences.MobileLayout ? "mobile" : "bureau";
    // SCOLIA_PARTAGE_OUVERT=1 : simule le partage Wi-Fi ouvert (réglage lu dans appsettings.json du poste).
    var settings = Path.Combine(AppContext.BaseDirectory, "appsettings.json");
    var previousSettings = File.Exists(settings) ? File.ReadAllText(settings) : null;
    if (Environment.GetEnvironmentVariable("SCOLIA_PARTAGE_OUVERT") == "1")
    {
        File.WriteAllText(settings, "{\"Scolia\":{\"Reseau\":{\"AccesReseauLocal\":true}}}");
        suffix += "-ouvert";
    }
    Wait(shell.OpenSessionAsync(Result(api.LoginAsync("admin", password))));
    Wait(shell.Open(() => new NetworkHubPage(shell)));
    Wait(Task.Delay(800));
    Save(window, $"partage-1-reseau-{suffix}.png");
    var scrollers = window.GetVisualDescendants().OfType<ScrollViewer>().Where(v => v.IsEffectivelyVisible && v.Extent.Height > v.Viewport.Height + 4).ToList();
    var part = 1;
    foreach (var offset in new[] { 0.5, 1.0 })
    {
        foreach (var scroller in scrollers) scroller.Offset = new Vector(0, (scroller.Extent.Height - scroller.Viewport.Height) * offset);
        Wait(Task.Delay(200));
        Save(window, $"partage-1-reseau-{suffix}-{++part}.png");
    }
    shell.ShowNetwork();
    Wait(Task.Delay(600));
    Save(window, $"partage-2-activite-{suffix}.png");
    shell.CloseDialog();
    shell.ShowPairing();
    Wait(Task.Delay(1500));
    Save(window, $"partage-3-code-{suffix}.png");
    var pairing = shell.Dialog as PairingViewModel;
    Console.WriteLine($"QR prêt : {pairing?.Ready} · {pairing?.ProgressText} · {pairing?.RemainingText}");
    shell.CloseDialog();
    if (previousSettings is null) File.Delete(settings); else File.WriteAllText(settings, previousSettings);
    shell.Sync.Stop();
    window.Close();
    return;
}

// Assistant Tailscale : fenêtre Réseau puis assistant ouvert, sans réseau (téléchargement non lancé).
if (args.Length > 3 && args[3] == "tailscale")
{
    window.Width = Preferences.MobileLayout ? 360 : 1280;
    window.Height = Preferences.MobileLayout ? 760 : 820;
    var suffix = Preferences.MobileLayout ? "mobile" : "bureau";
    Wait(shell.OpenSessionAsync(Result(api.LoginAsync("admin", password))));
    shell.ShowNetwork();
    Save(window, $"tailscale-reseau-{suffix}.png");
    if (Preferences.MobileLayout)
    {
        // Comme sur Android : détection disponible, paquet APK officiel, installation remise au système.
        Platform.IsTailscaleInstalled = () => false;
        Platform.TailscalePackageKind = "android";
    }
    var wizard = TailscaleInstaller.Instance;
    var begin = wizard.BeginAsync();
    for (var i = 0; i < 300 && !begin.IsCompleted; i++) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(10); }
    Save(window, $"tailscale-assistant-{suffix}.png");
    var shown = window.GetVisualDescendants().OfType<TailscaleWizardView>().Count(v => v.IsEffectivelyVisible && v.Bounds.Height > 0);
    Console.WriteLine($"{(wizard.IsOpen && shown >= 1 ? "OK  " : "ECHEC")} Assistant Tailscale ouvert ({shown} vue visible), étape : {wizard.Step}");
    Console.WriteLine($"     Téléchargement proposé : {wizard.CanDownload} · magasin : {wizard.ShowStoreFallback} · état : {wizard.Status}");
    wizard.Close.Execute(null);
    shell.CloseDialog();
    shell.Sync.Stop();
    window.Close();
    Environment.ExitCode = wizard.IsOpen || shown < 1 ? 1 : 0;
    return;
}

// Vérification bureau autonome : redimensionnement, texte agrandi, dialogues et transitions.
if (args.Length > 3 && args[3] == "bureau")
{
    if (Preferences.MobileLayout) throw new InvalidOperationException("Le parcours bureau nécessite SCOLIA_MOBILE=0.");
    using var desktopServer = new LayoutServer();
    api.Retarget(desktopServer.Address);
    prefs.StatusBar = true;
    prefs.Startup = "normale";
    prefs.Scale = 1;
    var desktopFailures = 0;
    void CheckDesktop(string label, bool ok)
    {
        Console.WriteLine($"{(ok ? "OK  " : "ECHEC")} {label}");
        if (!ok) desktopFailures++;
    }
    void RenderDesktop()
    {
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
    }
    Control DesktopNamed(string name) => window.GetVisualDescendants().OfType<Control>().First(c => c.Name == name);
    bool InsideDesktop(Control control)
    {
        if (control.TransformToVisual(window) is not { } matrix) return false;
        var bounds = new Rect(control.Bounds.Size).TransformToAABB(matrix);
        return bounds.Width > 0 && bounds.Left >= -1 && bounds.Right <= window.Bounds.Width + 1;
    }
    prefs.Animations = false;
    shell.Login.SchoolName = "Institut supérieur des sciences de la santé et des techniques médicales";
    foreach (var (desktopWidth, desktopHeight) in new[] { (460, 640), (800, 600) })
    {
        window.Width = desktopWidth;
        window.Height = desktopHeight;
        RenderDesktop();
        CheckDesktop($"Connexion {desktopWidth}×{desktopHeight} : carte et champs dans la fenêtre",
            // Compte déjà reconnu : l'identifiant est masqué, le champ visible est celui du mot de passe.
            // Depuis 1.2.43, l'ordinateur affiche lui aussi la page iOS : la carte et le champ réellement visibles sont vérifiés.
            AuthLayout.UseIosStyle
                ? InsideDesktop(DesktopNamed("IosLoginCard"))
                    && InsideDesktop(DesktopNamed(DesktopNamed("IosUserNameBox").IsEffectivelyVisible ? "IosUserNameBox" : "IosPasswordBox"))
                : InsideDesktop(DesktopNamed("LoginCard"))
                    && InsideDesktop(DesktopNamed(DesktopNamed("UserNameBox").IsEffectivelyVisible ? "UserNameBox" : "PasswordBox")));
        Save(window, $"bureau-connexion-{desktopWidth}x{desktopHeight}.png");
    }
    var desktopSession = new SessionDto(Guid.NewGuid(), "desktop-test", "Amina Kabeya du secrétariat", "Lecteur", "Lecture", [], false,
        shell.Login.SchoolName, "Institut de test", "2026-2027", "FC", "+243");
    var previousOpening = ShellViewModel.MinimumOpening;
    ShellViewModel.MinimumOpening = TimeSpan.Zero;
    try { Wait(shell.OpenSessionAsync(desktopSession)); }
    finally { ShellViewModel.MinimumOpening = previousOpening; }
    window.WindowState = WindowState.Normal;
    foreach (var (desktopWidth, desktopHeight) in new[] { (760, 520), (1024, 600), (1366, 768), (1920, 1080) })
    {
        window.Width = desktopWidth;
        window.Height = desktopHeight;
        foreach (var textScale in new[] { 1d, 1.3, 1.6 })
        {
            prefs.Scale = textScale;
            RenderDesktop();
            CheckDesktop($"Bureau {desktopWidth}×{desktopHeight}, texte {textScale:P0} : forme bureau conservée", !shell.Phone);
            foreach (var name in new[] { "PageBar", "HeaderTitle", "HeaderFinderBar", "HeaderExtras", "DesktopStatusBar", "DesktopServerLine" })
                CheckDesktop($"{name} dans la fenêtre", InsideDesktop(DesktopNamed(name)));
            Save(window, $"bureau-{desktopWidth}x{desktopHeight}-texte-{textScale:0.0}.png");
        }
    }
    var desktopHost = (TransitioningContentControl)DesktopNamed("PageHost");
    CheckDesktop("Animations désactivées : transition absente", desktopHost.PageTransition is null);
    prefs.Animations = true;
    CheckDesktop("Animations activées : transition disponible", desktopHost.PageTransition is not null);
    prefs.PageTransitions = false;
    CheckDesktop("Transitions de pages désactivées indépendamment", desktopHost.PageTransition is null);
    window.WindowState = WindowState.Maximized;
    shell.ToggleFullscreen();
    CheckDesktop("Plein écran : état du shell synchronisé à l'entrée", shell.IsFullscreen && window.WindowState == WindowState.FullScreen);
    shell.ToggleFullscreen();
    CheckDesktop("Plein écran : sortie vers la maximisation précédente", !shell.IsFullscreen && window.WindowState == WindowState.Maximized);
    window.WindowState = WindowState.Normal;

    // Deux tailles arrivent avant le passage différé : seule la dernière doit déterminer les colonnes.
    var resizeGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*") };
    resizeGrid.Children.Add(new Border());
    resizeGrid.Children.Add(new Border());
    Grid.SetColumn(resizeGrid.Children[1], 1);
    Adaptive.SetStackBelow(resizeGrid, 900);
    resizeGrid.Measure(new Size(800, 100));
    resizeGrid.Arrange(new Rect(0, 0, 800, 100));
    resizeGrid.Measure(new Size(1200, 100));
    resizeGrid.Arrange(new Rect(0, 0, 1200, 100));
    Dispatcher.UIThread.RunJobs();
    CheckDesktop("Redimensionnement rapide : la grille garde les deux colonnes de la dernière taille", resizeGrid.ColumnDefinitions.Count == 2);
    var resizeCards = new Avalonia.Controls.Primitives.UniformGrid { Columns = 3 };
    for (var i = 0; i < 3; i++) resizeCards.Children.Add(new Border());
    Adaptive.SetMinItemWidth(resizeCards, 100);
    resizeCards.Measure(new Size(150, 100));
    resizeCards.Arrange(new Rect(0, 0, 150, 100));
    resizeCards.Measure(new Size(350, 100));
    resizeCards.Arrange(new Rect(0, 0, 350, 100));
    Dispatcher.UIThread.RunJobs();
    CheckDesktop("Redimensionnement rapide : les cartes suivent la dernière largeur", resizeCards.Columns == 3);

    var dialogProbe = new Border { Width = 700, MinWidth = 300, MaxWidth = 800, MinHeight = 100, MaxHeight = 320, Height = 500 };
    Adaptive.SetFitDialog(dialogProbe, true);
    var dialogContainer = new ContentControl { Margin = new Thickness(24), Content = dialogProbe };
    var dialogScrim = new Border { Child = dialogContainer };
    dialogScrim.Classes.Add("scrim");
    var dialogWindow = new Window { Width = 1024, Height = 600, Content = dialogScrim };
    dialogWindow.Show();
    Dispatcher.UIThread.RunJobs();
    dialogWindow.UpdateLayout();
    CheckDesktop("Dialogue : le plafond de hauteur propre est conservé", dialogProbe.MaxHeight == 320);
    dialogWindow.Width = 400;
    dialogWindow.Height = 260;
    dialogWindow.UpdateLayout();
    Dispatcher.UIThread.RunJobs();
    dialogWindow.UpdateLayout();
    CheckDesktop("Dialogue : marges et hauteur respectées en petite fenêtre",
        dialogProbe.Width <= dialogWindow.Bounds.Width - 48 && dialogProbe.MaxHeight <= dialogWindow.Bounds.Height - 48);
    dialogWindow.Close();
    desktopFailures += VerifyPayments(desktopServer, mobile: false);
    shell.Sync.Stop();
    var replacementPrefs = new Preferences { Animations = true, PageTransitions = true };
    var replacementShell = new ShellViewModel(new ScoliaClient(desktopServer.Address), replacementPrefs);
    window.DataContext = replacementShell;
    RenderDesktop();
    CheckDesktop("Changement de session : les services de l'ancienne vue sont libérés",
        shell.PickFileHandler is null && shell.CopyHandler is null && shell.IsTyping is null && shell.FullscreenHandler is null);
    prefs.Animations = false;
    prefs.PageTransitions = true;
    CheckDesktop("Anciennes préférences : aucune modification des transitions de la nouvelle session", desktopHost.PageTransition is not null);
    window.Close();
    CheckDesktop("Fermeture : les services de la vue sont libérés",
        replacementShell.PickFileHandler is null && replacementShell.CopyHandler is null && replacementShell.IsTyping is null && replacementShell.FullscreenHandler is null);
    Environment.ExitCode = desktopFailures == 0 ? 0 : 1;
    return;
}

// Contrôle mesuré des vues AVANT la connexion Android : une page à la fois, zéro scroll.
// Inclut le cas extrême 320×420 représentant une hauteur réduite par Android.
if (args.Length > 3 && args[3] == "connexion-compacte")
{
    if (!Preferences.MobileLayout) throw new InvalidOperationException("SCOLIA_MOBILE=1 est requis");
    var failures = 0;
    void CheckCompact(string label, bool passed)
    {
        Console.WriteLine((passed ? "OK  " : "ECHEC ") + label);
        if (!passed) failures++;
    }
    void RenderCompact()
    {
        for (var i = 0; i < 6; i++)
        {
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        }
    }
    shell.ReturnToPairingChooser("Aucun appareil relié. Scannez le code du serveur.");
    RenderCompact();
    foreach (var (width, height) in new[] { (320, 300), (320, 420), (320, 568), (360, 640), (412, 892) })
    {
        window.Width = width;
        window.Height = height;
        RenderCompact();
        var view = window.GetVisualDescendants()
            .OfType<Scolia.Bureau.Views.Phone.ConnectionCompactView>()
            .FirstOrDefault(control => control.IsEffectivelyVisible);
        CheckCompact("Avant connexion " + width + "×" + height + " : vue mobile active", view is not null);
        if (view is null) continue;

        // TextBox et ComboBox possèdent des ScrollViewer internes dans leurs templates.
        // On interdit le défilement de la PAGE, pas le caret d'un champ ou la liste d'un menu.
        var scrolls = view.GetVisualDescendants().OfType<ScrollViewer>()
            .Where(s => s.IsEffectivelyVisible && !s.GetVisualAncestors()
                .Any(a => a is TextBox or ComboBox or Button)).ToList();
        CheckCompact("Avant connexion " + width + "×" + height + " : aucun défilement de page", scrolls.Count == 0);

        Control NamedCompact(string name) =>
            view.GetVisualDescendants().OfType<Control>().First(control => control.Name == name);

        bool Fits(Control control)
        {
            if (!control.IsEffectivelyVisible || control.TransformToVisual(window) is not { } transform)
                return false;
            var rect = new Rect(control.Bounds.Size).TransformToAABB(transform);
            return rect.Width > 0 && rect.Height > 0
                && rect.Left >= -1 && rect.Right <= width + 1
                && rect.Top >= -1 && rect.Bottom <= height + 1;
        }

        void ClickCompact(string name)
        {
            var button = (Button)NamedCompact(name);
            button.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            RenderCompact();
        }
        // La barre est réservée aux petits écrans ; au-delà, boutons intégrés à la carte.
        var smallScreen = width < 390 || height < 700;
        var navbar = NamedCompact("CompactNavbar");
        CheckCompact("Navigation adaptative " + width + "×" + height,
            navbar.IsEffectivelyVisible == smallScreen);

        var central = (Button)NamedCompact(smallScreen ? "OpenSharedSchoolCompact" : "OpenSharedSchoolLarge");
        CheckCompact("Compte central " + width + "×" + height + " : bouton visible sans jumelage", Fits(central));
        var openUri = Platform.OpenUri;
        var destinations = new List<string>();
        try
        {
            Platform.OpenUri = destinations.Add;
            central.Command?.Execute(central.CommandParameter);
            RenderCompact();
            CheckCompact("Compte central : formulaire natif sans navigateur",
                shell.HasSharedSchool && !shell.IsLoggedIn && destinations.Count == 0 &&
                window.GetVisualDescendants().OfType<SharedSchoolView>().Any(v => v.IsEffectivelyVisible));
            if (height == 568) Save(window, "connexion-centrale-320x568.png");
            shell.SharedSchool?.Close.Execute(null);
            shell.Login.OpenSharedSchool.Execute(null);
            CheckCompact("Connexion locale : même formulaire central", shell.HasSharedSchool && destinations.Count == 0);
        }
        finally
        {
            shell.SharedSchool?.Close.Execute(null);
            Platform.OpenUri = openUri;
            RenderCompact();
        }

        ClickCompact("TabQr");
        CheckCompact("QR " + width + "×" + height + " : carte entière visible", Fits(NamedCompact("QrPage")));
        CheckCompact("QR " + width + "×" + height + " : accès aux méthodes",
            smallScreen ? Fits(NamedCompact("TabQr")) : Fits(NamedCompact("InlineCodeButton")));
        if (height == 568) Save(window, "preconnexion-qr-" + width + "x" + height + ".png");

        ClickCompact(smallScreen ? "TabCode" : "InlineCodeButton");
        CheckCompact("Code " + width + "×" + height + " : champs et actions dans l'écran", Fits(NamedCompact("CodePage")));
        if (height == 568) Save(window, "preconnexion-code-" + width + "x" + height + ".png");

        if (!smallScreen) ClickCompact("ReturnToQrFromCode");
        ClickCompact(smallScreen ? "TabWifi" : "InlineWifiButton");
        CheckCompact("Wi-Fi " + width + "×" + height + " : actions dans l'écran", Fits(NamedCompact("WifiPage")));
        if (height == 568) Save(window, "preconnexion-wifi-" + width + "x" + height + ".png");
        ClickCompact("ManualAddressButton");
        CheckCompact("Adresse " + width + "×" + height + " : saisie dans l'écran", Fits(NamedCompact("AddressPage")));
        ClickCompact("TabQr");
        ClickCompact("QrDetails");
        CheckCompact("État " + width + "×" + height + " : diagnostic dans l'écran", Fits(NamedCompact("DetailsPage")));
    }
    // Les captures doivent aussi garantir que les libellés des boutons ne sont pas coupés.
    var overflowReport = Path.Combine(output, "debordements.txt");
    if (File.Exists(overflowReport))
    {
        var diagnostics = File.ReadAllText(overflowReport);
        CheckCompact("Avant connexion : aucun bouton ou texte coupé",
            !diagnostics.Contains("texte coupé", StringComparison.Ordinal)
            && !diagnostics.Contains("sort de l'écran", StringComparison.Ordinal));
    }
    shell.Sync.Stop();
    window.Close();
    Environment.ExitCode = failures == 0 ? 0 : 1;
    return;
}

// Captures de la configuration Android 16 : navigation et commande réelles sur données fictives.
if (args.Length > 3 && args[3] == "android16-design")
{
    if (!Preferences.MobileLayout) throw new InvalidOperationException("SCOLIA_MOBILE=1 requis.");
    using var local = new LayoutServer();
    api.Retarget(local.Address);
    prefs.Animations = false;
    var opening = ShellViewModel.MinimumOpening;
    ShellViewModel.MinimumOpening = TimeSpan.Zero;
    try
    {
        Wait(shell.OpenSessionAsync(new SessionDto(Guid.NewGuid(), "test-design", "Agent de démonstration",
            "Secretaire", "Secrétariat", [Perm.SettingsWrite], false, "Institut de démonstration", "TEST", "2026-2027", "FC", "+243")));
    }
    finally { ShellViewModel.MinimumOpening = opening; }
    shell.Sync.Stop();
    void Layout()
    {
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
    }
    foreach (var (width, height) in new[] { (320, 640), (390, 844), (412, 892) })
    foreach (var theme in new[] { "light", "dark" })
    {
        window.Width = width; window.Height = height;
        prefs.Theme = theme;
        var previousSchoolReads = local.SchoolReads;
        var settings = new SettingsPage(shell);
        Wait(shell.Open(() => settings));
        Layout();
        if (local.SchoolReads != previousSchoolReads) throw new InvalidOperationException("La liste de rubriques a demandé une fiche cachée.");
        if (!settings.MobileCategoriesVisible) throw new InvalidOperationException("Rubriques mobiles absentes.");
        var categories = window.GetVisualDescendants().OfType<Button>()
            .Where(b => b.IsEffectivelyVisible && b.Classes.Contains("settingsentry") && b.CommandParameter is BackstageItemVm).ToList();
        if (categories.Count != settings.SchoolSections.Count + settings.PosteSections.Count ||
            categories.Any(c => c.Bounds.Height < 48 || c.Bounds.Width > width))
            throw new InvalidOperationException("Rubriques manquantes ou cibles inadaptées.");
        var settingsGlyphs = categories.SelectMany(c => c.GetVisualDescendants().OfType<Border>())
            .Where(b => b.Classes.Contains("tecnoicon")).ToList();
        if (settingsGlyphs.Count != categories.Count || settingsGlyphs.Any(b =>
            b.Child is not Image image || Math.Abs(image.Bounds.Width - 24) > 1 || Math.Abs(image.Bounds.Height - 24) > 1))
            throw new InvalidOperationException("Les pictogrammes Paramètres doivent être visuellement compacts (24 dp), sans réduire les cibles.");
        Save(window, $"android16-parametres-{width}-{theme}.png");
        shell.PhoneMenuOpen = true;
        Layout();
        var menuGlyphs = window.GetVisualDescendants().OfType<Border>()
            .Where(b => b.IsEffectivelyVisible && b.Classes.Contains("tecnoicon") && b.Child is Image).ToList();
        if (menuGlyphs.Count == 0 || menuGlyphs.Any(b => b.Child is Image image &&
            (Math.Abs(image.Bounds.Width - 24) > 1 || Math.Abs(image.Bounds.Height - 24) > 1)))
            throw new InvalidOperationException("Les pictogrammes Menu doivent être alignés au format compact (24 dp).");
        if (window.GetVisualDescendants().OfType<Button>().Any(b => b.IsEffectivelyVisible &&
            (b.Classes.Contains("phonerow") || b.Classes.Contains("phonecategory")) && b.Bounds.Height < 48))
            throw new InvalidOperationException("Une cible tactile du menu est inférieure à 48 dp.");
        Console.WriteLine($"OK Menu + Configuration {width}x{height} {theme}: pictogrammes 24 dp et cibles >= 48 dp.");
        Save(window, $"android16-menu-compact-{width}-{theme}.png");
        Button Card(string title) => window.GetVisualDescendants().OfType<Button>().Single(b =>
            b.IsEffectivelyVisible && b.Classes.Contains("phonecategorycard") &&
            b.DataContext is PhoneMenuBlockVm model && model.Title == title);
        var cards = window.GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible &&
            b.Classes.Contains("phonecategorycard")).ToArray();
        if (cards.Length != shell.PhoneMenuBlocks.Count || cards.Any(c => c.Bounds.Height < 56 ||
            c.DataContext is not PhoneMenuBlockVm model || string.IsNullOrWhiteSpace(model.Summary) ||
            string.IsNullOrWhiteSpace(Avalonia.Automation.AutomationProperties.GetName(c))))
            throw new InvalidOperationException("Une carte métier est absente, non décrite ou trop petite.");
        var schoolCard = Card("ÉTABLISSEMENT");
        schoolCard.Command!.Execute(schoolCard.CommandParameter);
        Layout();
        if (shell.ActivePhoneMenuBlock?.Title != "ÉTABLISSEMENT" || !shell.PhoneMenuOpen ||
            !window.GetVisualDescendants().OfType<Button>().Any(b => b.Name == "MenuCategoryBack" &&
                b.IsEffectivelyVisible && b.Bounds.Height >= 48))
            throw new InvalidOperationException("Le sous-menu Établissement ne s'ouvre pas nativement.");
        if (window.GetVisualDescendants().OfType<Button>().Any(b => b.IsEffectivelyVisible && b.Classes.Contains("phonecategorycard")))
            throw new InvalidOperationException("Les autres catégories restent affichées dans le détail.");
        Save(window, $"android16-menu-etablissement-{width}-{theme}.png");
        if (!shell.TryBackPhoneMenu() || !shell.PhoneMenuOpen || !shell.PhoneMenuAtRoot)
            throw new InvalidOperationException("Le retour ferme le menu au lieu de restaurer ses catégories.");
        Layout();
        // Vérification supplémentaire avec la taille de texte majorée, sans réduire les cibles tactiles.
        var oldScale = prefs.Scale;
        try
        {
            prefs.Scale = 1.2;
            Layout();
            Save(window, $"android16-menu-texte-{width}-{theme}.png");
            var scaled = Card("ÉTABLISSEMENT");
            scaled.Command!.Execute(scaled.CommandParameter);
            Layout();
            Save(window, $"android16-menu-etablissement-texte-{width}-{theme}.png");
            if (!shell.TryBackPhoneMenu() || !shell.PhoneMenuAtRoot)
                throw new InvalidOperationException("Le retour de catégorie ne fonctionne pas en texte agrandi.");
        }
        finally { prefs.Scale = oldScale; }
        shell.PhoneMenuOpen = false;
        Layout();
        var appearance = categories.Single(c => ((BackstageItemVm)c.CommandParameter!).Value == "apparence");
        appearance.Command!.Execute(appearance.CommandParameter);
        Layout();
        if (!settings.SettingsDetailVisible || !settings.IsAppearance)
            throw new InvalidOperationException("La rubrique Thème et couleurs ne s'ouvre pas.");
        var radios = window.GetVisualDescendants().OfType<RadioButton>().Where(c => c.IsEffectivelyVisible && c.Classes.Contains("themecard")).ToList();
        if (radios.Count != 3 || radios.Count(c => c.IsChecked == true) != 1)
            throw new InvalidOperationException("Les trois choix de thème doivent rester exclusifs.");
        Save(window, $"android16-apparence-{width}-{theme}.png");
        // Faire défiler jusqu’à la commande réelle : contrôle des bascules, pas seulement du choix de thème.
        var scroll = window.GetVisualDescendants().OfType<ScrollViewer>().First(c => c.IsEffectivelyVisible && c.GetVisualDescendants().OfType<ToggleSwitch>().Any(t => t.IsEffectivelyVisible));
        scroll.Offset = new Vector(0, Math.Max(0, scroll.Extent.Height - scroll.Viewport.Height));
        Layout();
        Save(window, $"android16-commandes-{width}-{theme}.png");
        var toggle = window.GetVisualDescendants().OfType<ToggleSwitch>().Single(c => c.IsEffectivelyVisible);
        var previous = prefs.Grid;
        toggle.IsChecked = !previous;
        Layout();
        if (prefs.Grid == previous) throw new InvalidOperationException("La bascule ne modifie pas le réglage.");
        toggle.IsChecked = previous;
        settings.BackToMobileSections.Execute(null);
        Layout();
        if (!settings.MobileCategoriesVisible) throw new InvalidOperationException("Retour aux rubriques impossible.");
        Console.WriteLine($"OK Android 16 : {width}x{height}, {theme}, rubriques, thème et bascule.");
    }
    shell.Sync.Stop();
    window.Close();
    return;
}

// Vérification du parcours mobile sur petit écran et quand le clavier réduit la hauteur.
// SCOLIA_MOBILE=1 dotnet run -- <sortie> http://localhost:1/ inutilise fluidite
// Les appels accessoires (logo, direct) vont au serveur HTTP fictif local, jamais à un établissement.
if (args.Length > 3 && args[3] == "fluidite")
{
    if (!Preferences.MobileLayout) throw new InvalidOperationException("Le parcours fluidite nécessite SCOLIA_MOBILE=1.");
    using var layoutServer = new LayoutServer();
    api.Retarget(layoutServer.Address);
    var failures = 0;
    void CheckLayout(string label, bool ok)
    {
        Console.WriteLine($"{(ok ? "OK  " : "ECHEC")} {label}");
        if (!ok) failures++;
    }
    void RenderLayout()
    {
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
    }
    Control Named(string name) => window.GetVisualDescendants().OfType<Control>().First(c => c.Name == name);
    Rect InWindow(Control control) => control.TransformToVisual(window) is { } m
        ? new Rect(control.Bounds.Size).TransformToAABB(m) : default;
    bool FitsHorizontally(Control control)
    {
        var rect = InWindow(control);
        return rect.Width > 0 && rect.Left >= -1 && rect.Right <= window.Bounds.Width + 1;
    }

    prefs.Animations = false;
    shell.Login.SchoolName = "Institut supérieur des sciences de la santé et des techniques médicales de l'établissement";
    shell.Login.Notice = "Le serveur de l'établissement est temporairement indisponible. Vous pouvez utiliser le dernier compte de cet appareil.";
    foreach (var (width, height) in new[] { (320, 568), (320, 300), (360, 640), (412, 892) })
    {
        window.Width = width;
        window.Height = height;
        RenderLayout();
        // Depuis 1.2.41, le téléphone utilise la page iOS ; l'ancien formulaire
        // Windows est masqué. Les captures ciblent la VUE réellement rendue.
        var isIosLogin = window.GetVisualDescendants().OfType<Control>()
            .Any(c => c.Name == "IosLoginScroll" && c.IsVisible);
        var scrollName = isIosLogin ? "IosLoginScroll" : "LoginScroll";
        var cardName = isIosLogin ? "IosLoginCard" : "LoginCard";
        var headingName = isIosLogin ? "IosSchoolHeading" : "SchoolHeading";
        var footerName = isIosLogin ? "IosLoginSubmitButton" : "LoginFooter";
        var loginScroll = (ScrollViewer)Named(scrollName);
        loginScroll.Offset = default;
        RenderLayout();
        CheckLayout($"Connexion {width}×{height} : carte dans l'écran", FitsHorizontally(Named(cardName)));
        CheckLayout($"Connexion {width}×{height} : nom d'établissement dans l'écran", FitsHorizontally(Named(headingName)));
        // Le nouveau modèle présente désormais l'établissement dans le panneau bleu.
        // Un titre invisible ou rendu hors panneau doit faire échouer la capture.
        var school = InWindow(Named(headingName));
        var cardBounds = InWindow(Named(cardName));
        CheckLayout($"Connexion {width}×{height} : établissement intégré au panneau",
            school.Height > 0 && school.Top >= cardBounds.Top - 1 &&
            school.Bottom <= cardBounds.Bottom + 1);
        if (height == 300)
            CheckLayout("Clavier : le formulaire peut défiler", loginScroll.Extent.Height > loginScroll.Viewport.Height);
        // Les options textuelles Compte et Serveur sont volontairement placées
        // APRÈS le bouton principal. Défilement jusqu'au bas ne signifie donc plus
        // que le bouton est encore dans la fenêtre : vérifier son accès réel.
        loginScroll.Offset = new Vector(0, Math.Max(0, loginScroll.Extent.Height - loginScroll.Viewport.Height));
        RenderLayout();
        if (isIosLogin)
        {
            AuthLayout.EnsureVisible(loginScroll, Named(footerName));
            RenderLayout();
        }
        var footer = InWindow(Named(footerName));
        var scrollViewport = InWindow(loginScroll);
        CheckLayout($"Connexion {width}×{height} : bouton de connexion atteignable",
            footer.Height > 0 &&
            footer.Top >= Math.Max(0, scrollViewport.Top) - 1 &&
            footer.Bottom <= Math.Min(window.Bounds.Height, scrollViewport.Bottom) + 1);
        // Un deuxième défilement doit également permettre d'ouvrir les options
        // compte/serveur : elles ne sont pas masquées pour rendre le bouton accessible.
        if (isIosLogin)
        {
            var links = Named("IosLoginMore");
            loginScroll.Offset = new Vector(0, Math.Max(0, loginScroll.Extent.Height - loginScroll.Viewport.Height));
            RenderLayout();
            var linksBounds = InWindow(links);
            CheckLayout($"Connexion {width}×{height} : options textuelles accessibles par défilement",
                links.IsEffectivelyVisible && linksBounds.Height > 0 &&
                linksBounds.Top >= Math.Max(0, scrollViewport.Top) - 1 &&
                linksBounds.Bottom <= Math.Min(window.Bounds.Height, scrollViewport.Bottom) + 1);
            AuthLayout.EnsureVisible(loginScroll, Named(footerName));
            RenderLayout();
        }
        Save(window, $"fluidite-connexion-{width}x{height}.png");
    }

    window.Width = 320;
    window.Height = 568;
    var mobileSession = new SessionDto(Guid.NewGuid(), "mobile-test", "Amina Kabeya", "Lecteur", "Lecture", [], false,
        shell.Login.SchoolName, "Institut de test", "2026-2027", "FC", "+243");
    var openingMinimum = ShellViewModel.MinimumOpening;
    ShellViewModel.MinimumOpening = TimeSpan.FromMilliseconds(1400);
    var mobileOpening = shell.OpenSessionAsync(mobileSession);
    RenderLayout();
    CheckLayout("Bienvenue : contenu compact dans l'écran", FitsHorizontally(Named("WelcomeContent")));
    Save(window, "fluidite-bienvenue-320x568.png");
    Wait(mobileOpening);
    ShellViewModel.MinimumOpening = openingMinimum;

    window.Height = 300;
    shell.ShowAccentSheet();
    RenderLayout();
    var sheet = InWindow(Named("ActionSheet"));
    var cancel = InWindow(Named("CancelSheetButton"));
    CheckLayout("Feuille : reste entièrement dans la hauteur disponible",
        sheet.Height > 0 && sheet.Top >= 0 && sheet.Bottom <= window.Bounds.Height + 1);
    CheckLayout("Feuille : Annuler reste visible sur écran court",
        cancel.Top >= 0 && cancel.Bottom <= window.Bounds.Height + 1);
    CheckLayout("Feuille : aucun débordement horizontal", FitsHorizontally(Named("ActionSheet")));
    Save(window, "fluidite-feuille-320x300.png");
    shell.CloseSheet();
    var phoneHost = (TransitioningContentControl)Named("PhoneHost");
    CheckLayout("Animations désactivées : aucune transition de page", phoneHost.PageTransition is null);
    prefs.Animations = true;
    CheckLayout("Animations activées : transition de page disponible", phoneHost.PageTransition is not null);
    failures += VerifyPayments(layoutServer, mobile: true);
    shell.Sync.Stop();
    window.Close();
    Environment.ExitCode = failures == 0 ? 0 : 1;
    return;
}

// Premier lancement sans configuration : l'assistant remplace la connexion (SCOLIA_ASSISTANT=1).
if (Environment.GetEnvironmentVariable("SCOLIA_ASSISTANT") == "1")
{
    shell.IsSetupRequired = true;
    Wait(shell.Setup.LoadAsync());
    Save(window, "00-accueil-choix-etablissement.png");
    shell.Setup.SelectInstitution.Execute("ItmIm");
    Save(window, "00-assistant-etape-1.png");
    shell.Setup.SchoolName = "Institut de test";
    shell.Setup.ShortName = "IT";
    // Logo et promotions sur la même page, comme le paramétrage de la version 79.
    shell.Setup.SetLogo(Result(api.DownloadAsync("api/etablissement/logo")), "logo-ecole.png");
    var infirmiere = shell.Setup.Promotions[0];
    infirmiere.ItmSection = infirmiere.ItmSections.Single(x => x.Value == "INF");
    infirmiere.ItmApproach = infirmiere.ItmApproaches.Single(x => x.Value == "APO");
    infirmiere.ItmLevel = infirmiere.ItmLevels.Single(x => x.Value == "1");
    infirmiere.Fee = "55000";
    shell.Setup.AddPromotion.Execute(null);
    var accoucheuse = shell.Setup.Promotions[1];
    accoucheuse.ItmSection = accoucheuse.ItmSections.Single(x => x.Value == "ACC");
    accoucheuse.ItmApproach = accoucheuse.ItmApproaches.Single(x => x.Value == "APC");
    accoucheuse.ItmLevel = accoucheuse.ItmLevels.Single(x => x.Value == "1");
    accoucheuse.Fee = "50000";
    Save(window, "00b-assistant-logo-promotions.png");
    Wait(Task.Delay(50));
    shell.Setup.Step = 2;
    Save(window, "00-assistant-etape-2.png");
    return;
}
// Captures fidèles de l'accueil Power BI, depuis l'interface Avalonia réelle,
// sur un serveur de démonstration local. Aucun établissement n'est contacté.
if (args.Length > 3 && args[3] == "accueil-powerbi")
{
    using var fixture = new LayoutServer { DemoHome = true };
    api.Retarget(fixture.Address);
    prefs.Animations = false;
    var opening = ShellViewModel.MinimumOpening;
    ShellViewModel.MinimumOpening = TimeSpan.Zero;
    try
    {
        Wait(shell.OpenSessionAsync(new SessionDto(Guid.NewGuid(), "preview-home", "Amina Kabeya",
            "Secretaire", "Secrétariat",
            [Scolia.Bureau.Ribbon.Perm.StudentsRead, Scolia.Bureau.Ribbon.Perm.StudentsWrite,
             Scolia.Bureau.Ribbon.Perm.PaymentsRead, Scolia.Bureau.Ribbon.Perm.PaymentsCreate,
             Scolia.Bureau.Ribbon.Perm.ReportsRead, Scolia.Bureau.Ribbon.Perm.AcademicsRead],
            false, "Institut Technique Médical de démonstration", "ITM Demo",
            "2026-2027", "FC", "+243")));
    }
    finally { ShellViewModel.MinimumOpening = opening; }
    shell.Sync.Stop();
    if (Preferences.MobileLayout)
    {
        if (shell.Current is not HomePage home || home.QuickActions.Count < 2 ||
            shell.Navigation.SelectMany(g => g.Items).Any(i => i.PageType == typeof(StartPage)))
            throw new InvalidOperationException("Le téléphone doit ouvrir Accueil, conserver les actions et retirer Démarrer.");
        var tabs = shell.PhoneTabs.Select(t => t.TabLabel).ToArray();
        if (!tabs.SequenceEqual(new[] { "Accueil", "Dossiers", "Paiement" }))
            throw new InvalidOperationException("Les trois destinations mobiles avant Menu doivent être Accueil, Dossiers, Paiement.");
        if (!shell.PhoneTabs[0].IsSelected)
            throw new InvalidOperationException("Accueil doit être sélectionné dès l'ouverture de session.");
        Save(window, "accueil-direct-mobile-clair.png");
    }
    else
    {
        if (shell.Current is not StartPage start || start.NewActions.Count != 2)
            throw new InvalidOperationException("Windows doit ouvrir Démarrer avec les deux commandes métier autorisées.");
        Save(window, "demarrer-clair.png");
        var entries = window.GetVisualDescendants().OfType<Button>()
            .Where(b => b.IsEffectivelyVisible && b.Classes.Contains("startentry")).ToList();
        if (entries.Count != 3 || entries.Any(b => Math.Abs(b.Bounds.Width - entries[0].Bounds.Width) > 1 ||
            Math.Abs(b.Bounds.Height - entries[0].Bounds.Height) > 1))
            throw new InvalidOperationException("Démarrer : Accueil, Inscrire et Encaisser doivent avoir le même gabarit.");
    }
    prefs.Theme = "dark";
    Save(window, Preferences.MobileLayout ? "accueil-direct-mobile-sombre.png" : "demarrer-sombre.png");
    prefs.Theme = "light";
    window.Width = Preferences.MobileLayout ? 320 : 760;
    window.Height = Preferences.MobileLayout ? 568 : 520;
    Save(window, Preferences.MobileLayout ? "accueil-direct-mobile-compact.png" : "demarrer-compact.png");
    var homeSizes = Preferences.MobileLayout
        ? new[] { (320, 568), (360, 740), (390, 740), (412, 892) }
        : new[] { (760, 520), (1024, 720), (1366, 768), (1600, 900), (1920, 1080) };
    foreach (var (width, height) in homeSizes)
    {
        window.Width = width;
        window.Height = height;
        prefs.Theme = "light";
        Wait(shell.Open(() => new HomePage(shell)));
        var home = shell.Current as HomePage;
        if (home is null || home.Kpis.Count != 4 || home.QuickActions.Count < 2)
            throw new InvalidOperationException($"Accueil Power BI {width}x{height} : indicateurs ou commandes absents.");
        window.UpdateLayout();
        Save(window, $"accueil-powerbi-{width}x{height}-clair.png");
        if (Preferences.MobileLayout)
        {
            var quick = window.GetVisualDescendants().OfType<ItemsControl>()
                .Single(c => c.IsEffectivelyVisible && c.Name == "WelcomeQuickActions");
            var tiles = quick.GetVisualDescendants().OfType<AdaptiveTiles>().Single();
            if (tiles.MaxColumns != 2)
                throw new InvalidOperationException("Material clair : deux colonnes adaptatives attendues.");
            var cards = quick.GetVisualDescendants().OfType<Button>()
                .Where(b => b.IsEffectivelyVisible && b.Classes.Contains("mobileactionrow")).ToArray();
            var columns = AdaptiveTiles.ColumnsFor(tiles.Bounds.Width, cards.Length, tiles.MinItemWidth, tiles.MaxColumns, true);
            if (cards.Length != home.QuickActions.Count || cards.Any(b => b.Bounds.Height < b.MinHeight))
                throw new InvalidOperationException($"Accueil mobile {width} : actions rapides manquantes ou trop petites.");
            if (columns == 2)
                for (var j = 0; j + 1 < cards.Length; j += 2)
                {
                    var left = cards[j].TranslatePoint(new Point(0, 0), tiles);
                    var right = cards[j + 1].TranslatePoint(new Point(0, 0), tiles);
                    if (left is null || right is null || Math.Abs(left.Value.Y - right.Value.Y) > 1 ||
                        Math.Abs(cards[j].Bounds.Height - cards[j + 1].Bounds.Height) > 1 || right.Value.X <= left.Value.X)
                        throw new InvalidOperationException($"Accueil mobile {width} : cartes de la rangée {j / 2 + 1} désalignées.");
                }
            prefs.Theme = "dark";
            Wait(Task.Delay(100));
            window.UpdateLayout();
            if (!ReferenceEquals(shell.Current, home) || tiles.MaxColumns != 1)
                throw new InvalidOperationException("Graphite : liste unique sans recréation du dossier courant.");
            Save(window, $"accueil-powerbi-{width}x{height}-graphite.png");
            prefs.Theme = "light";
            Wait(Task.Delay(100));
            window.UpdateLayout();
            if (!ReferenceEquals(shell.Current, home) || tiles.MaxColumns != 2)
                throw new InvalidOperationException("Retour au thème clair sans rechargement du dossier.");
        }
        if (!Preferences.MobileLayout)
        {
            var panels = window.GetVisualDescendants().OfType<Grid>()
                .Single(g => g.IsEffectivelyVisible && g.Name == "HomeSettingsPanels");
            var threshold = Adaptive.GetStackBelow(panels);
            if (panels.Bounds.Width < threshold && panels.ColumnDefinitions.Count != 1 ||
                panels.Bounds.Width >= threshold + 8 && panels.ColumnDefinitions.Count != 2)
                throw new InvalidOperationException($"Accueil {width}x{height} : les panneaux n'adoptent pas la disposition adaptée.");
            var rows = panels.GetVisualDescendants().OfType<Button>()
                .Where(b => b.IsEffectivelyVisible && b.Classes.Contains("pbiAction")).ToList();
            if (rows.Count != home.QuickActions.Count + home.MoreTools.Count ||
                rows.Any(row => Math.Abs(row.Bounds.Width - rows[0].Bounds.Width) > 2 || row.Bounds.Height < row.MinHeight))
                throw new InvalidOperationException($"Accueil {width}x{height} : les lignes d'action n'ont pas le même gabarit.");

            var header = window.GetVisualDescendants().OfType<TextBlock>()
                .FirstOrDefault(t => t.Name == "RecentAmountHeader" && t.IsEffectivelyVisible);
            var values = window.GetVisualDescendants().OfType<TextBlock>()
                .Where(t => t.Name == "RecentAmountValue" && t.IsEffectivelyVisible).ToList();
            if (header is null || values.Count == 0)
                throw new InvalidOperationException("En-tête ou montants récents absents.");
            var right = header.TranslatePoint(new Point(header.Bounds.Width, 0), window);
            if (right is null || values.Any(v => v.TranslatePoint(new Point(v.Bounds.Width, 0), window) is not { } point ||
                Math.Abs(point.X - right.Value.X) > 2))
                throw new InvalidOperationException($"Colonne Montant désalignée à {width}x{height}.");
        }
        home.ShowAllTools.Execute(null);
        window.UpdateLayout();
        Save(window, $"accueil-powerbi-{width}x{height}-catalogue.png");
        home.ShowAllTools.Execute(null);
    }
    window.Width = Preferences.MobileLayout ? 390 : 1600;
    window.Height = Preferences.MobileLayout ? 740 : 900;
    prefs.Theme = "dark";
    Wait(shell.Open(() => new HomePage(shell)));
    window.UpdateLayout();
    Save(window, $"accueil-powerbi-{window.Width}x{window.Height}-sombre.png");
    if (!Preferences.MobileLayout)
    {
        var headerSearch = window.GetVisualDescendants().OfType<Border>().Single(b => b.Name == "HeaderFinderBar");
        if (!headerSearch.IsEffectivelyVisible)
            throw new InvalidOperationException("Accueil : la recherche générale reste dans la barre de commandes.");
        shell.FindInHeader();
        if (!shell.HeaderFinderOpen || shell.HasDialog)
            throw new InvalidOperationException("Accueil : le raccourci doit activer la recherche de la barre.");
        shell.CloseHeaderFinder();
    }
    shell.ShowSearch();
    if (shell.Dialog is not SearchViewModel)
        throw new InvalidOperationException("L'accès à la recherche doit ouvrir l'interface de recherche.");
    SaveWorkspaceDialog("fenetre-recherche.png");
    shell.CloseDialog();
    shell.ShowAppInfo();
    SaveWorkspaceDialog("fenetre-informations.png");
    shell.CloseDialog();

    window.Width = Preferences.MobileLayout ? 320 : 760;
    window.Height = Preferences.MobileLayout ? 568 : 520;
    var workspaceForm = new FormViewModel("Inscrire un apprenant", "Institut technique médical", _ => Task.FromResult(true));
    workspaceForm.Fields.Add(new FormField("nom", "Nom de famille", FieldKind.Text, true, "Nom figurant sur le dossier."));
    workspaceForm.Fields.Add(new FormField("postnom", "Post-nom", FieldKind.Text, true, null));
    workspaceForm.Fields.Add(new FormField("prenom", "Prénom", FieldKind.Text, true, null));
    var completion = shell.Ask(workspaceForm);
    SaveWorkspaceDialog("fenetre-formulaire.png");
    workspaceForm.Cancel.Execute(null);
    Wait(completion);
    if (shell.HasDialog)
        throw new InvalidOperationException("La fermeture du formulaire doit rendre l'accueil accessible.");

    void SaveWorkspaceDialog(string name)
    {
        Save(window, name);
        var surface = window.GetVisualDescendants().OfType<Border>()
            .Single(b => b.IsEffectivelyVisible && b.Classes.Contains("dialogsurface"));
        if (surface.TranslatePoint(default, window) is not { } origin || origin.X < -1 || origin.Y < -1 ||
            origin.X + surface.Bounds.Width > window.Bounds.Width + 1 ||
            origin.Y + surface.Bounds.Height > window.Bounds.Height + 1)
            throw new InvalidOperationException($"La fenêtre {name} dépasse l'espace disponible.");
    }

    Console.WriteLine("OK : Accueil, Démarrer, commandes et fenêtres de dialogue.");
    shell.Sync.Stop();
    window.Close();
    return;
}

// Revue visuelle autonome des interfaces de préparation : uniquement des comptes et candidats fictifs.
// Aucune ouverture de base réelle, aucune requête vers Cloudflare et aucun export scolaire.
if (args.Length > 3 && args[3] == "cartes-ui")
{
    using var localFixture = new LayoutServer { DemoCards = true };
    api.Retarget(localFixture.Address);
    prefs.Animations = false;
    var opening = ShellViewModel.MinimumOpening;
    ShellViewModel.MinimumOpening = TimeSpan.Zero;
    try
    {
        Wait(shell.OpenSessionAsync(new SessionDto(Guid.NewGuid(), "test-cartes", "Agent de démonstration",
            "Secrétaire", "Secretariat", [Scolia.Bureau.Ribbon.Perm.StudentsRead, Scolia.Bureau.Ribbon.Perm.StudentsWrite],
            false, "Établissement fictif", "Test", "2026-2027", "FC", "+243")));
    }
    finally { ShellViewModel.MinimumOpening = opening; }
    shell.Sync.Stop();

    var sizes = Preferences.MobileLayout
        ? new[] { (360, 720), (412, 892) }
        : new[] { (760, 520), (1024, 600), (1366, 768), (1920, 1080) };
    foreach (var (width, height) in sizes)
    {
        window.Width = width;
        window.Height = height;
        Wait(shell.Open(() => new CardsPage(shell)));
        if (shell.Current is not CardsPage page || page.Rows.Count != 3)
            throw new InvalidOperationException("La préparation des cartes de démonstration n'est pas chargée.");
        page.SelectAllCards.Execute(null);
        if (page.SelectedCount != 2)
            throw new InvalidOperationException("Seules les deux cartes éligibles doivent être cochées.");
        page.ClearSelectedCards.Execute(null);
        if (page.SelectedCount != 0)
            throw new InvalidOperationException("Tout décocher n'a pas vidé la sélection.");
        page.SelectAllCards.Execute(null);
        // La notification temporaire de sélection ne doit pas masquer les champs de la capture.
        Wait(Task.Delay(TimeSpan.FromMilliseconds(4300)));
        window.UpdateLayout();
        Save(window, $"cartes-interface-{(Preferences.MobileLayout ? "mobile" : "bureau")}-{width}x{height}.png");

        if (!Preferences.MobileLayout)
        {
            var cardsView = window.GetVisualDescendants().OfType<CardsView>()
                .First(view => view.IsEffectivelyVisible);
            var hint = cardsView.GetVisualDescendants().OfType<TextBlock>()
                .First(text => text.Text == "Cochez les participants de chaque promotion.");
            var table = cardsView.GetVisualDescendants().OfType<DataGrid>()
                .First(grid => grid.IsEffectivelyVisible);
            if (hint.TransformToVisual(window) is not { } hintTransform ||
                table.TransformToVisual(window) is not { } tableTransform ||
                new Rect(hint.Bounds.Size).TransformToAABB(hintTransform).Bottom >=
                new Rect(table.Bounds.Size).TransformToAABB(tableTransform).Top)
                throw new InvalidOperationException($"Cartes {width}x{height} : le texte de sélection chevauche le tableau.");
        }
    }
    if (Preferences.MobileLayout)
    {
        var report = Path.Combine(output, "debordements.txt");
        if (!File.Exists(report) || File.ReadAllLines(report).Any(line => line.StartsWith("  ", StringComparison.Ordinal)))
            throw new InvalidOperationException("Cartes Android : du texte dépasse ou est tronqué sur un petit écran.");
    }
    Console.WriteLine("OK : interface des cartes, sélection et absence de chevauchement validées.");
    return;
}

shell.Login.SchoolName = Result(api.GetAsync<SetupStatusDto>("api/installation")).SchoolName ?? string.Empty;
Wait(shell.RefreshLogoAsync());
Save(window, "01-connexion.png");
// Verrouillage après 5 erreurs : compte à rebours en cours, puis accès rétabli.
shell.Login.UserName = "admin";
shell.Login.StartLock(120, DateTime.UtcNow.AddSeconds(-23));
shell.Login.Tick(DateTime.UtcNow);
Save(window, "01b-connexion-verrouillee.png");
shell.Login.Tick(DateTime.UtcNow.AddMinutes(3));
Save(window, "01c-connexion-retablie.png");
shell.Login.Reset();
shell.Login.UserName = string.Empty;

// Passage de toutes les commandes (argument « commandes ») : chacune doit produire un effet visible.
if (args.Length > 3 && args[3] == "commandes")
{
    var sweepSession = Result(api.LoginAsync("admin", password));
    Wait(shell.OpenSessionAsync(sweepSession));
    var failed = CommandSweep(shell);
    window.Close();
    Environment.Exit(failed);
}

// Défilement du téléphone (argument « defilement ») : la page reste là où le doigt la laisse, en descendant
// comme en remontant. Chaque pas compare la position demandée à celle obtenue après la mise en page.
// Vérifie les champs conditionnels sur un vrai arbre visuel Avalonia, sans données scolaires.
void VerifyConditionalFilters()
{
    var source = new Border { IsVisible = false };
    StackPanel Field(string label)
    {
        var field = new StackPanel();
        field.Classes.Add("field");
        field.Children.Add(new TextBlock { Text = label });
        field.Children.Add(new ComboBox());
        return field;
    }
    var primary = Field("Promotion");
    var secondary = Field("Mois");
    var conditional = Field("Session");
    conditional.Bind(Visual.IsVisibleProperty, new Avalonia.Data.Binding(nameof(Visual.IsVisible)) { Source = source });
    var panel = new WrapPanel { Children = { primary, secondary, conditional } };
    var band = new Border { Child = panel };
    band.Classes.Add("band");
    var form = new Border { Child = new WrapPanel { Children = { Field("Code"), Field("Intitulé"), Field("Maximum") } } };
    form.Classes.Add("band");
    form.Classes.Add("nofold");
    var fixture = new Window { Width = 360, Height = 600, Content = new StackPanel { Children = { band, form } } };
    try
    {
        fixture.Show();
        Wait(Task.Delay(200));
        var toggle = panel.Children.OfType<Button>().Single(b => b.Classes.Contains("filtertoggle"));
        void Click()
        {
            toggle.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Wait(Task.Delay(50));
        }
        void Expect(bool regular, bool dependent)
        {
            if (!primary.IsVisible || secondary.IsVisible != regular || conditional.IsVisible != dependent)
                throw new InvalidOperationException("Filtres mobiles : les conditions de visibilité ont été altérées.");
        }
        Expect(false, false);
        Click();
        Expect(true, false);
        source.IsVisible = true;
        Wait(Task.Delay(50));
        Expect(true, true);
        Click();
        Expect(false, false);
        source.IsVisible = false;
        Wait(Task.Delay(50));
        Expect(false, false);
        Click();
        Expect(true, false);
        Click();
        source.IsVisible = true;
        Wait(Task.Delay(50));
        Expect(false, false);
        Click();
        Expect(true, true);
        if (((WrapPanel)form.Child!).Children.Count != 3 || ((WrapPanel)form.Child!).Children.Any(c => !c.IsVisible))
            throw new InvalidOperationException("Les champs obligatoires d'une évaluation ont été repliés.");
        Console.WriteLine("OK : filtres conditionnels et formulaire de saisie intacts après plusieurs ouvertures.");
    }
    finally { fixture.Close(); }
}

// Visite de tous les écrans : chaque page qui s'ouvre avec le seul shell est capturée (ordinateur ou téléphone).
// SCOLIA_MOBILE=0 dotnet run -- <sortie> <serveur> <mot_de_passe> visite
if (args.Length > 3 && args[3] is "visite" or "visite-fluent")
{
    prefs.Animations = false;
    prefs.Tips = false;
    Wait(shell.OpenSessionAsync(Result(api.LoginAsync("admin", password))));
    window.Width = int.Parse(taille[0]);
    window.Height = int.Parse(taille[1]);
    var strict = args[3] == "visite-fluent";
    if (strict && Preferences.MobileLayout) VerifyConditionalFilters();
    var failures = new List<string>();
    var visited = new List<string>();
    var suffix = Preferences.MobileLayout ? "mobile" : "bureau";
    var pages = typeof(PageViewModel).Assembly.GetTypes()
        .Where(t => !t.IsAbstract && typeof(PageViewModel).IsAssignableFrom(t)
                    && t.GetConstructors().Any(c => c.GetParameters() is [var first, .. var rest]
                        && first.ParameterType == typeof(ShellViewModel) && rest.All(p => p.IsOptional)))
        .OrderBy(t => t.Name, StringComparer.Ordinal).ToList();
    var onlyPages = Environment.GetEnvironmentVariable("SCOLIA_PAGES")?.Split(',', StringSplitOptions.RemoveEmptyEntries);
    foreach (var type in pages)
    {
        if (onlyPages is { Length: > 0 } && !onlyPages.Contains(type.Name)) continue;
        try
        {
            var constructor = type.GetConstructors().First(c => c.GetParameters() is [var first, .. var rest]
                && first.ParameterType == typeof(ShellViewModel) && rest.All(p => p.IsOptional));
            var parameters = constructor.GetParameters().Select((p, index) => index == 0 ? (object)shell : p.DefaultValue).ToArray();
            Wait(shell.Open(() => (PageViewModel)constructor.Invoke(parameters)));
            Wait(Task.Delay(500));
            Save(window, $"visite-{type.Name}-{suffix}.png");
            if (strict) VerifyFluentArtwork(window);
            visited.Add(type.Name);
        }
        catch (Exception ex)
        {
            var failure = $"VISITE {type.Name} : {ex.GetBaseException().Message}";
            Console.WriteLine(failure);
            failures.Add(failure);
        }
    }
    // Vérifier la nouvelle action du registre sur le vrai arbre Avalonia. Ne pas
    // attribuer de codes pendant une visite visuelle : fermer sans écrire.
    if (strict && (onlyPages is null || onlyPages.Length == 0))
    {
        try
        {
            Wait(shell.Open(() => new StudentsPage(shell)));
            Wait(Task.Delay(100));
            var registry = (StudentsPage)shell.Current!;
            var bulk = registry.HeaderActions.Single(a => a.Label == "Attribuer les codes anonymes" && !a.Row);
            Rect ScreenRectangle(Control control) => control.TransformToVisual(window) is { } m
                ? new Rect(control.Bounds.Size).TransformToAABB(m)
                : throw new InvalidOperationException("Contrôle hors de l'arbre visuel.");
            bool OnScreen(Control control)
            {
                var rect = ScreenRectangle(control);
                return rect.Width > 0 && rect.Height > 0 && rect.Left >= -1 && rect.Top >= -1
                    && rect.Right <= window.Bounds.Width + 1 && rect.Bottom <= window.Bounds.Height + 1;
            }
            if (Preferences.MobileLayout)
            {
                shell.ShowPageSheet();
                Save(window, $"menu-apprenants-codes-{suffix}.png");
                var item = shell.Sheet!.Items.Single(a => a.Label == bulk.Label);
                var actionSheet = window.GetVisualDescendants().OfType<Border>().Single(b => b.Name == "ActionSheet" && b.IsEffectivelyVisible);
                var cancel = window.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "CancelSheetButton" && b.IsEffectivelyVisible);
                if (!OnScreen(actionSheet) || !OnScreen(cancel))
                    throw new InvalidOperationException("Menu des apprenants : feuille ou Annuler hors écran.");
                item.Command.Execute(null);
                visited.Add("StudentActionSheet");
            }
            else bulk.Command.Execute(null);
            for (var i = 0; i < 100 && shell.Dialog is not FormViewModel; i++) Wait(Task.Delay(60));
            if (shell.Dialog is not FormViewModel assignment || assignment.Title != "Attribuer les codes anonymes"
                || assignment.ChoiceValue("promotion") != "all")
                throw new InvalidOperationException("Le formulaire global doit sélectionner toutes les promotions par défaut.");
            if (!assignment.Find("promotion").Options.Any(option => option.Value != "all"))
                throw new InvalidOperationException("Le choix d'une promotion est absent.");
            Save(window, $"dialogue-attribution-codes-{suffix}.png");
            var formView = window.GetVisualDescendants().OfType<FormView>().Single(v => v.IsEffectivelyVisible);
            var surface = formView.GetVisualDescendants().OfType<Border>().Single(b => b.Classes.Contains("dialogsurface"));
            var submit = formView.GetVisualDescendants().OfType<Button>().Single(b => ReferenceEquals(b.Command, assignment.Submit));
            var selector = formView.GetVisualDescendants().OfType<ComboBox>().Single(b => b.IsEffectivelyVisible);
            if (!OnScreen(surface) || !OnScreen(submit) || selector.Bounds.Width <= 0)
                throw new InvalidOperationException("Attribution des codes : formulaire ou validation non accessible.");
            assignment.Cancel.Execute(null);
            Wait(Task.Delay(100));
            if (shell.HasDialog) throw new InvalidOperationException("Annulation du formulaire impossible.");
            Console.WriteLine("OK attribution groupée : action de page, choix global par défaut, promotion disponible, validation accessible, annulation.");
            visited.Add("BulkAnonymousCodeDialog");
        }
        catch (Exception ex)
        {
            failures.Add($"VISITE BulkAnonymousCodeDialog : {ex.GetBaseException().Message}");
        }
        finally { shell.CloseSheet(); shell.CloseDialog(); }
    }
    // Les pages principales n'incluent pas les dialogues : reproduire ici le QR du serveur
    // sur les six formats, exclusivement avec le serveur de démonstration temporaire.
    if (strict && (onlyPages is null || onlyPages.Length == 0))
    {
        var settings = Path.Combine(AppContext.BaseDirectory, "appsettings.json");
        var previousSettings = File.Exists(settings) ? File.ReadAllText(settings) : null;
        try
        {
            File.WriteAllText(settings, "{\"Scolia\":{\"Reseau\":{\"AccesReseauLocal\":true}}}");
            shell.CloseDialog();
            Wait(shell.Open(() => new NetworkHubPage(shell)));
            shell.ShowNetwork();
            Save(window, $"dialogue-reseau-activite-{suffix}.png");
            var network = window.GetVisualDescendants().OfType<NetworkView>().Single(v => v.IsEffectivelyVisible);
            var networkSurface = network.GetVisualDescendants().OfType<Border>()
                .Single(b => b.IsEffectivelyVisible && b.Classes.Contains("dialogsurface"));
            if (networkSurface.TranslatePoint(default, window) is not { } origin || origin.X < -1 || origin.Y < -1 ||
                origin.X + networkSurface.Bounds.Width > window.Bounds.Width + 1 ||
                origin.Y + networkSurface.Bounds.Height > window.Bounds.Height + 1)
                throw new InvalidOperationException("Dialogue Réseau et activité hors écran.");
            var syncNow = network.FindControl<Button>("NetworkSyncNow")
                ?? throw new InvalidOperationException("Commande Synchroniser absente.");
            var syncLabel = syncNow.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Text == "Synchroniser");
            if (syncLabel.TextLayout.TextLines.Count != 1 || syncLabel.TextLayout.TextLines.Any(line => line.HasCollapsed) ||
                syncNow.Bounds.Height < 47.5)
                throw new InvalidOperationException("Commande Synchroniser coupée ou trop petite.");
            shell.CloseDialog();
            visited.Add("NetworkActivityDialog");
            shell.ShowPairing();
            var pairing = shell.Dialog as PairingViewModel ?? throw new InvalidOperationException("Dialogue QR absent.");
            for (var i = 0; i < 100 && !pairing.Ready; i++) Wait(Task.Delay(80));
            if (!pairing.Ready) throw new InvalidOperationException("Invitation de démonstration indisponible.");
            Save(window, $"dialogue-jumelage-{suffix}.png");
            var view = window.GetVisualDescendants().OfType<PairingView>().Single(v => v.IsEffectivelyVisible);
            var surface = view.FindControl<Border>("PairingSurface")!;
            var frame = view.FindControl<Border>("PairingQrFrame")!;
            var code = view.FindControl<Image>("CodeImage")!;
            var body = view.FindControl<ScrollViewer>("PairingBody")!;
            var done = view.FindControl<Button>("PairingDone")!;
            var renew = view.FindControl<Button>("PairingRenew")!;
            var copy = view.FindControl<Button>("PairingCopy")!;
            Rect ScreenBounds(Control control) => control.TransformToVisual(window) is { } m
                ? new Rect(control.Bounds.Size).TransformToAABB(m)
                : throw new InvalidOperationException("Contrôle du dialogue hors de l'arbre visuel.");
            bool Inside(Rect child, Rect parent) => child.X >= parent.X - 1 && child.Y >= parent.Y - 1
                && child.Right <= parent.Right + 1 && child.Bottom <= parent.Bottom + 1;
            if (!Inside(ScreenBounds(surface), new Rect(window.Bounds.Size)))
                throw new InvalidOperationException("Dialogue QR hors écran.");
            var qr = ScreenBounds(code);
            if (qr.Width < 150 || Math.Abs(qr.Width - qr.Height) > 1 || !Inside(qr, ScreenBounds(frame)))
                throw new InvalidOperationException("Le QR doit conserver un carré entier et sa zone blanche à l’intérieur du cadre.");
            var detail = view.FindControl<Expander>("PairingRouteDetails")!;
            if (detail.IsExpanded) throw new InvalidOperationException("Détails techniques affichés par défaut.");
            if (!renew.IsEnabled || !copy.IsEnabled || !Inside(ScreenBounds(done), ScreenBounds(surface))
                || !Inside(ScreenBounds(copy), ScreenBounds(surface)) || !Inside(ScreenBounds(renew), ScreenBounds(surface)))
                throw new InvalidOperationException("Actions du QR non accessibles.");
            detail.IsExpanded = true;
            Wait(Task.Delay(200));
            body.Offset = new Vector(0, Math.Max(0, body.Extent.Height - body.Viewport.Height));
            Save(window, $"dialogue-jumelage-details-{suffix}.png");
            if (!Inside(ScreenBounds(done), ScreenBounds(surface)) || !Inside(ScreenBounds(renew), ScreenBounds(surface)))
                throw new InvalidOperationException("Actions masquées après ouverture des détails.");
            detail.IsExpanded = false;
            body.Offset = default;
            var previousCode = pairing.CodeText;
            Wait(pairing.Renew.ExecuteAsync());
            Wait(Task.Delay(200));
            if (!pairing.Ready || string.Equals(previousCode, pairing.CodeText, StringComparison.Ordinal))
                throw new InvalidOperationException("Le renouvellement n'a pas créé une invitation distincte.");
            done.Command!.Execute(null);
            if (shell.HasDialog) throw new InvalidOperationException("Le bouton Terminé doit fermer le dialogue.");
            Console.WriteLine("OK QR de démonstration : carré contenu, détails repliables, actions fixes, renouvellement et fermeture.");
            visited.Add("PairingDialog");
        }
        catch (Exception ex)
        {
            var failure = $"VISITE PairingDialog : {ex.GetBaseException().Message}";
            Console.WriteLine(failure);
            failures.Add(failure);
        }
        finally
        {
            shell.CloseDialog();
            if (previousSettings is null) File.Delete(settings); else File.WriteAllText(settings, previousSettings);
        }
    }
    // Vérifier la véritable page Avalonia d'importation avec un serveur de recette,
    // sans appliquer les modifications à ses autres promotions.
    if (strict && ItmCatalogImportPage.CanAccess(shell) &&
        (onlyPages is null || onlyPages.Contains(nameof(ItmCatalogImportPage))))
    {
        try
        {
            var currentPromotions = Result(api.GetFreshAsync<List<PromotionDto>>("api/etablissement/promotions"));
            var legacy = currentPromotions.FirstOrDefault(p => p.Code == "A0C1");
            if (legacy is null)
                legacy = Result(api.SendAsync<PromotionDto>(HttpMethod.Post, "api/etablissement/promotions",
                    new { code = "A0C1", name = "Promotion de recette", level = 1, monthlyFee = 1000, isActive = true, oneTimeFees = Array.Empty<object>() }));
            if (Preferences.MobileLayout)
            {
                shell.PhoneMenuOpen = true;
                Wait(Task.Delay(120));
                var card = window.GetVisualDescendants().OfType<Button>().Single(b => b.IsEffectivelyVisible &&
                    b.Classes.Contains("phonecategorycard") && b.DataContext is PhoneMenuBlockVm block &&
                    block.Title == "ÉTABLISSEMENT");
                Save(window, $"menu-metiers-{suffix}.png");
                card.Command!.Execute(card.CommandParameter);
                Wait(Task.Delay(120));
                var group = shell.ActivePhoneMenuBlock?.NavigationGroups.Single(g => g.Title == "Établissement")
                    ?? throw new InvalidOperationException("La carte Établissement ne révèle pas ses sous-groupes.");
                if (!group.IsExpanded)
                {
                    var button = window.GetVisualDescendants().OfType<Button>().Single(b => b.IsEffectivelyVisible &&
                        b.Classes.Contains("phonecategory") && ReferenceEquals(b.DataContext, group));
                    button.Command!.Execute(button.CommandParameter);
                }
                Wait(Task.Delay(120));
                Save(window, $"menu-etablissement-import-{suffix}.png");
                var importButton = window.GetVisualDescendants().OfType<Button>().Single(b => b.IsEffectivelyVisible &&
                    b.DataContext is NavItemVm nav && nav.PageType == typeof(ItmCatalogImportPage));
                if (importButton.Command is not AsyncCommand command)
                    throw new InvalidOperationException("Commande native de l'import absente.");
                Wait(command.ExecuteAsync());
                if (shell.PhoneMenuOpen) throw new InvalidOperationException("Le menu ne se ferme pas sur la destination.");
            }
            else Wait(shell.Open(() => new ItmCatalogImportPage(shell)));
            var importer = shell.Current as ItmCatalogImportPage ?? throw new InvalidOperationException("Assistant d'import absent.");
            var draft = importer.Drafts.Single(d => d.Promotion.Id == legacy.Id);
            draft.Included = true;
            draft.Section = draft.Sections.Single(s => s.Value == "INF");
            draft.Approach = draft.Approaches.Single(s => s.Value == "APO");
            Wait(Task.Delay(140));
            if (!importer.CanPreview) throw new InvalidOperationException("Sélection de la promotion incomplète.");
            Save(window, $"import-cours-selection-{suffix}.png");
            Wait(importer.Preview.ExecuteAsync());
            if (!importer.Reviewing || !importer.CanApply || importer.Results.Count != 1 ||
                importer.Results[0].Courses.Count != 18)
                throw new InvalidOperationException("Le serveur n'a pas renvoyé les 18 lignes INF1 APO.");
            Save(window, $"import-cours-apercu-{suffix}.png");
            var expander = window.GetVisualDescendants().OfType<Expander>()
                .First(e => e.Header?.ToString() == "Détails du programme" && e.IsEffectivelyVisible);
            expander.IsExpanded = true;
            Wait(Task.Delay(140));
            expander.BringIntoView();
            Wait(Task.Delay(140));
            Save(window, $"import-cours-detail-{suffix}.png");
            VerifyFluentArtwork(window);
            visited.Add("ItmCatalogImportPreview");
            importer.Back.Execute(null);
            if (!importer.Choosing) throw new InvalidOperationException("Retour à la sélection impossible.");
        }
        catch (Exception ex) { failures.Add($"VISITE ItmCatalogImportPreview : {ex.GetBaseException().Message}"); }
    }
    // Parcours volontaire du guide, uniquement sur les comptes de recette de cette visite.
    if (strict && (onlyPages is null || onlyPages.Length == 0))
    {
        var oldTips = prefs.Tips;
        try
        {
            prefs.Tips = true;
            Wait(shell.Open(() => new HomePage(shell)));
            var home = (HomePage)shell.Current!;
            if (!home.Guidance.Visible)
            {
                var initial = new GuidedUsePage(shell);
                initial.ToggleSuggestions.Execute(null);
                home.Guidance.Refresh();
            }
            if (!home.Guidance.Visible)
                throw new InvalidOperationException("Le guide initial ne s'affiche pas.");
            Save(window, $"guide-initial-{suffix}.png");
            Wait(home.Guidance.Open.ExecuteAsync());
            if (shell.Current is not GuidedUsePage guide || guide.Steps.Count == 0)
                throw new InvalidOperationException("Le guide ne présente aucun chemin pour le rôle courant.");
            Save(window, $"guide-etapes-{suffix}.png");
            guide.ToggleSuggestions.Execute(null);
            Wait(shell.Open(() => new HomePage(shell)));
            if (((HomePage)shell.Current!).Guidance.Visible)
                throw new InvalidOperationException("Le conseil masqué reste visible.");
            var menu = shell.Navigation.SelectMany(group => group.Items).Single(item => item.PageType == typeof(GuidedUsePage));
            Wait(menu.Open.ExecuteAsync());
            if (shell.Current is not GuidedUsePage reopened)
                throw new InvalidOperationException("Le guide ne se rouvre pas depuis Aide.");
            reopened.ToggleSuggestions.Execute(null);
            Wait(shell.Open(() => new HomePage(shell)));
            if (!((HomePage)shell.Current!).Guidance.Visible)
                throw new InvalidOperationException("Le guide ne peut pas être réactivé.");
            visited.Add("GuidedFirstUse");
        }
        catch (Exception ex) { failures.Add($"VISITE Guide : {ex.GetBaseException().Message}"); }
        finally { prefs.Tips = oldTips; }
    }

    // Le parcours de présence doit conserver le compte local déjà ouvert. Le GPS de recette
    // est synthétique et n'est jamais fourni au système hors de cette exécution de captures.
    if (strict && (onlyPages is null || onlyPages.Length == 0))
    {
        var previousLocation = Platform.LocateForAttendanceAsync;
        Platform.LocateForAttendanceAsync = (_, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(new StaffLocationFix(-11.42, 27.31, 3, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()));
        };
        try
        {
            Wait(shell.OpenPointageAsync());
            if (shell.Current is not NativePointagePage initialPointage) throw new InvalidOperationException("Mon pointage est introuvable.");
            Wait(initialPointage.Panel.Refresh.ExecuteAsync());
            if (!initialPointage.Panel.ShowAdministrationShortcut)
                throw new InvalidOperationException("Le secrétariat ne voit pas l’accès direct à l’administration.");
            Save(window, $"pointage-raccourci-secretariat-{suffix}.png");
            Wait(initialPointage.Panel.Administer.ExecuteAsync());
            if (shell.Current is not SettingsPage { IsAttendanceAdministration: true } settingsPage)
                throw new InvalidOperationException("La rubrique de présence est introuvable.");
            var panel = settingsPage.AttendanceConfiguration;
            Wait(panel.Refresh.ExecuteAsync());
            if (shell.HasSharedSchool || !panel.CanCapture)
                throw new InvalidOperationException("La configuration de l'établissement exige un autre compte ou ne répond pas.");
            Save(window, $"configuration-presences-{suffix}.png");
            Wait(panel.Capture.ExecuteAsync());
            if (!panel.CanSave) throw new InvalidOperationException("La mesure synthétique ne permet pas d'enregistrer la zone.");
            Save(window, $"pointage-admin-zone-{suffix}.png");
            var saving = panel.Save.ExecuteAsync();
            for (var i = 0; i < 150 && shell.Dialog is not FormViewModel; i++) Wait(Task.Delay(20));
            if (shell.Dialog is not FormViewModel confirmation || confirmation.Title is not ("Enregistrer la zone de présence" or "Modifier la zone de présence"))
                throw new InvalidOperationException("La confirmation du compte scolaire courant est absente.");
            Save(window, $"pointage-admin-validation-{suffix}.png");
            confirmation.Find("code").Text = password;
            Wait(confirmation.Submit.ExecuteAsync());
            if (shell.Dialog is not null)
                throw new InvalidOperationException("La zone n'a pas été enregistrée : " + confirmation.Error);
            Wait(saving);
            Wait(panel.Check.ExecuteAsync());
            if (!panel.Message.Contains("Position autorisée", StringComparison.Ordinal))
                throw new InvalidOperationException("Le serveur scolaire n'a pas vérifié la zone : " + panel.Message);
            Save(window, $"pointage-admin-configuration-enregistree-{suffix}.png");
            // Modifier l'ancienne zone sans nouvelle connexion ni changement de compte.
            panel.Radius = panel.Radius == "40" ? "45" : "40";
            Wait(panel.Capture.ExecuteAsync());
            if (!panel.CanSave || !panel.ZoneConfigured || panel.SaveLabel != "Enregistrer la modification")
                throw new InvalidOperationException("Modification de la zone non disponible.");
            var modifying = panel.Save.ExecuteAsync();
            for (var i = 0; i < 150 && shell.Dialog is not FormViewModel; i++) Wait(Task.Delay(20));
            if (shell.Dialog is not FormViewModel edit || edit.Title != "Modifier la zone de présence")
                throw new InvalidOperationException("Confirmation de modification absente.");
            edit.Find("code").Text = password;
            Wait(edit.Submit.ExecuteAsync());
            if (shell.Dialog is not null) throw new InvalidOperationException("La zone modifiée n'a pas été enregistrée : " + edit.Error);
            Wait(modifying);
            Wait(panel.Check.ExecuteAsync());
            if (!panel.Message.Contains("Position autorisée", StringComparison.Ordinal))
                throw new InvalidOperationException("La nouvelle zone n'est pas vérifiée.");
            Save(window, $"pointage-admin-zone-modifiee-{suffix}.png");
            Wait(panel.Register.ExecuteAsync());
            if (shell.Current is not StaffAttendancePage register || !register.CanReadHistory)
                throw new InvalidOperationException("Registre du secrétariat inaccessible.");
            var choosing = register.ChooseDate.ExecuteAsync();
            for (var i = 0; i < 150 && shell.Dialog is not FormViewModel; i++) Wait(Task.Delay(20));
            if (shell.Dialog is not FormViewModel dateForm || dateForm.Title != "Consulter une journée")
                throw new InvalidOperationException("Le filtre de date est introuvable.");
            Save(window, $"pointage-registre-filtre-date-{suffix}.png");
            Wait(dateForm.Submit.ExecuteAsync()); Wait(choosing);
            if (!register.HistoryMode || !register.HistoryMessage.Contains("Registre confirmé", StringComparison.Ordinal))
                throw new InvalidOperationException("Le registre historique n'a pas été confirmé.");
            Save(window, $"pointage-registre-historique-{suffix}.png");
            register.Search = "zzz sans correspondance";
            if (!register.Empty) throw new InvalidOperationException("Le filtre de travailleurs n’a pas été appliqué.");
            register.Search = string.Empty;
            Wait(register.ReturnToday.ExecuteAsync());
            if (register.HistoryMode) throw new InvalidOperationException("Le retour au registre actuel a échoué.");
            visited.Add("NativeAttendanceHistory");
            Wait(shell.OpenPointageAsync());
            if (shell.HasSharedSchool || shell.Current is not NativePointagePage pointage)
                throw new InvalidOperationException("Le pointage ouvre encore une autre authentification.");
            Wait(pointage.Panel.Refresh.ExecuteAsync());
            Save(window, $"pointage-personnel-natif-{suffix}.png");
            visited.Add("NativeAttendanceAdministration");
            visited.Add("NativePersonalAttendance");
        }
        catch (Exception ex) { failures.Add($"VISITE NativeAttendanceAdministration : {ex.GetBaseException().Message}"); }
        finally
        {
            Platform.LocateForAttendanceAsync = previousLocation;
            if (shell.HasDialog) shell.CloseDialog();
        }
    }
    File.WriteAllLines(Path.Combine(output, "interfaces-verifiees.txt"),
        [$"{visited.Count} interfaces rendues, {failures.Count} échec(s).", .. visited, .. failures]);
    shell.Sync.Stop();
    window.Close();
    Environment.ExitCode = failures.Count == 0 ? 0 : 1;
    return;
}

// Cartes et codes anonymes : captures des deux écrans (ordinateur ou téléphone).
// SCOLIA_MOBILE=0 dotnet run -- <sortie> <serveur> <mot_de_passe> cartes
if (args.Length > 3 && args[3] == "cartes")
{
    prefs.Animations = false;
    Wait(shell.OpenSessionAsync(Result(api.LoginAsync("admin", password))));
    var suffix = Preferences.MobileLayout ? "mobile" : "bureau";
    Wait(shell.Open(() => new CardsPage(shell)));
    Wait(Task.Delay(800));
    Save(window, $"cartes-{suffix}.png");
    Wait(shell.Open(() => new AnonymousCodesPage(shell)));
    Wait(Task.Delay(800));
    Save(window, $"codes-anonymes-{suffix}.png");
    Wait(shell.Open(() => new StudentsPage(shell)));
    Wait(Task.Delay(800));
    Save(window, $"apprenants-{suffix}.png");
    Wait(shell.Open(() => new DashboardPage(shell)));
    Wait(Task.Delay(1200));
    Save(window, $"tableau-de-bord-{suffix}.png");
    // Bas du tableau de bord : graphique, retards et promotions.
    if (window.GetVisualDescendants().OfType<ScrollViewer>().Where(v => v.IsEffectivelyVisible && v.Extent.Height > v.Viewport.Height + 50)
            .OrderByDescending(v => v.Extent.Height).FirstOrDefault() is { } board)
    {
        board.Offset = new Vector(0, Math.Max(0, board.Extent.Height - board.Viewport.Height));
        Save(window, $"tableau-de-bord-bas-{suffix}.png");
    }
    return;
}

// Défilement à la molette amorti (ordinateur) : chaque cran fixe une destination, la page y glisse.
// SCOLIA_MOBILE=0 dotnet run -- <sortie> <serveur> <mot_de_passe> molette
if (args.Length > 3 && args[3] == "molette")
{
    if (Preferences.MobileLayout) throw new InvalidOperationException("Le parcours molette nécessite SCOLIA_MOBILE=0.");
    prefs.Animations = true;
    Wait(shell.OpenSessionAsync(Result(api.LoginAsync("admin", password))));
    var wheelFailures = 0;
    void WheelCheck(string label, bool ok)
    {
        Console.WriteLine($"{(ok ? "OK  " : "ECHEC")} {label}");
        if (!ok) wheelFailures++;
    }
    void Frames(int count)
    {
        for (var i = 0; i < count; i++) { Dispatcher.UIThread.RunJobs(); AvaloniaHeadlessPlatform.ForceRenderTimerTick(); Thread.Sleep(16); }
    }
    window.Width = 1280; window.Height = 600;
    Frames(20);
    var viewer = window.GetVisualDescendants().OfType<ScrollViewer>()
        .Where(v => v.IsEffectivelyVisible && v.Extent.Height - v.Viewport.Height > 200)
        .OrderByDescending(v => v.Viewport.Height).FirstOrDefault();
    WheelCheck("Accueil : une zone défilante est trouvée", viewer is not null);
    if (viewer is not null)
    {
        viewer.Offset = default;
        Frames(3);
        var center = viewer.TranslatePoint(new Point(viewer.Bounds.Width / 2, viewer.Bounds.Height / 2), window) ?? default;
        // Positions successives de la zone pendant un cran : un glissement en passe par plusieurs.
        var positions = new List<double>();
        void OnScroll(object? sender, ScrollChangedEventArgs e) => positions.Add(viewer.Offset.Y);
        viewer.ScrollChanged += OnScroll;
        window.MouseWheel(center, new Vector(0, -1));
        Frames(40);
        viewer.ScrollChanged -= OnScroll;
        var settled = viewer.Offset.Y;
        var between = positions.Count(y => y > 0.5 && y < SmoothScroll.Step - 0.5);
        WheelCheck($"Un cran : glissement progressif ({between} positions intermédiaires)", between >= 4);
        WheelCheck($"Un cran : arrivée à {settled:0.0} px", Math.Abs(settled - SmoothScroll.Step) < 1);
        window.MouseWheel(center, new Vector(0, -1));
        window.MouseWheel(center, new Vector(0, -1));
        Frames(40);
        WheelCheck($"Deux crans rapides s'additionnent ({viewer.Offset.Y:0.0} px)", Math.Abs(viewer.Offset.Y - 3 * SmoothScroll.Step) < 1);
        window.MouseWheel(center, new Vector(0, 0.4));
        Frames(2);
        WheelCheck("Pavé tactile : défilement natif immédiat", viewer.Offset.Y < 3 * SmoothScroll.Step - 1);
    }
    Console.WriteLine(wheelFailures == 0 ? "Molette : tout est en place." : $"Molette : {wheelFailures} échec(s).");
    Environment.ExitCode = wheelFailures == 0 ? 0 : 1;
    return;
}

if (args.Length > 3 && args[3] == "defilement")
{
    var scrollSession = Result(api.LoginAsync("admin", password));
    Wait(shell.OpenSessionAsync(scrollSession));
    var drift = 0;
    foreach (var make in new Func<PageViewModel>[] { () => new ReceiptsPage(shell), () => new StudentsPage(shell), () => new MonthlyPage(shell) })
    {
        var opening = System.Diagnostics.Stopwatch.StartNew();
        Wait(shell.Open(make));
        window.UpdateLayout();
        var openMs = opening.ElapsedMilliseconds;
        Wait(Task.Delay(500));
        var scroll = window.GetVisualDescendants().OfType<ScrollViewer>().First(v => v.Name == "PhoneScroll");
        Console.WriteLine($"OUVERTURE {shell.Current?.Title} : {openMs} ms, {scroll.GetVisualDescendants().Count()} éléments");
        // « Afficher plus » jusqu'au bout : le défilement est éprouvé sur la liste entière.
        while (scroll.GetVisualDescendants().OfType<Button>().FirstOrDefault(b => b.Classes.Contains("phoneshowmore") && b.IsVisible) is { } showMore)
        {
            showMore.Command?.Execute(null);
            showMore.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
        }
        void Settle() { for (var i = 0; i < 5; i++) { Dispatcher.UIThread.RunJobs(); window.UpdateLayout(); Thread.Sleep(20); } }
        Settle();
        var bottom = Math.Max(0, scroll.Extent.Height - scroll.Viewport.Height);
        // Descente puis remontée, par pas d'un doigt (180 points), comme sur l'écran.
        var steps = new List<double>();
        for (var y = 0d; y <= bottom; y += 180) steps.Add(y);
        for (var y = bottom; y >= 0; y -= 180) steps.Add(y);
        var worst = 0d;
        // Une carte visible sert de repère : quand la page défile de d points, elle doit bouger de d points, pas plus.
        (object Item, double Y)? Anchor()
        {
            foreach (var card in scroll.GetVisualDescendants().OfType<Border>().Where(b => b.Classes.Contains("phonecard") && b.IsVisible))
            {
                if (card.DataContext is not { } item || card.TranslatePoint(new Point(0, 0), scroll) is not { } p) continue;
                if (p.Y >= 0 && p.Y + card.Bounds.Height <= scroll.Viewport.Height) return (item, p.Y);
            }
            return null;
        }
        double? Find(object item) => scroll.GetVisualDescendants().OfType<Border>()
            .Where(b => b.Classes.Contains("phonecard") && ReferenceEquals(b.DataContext, item))
            .Select(b => b.TranslatePoint(new Point(0, 0), scroll)?.Y).FirstOrDefault();
        var extents = new List<double>();
        foreach (var target in steps)
        {
            extents.Add(scroll.Extent.Height);
            var before = Anchor();
            var from = scroll.Offset.Y;
            scroll.Offset = new Vector(0, target);
            Settle();
            if (before is { } b && Find(b.Item) is { } y)
                worst = Math.Max(worst, Math.Abs(y - (b.Y + (from - scroll.Offset.Y))));
        }
        var name = shell.Current?.Title ?? "?";
        Console.WriteLine($"{name} : {steps.Count} pas, hauteur {extents.Min():0} à {extents.Max():0}, écart maximal {worst:0} points");
        if (worst > 2) drift++;
        // Le doigt se pose sur une carte au milieu de la liste puis se lève : la page ne doit pas bouger d'elle-même.
        scroll.Offset = new Vector(0, Math.Min(bottom, 3000));
        Settle();
        if (Anchor() is { } touched && scroll.GetVisualDescendants().OfType<Border>().FirstOrDefault(c => ReferenceEquals(c.DataContext, touched.Item) && c.Classes.Contains("phonecard")) is { } touchedCard
            && touchedCard.TranslatePoint(new Point(touchedCard.Bounds.Width / 3, touchedCard.Bounds.Height / 2), window) is { } at)
        {
            var was = scroll.Offset.Y;
            window.MouseDown(at, Avalonia.Input.MouseButton.Left);
            Settle();
            window.MouseUp(at, Avalonia.Input.MouseButton.Left);
            Settle();
            var focused = TopLevel.GetTopLevel(window)?.FocusManager?.GetFocusedElement();
            Console.WriteLine($"   appui sur une carte : page déplacée de {scroll.Offset.Y - was:0} points · focus sur {focused?.GetType().Name}");
            if (Math.Abs(scroll.Offset.Y - was) > 2) drift++;
        }
    }
    // Glissement du doigt, comme sur l'écran : poser, monter de 300 points en 300 ms, lâcher, puis l'inertie.
    // La page doit aller dans le sens du doigt, et seulement dans ce sens.
    foreach (var make in new Func<PageViewModel>[] { () => new StudentsPage(shell), () => new ReceiptsPage(shell), () => new DashboardPage(shell), () => new CashPage(shell) })
    {
        Wait(shell.Open(make));
        Wait(Task.Delay(600));
        var scroll = window.GetVisualDescendants().OfType<ScrollViewer>().First(v => v.Name == "PhoneScroll");
        // Geste rapide vers le bas de la page, puis aussitôt le doigt redescend : l'inertie du premier geste
        // doit s'arrêter dès que le doigt se repose, et la page suivre le second geste.
        {
            scroll.Offset = new Vector(0, 2000);
            for (var i = 0; i < 5; i++) { Dispatcher.UIThread.RunJobs(); window.UpdateLayout(); }
            var x = window.Bounds.Width / 2;
            ulong t = 0;
            Touch.Send(window, "TouchBegin", new Point(x, 700), t);
            for (var k = 1; k <= 10; k++) { Thread.Sleep(10); t += 10; Touch.Send(window, "TouchUpdate", new Point(x, 700 - k * 40), t); Dispatcher.UIThread.RunJobs(); }
            Touch.Send(window, "TouchEnd", new Point(x, 300), t + 2);
            for (var k = 0; k < 10; k++) { Thread.Sleep(16); Dispatcher.UIThread.RunJobs(); }
            var before = scroll.Offset.Y;
            t += 300;
            var trace = new List<double> { before };
            Touch.Send(window, "TouchBegin", new Point(x, 300), t);
            Dispatcher.UIThread.RunJobs();
            for (var k = 1; k <= 20; k++) { Thread.Sleep(15); t += 15; Touch.Send(window, "TouchUpdate", new Point(x, 300 + k * 10), t); Dispatcher.UIThread.RunJobs(); trace.Add(scroll.Offset.Y); }
            // Doigt immobile un instant avant de se lever : la page ne doit plus bouger.
            for (var k = 0; k < 10; k++) { Thread.Sleep(16); Dispatcher.UIThread.RunJobs(); trace.Add(scroll.Offset.Y); }
            var held = scroll.Offset.Y;
            Touch.Send(window, "TouchEnd", new Point(x, 500), t + 160);
            var against = trace.Zip(trace.Skip(1), (a, b) => b - a).Where(d => d > 0.5).Sum();
            var creep = Math.Abs(held - trace[trace.Count - 11]);
            Console.WriteLine($"INVERSE   {shell.Current?.Title} : après le premier geste {before:0}, doigt redescendu 200 pts → {held:0} · contre le doigt {against:0} · dérive doigt immobile {creep:0}");
            if (against > 1 || creep > 1) drift++;
            for (var k = 0; k < 200; k++) { Thread.Sleep(10); Dispatcher.UIThread.RunJobs(); }
        }
        // (sens, pas en points, pause en ms, abscisse) : vers le bas ou le haut, rapide ou lent, au milieu ou près du bord.
        foreach (var (dir, step, pause, xr) in new[] { (1, 15, 15, 0.5), (-1, 15, 15, 0.5), (-1, 6, 30, 0.2), (1, 30, 10, 0.85), (-1, 30, 10, 0.85) })
        {
            scroll.Offset = new Vector(0, 2000);
            for (var i = 0; i < 5; i++) { Dispatcher.UIThread.RunJobs(); window.UpdateLayout(); }
            var start = scroll.Offset.Y;
            var trace = new List<double> { start };
            var x = window.Bounds.Width * xr;
            var y0 = dir > 0 ? 700d : 250d;
            ulong t = 0;
            Touch.Send(window, "TouchBegin", new Point(x, y0), t);
            for (var k = 1; k <= 20; k++)
            {
                Thread.Sleep(pause);
                t += (ulong)pause;
                Touch.Send(window, "TouchUpdate", new Point(x, y0 - dir * k * step), t);
                Dispatcher.UIThread.RunJobs();
                trace.Add(scroll.Offset.Y);
            }
            Touch.Send(window, "TouchEnd", new Point(x, y0 - dir * 20 * step), t + 5);
            var released = scroll.Offset.Y;
            for (var k = 0; k < 90; k++) { Thread.Sleep(16); Dispatcher.UIThread.RunJobs(); trace.Add(scroll.Offset.Y); }
            // Le doigt monte (dir 1) : la page avance ; il descend (dir -1) : elle recule. Tout mouvement contraire est un défaut.
            var against = trace.Zip(trace.Skip(1), (a, b) => (b - a) * dir).Where(d => d < -0.5).Sum(d => -d);
            Console.WriteLine($"DOIGT     {shell.Current?.Title} : {(dir > 0 ? "monte" : "descend")} {20 * step} pts en {20 * pause} ms · page {start:0} → {released:0} au lâcher → {scroll.Offset.Y:0} · contraire {against:0}");
            if (against > 1) drift++;
        }
    }

    // Mise à jour venue d'un autre poste pendant la lecture : la page se recharge sans changer de hauteur.
    foreach (var make in new Func<PageViewModel>[] { () => new StudentsPage(shell), () => new ReceiptsPage(shell), () => new MonthlyPage(shell) })
    {
        Wait(shell.Open(make));
        Wait(Task.Delay(500));
        var scroll = window.GetVisualDescendants().OfType<ScrollViewer>().First(v => v.Name == "PhoneScroll");
        scroll.Offset = new Vector(0, 1500);
        for (var i = 0; i < 5; i++) { Dispatcher.UIThread.RunJobs(); window.UpdateLayout(); }
        var was = scroll.Offset.Y;
        Wait(shell.RefreshQuietlyAsync());
        for (var i = 0; i < 10; i++) { Dispatcher.UIThread.RunJobs(); window.UpdateLayout(); Thread.Sleep(10); }
        Console.WriteLine($"DISTANT   {shell.Current?.Title} : avant {was:0}, après la mise à jour {scroll.Offset.Y:0}");
        if (Math.Abs(scroll.Offset.Y - was) > 1) drift++;
    }

    // Rechargements spontanés : une page laissée ouverte sans y toucher ne doit pas se recharger seule.
    foreach (var entry in shell.Navigation.SelectMany(g => g.Items).Take(30))
    {
        try { entry.Open.Execute(null); } catch { continue; }
        Wait(Task.Delay(1500));
        if (shell.Current is not { } still) continue;
        var reloads = 0;
        void Count(object? _, System.ComponentModel.PropertyChangedEventArgs e) { if (e.PropertyName == nameof(PageViewModel.Busy) && still.Busy) reloads++; }
        still.PropertyChanged += Count;
        Wait(Task.Delay(12000));
        still.PropertyChanged -= Count;
        if (reloads > 0) Console.WriteLine($"RECHARGE  {entry.Label} : {reloads} rechargement(s) en 12 s sans action");
    }

    // Défilements imbriqués : sur le téléphone, la page entière défile ; un second défilement vertical à l'intérieur
    // se disputerait le doigt avec elle.
    foreach (var entry in shell.Navigation.SelectMany(g => g.Items))
    {
        try { entry.Open.Execute(null); } catch { continue; }
        Wait(Task.Delay(400));
        var host = window.GetVisualDescendants().OfType<TransitioningContentControl>().FirstOrDefault(c => c.Name == "PhoneHost");
        if (host is null) continue;
        var inner = host.GetVisualDescendants().OfType<ScrollViewer>().Where(v => v.IsEffectivelyVisible).ToList();
        var vertical = inner.Where(v => v.VerticalScrollBarVisibility != Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled).ToList();
        if (vertical.Count > 0)
            Console.WriteLine($"IMBRIQUÉ  {entry.Label} : {vertical.Count} défilement(s) vertical(aux) · " + string.Join(", ", vertical.Select(v => $"{v.Parent?.GetType().Name}/{v.TemplatedParent?.GetType().Name} vue {v.Viewport.Height:0} contenu {v.Extent.Height:0}")));
    }
    window.Close();
    Environment.Exit(drift);
}

if (args.Length > 3 && args[3] == "smoke")
{
    Smoke(shell, api, window, password);
    window.Close();
    return;
}

// Finitions par rôle : données réelles de démonstration, navigation et stabilité de l'actualisation.
if (args.Length > 3 && args[3] == "finitions-roles")
{
    prefs.Animations = false;
    prefs.Tips = false;
    var account = Environment.GetEnvironmentVariable("SCOLIA_COMPTE") ?? "admin";
    var roleSession = Result(api.LoginAsync(account, password));
    Wait(shell.OpenSessionAsync(roleSession));
    window.Width = int.Parse(taille[0]);
    window.Height = int.Parse(taille[1]);
    if (double.TryParse(Environment.GetEnvironmentVariable("SCOLIA_PREMIUM_TEXTE"), System.Globalization.NumberStyles.Float,
        System.Globalization.CultureInfo.InvariantCulture, out var textScale)) prefs.Scale = textScale;
    if (double.TryParse(Environment.GetEnvironmentVariable("SCOLIA_PREMIUM_INTERLIGNE"), System.Globalization.NumberStyles.Float,
        System.Globalization.CultureInfo.InvariantCulture, out var lineSpacing)) prefs.LineSpacing = lineSpacing;
    if (double.TryParse(Environment.GetEnvironmentVariable("SCOLIA_PREMIUM_ESPACES"), System.Globalization.NumberStyles.Float,
        System.Globalization.CultureInfo.InvariantCulture, out var contentSpacing)) prefs.ContentSpacing = contentSpacing;
    shell.Sync.Stop();
    var failures = new List<string>();
    var report = new List<string>();
    void CheckRole(string label, bool valid)
    {
        report.Add($"{(valid ? "OK" : "ECHEC")} {label}");
        if (!valid) failures.Add(label);
    }
    void RenderRole(string name)
    {
        Save(window, $"{account}-{name}.png");
        var openingOverlay = window.GetVisualDescendants().OfType<Control>().Single(c => c.Name == "OpeningHost");
        CheckRole("Le logo d'ouverture est entièrement masqué dans l'espace de travail", !shell.ShowOpening && !openingOverlay.IsVisible);
        VerifyFluentArtwork(window);
        if (!Preferences.MobileLayout) return;
        var frame = window.GetVisualDescendants().OfType<Scolia.Bureau.Views.PhoneFrame>().FirstOrDefault(c => c.IsEffectivelyVisible);
        if (frame is not null && !shell.HasDialog && !shell.PhoneMenuOpen)
        {
            var header = frame.GetVisualDescendants().OfType<Grid>().First(c => c.Name == "PhoneHeaderGrid");
            var heading = frame.GetVisualDescendants().OfType<TextBlock>().First(c => c.Name == "PhonePageHeading");
            var brand = frame.GetVisualDescendants().OfType<Border>().First(c => c.Name == "PhoneBrandMark");
            var host = frame.GetVisualDescendants().OfType<TransitioningContentControl>().First(c => c.Name == "PhoneHost");
            if (header.IsEffectivelyVisible)
            {
                var theme = frame.GetVisualDescendants().OfType<Button>().Single(c => c.Name == "PhoneThemeToggle");
                var expectedHome = shell.Current is HomePage or TeacherHomePage or TeacherCurriculumPage or PromoterDashboardPage
                    or StudentResultsPage or ParentPortalPage;
                expectedHome = expectedHome && shell.PhoneTabs.Count > 0 && shell.PhoneTabs[0].PageType == shell.Current?.GetType();
                CheckRole("Raccourci du thème uniquement sur l'accueil du métier", theme.IsEffectivelyVisible == expectedHome);
                if (expectedHome)
                {
                    var network = frame.GetVisualDescendants().OfType<Button>().Single(c => c.Name == "PhoneNetwork");
                    CheckRole("Thème : ordre des actions et cible sans débordement",
                        theme.Bounds.Width >= 47.5 && theme.Bounds.Height >= 47.5 &&
                        theme.TranslatePoint(new Point(theme.Bounds.Width, 0), header) is { } themeEnd &&
                        theme.TranslatePoint(default, header) is { } themeStart &&
                        network.TranslatePoint(default, header) is { } networkStart &&
                        themeStart.X >= -0.5 && themeEnd.X <= networkStart.X + 0.5 &&
                        networkStart.X + network.Bounds.Width <= header.Bounds.Width + 0.5);
                }
            }
            if (header.IsEffectivelyVisible && header.Bounds.Width > 0 && host.Bounds.Width > 0 &&
                header.TranslatePoint(new Point(0, 0), frame) is { } headerStart &&
                host.TranslatePoint(new Point(0, 0), frame) is { } contentStart)
            {
                CheckRole("La barre mobile respecte le retrait du contenu", Math.Abs(headerStart.X - contentStart.X) <= 1.5);
                if (brand.IsEffectivelyVisible && brand.Bounds.Width > 0 && Grid.GetRow(heading) == 1 &&
                    brand.TranslatePoint(new Point(0, 0), frame) is { } brandStart &&
                    heading.TranslatePoint(new Point(0, 0), frame) is { } headingStart)
                {
                    CheckRole("Le logo SCOLIA garde ses proportions et s'aligne au titre",
                        Math.Abs(brand.Bounds.Width - 40) <= 0.5 && Math.Abs(brand.Bounds.Height - 40) <= 0.5 &&
                        Math.Abs(brandStart.X - headingStart.X) <= 1.5 && brandStart.Y >= 6);
                }
            }
        }
        if (frame is { Bounds.Height: < 520 })
        {
            var context = frame.GetVisualDescendants().OfType<Control>().First(c => c.Name == "PhoneContextLine");
            CheckRole("Le paysage réserve la hauteur au contenu", !context.IsEffectivelyVisible);
        }
        foreach (var button in window.GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible &&
                     b.Classes.Any(c => c is "phoneicon" or "mobileactionrow" or "mobilecourse" or "phonemore" or "phoneshowmore" or "stickyaction")))
            CheckRole($"Cible tactile {button.Name ?? button.Classes.ToString()}", button.Bounds.Width >= 43.5 && button.Bounds.Height >= 43.5);
        foreach (var button in window.GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible && b.Classes.Contains("phonemore")))
            CheckRole("Le menu des actions possède un nom accessible", !string.IsNullOrWhiteSpace(Avalonia.Automation.AutomationProperties.GetName(button)));
        foreach (var label in window.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible &&
                     t.Text is { Length: > 0 } text && !text.Contains(' ') &&
                     t.GetVisualAncestors().OfType<Button>().Any(b => b.Classes.Contains("phonetab"))))
            CheckRole($"L'onglet « {label.Text} » reste entier", label.TextLayout.TextLines.Count == 1 && !label.TextLayout.TextLines.Any(line => line.HasCollapsed));
    }
    void ShowRole(Func<PageViewModel> create, string name)
    {
        Wait(shell.Open(create));
        Wait(Task.Delay(150));
        RenderRole(name);
    }
    void CheckForm(PageViewModel page, string name)
    {
        if (page.PrimaryAction is not { } action || !action.Command.CanExecute(null)) return;
        action.Command.Execute(null);
        var until = DateTime.UtcNow.AddSeconds(8);
        while (shell.Dialog is not FormViewModel && DateTime.UtcNow < until) Wait(Task.Delay(25));
        CheckRole($"Formulaire {name} ouvert", shell.Dialog is FormViewModel);
        if (shell.Dialog is FormViewModel form)
        {
            RenderRole(name);
            form.Cancel.Execute(null);
            Wait(Task.Delay(150));
            CheckRole($"Formulaire {name} refermé", !shell.HasDialog);
        }
    }

    if (shell.Current is { } initialPage)
    {
        // Cette recette est limitée aux comptes fictifs de la matrice des quatre métiers.
        prefs.Tips = true;
        var guideAccess = shell.Navigation.SelectMany(group => group.Items)
            .Single(item => item.PageType == typeof(GuidedUsePage));
        if (!initialPage.Guidance.Visible)
        {
            var temporaryGuide = new GuidedUsePage(shell);
            temporaryGuide.ToggleSuggestions.Execute(null);
            initialPage.Guidance.Refresh();
        }
        CheckRole("Conseil de premier démarrage visible", initialPage.Guidance.Visible);
        RenderRole("guide-premiers-pas");
        // Le vrai mécanisme diffère un rafraîchissement pendant une saisie.
        // Une injection directe de RemoteWaiting pouvait être aussitôt effacée
        // par la surveillance réseau de la recette (signal transitoire, pas un
        // problème de géométrie). Maintenir la saisie pendant la mesure exerce
        // le chemin de production et permet de tester les DEUX éléments visibles.
        var noticeProperty = shell.GetType().GetProperty(nameof(shell.RemoteWaiting))!;
        var previousNotice = shell.RemoteWaiting;
        var previousTyping = shell.IsTyping;
        try
        {
            shell.IsTyping = () => true;
            Wait(shell.RefreshQuietlyAsync());
            CheckRole("Le rafraîchissement distant attend pendant une saisie", shell.RemoteWaiting);
            Wait(Task.Delay(80));
            RenderRole("guide-avec-notice");
            var notice = window.GetVisualDescendants().OfType<Button>()
                .SingleOrDefault(c => c.Name == (Preferences.MobileLayout ? "PhoneRemoteNotice" : "DesktopRemoteNotice") && c.IsEffectivelyVisible);
            var panel = window.GetVisualDescendants().OfType<GuidePanelView>()
                .SingleOrDefault(c => c.IsEffectivelyVisible);
            CheckRole("La notification distante reste accessible sans recouvrir le guide",
                notice is not null && panel is not null &&
                // Les deux points sont exprimés dans le même repère de fenêtre, y compris en zoom bureau.
                notice.TranslatePoint(new Point(0, notice.Bounds.Height), window) is { } noticeBottom &&
                panel.TranslatePoint(default, window) is { } panelStart &&
                noticeBottom.Y <= panelStart.Y + 1);
        }
        finally
        {
            shell.IsTyping = previousTyping;
            noticeProperty.SetValue(shell, previousNotice);
        }

        Wait(guideAccess.Open.ExecuteAsync());
        CheckRole("Guide adapté aux destinations du compte", shell.Current is GuidedUsePage guided && guided.Steps.Count > 0);
        RenderRole("guide-par-role");
        prefs.Tips = false; // La suite des tests de navigation mesure les interfaces sans aide temporaire.
        shell.BackCommand.Execute(null);
        Wait(Task.Delay(200));
        CheckRole("Le guide revient à l’écran initial", ReferenceEquals(shell.Current, initialPage));
        if (Preferences.MobileLayout)
        {
            var originalTheme = prefs.Theme;
            var originalSession = shell.Session;
            var originalNavigation = shell.Navigation;
            var theme = window.GetVisualDescendants().OfType<Button>()
                .Single(b => b.Name == "PhoneThemeToggle");
            CheckRole("Accueil : bouton de thème visible", theme.IsEffectivelyVisible && theme.IsEnabled);
            void TapTheme()
            {
                var expected = window.ActualThemeVariant == ThemeVariant.Dark ? "light" : "dark";
                var expectedLabel = expected == "light" ? "Activer le thème clair" : "Activer le thème sombre";
                CheckRole("Thème : nom accessible de l'action", Avalonia.Automation.AutomationProperties.GetName(theme) == expectedLabel);
                // Le retour du guide peut laisser un calcul de géométrie en attente
                // sur le moteur sans écran. Actualiser la vraie mise en page puis
                // effectuer un seul contact tactile, comme sur Android.
                window.UpdateLayout();
                AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                var point = theme.TranslatePoint(new Point(theme.Bounds.Width / 2, theme.Bounds.Height / 2), window)!.Value;
                using (var contact = window.TouchBegin(point)) window.TouchEnd(contact, point);
                Wait(Task.Delay(50));
                CheckRole("Thème : changement de préférence direct après un seul appui", prefs.Theme == expected);
                CheckRole("Thème : préférence sauvegardée immédiatement", Preferences.Load().Theme == expected);
                var expectedVariant = expected == "dark" ? ThemeVariant.Dark : ThemeVariant.Light;
                var themeDeadline = DateTime.UtcNow.AddMilliseconds(500);
                while (window.ActualThemeVariant != expectedVariant && DateTime.UtcNow < themeDeadline)
                {
                    window.UpdateLayout();
                    AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                    Wait(Task.Delay(15));
                }
                CheckRole("Thème : palette effective au prochain cycle natif", window.ActualThemeVariant == expectedVariant);
                CheckRole("Thème : même écran, session et navigation", ReferenceEquals(initialPage, shell.Current)
                    && ReferenceEquals(originalSession, shell.Session) && ReferenceEquals(originalNavigation, shell.Navigation));
                RenderRole($"accueil-theme-{expected}");
            }
            try
            {
                TapTheme();
                TapTheme();
                // Le mode système reste disponible via le même réglage : le prochain
                // appui doit prendre en compte le thème réellement affiché.
                prefs.Theme = "system";
                Wait(Task.Delay(100));
                TapTheme();
            }
            finally { prefs.Theme = originalTheme; }
        }
    }

    if (!Preferences.MobileLayout)
    {
        CheckRole("Bureau : aucune commande de thème mobile",
            !window.GetVisualDescendants().OfType<Button>().Any(b => b.Name == "PhoneThemeToggle" && b.IsEffectivelyVisible)
            && window.GetVisualDescendants().OfType<Button>().Any(b => b.Name == "DesktopThemeToggle" && b.IsEffectivelyVisible));
        var originalScale = prefs.Scale;
        var zoomOut = window.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "DesktopZoomOut");
        var zoomIn = window.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "DesktopZoomIn");
        prefs.Scale = Preferences.MinimumTextScale;
        CheckRole("Le zoom minimum désactive seulement Réduire", !zoomOut.IsEnabled && zoomIn.IsEnabled);
        prefs.Scale = Preferences.MaximumTextScale;
        CheckRole("Le zoom maximum désactive seulement Agrandir", zoomOut.IsEnabled && !zoomIn.IsEnabled);
        prefs.Scale = originalScale;
    }
    RenderRole("ouverture");
    Scolia.Bureau.Captures.SchoolCarouselCapture.Verify(window, shell, CheckRole, RenderRole, Wait);
    if (Preferences.MobileLayout && shell.PhoneBottomTabs && shell.PhoneTabs.Count > 0)
    {
        var initialTab = shell.PhoneSwipeTabIndex;
        var initialSession = shell.Session;
        CheckRole("Glissement : l'accueil est le premier onglet", initialTab == 0);
        var navChanges = 0;
        void CountNavigation(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(ShellViewModel.Current)) navChanges++;
        }
        void Swipe(double dx, double dy, int expected, int expectedChanges, string label)
        {
            // Ce scénario vérifie les gestes sur la racine interactive d'un onglet. La
            // sélection immédiate reste vérifiée après chaque geste ; la requête suivante
            // peut encore afficher un SkeletonView superposé au ScrollViewer. Ne pas
            // cliquer artificiellement à travers cette couche : attendre son retrait réel,
            // borné, puis garder les mêmes assertions de destination et de nombre de clics.
            if (!shell.PhoneMenuOpen && shell.Current is { } activePage)
            {
                var readyDeadline = DateTime.UtcNow.AddSeconds(12);
                while (activePage.ShowSkeleton && ReferenceEquals(shell.Current, activePage) && DateTime.UtcNow < readyDeadline)
                    Wait(Task.Delay(25));
                CheckRole("Glissement : racine interactive chargée avant le geste", !activePage.ShowSkeleton && ReferenceEquals(shell.Current, activePage));
            }
            var region = window.GetVisualDescendants().OfType<ScrollViewer>().Single(v =>
                v.Name == (shell.PhoneMenuOpen ? "MenuScroll" : "PhoneScroll") && v.IsEffectivelyVisible);
            var start = region.TranslatePoint(new Point(region.Bounds.Width / 2, 5), window)!.Value;
            var before = navChanges;
            using var contact = window.TouchBegin(start);
            window.TouchMove(contact, start + new Vector(dx / 2, dy / 2));
            Wait(Task.Delay(30));
            window.TouchMove(contact, start + new Vector(dx, dy));
            Wait(Task.Delay(30));
            window.TouchEnd(contact, start + new Vector(dx, dy));
            Wait(Task.Delay(140));
            CheckRole(label, shell.PhoneSwipeTabIndex == expected && navChanges - before == expectedChanges
                && ReferenceEquals(initialSession, shell.Session));
        }
        shell.PropertyChanged += CountNavigation;
        try
        {
            Swipe(-96, 0, 0, 0, "Glissement gauche : arrêt au premier onglet");
            Swipe(12, 95, 0, 0, "Glissement vertical : aucune navigation");
            Swipe(80, 80, 0, 0, "Glissement diagonal : aucune navigation");
            Swipe(96, 0, 1, shell.PhoneTabs.Count == 1 ? 0 : 1,
                "Glissement droite : voisin droit, une seule navigation");
            RenderRole("glissement-droite");
            Swipe(-96, 0, 0, shell.PhoneTabs.Count == 1 ? 0 : 1,
                "Glissement gauche : retour au voisin gauche");
            shell.PhoneMenuOpen = true;
            Wait(Task.Delay(120));
            Swipe(96, 0, shell.PhoneTabs.Count, 0, "Glissement droite : arrêt sur Menu");
            Swipe(-96, 0, shell.PhoneTabs.Count - 1, shell.PhoneTabs.Count > 1 ? 1 : 0,
                "Depuis Menu : voisin gauche sans boucle");
            shell.PhoneTabs[0].OpenTab.Execute(null);
            Wait(Task.Delay(200));
            CheckRole("Glissement : retour accueil et session inchangée", shell.PhoneSwipeTabIndex == 0
                && ReferenceEquals(shell.Session, initialSession));
            shell.ShowThemeSheet();
            CheckRole("Glissement désactivé devant une feuille", shell.PhoneSwipeTabIndex < 0);
            shell.CloseSheet();
        }
        finally
        {
            shell.PropertyChanged -= CountNavigation;
            shell.PhoneMenuOpen = false;
        }
    }
    if (roleSession.Role == "Enseignant")
    {
        var teacher = new TeacherHomePage(shell);
        ShowRole(() => teacher, "espace-enseignant");
        Wait(teacher.LoadAsync());
        var cards = teacher.Courses.ToArray();
        CheckRole("Les cours de démonstration sont chargés", cards.Length == 4);
        if (Preferences.MobileLayout)
        {
            var fold = window.GetVisualDescendants().OfType<Expander>().Single(e => e.Name == "TeacherCoursesExpander");
            fold.IsExpanded = false;
            Wait(Task.Delay(100));
            CheckRole("Accueil enseignant : cours repliables", !fold.IsExpanded && teacher.Courses.SequenceEqual(cards));
            fold.IsExpanded = true;
            Wait(Task.Delay(100));
            CheckRole("Accueil enseignant : cours restaurés sans rechargement", teacher.Courses.Zip(cards).All(pair => ReferenceEquals(pair.First, pair.Second)));
        }

        var reset = false;
        System.Collections.Specialized.NotifyCollectionChangedEventHandler changed = (_, e) =>
            reset |= e.Action == System.Collections.Specialized.NotifyCollectionChangedAction.Reset;
        teacher.Courses.CollectionChanged += changed;
        var refresh = teacher.LoadAsync();
        CheckRole("Les cours restent affichés pendant le rafraîchissement", teacher.Courses.Count == cards.Length);
        Wait(refresh);
        teacher.Courses.CollectionChanged -= changed;
        CheckRole("Les cartes de cours inchangées sont conservées", !reset && teacher.Courses.Count == cards.Length &&
            teacher.Courses.Zip(cards).All(pair => ReferenceEquals(pair.First, pair.Second)));
        if (cards.FirstOrDefault() is { } course)
        {
            var marks = new MarksPage(shell, course.PromotionId, course.CourseId);
            Wait(shell.Open(() => marks));
            // Une actualisation de la sélection peut encore être en cours après l'ouverture.
            // Attendre l'état métier réel, avec une borne ; une feuille absente reste un échec.
            var sheetDeadline = DateTime.UtcNow.AddSeconds(12);
            while (!marks.HasSheet && DateTime.UtcNow < sheetDeadline) Wait(Task.Delay(25));
            RenderRole("cotes");
            CheckRole("La feuille enseignant conserve l'anonymat", marks.HasSheet && marks.Course?.Id == course.CourseId &&
                marks.Rows.Count > 0 && marks.Rows.All(r => r.FullName == "Anonyme"));
            if (marks.HasSheet)
            {
                var selectedPromotion = marks.Promotion;
                var selectedCourse = marks.Course;
                var selectedKind = marks.Kind;
                // Les contrôles de sélection peuvent envoyer null lorsqu'ils remplacent leur collection.
                // Cette notification n'est pas une demande métier de changer de feuille.
                marks.Promotion = null;
                marks.Course = null;
                marks.Kind = null;
                CheckRole("La désélection technique ne vide pas la feuille",
                    marks.HasSheet && marks.Promotion == selectedPromotion && marks.Course == selectedCourse && marks.Kind == selectedKind);
                Wait(marks.RefreshAsync());
                CheckRole("Actualiser conserve le cours, la période et les copies anonymes",
                    marks.HasSheet && marks.Course?.Id == course.CourseId && marks.Kind == selectedKind &&
                    marks.Rows.Count > 0 && marks.Rows.All(r => r.FullName == "Anonyme"));
            }
            var toggle = window.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "MarkListToggle");
            var table = window.GetVisualDescendants().OfType<DataGrid>().Single(g => g.Name == "MarkTable");
            CheckRole("La saisie par code reste prioritaire et la liste est fermée", !marks.MarkListExpanded && !table.IsEffectivelyVisible && toggle.IsEffectivelyVisible);
            var courseBefore = marks.Course;
            var originalRows = marks.Rows.ToArray();
            var firstRow = originalRows.FirstOrDefault();
            var originalValue = firstRow?.Value;
            if (firstRow is not null) firstRow.Value = "7";
            toggle.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Wait(Task.Delay(150));
            CheckRole("La liste des cotes s'ouvre", marks.MarkListExpanded && table.IsEffectivelyVisible);
            CheckRole("La liste anonyme exclut les colonnes d'identité", table.Columns.Where(c => Equals(c.Header, "Matricule") || Equals(c.Header, "Nom complet")).All(c => !GridPriority.GetAllowed(c)));
            if (Preferences.MobileLayout)
                CheckRole("Les cartes ne présentent pas les noms ou matricules", !table.GetVisualDescendants().OfType<TextBlock>().Any(t => t.IsEffectivelyVisible && (t.Text is "Anonyme" or "Nom complet" or "Matricule")));
            RenderRole("cotes-liste-visible");
            toggle.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Wait(Task.Delay(100));
            CheckRole("Masquer conserve cours, feuille et modification locale", !marks.MarkListExpanded && !table.IsEffectivelyVisible &&
                ReferenceEquals(courseBefore, marks.Course) && marks.Rows.Zip(originalRows).All(pair => ReferenceEquals(pair.First, pair.Second)) &&
                marks.Rows.Count == originalRows.Length && (firstRow is null || firstRow.Value == "7"));
            if (firstRow is not null) firstRow.Value = originalValue!;
            RenderRole("cotes-liste-repliee");

            if (Preferences.MobileLayout)
            {
                var picker = window.GetVisualDescendants().OfType<ComboBox>().FirstOrDefault(c => c.Name == "MobileCoursePicker");
                CheckRole("Encodage mobile : choix du cours accessible", picker is { IsEffectivelyVisible: true });
                CheckRole("Encodage mobile : le cours sélectionné est conservé", picker?.SelectedItem == marks.Course);
            }
        }
    }
    else if (roleSession.Role == "Promoteur")
    {
        var pilotage = new PromoterDashboardPage(shell);
        ShowRole(() => pilotage, "pilotage");
        Wait(pilotage.LoadAsync());
        var cards = pilotage.Promotions.ToArray();
        CheckRole("Les promotions de démonstration sont chargées", cards.Length > 0);
        Wait(pilotage.LoadAsync());
        CheckRole("Les promotions inchangées ne sont pas recréées", cards.Length == pilotage.Promotions.Count &&
            pilotage.Promotions.Zip(cards).All(pair => ReferenceEquals(pair.First, pair.Second)));
        pilotage.Filters.Expanded = true;
        RenderRole("pilotage-filtres");
        pilotage.Filters.Gender = pilotage.Filters.Genders[2];
        Wait(pilotage.RefreshAsync());
        CheckRole("Le pilotage explique le total de la sélection", pilotage.Filters.HasScope && pilotage.SelectionTotal.StartsWith("Total de la sélection", StringComparison.Ordinal));
        RenderRole("pilotage-selection");
        var resetEvents = 0;
        pilotage.Filters.Changed += () => resetEvents++;
        pilotage.Filters.Reset.Execute(null);
        CheckRole("Réinitialiser ne déclenche qu'un seul changement de sélection", resetEvents == 1);
        Wait(pilotage.RefreshAsync());
        pilotage.Filters.Expanded = false;
        var details = window.GetVisualDescendants().OfType<Expander>().FirstOrDefault(e => e.IsEffectivelyVisible &&
            e.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text?.Contains("mois par mois", StringComparison.Ordinal) == true));
        if (details is not null)
        {
            details.IsExpanded = true;
            details.BringIntoView();
            RenderRole("pilotage-mois");
            Wait(pilotage.LoadAsync());
            CheckRole("Le détail mensuel reste ouvert à l'actualisation", details.IsExpanded);
        }
    }
    else
    {
        var allowed = shell.Navigation.SelectMany(g => g.Items).Select(i => i.PageType).ToHashSet();
        if (allowed.Contains(typeof(HomePage))) ShowRole(() => new HomePage(shell), "accueil");
        if (allowed.Contains(typeof(DashboardPage)))
        {
            var dashboard = new DashboardPage(shell);
            ShowRole(() => dashboard, "tableau-de-bord");
            dashboard.Filters.Expanded = true;
            RenderRole("tableau-de-bord-filtres");
        }
        if (shell.Can(Perm.SettingsWrite) && shell.Can(Perm.BackupManage))
        {
            var backupSettings = new SettingsPage(shell, "sauvegardes");
            ShowRole(() => backupSettings, "parametres-sauvegardes");
            backupSettings.ConfigureBackupSchedule.Execute(null);
            var waitForDialog = DateTime.UtcNow.AddSeconds(8);
            while (shell.Dialog is not FormViewModel && DateTime.UtcNow < waitForDialog) Wait(Task.Delay(25));
            CheckRole("Les fréquences de sauvegarde sont accessibles dans Paramètres", shell.Dialog is FormViewModel);
            RenderRole("frequences-sauvegardes");
            if (shell.Dialog is FormViewModel backupForm) backupForm.Cancel.Execute(null);
        }
        if (ManagementModePage.CanAccess(shell))
        {
            shell.OpenBackstage();
            CheckRole("Le compte du secrétariat propose le type de gestion", shell.Backstage.Items.Any(item => item.Value == "gestion"));
            RenderRole("compte-type-gestion");
            shell.CloseBackstage();
            var management = new ManagementModePage(shell);
            ShowRole(() => management, "type-gestion");
            CheckRole("Le type de gestion est chargé depuis le serveur", management.Supported);
            management.SelectedMode = shell.Session?.ManagementMode == "Separee" ? "Mixte" : "Separee";
            RenderRole("type-gestion-selection");
            if (management.CanApply)
            {
                management.Apply.Execute(null);
                var waitForCode = DateTime.UtcNow.AddSeconds(8);
                while (shell.Dialog is not FormViewModel && DateTime.UtcNow < waitForCode) Wait(Task.Delay(25));
                CheckRole("Modifier l'organisation demande le code actuel", shell.Dialog is FormViewModel modeForm
                    && modeForm.Find("code")?.Kind == FieldKind.Secret);
                RenderRole("type-gestion-code");
                if (shell.Dialog is FormViewModel modeCode) modeCode.Cancel.Execute(null);
                Wait(Task.Delay(50));
            }
        }
        else CheckRole("Le type de gestion reste réservé au secrétariat", !shell.Backstage.Items.Any(item => item.Value == "gestion"));
        if (allowed.Contains(typeof(StudentsPage)))
        {
            var roleStudents = new StudentsPage(shell);
            ShowRole(() => roleStudents, "apprenants");
            // Le module d'anonymat ITM n'est proposé qu'aux comptes habilités.
            CheckRole("Attribution groupée : droit de délibération requis",
                roleStudents.HeaderActions.Any(action => action.Label == "Attribuer les codes anonymes" && !action.Row)
                    == shell.Can(Perm.DeliberationManage));
            var registryView = window.GetVisualDescendants().OfType<StudentsView>().First(v => v.IsEffectivelyVisible);
            if (Preferences.MobileLayout)
            {
                var registryFold = registryView.FindControl<Expander>("RegistryFiltersExpander")!;
                var registryFilters = registryView.FindControl<Grid>("PrimaryRegistryFilters")!;
                CheckRole("Apprenants : filtres repliés au départ", !registryFold.IsExpanded);
                registryFold.IsExpanded = true;
                Wait(Task.Delay(350));
                CheckRole("Apprenants : filtres ouverts et réellement affichés",
                    registryFold.IsExpanded && registryFilters.IsEffectivelyVisible && registryFilters.Bounds.Width > 0);
                if (registryFilters.Bounds.Width < 300)
                    CheckRole("Apprenants : les filtres étroits disposent chacun de la largeur de la page",
                        registryFilters.ColumnDefinitions.Count == 1 && registryFilters.RowDefinitions.Count == 2);
                RenderRole("apprenants-filtres-ouverts");
                registryFold.IsExpanded = false;
                Wait(Task.Delay(150));
                CheckRole("Apprenants : filtres refermés pour retrouver la liste", !registryFold.IsExpanded);
            }
            CheckForm(roleStudents, "inscription");
            if (roleStudents.Items.FirstOrDefault() is { } student)
            {
                var scroll = window.GetVisualDescendants().OfType<ScrollViewer>()
                    .FirstOrDefault(v => v.Name == "PhoneScroll" && v.IsEffectivelyVisible);
                var readingOffset = scroll is null ? 0 : Math.Clamp(scroll.Extent.Height - scroll.Viewport.Height, 0, 180);
                if (readingOffset > 0) scroll!.Offset = new Vector(0, readingOffset);
                var detail = new StudentDetailPage(shell, student.Id);
                ShowRole(() => detail, "dossier-droits");
                CheckRole("La consultation individuelle reste accessible", detail.Actions.Any(action => action.Label == "Relevé de compte") == shell.Can(Perm.StudentFinanceRead));
                CheckRole("Les opérations de prise en charge suivent le métier", detail.Actions.Any(action => action.Label == "Prise en charge") == shell.Can(Perm.SponsorshipManage));
                CheckRole("Encaisser suit les droits du compte", detail.Actions.Any(action => action.Label == "Encaisser") == shell.Can(Perm.PaymentsCreate));
                if (readingOffset > 0)
                {
                    CheckRole("Apprenants : le retour depuis un dossier est pris en charge", shell.TryGoBackOnPhone());
                    Wait(Task.Delay(250));
                    CheckRole("Apprenants : le retour conserve la position dans la liste",
                        ReferenceEquals(shell.Current, roleStudents) && Math.Abs(scroll!.Offset.Y - readingOffset) < 1);
                }
            }
        }
        if (allowed.Contains(typeof(StaffPage)))
        {
            var members = new StaffPage(shell);
            ShowRole(() => members, "personnel-droits");
            members.ShowPayroll = false;
            Wait(members.RefreshAsync());
            RenderRole("personnel-dossiers");
            var view = window.GetVisualDescendants().OfType<Scolia.Bureau.Views.StaffView>().FirstOrDefault();
            var salaryColumn = view?.FindControl<DataGrid>("StaffTable")?.Columns.Single(column => Equals(column.Header, "Salaire de base"));
            CheckRole("La colonne salaire respecte le droit de paie", salaryColumn is not null && salaryColumn.IsVisible == shell.Can(Perm.PayrollManage));
            CheckRole("Modifier le personnel reste une action administrative", members.Actions.Any(action => action.Label == "Nouveau membre") == shell.Can(Perm.StaffManage));
            CheckRole("Payer un salaire reste une action comptable", members.Actions.Any(action => action.Label == "Payer le salaire") == shell.Can(Perm.PayrollManage));
        }
        if (allowed.Contains(typeof(CashierPage)))
        {
            var cashier = new CashierPage(shell);
            Wait(shell.Open(() => cashier));
            cashier.Search = "ACC";
            Wait(cashier.SearchAsync());
            foreach (var candidate in cashier.Results)
            {
                Wait(cashier.ChooseAsync(candidate));
                if (cashier.Months.Count > 0) break;
            }
            if (cashier.Months.FirstOrDefault() is { } month)
            {
                month.IsSelected = true;
                Wait(cashier.PreviewAsync());
            }
            RenderRole("encaissement");
        }
        if (allowed.Contains(typeof(MonthlyPage)))
        {
            var monthly = new MonthlyPage(shell);
            ShowRole(() => monthly, "suivi-mensuel");
            if (Preferences.MobileLayout)
            {
                var allRows = monthly.Items.Count;
                CheckRole("Suivi mensuel : les lignes sont chargées", monthly.MobileRowsReady && allRows > 0);
                CheckRole("Suivi mensuel : rendu limité à vingt cartes", monthly.MobileRows.Count == Math.Min(20, allRows));
                if (monthly.MobileRows.FirstOrDefault() is { } row)
                {
                    monthly.MobileRowActions.Execute(row);
                    CheckRole("Suivi mensuel : les actions ouvrent la bonne ligne", shell.HasSheet && monthly.Selected == row);
                    RenderRole("suivi-mensuel-actions");
                    shell.CloseSheet();
                }
                if (monthly.CanMobileNext)
                {
                    monthly.NextMobilePage.Execute(null);
                    CheckRole("Suivi mensuel : page suivante sans réduire les données d'export",
                        monthly.Items.Count == allRows && monthly.MobileRows.SequenceEqual(monthly.Items.Skip(20).Take(20)));
                    monthly.PreviousMobilePage.Execute(null);
                    CheckRole("Suivi mensuel : retour à la première page", monthly.MobileRows.SequenceEqual(monthly.Items.Take(20)));
                }
            }
        }
        if (allowed.Contains(typeof(ReceiptsPage))) ShowRole(() => new ReceiptsPage(shell), "recus");
        if (allowed.Contains(typeof(CashPage))) ShowRole(() => new CashPage(shell), "caisse");
        if (allowed.Contains(typeof(ExpensesPage)))
        {
            var expenses = new ExpensesPage(shell);
            ShowRole(() => expenses, "depenses");
            CheckForm(expenses, "nouvelle-depense");
        }
    }
    // Les boutons visibles sont exercés avec la souris/tactile, plutôt qu'en appelant le ViewModel.
    if (shell.CanGoBack && shell.Current is { } beforeBack)
    {
        var name = Preferences.MobileLayout ? "PhoneBack" : "DesktopBack";
        var back = window.GetVisualDescendants().OfType<Button>().Single(b => b.Name == name && b.IsEffectivelyVisible);
        CheckRole("Retour : nom accessible", !string.IsNullOrWhiteSpace(Avalonia.Automation.AutomationProperties.GetName(back)));
        if (!Preferences.MobileLayout) CheckRole("Retour : un seul contour de navigation", back.BorderThickness == new Thickness(0));
        var point = back.TranslatePoint(new Point(back.Bounds.Width / 2, back.Bounds.Height / 2), window)!.Value;
        window.MouseDown(point, Avalonia.Input.MouseButton.Left);
        window.MouseUp(point, Avalonia.Input.MouseButton.Left);
        Wait(Task.Delay(180));
        CheckRole("Retour : le bouton restaure la page précédente", !ReferenceEquals(beforeBack, shell.Current) && shell.CanGoForward);
        RenderRole("navigation-retour");
        if (!Preferences.MobileLayout)
        {
            var next = window.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "DesktopForward" && b.IsEffectivelyVisible);
            CheckRole("Suivant : disponible et sans contour intérieur", next.IsEnabled && next.BorderThickness == new Thickness(0));
            point = next.TranslatePoint(new Point(next.Bounds.Width / 2, next.Bounds.Height / 2), window)!.Value;
            window.MouseDown(point, Avalonia.Input.MouseButton.Left);
            window.MouseUp(point, Avalonia.Input.MouseButton.Left);
            Wait(Task.Delay(180));
            CheckRole("Suivant : le bouton restaure la bonne page", ReferenceEquals(beforeBack, shell.Current));
        }
    }
    if (Preferences.MobileLayout)
    {
        shell.PhoneMenuOpen = true;
        RenderRole("menu");
    }
    File.WriteAllLines(Path.Combine(output, "finitions-verifiees.txt"),
        [$"{account} · {failures.Count} échec(s).", .. report]);
    Console.WriteLine(string.Join(Environment.NewLine, report));
    window.Close();
    Environment.ExitCode = failures.Count == 0 ? 0 : 1;
    return;
}

// Audit par rôle (SCOLIA_COMPTE=admin|comptable|promoteur|enseignant) : chaque écran du menu de ce compte,
// une image par écran, et un rapport (droits, menus, ruban, actions, notifications d'erreur).
if (args.Length > 3 && args[3] == "roles")
{
    var account = Environment.GetEnvironmentVariable("SCOLIA_COMPTE") ?? "admin";
    var layout = Preferences.MobileLayout ? "mobile" : "bureau";
    var report = new List<string>();
    static string Slug(string text) => new string(text.Normalize(System.Text.NormalizationForm.FormD)
        .Where(c => System.Globalization.CharUnicodeInfo.GetUnicodeCategory(c) != System.Globalization.UnicodeCategory.NonSpacingMark)
        .Select(c => char.IsAsciiLetterOrDigit(c) ? char.ToLowerInvariant(c) : '-').ToArray()).Trim('-');
    void Settle(int milliseconds)
    {
        var until = DateTime.UtcNow.AddMilliseconds(milliseconds);
        while (DateTime.UtcNow < until) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(15); }
    }
    var roleSession = Result(api.LoginAsync(account, password));
    Wait(shell.OpenSessionAsync(roleSession));
    Settle(1500);
    report.Add($"# {roleSession.DisplayName} — {account} ({roleSession.RoleLabel}) — {layout}");
    report.Add("Permissions : " + string.Join(", ", roleSession.Permissions));
    report.Add($"Écran d'ouverture : {shell.Current?.Title} · {shell.Current?.Subtitle}");
    if (shell.Notice is { Length: > 0 } openingNotice) report.Add("Notification à l'ouverture : " + openingNotice);
    report.Add("Menu : " + string.Join(" | ", shell.Navigation.Select(g => (g.Title.Length == 0 ? "(accueil)" : g.Title) + " [" + string.Join(", ", g.Items.Select(i => i.Label)) + "]")));
    report.Add("Ruban : " + string.Join(" | ", shell.Tabs.Select(t => t.Title + " [" + string.Join(", ", t.Groups.SelectMany(g => g.Commands).Select(c => c.Label)) + "]")));
    Save(window, $"{account}-{layout}-00-ouverture.png");
    var index = 1;
    foreach (var group in shell.Navigation.ToList())
        foreach (var item in group.Items.ToList())
        {
            var before = shell.Notice;
            item.Open.Execute(null);
            var limit = DateTime.UtcNow.AddSeconds(20);
            while (shell.Current?.GetType() != item.PageType && DateTime.UtcNow < limit) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(15); }
            Settle(1800);
            var page = shell.Current;
            var notice = shell.Notice is { Length: > 0 } n && n != before ? n : null;
            report.Add($"{index:00} {(group.Title.Length == 0 ? "(accueil)" : group.Title)} › {item.Label} → {(page?.GetType() == item.PageType ? "ouvert" : "NON OUVERT")} : {page?.Title} · {page?.Subtitle}"
                + $" · actions : {string.Join(", ", page?.Actions.Select(a => a.Label) ?? [])}"
                + (notice is null ? string.Empty : $" · NOTIFICATION : {notice}"));
            try { Save(window, $"{account}-{layout}-{index:00}-{Slug(item.Label)}.png"); }
            catch (InvalidOperationException ex) { report.Add($"   capture impossible : {ex.Message}"); }
            index++;
        }
    // Enseignant : un vrai parcours d'encodage (feuille ouverte, cotes tapées, enregistrement) sur sa feuille anonyme.
    if (roleSession.Permissions.Contains(Scolia.Bureau.Ribbon.Perm.MarksEncode) && !roleSession.Permissions.Contains(Scolia.Bureau.Ribbon.Perm.AcademicsRead)
        && Scolia.Domain.School.InstitutionProfiles.Canonicalize(roleSession.InstitutionType) == Scolia.Domain.School.InstitutionProfiles.ItmIm)
    {
        var marks = new MarksPage(shell);
        Wait(shell.Open(() => marks));
        Settle(1200);
        marks.Course = marks.Courses.FirstOrDefault();
        Settle(1500);
        var typed = 0;
        foreach (var row in marks.Rows.Where(r => r.Value.Length == 0).Take(3)) { row.Value = (12 + typed).ToString(System.Globalization.CultureInfo.InvariantCulture); typed++; }
        var noticeBefore = shell.Notice;
        var saveAction = marks.Actions.First(a => a.Label == "Enregistrer les cotes");
        saveAction.Command.Execute(null);
        Settle(2500);
        var anonymous = marks.Rows.All(r => r.FullName == "Anonyme" && r.Code != "—");
        report.Add($"Parcours d'encodage : {typed} cote(s) tapée(s) · feuille {(anonymous ? "anonyme (codes seulement)" : "NOMINATIVE")} · {marks.SheetHint}"
            + (shell.Notice is { Length: > 0 } saved && saved != noticeBefore ? $" · NOTIFICATION : {saved}" : string.Empty));
        Save(window, $"{account}-{layout}-90-feuille-encodee.png");
    }
    if (Preferences.MobileLayout)
    {
        shell.PhoneMenuOpen = true;
        Settle(800);
        Save(window, $"{account}-{layout}-99-menu.png");
        shell.PhoneMenuOpen = false;
    }
    File.WriteAllLines(Path.Combine(output, $"rapport-{account}-{layout}.txt"), report);
    Console.WriteLine(string.Join(Environment.NewLine, report));
    window.Close();
    return;
}

var session = Result(api.LoginAsync(Environment.GetEnvironmentVariable("SCOLIA_COMPTE") ?? "admin", password));
// Ouverture : la roue et les étapes, capturées en cours de route, puis l'accueil.
var openingTask = shell.OpenSessionAsync(session);
var openingSeen = DateTime.UtcNow.AddMilliseconds(1100);
while (DateTime.UtcNow < openingSeen) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(10); }
Save(window, "01d-ouverture.png");
Wait(openingTask);
Save(window, "02-accueil.png");
// Itération rapide sur l'accueil (SCOLIA_ACCUEIL=1) : la page entière, puis le thème sombre, sans parcourir les autres écrans.
if (Environment.GetEnvironmentVariable("SCOLIA_ACCUEIL") == "1")
{
    window.Height = 1500;
    Save(window, "02b-accueil-complet.png");
    prefs.Theme = "dark";
    prefs.Apply();
    Wait(shell.Current!.LoadAsync());
    Save(window, "02c-accueil-sombre.png");
    return;
}


// Ouvre un formulaire (boîte de dialogue) lancé par une action, attend qu'il s'affiche.
static FormViewModel AwaitForm(ShellViewModel shell, Task opening)
{
    for (var i = 0; i < 500 && shell.Dialog is not FormViewModel; i++)
    {
        if (opening.IsFaulted) opening.GetAwaiter().GetResult();
        Dispatcher.UIThread.RunJobs();
        Thread.Sleep(10);
    }
    return shell.Dialog as FormViewModel ?? throw new InvalidOperationException("Formulaire non affiché.");
}

// Remplit le formulaire comme le ferait l'utilisateur, puis le valide et attend la fin de l'action.
// Attend la fin d'une validation : la boîte se ferme (succès) ou reste ouverte avec une erreur.
static void WaitValidation(FormViewModel form, Task opening)
{
    var limit = DateTime.UtcNow.AddSeconds(30);
    while (form.Busy || (!opening.IsCompleted && form.Error is null))
    {
        if (DateTime.UtcNow > limit) throw new TimeoutException("Validation trop longue.");
        Dispatcher.UIThread.RunJobs();
        Thread.Sleep(10);
    }
}

static bool Submit(ShellViewModel shell, Task opening, Action<FormViewModel> fill)
{
    var form = AwaitForm(shell, opening);
    fill(form);
    form.Submit.Execute(null);
    WaitValidation(form, opening);
    if (opening.IsCompleted) return true;
    // Validation refusée : le formulaire est fermé, comme le ferait l'utilisateur, pour laisser la suite du parcours s'exécuter.
    Console.WriteLine($"  (formulaire refusé : {form.Error})");
    form.Close(false);
    Wait(opening);
    return false;
}

// Parcours métier réels : chaque écran est chargé, chaque action d'écriture est exécutée contre le serveur.
// Une erreur remontée par le serveur apparaît comme notification : le parcours la signale et échoue.
void Smoke(ShellViewModel shell, ScoliaClient api, Window window, string password)
{
    var failures = 0;
    void Check(string label, bool ok, string? detail = null)
    {
        Console.WriteLine($"{(ok ? "OK  " : "ECHEC")} {label}{(detail is null ? string.Empty : $" : {detail}")}");
        if (!ok) failures++;
    }
    string? Notice(ShellViewModel s) => s.Notice;

    var session = Result(api.LoginAsync("admin", password));
    Wait(shell.OpenSessionAsync(session));
    Check("ouverture de session", shell.IsLoggedIn);

    var students = new StudentsPage(shell);
    Wait(shell.Open(() => students));
    Check("liste des apprenants", students.Items.Count > 0, $"{students.Items.Count} ligne(s)");
    Wait(Task.Delay(50));

    var first = Result(api.GetAsync<PagedResult<StudentListItem>>("api/apprenants?taille=1")).Items[0];
    var detail = new StudentDetailPage(shell, first.Id);
    Wait(shell.Open(() => detail));
    Check("fiche apprenant", detail.Details.Count > 0 && detail.Totals.Count > 0, $"{detail.Lines.Count} échéance(s), {detail.Receipts.Count} reçu(s)");

    var cashier = new CashierPage(shell);
    Wait(shell.Open(() => cashier));
    cashier.Search = "ACC";
    Wait(cashier.SearchAsync());
    Check("recherche d'apprenant à l'encaissement", cashier.Results.Count > 0, $"{cashier.Results.Count} résultat(s)");
    // Le premier apprenant qui a encore un mois à payer : sur une base déjà utilisée, les premiers peuvent être soldés.
    foreach (var candidate in cashier.Results.ToList())
    {
        Wait(cashier.ChooseAsync(candidate));
        if (cashier.Months.Count > 0) break;
    }
    Check("un apprenant avec un mois à payer", cashier.Months.Count > 0, $"{cashier.Months.Count} mois proposé(s)");
    // Encaissement par mois : on coche le premier mois dû, le montant vient de l'échéance.
    var firstMonth = cashier.Months.First();
    firstMonth.IsSelected = true;
    Wait(cashier.PreviewAsync());
    Check("aperçu de répartition", cashier.Allocations.Count > 0 && cashier.Total == cashier.Months.First(m => m.IsSelected).AmountText, $"{cashier.Allocations.Count} imputation(s), {cashier.Total}");
    var before = Result(api.GetAsync<PagedResult<ReceiptRowDto>>("api/paiements?taille=1")).Total;
    // L'encaissement demande d'abord une confirmation avec le récapitulatif.
    var paying = shell.Run(() => cashier.PayAsync());
    var confirmUntil = DateTime.UtcNow.AddSeconds(10);
    while (shell.Dialog is not FormViewModel && !paying.IsCompleted && DateTime.UtcNow < confirmUntil) Wait(Task.Delay(50));
    Check("confirmation avant encaissement", shell.Dialog is FormViewModel { Title: "Confirmer l'encaissement" }, shell.Dialog?.GetType().Name ?? "aucune fenêtre");
    if (shell.Dialog is FormViewModel confirmPay) confirmPay.Submit.Execute(null);
    Wait(paying);
    Wait(Task.Delay(200));
    var after = Result(api.GetAsync<PagedResult<ReceiptRowDto>>("api/paiements?taille=1")).Total;
    Check("encaissement crée un reçu", cashier.HasReceipt && after == before + 1, cashier.HasReceipt ? cashier.ReceiptText : Notice(shell));

    var receipts = new ReceiptsPage(shell);
    Wait(shell.Open(() => receipts));
    Check("journal des reçus", receipts.Items.Count > 0, receipts.Subtitle);
    var receiptId = receipts.Items[0].Id;
    var receipt = new ReceiptDetailPage(shell, receiptId);
    Wait(shell.Open(() => receipt));
    Check("détail du reçu", receipt.Details.Count == 9, $"{receipt.Details.Count} ligne(s)");

    var debtors = new DebtorsPage(shell);
    Wait(shell.Open(() => debtors));
    Check("recouvrement", debtors.Items.Count > 0, debtors.Subtitle);
    var sponsorships = new SponsorshipsPage(shell);
    Wait(shell.Open(() => sponsorships));
    Check("prises en charge", true, sponsorships.Subtitle);
    var cash = new CashPage(shell);
    Wait(shell.Open(() => cash));
    Check("caisse et situation", cash.Figures.Count == 4 && cash.Movements.Count > 0, $"{cash.Movements.Count} mouvement(s)");
    var expenses = new ExpensesPage(shell);
    Wait(shell.Open(() => expenses));
    Check("dépenses", expenses.Items.Count > 0, expenses.Subtitle);
    var reenroll = new ReEnrollmentPage(shell);
    Wait(shell.Open(() => reenroll));
    Check("réinscriptions (plan)", reenroll.Years.Count > 0, $"{reenroll.Years.Count} année(s)");

    var grades = new GradesPage(shell);
    Wait(shell.Open(() => grades));
    Check("cours de la promotion", grades.Courses.Count > 0, $"{grades.Courses.Count} cours");
    grades.Course = grades.Courses[0];
    Wait(Task.Delay(400));
    Check("évaluations du cours", grades.Assessments.Count > 0, $"{grades.Assessments.Count} évaluation(s)");
    if (grades.Assessments.Count > 0)
    {
        grades.Assessment = grades.Assessments[0];
        // La feuille se charge en arrière-plan : attendre qu'elle arrive, sans délai fixe trop court.
        for (var waited = 0; waited < 5000 && grades.Grades.Count == 0; waited += 100) Wait(Task.Delay(100));
        Check("feuille de notes", grades.Grades.Count > 0, $"{grades.Grades.Count} élève(s)");
    }
    var results = new ResultsPage(shell);
    Wait(shell.Open(() => results));
    Check("résultats", results.Items.Count > 0, results.Subtitle);

    var attendance = new AttendancePage(shell);
    Wait(shell.Open(() => attendance));
    Check("feuille d'appel", attendance.Rows.Count > 0, attendance.Subtitle);
    var discipline = new DisciplinePage(shell);
    Wait(shell.Open(() => discipline));
    Check("discipline", true, discipline.Subtitle);

    var staff = new StaffPage(shell);
    Wait(shell.Open(() => staff));
    Check("personnel", staff.Staff.Count > 0, staff.Subtitle);
    var payroll = new StaffPage(shell) { ShowPayroll = true };
    Wait(shell.Open(() => payroll));
    Check("paie du mois", true, payroll.Subtitle);

    var settings = new SettingsPage(shell);
    Wait(shell.Open(() => settings));
    if (settings.MobileCategoriesVisible)
    {
        settings.OpenMobileSection.Execute(settings.SchoolSections[0]);
        for (var waited = 0; waited < 5000 && settings.SchoolForm is null; waited += 100) Wait(Task.Delay(100));
    }
    Check("établissement", settings.SchoolForm is not null);
    var years = new SettingsPage(shell);
    Wait(shell.Open(() => years));
    years.Section = years.SchoolSections[1];
    Wait(Task.Delay(400));
    Check("années scolaires", years.Years.Count > 0, $"{years.Years.Count} année(s)");

    var users = new UsersPage(shell);
    Wait(shell.Open(() => users));
    Check("utilisateurs", users.Items.Count > 0, $"{users.Items.Count} compte(s)");
    Wait(DataPage.BackupNowAsync(shell));
    var data = new DataPage(shell);
    Wait(shell.Open(() => data));
    Check("sauvegardes", data.Items.Count > 0, $"{data.Items.Count} fichier(s)");
    var audit = new AuditPage(shell);
    Wait(shell.Open(() => audit));
    Check("journal d'audit", audit.Items.Count > 0, audit.Subtitle);

    // Écritures : chaque formulaire est rempli, validé, et son effet vérifié sur le serveur.
    var todayText = DateOnly.FromDateTime(DateTime.Today);
    var expenseBefore = Result(api.GetAsync<PagedResult<ExpenseDto>>("api/depenses?taille=1")).Total;
    var ok = Submit(shell, ExpensesPage.NewExpenseAsync(shell), f =>
    {
        // La catégorie est un choix obligatoire sans valeur par défaut.
        f.Find("categorie").Choice = f.Find("categorie").Options[0];
        f.Find("beneficiaire").Text = "Smoke fournisseur";
        f.Find("description").Text = "Dépense de test du parcours";
        f.Find("montant").Text = "5000";
    });
    Check("nouvelle dépense", ok && Result(api.GetAsync<PagedResult<ExpenseDto>>("api/depenses?taille=1")).Total == expenseBefore + 1);

    var studentsBefore = Result(api.GetAsync<PagedResult<StudentListItem>>("api/apprenants?taille=1")).Total;
    var inscription = StudentForms.CreateAsync(shell);
    var inscriptionForm = AwaitForm(shell, inscription);
    inscriptionForm.Find("nom").Text = "SMOKETEST";
    inscriptionForm.Find("prenom").Text = "Parcours";
    inscriptionForm.Find("postNom").Text = "Test";
    // Promotion et sexe ne sont plus préremplis : on les choisit, comme un utilisateur.
    inscriptionForm.Find("promotion").Choice ??= inscriptionForm.Find("promotion").Options[0];
    inscriptionForm.Find("sexe").Choice = inscriptionForm.Find("sexe").Options[0];
    // Champs obligatoires comme dans la version 79 : naissance, lieu et contact du parent.
    inscriptionForm.Find("naissance").Day = new DateTime(2008, 3, 14);
    inscriptionForm.Find("lieu").Text = "Lubumbashi";
    inscriptionForm.Find("contact1").Text = "0812345678";
    inscriptionForm.Submit.Execute(null);
    WaitValidation(inscriptionForm, inscription);
    if (!inscription.IsCompleted)
    {
        // Doublon signalé par le serveur : la seconde validation confirme l'inscription.
        Console.WriteLine($"  (doublon signalé : {inscriptionForm.Error})");
        inscriptionForm.Submit.Execute(null);
        WaitValidation(inscriptionForm, inscription);
    }
    // Les essais répétés remplissent la promotion de démonstration : on passe à une promotion qui a encore des places,
    // comme le ferait la secrétaire devant le message « complète ».
    foreach (var other in inscriptionForm.Find("promotion").Options.Skip(1))
    {
        if (inscription.IsCompleted || !(inscriptionForm.Error ?? string.Empty).Contains("complète", StringComparison.Ordinal)) break;
        Console.WriteLine($"  (promotion complète, essai sur {other})");
        inscriptionForm.Find("promotion").Choice = other;
        inscriptionForm.Submit.Execute(null);
        WaitValidation(inscriptionForm, inscription);
        if (!inscription.IsCompleted && (inscriptionForm.Error ?? string.Empty).Contains("identité", StringComparison.Ordinal))
        {
            inscriptionForm.Submit.Execute(null);
            WaitValidation(inscriptionForm, inscription);
        }
    }
    var inscriptionDone = inscription.IsCompleted;
    if (!inscriptionDone) Console.WriteLine($"  (inscription non terminée : {inscriptionForm.Error} · "
        + string.Join(", ", inscriptionForm.Fields.Where(f => f.HasError).Select(f => $"{f.Label} : {f.Error}")) + ")");
    Check("nouvelle inscription", Result(api.GetAsync<PagedResult<StudentListItem>>("api/apprenants?taille=1")).Total == studentsBefore + 1);

    var detailForModif = new StudentDetailPage(shell, first.Id);
    Wait(shell.Open(() => detailForModif));
    var receiptBeforeEdit = detailForModif.Receipts.Count > 0 ? detailForModif.Receipts[0].Id : (Guid?)null;
    var editing = detailForModif.EditAsync();
    ok = Submit(shell, editing, f =>
    {
        f.Find("contact1").Text = "+243 800 111 222";
        f.Find("nom").Text = "CONTROLE";
    });
    Check("modification de l'apprenant", ok);
    // Un reçu déjà enregistré affiche l'identité corrigée : il n'est pas figé à la date du paiement.
    if (receiptBeforeEdit is { } existing)
    {
        var updated = Result(api.GetAsync<System.Text.Json.JsonElement>($"api/paiements/{existing}"));
        Check("reçu déjà enregistré mis à jour", updated.GetProperty("studentName").GetString()!.StartsWith("CONTROLE", StringComparison.Ordinal), updated.GetProperty("studentName").GetString());
    }

    var courses = Result(api.GetAsync<List<CourseDto>>("api/scolarite/cours?promotionId=" + grades.Promotion!.Value));
    var courseBefore = courses.Count;
    var newCourse = GradesPage.NewCourseAsync(shell, Guid.Parse(grades.Promotion!.Value));
    ok = Submit(shell, newCourse, f =>
    {
        // Le numéro du cours est proposé d'office ; seul l'intitulé est à saisir.
        f.Find("intitule").Text = "Cours de test " + DateTime.Now.ToString("HHmmss");
        f.Find("heures").Text = "10";
    });
    Check("nouveau cours", ok && Result(api.GetAsync<List<CourseDto>>("api/scolarite/cours?promotionId=" + grades.Promotion!.Value)).Count == courseBefore + 1);

    var assessmentCourse = Result(api.GetAsync<List<CourseDto>>("api/scolarite/cours?promotionId=" + grades.Promotion!.Value))[0].Id;
    ok = Submit(shell, GradesPage.NewAssessmentAsync(shell, assessmentCourse), f =>
    {
        f.Find("intitule").Text = "Évaluation de test";
        f.Find("periode").Text = "1";
    });
    Check("nouvelle évaluation", ok);

    Wait(grades.LoadAsync());
    grades.Course = grades.Courses[0];
    Wait(Task.Delay(500));
    grades.Assessment = grades.Assessments[0];
    Wait(Task.Delay(500));
    var firstGrade = grades.Grades[0];
    firstGrade.Score = "15";
    firstGrade.Comment = "Test";
    Wait(grades.SaveGradesAsync());
    Check("enregistrement des notes", Result(api.GetAsync<GradeSheetDto>($"api/scolarite/evaluations/{grades.Assessment!.Id}/notes")).Rows.Any(r => r.Score == 15m));

    attendance.Promotion = attendance.Promotions[0];
    Wait(attendance.LoadAsync());
    Wait(attendance.SaveAsync());
    Check("enregistrement de l'appel", attendance.Rows.Count > 0);

    var staffBefore = Result(api.GetAsync<List<StaffDto>>("api/personnel")).Count;
    ok = Submit(shell, StaffPage.NewMemberAsync(shell), f =>
    {
        f.Find("nom").Text = "SMOKE";
        f.Find("prenom").Text = "Membre";
        f.Find("fonction").Text = "Test";
        f.Find("salaire").Text = "300000";
    });
    Check("nouveau membre du personnel", ok && Result(api.GetAsync<List<StaffDto>>("api/personnel")).Count == staffBefore + 1);

    var usersBefore = Result(api.GetAsync<List<UserDto>>("api/utilisateurs")).Count;
    ok = Submit(shell, UsersPage.NewUserAsync(shell), f =>
    {
        f.Find("identifiant").Text = "smoke" + Guid.NewGuid().ToString("N")[..6];
        f.Find("nom").Text = "Utilisateur test";
        f.Find("motDePasse").Text = "Smoke2026!";
    });
    Check("nouvel utilisateur", ok && Result(api.GetAsync<List<UserDto>>("api/utilisateurs")).Count == usersBefore + 1);

    Wait(DataPage.BackupNowAsync(shell));
    Check("sauvegarde immédiate", !shell.HasNotice || !shell.Notice!.Contains("erreur", StringComparison.OrdinalIgnoreCase));

    shell.ShowSearch();
    var search = (SearchViewModel)shell.Dialog!;
    search.Query = "ACC";
    Wait(search.SearchAsync());
    Check("recherche globale", search.Results.Count > 0, $"{search.Results.Count} résultat(s)");
    shell.CloseDialog();

    Console.WriteLine(failures == 0 ? "PARCOURS OK" : $"{failures} échec(s)");
}

// Écran suivant : ouvre la page, attend ses données, enregistre l'image.
// Filtre facultatif (SCOLIA_PAGES=22e,08b) : ne capture que les pages dont le nom commence ainsi, pour isoler un écran.
var only = (Environment.GetEnvironmentVariable("SCOLIA_PAGES") ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries);
void Page(Func<PageViewModel> create, string name, Action<PageViewModel>? prepare = null)
{
    if (only.Length > 0 && !only.Any(o => name.StartsWith(o, StringComparison.Ordinal))) return;
    var page = create();
    prepare?.Invoke(page);
    Wait(shell.Open(() => page));
    Save(window, name);
    // Tableau de bord : la page entière, en plusieurs vues, pour contrôler graphiques et barres jusqu'en bas.
    if (name.StartsWith("22e", StringComparison.Ordinal))
    {
        var scroller = window.GetVisualDescendants().OfType<ScrollViewer>()
            .Where(v => v.IsEffectivelyVisible && v.Extent.Height > v.Viewport.Height + 40)
            .OrderByDescending(v => v.Viewport.Height * v.Viewport.Width).FirstOrDefault();
        if (scroller is null) return;
        var step = Math.Max(200, scroller.Viewport.Height - 80);
        for (var (y, i) = (step, 2); i <= 6; y += step, i++)
        {
            scroller.Offset = new Vector(0, Math.Min(y, scroller.Extent.Height - scroller.Viewport.Height));
            Wait(Task.Delay(250));
            Save(window, name.Replace(".png", $"-{i}.png", StringComparison.Ordinal));
            if (y >= scroller.Extent.Height - scroller.Viewport.Height) break;
        }
        scroller.Offset = default;
    }
}

var students = Result(api.GetAsync<PagedResult<StudentListItem>>("api/apprenants?taille=1"));
var receipts = Result(api.GetAsync<PagedResult<ReceiptRowDto>>("api/paiements?taille=1"));
// Établissement tout neuf (sans apprenant ni reçu) : on capture aussi ses écrans vides.
var firstStudent = students.Items.Count > 0 ? students.Items[0].Id : Guid.Empty;
var firstReceipt = receipts.Items.Count > 0 ? receipts.Items[0].Id : Guid.Empty;
if (firstStudent == Guid.Empty)
{
    Page(() => new StudentsPage(shell), "03-apprenants.png");
    Page(() => new CashierPage(shell), "05-encaisser.png");
    Page(() => new ReceiptsPage(shell), "06-journal-recus.png");
    Page(() => new SponsorshipsPage(shell), "09-prises-en-charge.png");
    Page(() => new GradesPage(shell), "13-cours-et-notes.png");
    Page(() => new AttendancePage(shell), "15-presences.png");
    Page(() => new DashboardPage(shell), "22e-tableau-de-bord.png");
    window.Close();
    return;
}

Page(() => new StudentsPage(shell), "03-apprenants.png");
Page(() => new StudentDetailPage(shell, firstStudent), "04-fiche-apprenant.png");
Page(() => new CashierPage(shell, firstStudent), "05-encaisser.png");
Page(() => new BatchPaymentPage(shell), "05b-encaissement-lot.png");
Page(() => new ReceiptsPage(shell), "06-journal-recus.png");
Page(() => new ReceiptDetailPage(shell, firstReceipt), "07-recu.png");
Page(() => new DebtorsPage(shell), "08-recouvrement.png");
Page(() => new SponsorshipsPage(shell), "09-prises-en-charge.png");
Page(() => new CashPage(shell), "10-caisse.png");
Page(() => new ExpensesPage(shell), "11-depenses.png");
Page(() => new ReEnrollmentPage(shell), "12-reinscriptions.png");
Page(() => new GradesPage(shell), "13-cours-et-notes.png");
Page(() => new ResultsPage(shell), "14-resultats.png");
Page(() => new AttendancePage(shell), "15-presences.png");
Page(() => new DisciplinePage(shell), "16-discipline.png");
Page(() => new StaffPage(shell), "17-personnel.png");
Page(() => new StaffPage(shell) { ShowPayroll = true }, "18-paie.png");
Page(() => new SettingsPage(shell), "19-parametres-etablissement.png");
Page(() => new SettingsPage(shell), "20-parametres-annees.png", p => ((SettingsPage)p).Section = ((SettingsPage)p).SchoolSections[1]);
foreach (var (key, file) in new[] { ("apparence", "20b-parametres-theme.png"), ("texte", "20c-parametres-texte.png"), ("fenetres", "20d-parametres-fenetres.png"), ("animations", "20e-parametres-animations.png"), ("sons", "20f-parametres-sons.png") })
    Page(() => new SettingsPage(shell, key), file);
Page(() => new UsersPage(shell), "21-utilisateurs.png");
Page(() => new DataPage(shell), "22-donnees.png");
Page(() => new ReportsPage(shell), "22d-rapports-exports.png");
Page(() => new DashboardPage(shell), "22e-tableau-de-bord.png");
Page(() => new SettingsPage(shell, "frais"), "20d-parametres-categories-frais.png");
Page(() => new CardsPage(shell), "16b-cartes-acces.png");
Page(() => new MonthlyPage(shell), "08b-suivi-mensuel.png");
Page(() => new MonthlyPage(shell, "nonpaye"), "08c-suivi-mensuel-non-payes.png");
Page(() => new TeachingPage(shell), "16c-enseignants-cours.png");
Page(() => new AnonymousCodesPage(shell), "16d-codes-anonymes.png");
Page(() => new MarksPage(shell), "16e-encodage-cotes.png");
if (only.Length == 0 || only.Any(o => "16f".StartsWith(o, StringComparison.Ordinal)))
{
    // Feuille de cotes ouverte sur le premier cours, pour contrôler la saisie et la cote retenue.
    var marks = new MarksPage(shell);
    Wait(shell.Open(() => marks));
    marks.Course = marks.Courses.FirstOrDefault();
    Wait(Task.Delay(600));
    Save(window, "16f-encodage-feuille.png");
}
Page(() => new DeliberationPage(shell), "16g-deliberation.png");
Page(() => new EncodingProgressPage(shell), "16h-suivi-encodage.png");
Page(() => new DeliberationSettingsPage(shell), "16i-parametres-deliberation.png");
Page(() => new TeacherAccountsPage(shell), "16j-comptes-enseignants.png");
Page(() => new CloudBackupPage(shell), "21b-sauvegarde-en-ligne.png");
Page(() => new StaffAttendancePage(shell), "18b-pointage.png");
Page(() => new EraseDataPage(shell, payments: true), "22b-effacer-donnees.png");
Page(() => new EraseDataPage(shell, payments: false), "22c-effacer-apprenants.png");
Page(() => new AuditPage(shell), "23-audit.png");

// Traitement qui dure : l'indicateur au centre de la fenêtre.
var longTask = shell.Run(() => Task.Delay(1500));
Wait(Task.Delay(600));
Save(window, "29-traitement-en-cours.png");
Wait(longTask);

// Clic droit sur une ligne du suivi mensuel : actions de la ligne, copie, actions de la page.
Wait(shell.Open(() => new MonthlyPage(shell, "nonpaye")));
if (window.GetVisualDescendants().OfType<DataGrid>().FirstOrDefault() is { } monthlyGrid
    && monthlyGrid.GetVisualDescendants().OfType<DataGridRow>().Skip(2).FirstOrDefault() is { } monthlyRow)
{
    monthlyGrid.SelectedItem = monthlyRow.DataContext;
    var rowMenu = RowMenu.Show(monthlyGrid, monthlyRow, monthlyRow.GetVisualDescendants().OfType<DataGridCell>().Skip(1).FirstOrDefault(), atPointer: false);
    Save(window, "28-menu-ligne.png");
    rowMenu.Hide();
}
if (shell.Current is { } monthlyCurrent && RowMenu.PageMenu(monthlyCurrent) is { } pageMenu)
{
    var host = window.GetVisualDescendants().OfType<TransitioningContentControl>().First();
    pageMenu.Placement = Avalonia.Controls.PlacementMode.Center;
    pageMenu.ShowAt(host, false);
    Save(window, "28c-menu-page.png");
    pageMenu.Hide();
}
// Aperçu rapide d'un apprenant, depuis ce même menu.
if (shell.Current is MonthlyPage monthlyPage && monthlyPage.Selected is { } peek)
{
    _ = QuickView.StudentAsync(shell, peek.StudentId);
    Wait(Task.Delay(700));
    Save(window, "28b-apercu-rapide.png");
    shell.CloseDialog();
}

// Clic droit sur un apprenant : renommer et supprimer le dossier, puis leurs deux fenêtres.
Wait(shell.Open(() => new StudentsPage(shell)));
Wait(Task.Delay(400));
if (shell.Current is StudentsPage studentsPage && studentsPage.Items.Count > 2)
{
    studentsPage.Selected = studentsPage.Items[2];
    if (window.GetVisualDescendants().OfType<DataGrid>().FirstOrDefault() is { } studentGrid
        && studentGrid.GetVisualDescendants().OfType<DataGridRow>().FirstOrDefault(r => Equals(r.DataContext, studentsPage.Selected)) is { } studentRow)
    {
        var menu = RowMenu.Show(studentGrid, studentRow, null, atPointer: false);
        Save(window, "28d-menu-apprenant.png");
        menu.Hide();
    }
    var chosen = studentsPage.Selected.Id;
    _ = StudentForms.RenameAsync(shell, chosen);
    Wait(Task.Delay(700));
    Save(window, "28e-renommer-apprenant.png");
    shell.CloseDialog();
    Wait(Task.Delay(300));
    _ = StudentForms.DeleteAsync(shell, chosen);
    Wait(Task.Delay(900));
    Save(window, "28f-supprimer-apprenant.png");
    shell.CloseDialog();
    Wait(Task.Delay(300));
}

// Boîtes de dialogue : recherche globale et formulaire d'inscription.
Wait(shell.Open(() => new DashboardPage(shell)));
if (Platform.IsMobile)
{
    shell.ShowSearch();
    if (shell.Dialog is SearchViewModel search)
    {
        search.Query = "ACC";
        Wait(Task.Delay(900));
    }
    Save(window, "24-recherche.png");
    shell.CloseDialog();
}
else
{
    // Ordinateur : la recherche se fait dans la barre du haut, résultats déroulés dessous.
    shell.FindInHeader();
    Wait(Task.Delay(300));
    Save(window, "24-recherche-vide.png");
    shell.HeaderFinder.Query = "ACC";
    Wait(Task.Delay(900));
    Save(window, "24-recherche.png");
    shell.CloseHeaderFinder();
}

// À propos, et l'aide des raccourcis : chaque fenêtre a son bouton Fermer.
shell.ShowAbout();
Save(window, "24b-a-propos.png");
shell.CloseDialog();
var shortcuts = ShortcutsDialog.ShowAsync(shell);
Save(window, "24c-raccourcis.png");
shell.CloseDialog();

// Le vrai formulaire d'inscription, avec les champs obligatoires de SCOLIA V79.
_ = StudentForms.CreateAsync(shell);
Wait(Task.Delay(600));
Save(window, "25-formulaire.png");
if (shell.Dialog is FormViewModel form)
{
    // Bas du formulaire : les contacts du parent, puis les erreurs affichées quand on inscrit sans les remplir.
    var scroller = window.GetVisualDescendants().OfType<ScrollViewer>().LastOrDefault(sv => sv.DataContext is FormViewModel);
    if (scroller is not null) scroller.Offset = new Vector(0, scroller.Extent.Height);
    Save(window, "25b-formulaire-contacts.png");
    form.Fields.First(f => f.Key == "nom").Text = "Mukendi";
    form.Fields.First(f => f.Key == "postNom").Text = "Kabeya";
    form.Fields.First(f => f.Key == "prenom").Text = "Grâce";
    form.Submit.Execute(null);
    Wait(Task.Delay(300));
    Save(window, "25c-formulaire-erreurs.png");
    form.Close(false);
}
Wait(Task.Delay(100));

shell.OpenBackstage();
Save(window, "26-fichier.png");
// Téléphone serveur encore freiné par Android : la carte d'arrière-plan doit se voir, avec le réglage de la marque.
if (Platform.IsMobile)
{
    Platform.BackgroundAllowed = () => false;
    Platform.BackgroundHint = "Sur ce téléphone, ouvrez aussi Réglages, Gestion des applications au démarrage : mettez SCOLIA en manuel et autorisez tout.";
}
shell.Backstage.Section = shell.Backstage.Items.First(i => i.Value == "poste");
Save(window, "26b-poste.png");
// Relier un autre appareil : le code QR du serveur, au-dessus du menu Fichier.
shell.ShowPairing();
Wait(Task.Delay(300));
Save(window, "26c-code-qr.png");
shell.CloseDialog();
Platform.BackgroundAllowed = null;
Platform.BackgroundHint = string.Empty;
shell.CloseBackstage();

// Préférences et mot de passe du menu Compte.
shell.OpenBackstage();
shell.Backstage.Section = shell.Backstage.Items.First(i => i.Value == "mot-de-passe");
Save(window, "26d-mot-de-passe.png");
shell.CloseBackstage();

// Thème sombre : même écran, palette inversée.
prefs.Theme = "dark";
Wait(shell.Open(() => new CashPage(shell)));
Save(window, "27-sombre-caisse.png");
prefs.Theme = "light";

// Mobile : le menu de tous les outils, ses commandes, puis la feuille des actions d'une page.
if (Preferences.MobileLayout)
{
    Wait(shell.Open(() => new HomePage(shell)));
    shell.PhoneMenuOpen = true;
    Save(window, "30-mobile-menu.png");
    var menuScroll = window.GetVisualDescendants().OfType<StackPanel>().First(p => p.Name == "MenuPanel").GetVisualAncestors().OfType<ScrollViewer>().First();
    menuScroll.Offset = new Vector(0, menuScroll.Extent.Height);
    Save(window, "30b-mobile-commandes.png");
    shell.PhoneMenuOpen = false;
    // Réglages du téléphone : le thème se choisit dans une feuille, la police et la taille dans leur fenêtre.
    shell.ShowThemeSheet();
    Save(window, "37-mobile-theme.png");
    shell.ShowAccentSheet();
    Save(window, "37b-mobile-couleur.png");
    shell.CloseSheet();
    shell.ShowTextSettings();
    Save(window, "38-mobile-police.png");
    if (shell.Dialog is TextSettingsViewModel textSettings)
    {
        var (keepFont, keepScale) = (shell.Prefs.Font, shell.Prefs.Scale);
        textSettings.Font = "serif";
        textSettings.Scale = 1.2;
        Save(window, "38b-mobile-police-serif.png");
        textSettings.Font = keepFont;
        textSettings.Scale = keepScale;
    }
    shell.CloseDialog();
    Wait(shell.Open(() => new ReceiptsPage(shell)));
    shell.ShowPageSheet();
    Save(window, "31-mobile-actions-page.png");
    shell.CloseSheet();

    // Un second poste travaille en même temps : il s'annonce, puis enregistre une modification.
    Wait(shell.Open(() => new HomePage(shell)));
    var cookies = new System.Net.CookieContainer();
    using var other = new HttpClient(new HttpClientHandler { CookieContainer = cookies }) { BaseAddress = server };
    other.DefaultRequestHeaders.Add("X-Scolia", "1");
    other.DefaultRequestHeaders.Add("X-Scolia-Poste", "poste-capture-secretariat");
    other.DefaultRequestHeaders.Add("X-Scolia-Appareil", Uri.EscapeDataString("PC Secrétariat"));
    Wait(other.PostAsJsonAsync("api/session", new { userName = "admin", password }));
    Wait(other.PostAsJsonAsync("api/direct/presence", new { page = "Encaisser", activity = "Encaissement de KASONGO Patrick" }));
    Wait(Task.Delay(1500));
    Wait(other.PostAsJsonAsync("api/etablissement/sections", new { code = $"S{DateTime.Now:HHmmss}", name = "Maternelle", isActive = true }));
    for (var i = 0; i < 40 && !shell.Sync.HasTicker; i++) Wait(Task.Delay(100));
    Save(window, "32-mobile-direct.png");
    shell.ShowNetwork();
    Wait(Task.Delay(500));
    Save(window, "33-mobile-reseau.png");
    shell.CloseDialog();

    // L'autre poste encaisse déjà un apprenant : sur le téléphone, cet encaissement est bloqué et dit pourquoi.
    var target = Result(api.GetAsync<PagedResult<StudentListItem>>("api/apprenants?taille=1")).Items[0];
    Wait(other.PostAsJsonAsync("api/direct/verrous", new { key = $"encaissement:{target.EnrollmentId}", label = $"Encaissement de {target.LastName} {target.FirstName}" }));
    Wait(shell.Open(() => new CashierPage(shell, target.Id)));
    Save(window, "36-mobile-encaissement-bloque.png");
    Wait(other.DeleteAsync($"api/direct/verrous?cle={Uri.EscapeDataString($"encaissement:{target.EnrollmentId}")}"));
    Wait(shell.Open(() => new HomePage(shell)));

    // L'ordinateur principal disparaît : l'application continue sur les données gardées.
    api.Retarget(new Uri("http://localhost:1/"));
    Wait(shell.RefreshQuietlyAsync());
    Wait(Task.Delay(300));
    Save(window, "34-mobile-hors-ligne.png");
    shell.ShowNetwork();
    Save(window, "35-mobile-reseau-hors-ligne.png");
    shell.CloseDialog();

    // Premier lancement du téléphone : rejoindre l'établissement, ou en devenir le serveur.
    api.Retarget(server);
    Wait(shell.LogoutAsync());
    Wait(shell.ChooseServerAsync());
    Save(window, "39-mobile-premier-lancement.png");
}

window.Close();
Console.WriteLine("terminé");

// Téléphone : chaque choix du thème, de la couleur, de la police et de la taille doit s'appliquer, puis être rétabli.
void MobileChoices(ShellViewModel shell, List<string> problems)
{
    var prefs = shell.Prefs;
    var (theme, accent, font, scale) = (prefs.Theme, prefs.Accent, prefs.Font, prefs.Scale);
    void Check(string what, bool ok)
    {
        Console.WriteLine($"{(ok ? "OK        " : "ÉCHEC     ")} Choix › {what}");
        if (!ok) problems.Add($"Choix › {what}");
    }
    foreach (var value in new[] { "dark", "light", "system" })
    {
        shell.ShowThemeSheet();
        var item = shell.Sheet?.Items.FirstOrDefault(i => i.Label == Preferences.Themes.First(t => t.Value == value).Label);
        item?.Command.Execute(null);
        Dispatcher.UIThread.RunJobs();
        Check($"Thème {value} : la feuille se referme et le thème change", item is not null && !shell.HasSheet && prefs.Theme == value);
    }
    shell.ShowThemeSheet();
    Check("Thème : la valeur en cours est cochée", shell.Sheet?.Items.Count(i => i.IsChecked) == 1);
    shell.CloseSheet();
    foreach (var a in Preferences.AccentSwatches)
    {
        shell.ShowAccentSheet();
        shell.Sheet?.Items.First(i => i.Label == a.Label).Command.Execute(null);
        Check($"Couleur {a.Label}", prefs.Accent == a.Key);
    }
    shell.ShowTextSettings();
    if (shell.Dialog is TextSettingsViewModel text)
    {
        foreach (var f in text.Fonts)
        {
            f.Choose.Execute(null);
            Check($"Police {f.Label} : appliquée et seule cochée", prefs.Font == f.Key && text.Fonts.Count(x => x.IsSelected) == 1);
        }
        text.Scale = 1.23;
        Check("Taille au curseur : arrondie à 1,25", Math.Abs(prefs.Scale - 1.25) < 0.001 && text.ScaleLabel == "125 %");
        text.Larger.Execute(null); text.Larger.Execute(null); text.Larger.Execute(null);
        Check("Taille A+ : bornée à 140 %", Math.Abs(prefs.Scale - TextSettingsViewModel.MaxScale) < 0.001);
        for (var i = 0; i < 20; i++) text.Smaller.Execute(null);
        Check("Taille A- : bornée à 85 %", Math.Abs(prefs.Scale - TextSettingsViewModel.MinScale) < 0.001);
        foreach (var p in text.Presets)
        {
            p.Choose.Execute(null);
            Check($"Taille prête {p.Label}", Math.Abs(prefs.Scale - p.Value) < 0.001 && text.Presets.Count(x => x.IsSelected) == 1);
        }
        text.Reset.Execute(null);
        Check("Rétablir : Inter à 100 %", prefs.Font == "inter" && Math.Abs(prefs.Scale - 1) < 0.001);
        shell.CloseDialog();
    }
    else Check("Police et taille : la fenêtre s'ouvre", false);
    (prefs.Theme, prefs.Accent, prefs.Font, prefs.Scale) = (theme, accent, font, scale);
}

// ---------- Passage des commandes ----------
// Lance chaque commande du ruban et chaque action d'en-tête de chaque page, sans ligne choisie, puis attend un effet
// visible : une fenêtre, une autre page, le menu Fichier, un message ou un réglage changé. Une commande sans effet
// est signalée : c'est ce que l'utilisateur vit comme « la commande ne fonctionne pas ».
int CommandSweep(ShellViewModel shell)
{
    var skipped = new HashSet<string>(StringComparer.Ordinal)
    {
        "Se déconnecter", "Quitter", "Plein écran", "Changer de serveur", "Installer le service", "Désinstaller le service",
        "Ouvrir le pare-feu", "Démarrer avec Windows", "Autoriser le réseau",
    };
    var problems = new List<string>();
    var total = 0;
    var noticed = false;
    string? lastNotice = null;
    shell.PropertyChanged += (_, e) =>
    {
        if (e.PropertyName == nameof(ShellViewModel.Notice) && shell.Notice is { } n) { noticed = true; lastNotice = n; }
    };
    // Le sélecteur de fichiers de Windows ne s'ouvre pas sans écran : son appel compte comme l'effet attendu.
    shell.PickFileHandler = _ => { noticed = true; lastNotice = "sélecteur de fichiers ouvert"; return Task.FromResult<PickedFile?>(null); };
    string PrefsKey() => System.Text.Json.JsonSerializer.Serialize(shell.Prefs) + shell.SidebarShown + shell.Prefs.RibbonCollapsed;
    static string DialogName(object? d) => d switch
    {
        FormViewModel f => f.Title,
        SearchViewModel => "Recherche",
        ShortcutsViewModel => "Raccourcis clavier",
        AboutViewModel => "À propos",
        TextSettingsViewModel => "Police et taille du texte",
        null => string.Empty,
        _ => d.GetType().Name,
    };
    void Pump(int ms)
    {
        var end = DateTime.UtcNow.AddMilliseconds(ms);
        while (DateTime.UtcNow < end) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(15); }
    }
    void CloseAll()
    {
        for (var i = 0; i < 4 && shell.HasDialog; i++)
        {
            if (shell.Dialog is FormViewModel f) f.Cancel.Execute(null); else shell.CloseDialog();
            Pump(120);
        }
        if (shell.BackstageOpen) shell.CloseBackstage();
        shell.CloseSheet();
        shell.CloseHeaderFinder();
        shell.PhoneMenuOpen = false;
    }
    string? Try(string where, string label, System.Windows.Input.ICommand command, bool toggle)
    {
        total++;
        CloseAll();
        Pump(150);
        var page = shell.Current;
        var prefs = PrefsKey();
        noticed = false;
        string? effect = null;
        try
        {
            if (!command.CanExecute(null)) return "désactivée";
            command.Execute(null);
            var until = DateTime.UtcNow.AddSeconds(5);
            while (DateTime.UtcNow < until && effect is null)
            {
                Dispatcher.UIThread.RunJobs();
                Thread.Sleep(20);
                effect = shell.HasDialog ? $"fenêtre « {DialogName(shell.Dialog)} »"
                    : shell.HasSheet ? $"choix « {shell.Sheet!.Title} » : {string.Join(", ", shell.Sheet.Items.Select(i => i.IsChecked ? i.Label + " (coché)" : i.Label))}"
                    : !ReferenceEquals(shell.Current, page) ? $"page « {shell.Current?.Title} »"
                    : shell.BackstageOpen ? "menu Fichier"
                    : shell.HeaderFinderOpen ? "recherche dans la barre du haut"
                    : noticed ? $"message « {lastNotice} »"
                    : PrefsKey() != prefs ? "réglage modifié"
                    : null;
            }
        }
        catch (Exception ex) { effect = null; problems.Add($"{where} › {label} : ERREUR {ex.GetType().Name} {ex.Message}"); Console.WriteLine($"ERREUR {where} › {label} : {ex.Message}"); return "erreur"; }
        if (toggle && effect is not null) { command.Execute(null); Pump(300); }
        if (effect is null) problems.Add($"{where} › {label} : aucun effet visible");
        Console.WriteLine($"{(effect is null ? "SANS EFFET" : "OK        ")} {where} › {label}{(effect is null ? string.Empty : $" : {effect}")}");
        CloseAll();
        return effect;
    }

    // 1. Ruban et menu : toutes les commandes de tous les onglets. Sur le téléphone, celles du menu plein écran.
    if (Preferences.MobileLayout)
        foreach (var group in shell.PhoneTools.ToList())
            foreach (var command in group.Commands)
            {
                if (skipped.Contains(command.Label)) { Console.WriteLine($"PASSÉE     Menu {group.Title} › {command.Label}"); continue; }
                Try($"Menu {group.Title}", command.Label, command.Command, command.IsToggle);
            }
    if (Preferences.MobileLayout) MobileChoices(shell, problems);
    foreach (var tab in shell.Tabs.Where(t => !t.IsFile && !Preferences.MobileLayout).ToList())
        foreach (var group in tab.Groups)
            foreach (var command in group.Commands)
            {
                if (skipped.Contains(command.Label)) { Console.WriteLine($"PASSÉE     {tab.Title} › {command.Label}"); continue; }
                Try($"{tab.Title} / {group.Title}", command.Label, command.Command, command.IsToggle);
            }

    // 2. Chaque page du volet latéral, puis chaque action de son en-tête, sans ligne choisie.
    foreach (var item in shell.Navigation.SelectMany(g => g.Items).ToList())
    {
        CloseAll();
        Wait(Task.Run(() => { }));
        item.Open.Execute(null);
        Pump(1500);
        if (shell.Current is not { } current) { problems.Add($"{item.Label} : la page ne s'ouvre pas"); continue; }
        Console.WriteLine($"PAGE       {item.Label} : {current.Title}");
        foreach (var action in current.HeaderActions.ToList())
        {
            if (skipped.Contains(action.Label)) continue;
            if (!ReferenceEquals(shell.Current, current)) { item.Open.Execute(null); Pump(1200); current = shell.Current!; }
            Try(item.Label, action.Label, action.Command, toggle: false);
        }
    }

    Console.WriteLine();
    Console.WriteLine($"{total} commandes essayées, {problems.Count} à revoir.");
    foreach (var p in problems) Console.WriteLine($"  À REVOIR  {p}");
    return problems.Count == 0 ? 0 : 1;
}

/// <summary>
/// Serveur borné au loopback pour les seuls tests de mise en page : les ressources accessoires sont absentes.
/// Le parcours d'ouverture utilise une session fictive sans permissions et n'accède à aucune donnée métier.
/// </summary>
sealed class LayoutServer : IDisposable
{
    private readonly System.Net.HttpListener listener = new();
    public Uri Address { get; }
    public AccountDto? PaymentAccount { get; set; }
    public bool DemoCards { get; set; }
    public bool DemoHome { get; set; }
    public int PaymentCount { get; private set; }
    public TaskCompletionSource? HoldPayment { get; set; }
    public TaskCompletionSource? HoldStudents { get; set; }
    public int StudentReads { get; private set; }
    public int SchoolReads { get; private set; }

    public LayoutServer()
    {
        // Réserver un port libre ; l'écoute HTTP ne concerne que la machine de test.
        using var portProbe = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        portProbe.Start();
        var port = ((System.Net.IPEndPoint)portProbe.LocalEndpoint).Port;
        portProbe.Stop();
        Address = new Uri($"http://127.0.0.1:{port}/");
        listener.Prefixes.Add(Address.AbsoluteUri);
        listener.Start();
        _ = ServeAsync();
    }

    private async Task ServeAsync()
    {
        while (listener.IsListening)
        {
            System.Net.HttpListenerContext context;
            try { context = await listener.GetContextAsync(); }
            catch (Exception ex) when (ex is System.Net.HttpListenerException or ObjectDisposedException) { return; }
            _ = RespondAsync(context);
        }
    }

    private async Task RespondAsync(System.Net.HttpListenerContext context)
    {
        try
        {
            var path = context.Request.Url?.AbsolutePath;
            if (path == "/api/etablissement") SchoolReads++;
            // Un serveur de test disponible doit répondre à la sonde réelle.
            // Sinon la détection accélérée signale à tort une panne réseau
            // et empêche le chargement du compte pendant les captures.
            object? result = path == "/api/sante"
                ? (DemoCards
                    ? new { status = "ok", version = "1.2.90", cardGenerator = Scolia.Domain.Students.CardGeneratorManifest.Id }
                    : (object)new { status = "ok" })
                : null;
            if (path == "/api/licence")
                result = new SchoolLicenseStatus(false, true, false, "unregistered", null, null,
                    "Invitation en attente", false, null, true, true);
            if (DemoHome && path == "/api/rapports/tableau-de-bord")
                result = new DashboardDto("2026-2027", 186, 18, 8450000m, 2430000m, 125000m,
                    12500000m, 4050000m, 3250000m, 68m, 122, 64, 400000m,
                    [], [], [],
                    [new ReceiptSummaryDto(Guid.NewGuid(), "REC-2026-00123", DateOnly.FromDateTime(DateTime.Today),
                        55000m, "Especes", "Valide", "Agent de démonstration", "INF1 · MUKENDI KABUYA Alice"),
                     new ReceiptSummaryDto(Guid.NewGuid(), "REC-2026-00122", DateOnly.FromDateTime(DateTime.Today),
                        70000m, "Especes", "Valide", "Agent de démonstration", "ACC2 · NGOY BAKAJIKA Marcel")],
                    91, 95);
            if (DemoHome && path == "/api/rapports/aujourdhui")
                result = new TodayDto(DateOnly.FromDateTime(DateTime.Today), 3, 125000m, 0m,
                    false, 0, 0, [], []);
            if (DemoCards && path == "/api/etablissement/promotions")
                result = Array.Empty<PromotionDto>();
            if (DemoCards && path == "/api/cartes/candidats")
                result = new[]
                {
                    new CardCandidateDto(Guid.Parse("00000000-0000-0000-0000-000000000101"),
                        "DEMO01", "MOYO MUKENDI Alice", "INF1", "Actif", true, true, false),
                    new CardCandidateDto(Guid.Parse("00000000-0000-0000-0000-000000000102"),
                        "", "KABILA KASONGO Cédric", "ACC2", "Actif", true, true, false),
                    new CardCandidateDto(Guid.Parse("00000000-0000-0000-0000-000000000103"),
                        "", "ÉLÈVE DE TEST NON ÉLIGIBLE", "INF3", "Suspendu", false, true, false),
                };
            if (PaymentAccount is { } account)
            {
                if (path == $"/api/inscriptions/{account.EnrollmentId}/compte") result = account;
                else if (path == $"/api/inscriptions/{account.EnrollmentId}/prises-en-charge") result = Array.Empty<SponsorshipDto>();
                else if (path == $"/api/apprenants/{account.StudentId}")
                    result = new StudentDto(account.StudentId, account.Matricule, "Kabeya", "Mbuyi", "Amina", "F", null, null,
                        null, null, null, null, null, null, account.GuardianPhone, null, null, false,
                        [new EnrollmentDto(account.EnrollmentId, Guid.NewGuid(), account.AcademicYear, Guid.NewGuid(), account.PromotionCode,
                            "Première année", DateOnly.FromDateTime(DateTime.Today), "Actif", null, null, false)], 1);
                else if (path == "/api/etablissement/promotions") result = Array.Empty<PromotionDto>();
                else if (path == "/api/apprenants")
                {
                    StudentReads++;
                    if (HoldStudents is { } hold) await hold.Task;
                    result = new PagedResult<StudentListItem>(Enumerable.Range(1, 40).Select(i =>
                        new StudentListItem(new Guid(i, 0, 0, new byte[8]), account.EnrollmentId, $"SC-{i:000}", "Kabeya", "Mbuyi", $"Amina {i}", "F",
                            account.PromotionCode, "Actif", account.GuardianPhone, account.Balance, account.Overdue)).ToList(), 40, 1, 50, null);
                }
                else if (path == "/api/revision") result = new RevisionDto(1);
                else if (path == "/api/direct/etat") result = new LiveSnapshotDto(1, [], []);
                else if (path == "/api/direct/verrous") result = new LockDto("test", "Encaissement", "test", "Test", "Test", DateTime.UtcNow.AddMinutes(5));
                else if (path is "/api/paiements/apercu" or "/api/paiements" && context.Request.HttpMethod == "POST")
                {
                    using var document = await System.Text.Json.JsonDocument.ParseAsync(context.Request.InputStream);
                    var body = document.RootElement;
                    var ids = body.GetProperty("feeItemIds").EnumerateArray().Select(id => id.GetGuid()).ToHashSet();
                    var allocations = account.Lines.Where(line => ids.Contains(line.FeeItemId))
                        .Select(line => new AllocationDto(line.FeeItemId, line.Label, line.Remaining, 0)).ToList();
                    var total = allocations.Sum(line => line.Amount);
                    if (path == "/api/paiements/apercu") result = new PaymentPreviewDto(allocations, account.Balance - total);
                    else
                    {
                        PaymentCount++;
                        if (HoldPayment is { } hold) await hold.Task;
                        result = new ReceiptDto(Guid.NewGuid(), $"TEST-{PaymentCount:000}", "verification-test", DateOnly.FromDateTime(DateTime.Today),
                            account.StudentId, account.Matricule, account.FullName, account.PromotionCode, account.AcademicYear, total,
                            "Especes", "TR-TEST", null, account.GuardianPhone, "OK", "Caisse de test", "Valide", null, null, null, allocations, DateTime.UtcNow);
                        PaymentAccount = account with { Lines = account.Lines.Select(line => ids.Contains(line.FeeItemId)
                            ? line with { Paid = line.Paid + line.Remaining, Remaining = 0 } : line).ToList(), Balance = account.Balance - total };
                    }
                }
            }
            if (result is null)
            {
                context.Response.StatusCode = 404;
                context.Response.ContentLength64 = 0;
            }
            else
            {
                var bytes = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(result, new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web));
                context.Response.ContentType = "application/json";
                context.Response.ContentLength64 = bytes.Length;
                await context.Response.OutputStream.WriteAsync(bytes);
            }
        }
        catch (Exception ex) when (ex is System.Net.HttpListenerException or ObjectDisposedException or IOException) { }
        finally { context.Response.Close(); }
    }

    public void Dispose() => listener.Close();
}

/// <summary>Serveur du téléphone, sans démarrage : l'outil de captures montre seulement les écrans qui le proposent.</summary>
sealed class CaptureServer : ILocalServer
{
    public void Start() { }
    public void Restart() { }
    public void Stop() { }
}

/// <summary>Événements tactiles fabriqués comme ceux d'un écran de téléphone, pour éprouver le défilement au doigt.</summary>
static class Touch
{
    private static readonly System.Reflection.Assembly Base = typeof(Avalonia.Input.Pointer).Assembly;
    private static object? device;

    public static void Send(Window window, string kind, Point at, ulong time)
    {
        var impl = typeof(TopLevel).GetProperty("PlatformImpl")!.GetValue(window)!;
        var input = (Delegate)impl.GetType().GetInterfaces().Select(i => i.GetProperty("Input")).First(p => p is not null)!.GetValue(impl)!;
        device ??= Activator.CreateInstance(Base.GetType("Avalonia.Input.TouchDevice")!, true)!;
        var type = Base.GetType("Avalonia.Input.Raw.RawPointerEventType")!;
        var args = Base.GetType("Avalonia.Input.Raw.RawTouchEventArgs")!;
        var root = typeof(TopLevel).GetProperty("InputRoot", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic)?.GetValue(window) ?? window;
        var ctor = args.GetConstructors().OrderByDescending(c => c.GetParameters().Length).First();
        var values = ctor.GetParameters().Select(p => p.ParameterType.Name switch
        {
            "IInputDevice" or "TouchDevice" => device,
            "UInt64" => (object)time,
            "IInputRoot" => root,
            "RawPointerEventType" => Enum.Parse(type, kind),
            "Point" => at,
            "RawInputModifiers" => Enum.ToObject(p.ParameterType, 0),
            "Int64" => (object)1L,
            _ => p.HasDefaultValue ? p.DefaultValue : null,
        }).ToArray();
        input.DynamicInvoke(ctor.Invoke(values));
    }
}

/// <summary>Clavier simulé : il s'ouvre et se ferme comme celui d'Android, sans téléphone.</summary>
sealed class FakeKeyboard : IKeyboardArea
{
    public bool IsOpen { get; private set; }
    public Rect Area { get; private set; }
    public event Action<TimeSpan>? Changed;

    public void Open(Rect area)
    {
        Area = area;
        IsOpen = true;
        Changed?.Invoke(TimeSpan.Zero);
    }

    public void Close()
    {
        Area = default;
        IsOpen = false;
        Changed?.Invoke(TimeSpan.Zero);
    }
}

/// <summary>Page de vérification dont le chargement attend un signal : sert à voir les silhouettes.</summary>
sealed class SlowPage(ShellViewModel shell, Task gate) : PageViewModel(shell)
{
    public override string Title => "Chargement";
    public override Task LoadAsync() => gate;
}


/// <summary>Session centrale synthétique exclusivement réservée aux captures, sans réseau ni écriture.</summary>
sealed class AttendanceCaptureHandler(System.Net.CookieContainer cookies) : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var uri = request.RequestUri!;
        var json = uri.AbsolutePath switch
        {
            "/api/login" => "{}",
            "/api/logout" => "{}",
            "/api/pointage-context" => """
                {"today":"2026-12-23","name":"Secrétariat DEMO","available":false,"writable":true,
                 "canReadRegistry":true,"canConfigure":true,"recorded":false,"radius":30}
                """,
            _ => throw new InvalidOperationException("Appel inattendu dans la capture de pointage")
        };
        if (uri.AbsolutePath == "/api/login")
            cookies.SetCookies(uri, "__Host-scolia_session=demo; Secure; HttpOnly; Path=/");
        return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK)
        { Content = new StringContent(json, System.Text.Encoding.UTF8, "application/json") });
    }
}
