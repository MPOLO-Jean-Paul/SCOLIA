using System.Net;
using System.Reflection;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Scolia.Bureau.Api;
using Scolia.Bureau.Infrastructure;
using Scolia.Bureau.Ribbon;
using Scolia.Bureau.ViewModels;
using Scolia.Bureau.Views;

// Requête de lecture retenue explicitement, jamais un registre réel ni un délai réseau aléatoire.
internal static class LoadingSwipeCapture
{
    public static void Run(string output)
    {
        Platform.IsMobile = true;
        Preferences.MobileLayout = true;
        PhoneLayout.Set(true);
        PlatformTheme.Apply(true);
        Application.Current!.DataTemplates.Add(new ViewLocator());
        var report = new List<string>();
        var failures = 0;
        void Check(string name, bool pass)
        {
            var line = $"{(pass ? "OK" : "ECHEC")} {name}";
            report.Add(line); Console.WriteLine(line);
            if (!pass) failures++;
        }
        static void Pump(int milliseconds = 30)
        {
            var end = DateTime.UtcNow.AddMilliseconds(milliseconds);
            do { Dispatcher.UIThread.RunJobs(); AvaloniaHeadlessPlatform.ForceRenderTimerTick(); Thread.Sleep(5); }
            while (DateTime.UtcNow < end);
        }
        static void Until(Func<bool> condition, string error, int timeoutMs = 1500)
        {
            var end = DateTime.UtcNow.AddMilliseconds(timeoutMs);
            while (!condition() && DateTime.UtcNow < end) Pump(10);
            if (!condition()) throw new TimeoutException(error);
        }
        foreach (var (account, role, permissions, slowType, gatePath, timeoutScenario) in new[]
        {
            ("secretaire", "Secretariat", new[] { Perm.StudentsRead, Perm.StudentsWrite, Perm.PaymentsRead, Perm.PaymentsCreate, Perm.ReportsRead }, typeof(StudentsPage), "/api/etablissement/promotions", false),
            ("comptable", "Comptabilite", new[] { Perm.StudentsRead, Perm.StudentFinanceRead, Perm.PaymentsRead, Perm.PaymentsCreate, Perm.ReportsRead }, typeof(StudentsPage), "/api/etablissement/promotions", false),
            ("enseignant", "Enseignant", new[] { Perm.MarksEncode, Perm.JuryEncode }, typeof(MarksPage), "/api/deliberation/mes-cours", false),
            ("secretaire-delai", "Secretariat", new[] { Perm.StudentsRead, Perm.StudentsWrite, Perm.PaymentsRead, Perm.PaymentsCreate, Perm.ReportsRead }, typeof(StudentsPage), "/api/etablissement/promotions", true)
        })
        {
            using var api = new ScoliaClient(new Uri("http://127.0.0.1:1/"));
            using var handler = new GateHandler(gatePath, timeoutScenario);
            var field = typeof(ScoliaClient).GetField("http", BindingFlags.Instance | BindingFlags.NonPublic)!;
            ((HttpClient)field.GetValue(api)!).Dispose();
            field.SetValue(api, new HttpClient(handler, disposeHandler: false) { BaseAddress = api.Server });
            var session = new SessionDto(Guid.NewGuid(), account, "Compte de recette", role, role, permissions, false,
                "École fictive", "Recette", "2026-2027", "FC", "+243", PermissionPolicyVersion: 2);
            var shell = new ShellViewModel(api, new Preferences { Animations = false, Tips = false, LockMinutes = 0 }) { Phone = true, PhoneWidth = 320 };
            typeof(ShellViewModel).GetField("session", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(shell, session);
            shell.RebuildRibbon();
            var homeType = role == "Enseignant" ? typeof(TeacherHomePage) : typeof(HomePage);
            var opening = shell.Open(() => role == "Enseignant" ? new TeacherHomePage(shell) : new HomePage(shell));
            Until(() => opening.IsCompleted, account + ": accueil non chargé", 5000); opening.GetAwaiter().GetResult();
            shell.Sync.Stop();
            var frame = new PhoneFrame { DataContext = shell };
            var window = new Window { Width = 320, Height = 640, Content = frame };
            window.Show(); Pump(80); window.UpdateLayout(); Pump();
            // Préchauffage PNG avant d'armer la requête : la compilation JIT et
            // l'encodeur headless ne doivent pas décider du résultat métier.
            using (var warmBitmap = new RenderTargetBitmap(new PixelSize(320,640)))
            using (var warmStream = new MemoryStream())
            {
                warmBitmap.Render(window); warmBitmap.Save(warmStream);
            }
            Check(account + " : accueil et onglet suivant exacts", shell.Current?.GetType() == homeType && shell.PhoneSwipeTabIndex == 0 && shell.PhoneTabs[1].PageType == slowType);
            // Ouvrir la vraie page métier à travers sa commande native, sans créer de page de substitution.
            handler.Armed = true;
            shell.PhoneTabs[1].OpenTab.Execute(null);
            Until(() => handler.Entered.Task.IsCompleted && shell.Current?.ShowSkeleton == true, account + ": le chargement contrôlé n'affiche pas le squelette");
            var page = shell.Current!;
            Pump(40); window.UpdateLayout(); Pump();
            var skeleton = frame.GetVisualDescendants().OfType<SkeletonView>().Single(v => v.IsEffectivelyVisible);
            var start = skeleton.TranslatePoint(new Point(skeleton.Bounds.Width / 2, 42), window)!.Value;
            Visual? pressed = null;
            frame.AddHandler(InputElement.PointerPressedEvent, (_, e) => pressed = e.Source as Visual, RoutingStrategies.Tunnel, handledEventsToo: true);
            var navigation = 0;
            shell.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(ShellViewModel.Current)) navigation++; };
            var selectedAtRelease = false;
            long releaseMs = -1;
            void Gesture(double dx, double dy)
            {
                using var contact = window.TouchBegin(start);
                if (dx != 0 || dy != 0)
                {
                    window.TouchMove(contact, start + new Vector(dx / 2, dy / 2)); Pump(20);
                    window.TouchMove(contact, start + new Vector(dx, dy)); Pump(20);
                }
                var release = System.Diagnostics.Stopwatch.StartNew();
                window.TouchEnd(contact, start + new Vector(dx, dy));
                releaseMs = release.ElapsedMilliseconds;
                // Le changement de destination se produit dans le vrai pipeline
                // de relâchement lui-même, avant un pompage ou une réponse réseau.
                selectedAtRelease = shell.PhoneSwipeTabIndex == 0 && shell.Current?.GetType() == homeType && navigation == 1;
                Pump(40);
            }
            void Capture(string suffix)
            {
                using var bitmap = new RenderTargetBitmap(new PixelSize(320, 640));
                bitmap.Render(window); bitmap.Save(Path.Combine(output, account + "-" + suffix + ".png"));
            }
            if (timeoutScenario)
            {
                // Second scénario distinct : le transport coopératif respecte le vrai
                // deadline LAN du client. On n'allonge pas ce délai de production.
                Until(() => handler.Cancelled.Task.IsCompleted && !page.Busy, account + ": la vraie lecture LAN n'a pas expiré", 7000);
                Check(account + " : véritable expiration du délai réseau, écran stable", handler.Cancelled.Task.IsCompleted
                    && !handler.Release.Task.IsCompleted && shell.Current == page && navigation == 0 && !page.ShowSkeleton && handler.Writes == 0);
                var home = shell.PhoneTabs[0];
                var tab = frame.GetVisualDescendants().OfType<Button>().SingleOrDefault(b => ReferenceEquals(b.DataContext, home)
                    && b.Classes.Contains("phonetab") && b.IsEffectivelyVisible);
                var onClick = typeof(Button).GetMethod("OnClick", BindingFlags.Instance | BindingFlags.NonPublic)!;
                if (tab is not null) onClick.Invoke(tab, null);
                Check(account + " : clic natif immédiatement disponible après expiration", tab is not null && shell.PhoneSwipeTabIndex == 0
                    && shell.Current?.GetType() == homeType && navigation == 1 && ReferenceEquals(shell.Session, session));
                Pump(40); Capture("apres-delai");
                Check(account + " : aucune écriture ni perte de session après expiration et clic", handler.Writes == 0 && !shell.HasDialog
                    && navigation == 1 && ReferenceEquals(shell.Session, session));
                handler.Release.TrySetResult(); shell.Sync.Stop(); window.Close(); continue;
            }
            Capture("attente");
            Gesture(0, 0);
            var hit = pressed is not null && pressed.GetSelfAndVisualAncestors().Any(v => ReferenceEquals(v, skeleton));
            report.Add($"Source tactile pendant le chargement : {pressed?.GetType().Name ?? "aucune"}; squelette={hit}");
            Check(account + " : le squelette visible reçoit le toucher, pas un contrôle caché", hit);
            Check(account + " : toucher simple inerte, aucun dialogue ni écriture", navigation == 0 && !shell.HasDialog && handler.Writes == 0);
            Gesture(10, 92);
            Check(account + " : geste vertical ne change pas d'onglet", shell.Current == page && navigation == 0);
            var pendingBefore = page.ShowSkeleton && page.Busy && !handler.Release.Task.IsCompleted;
            var beforeSwipe = System.Diagnostics.Stopwatch.StartNew();
            Gesture(-96, 0);
            var trace = $"Trace {account}: pendingBefore={pendingBefore}; oldBusy={page.Busy}; oldSkeleton={page.ShowSkeleton}; released={handler.Release.Task.IsCompleted}; selected={shell.PhoneSwipeTabIndex}; current={shell.Current?.GetType().Name}; changes={navigation}; sameSession={ReferenceEquals(shell.Session, session)}; elapsedMs={beforeSwipe.ElapsedMilliseconds}; releaseMs={releaseMs}; atRelease={selectedAtRelease}; cancellationObserved={handler.Cancelled.Task.IsCompleted}; gateAgeMs={handler.GateAgeMs}; dialog={shell.HasDialog}; sheet={shell.HasSheet}";
            report.Add(trace); Console.WriteLine(trace);
            Check(account + " : retour horizontal immédiat malgré requête retenue", pendingBefore && page.Busy && !handler.Release.Task.IsCompleted && shell.PhoneSwipeTabIndex == 0 && shell.Current?.GetType() == homeType && navigation == 1 && ReferenceEquals(shell.Session, session));
            Check(account + " : sélection avant tout pompage après relâchement du doigt", selectedAtRelease);
            Capture("retour");
            handler.Release.TrySetResult();
            Until(() => !page.Busy, account + ": lecture synthétique non terminée", 4000);
            Check(account + " : réponse tardive ne remplace ni page ni session", shell.Current?.GetType() == homeType && navigation == 1 && ReferenceEquals(shell.Session, session) && handler.Writes == 0);
            shell.Sync.Stop(); window.Close();
        }
        File.WriteAllLines(Path.Combine(output, "loading-swipe.txt"), report);
        Console.WriteLine($"{report.Count(l => l.StartsWith("OK", StringComparison.Ordinal))} contrôles réussis, {failures} échecs.");
        if (failures > 0) Environment.ExitCode = 1;
    }

    private sealed class GateHandler(string path, bool honorCancellation) : HttpMessageHandler
    {
        internal bool Armed { get; set; }
        internal TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource Cancelled { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly System.Diagnostics.Stopwatch gateAge = new();
        internal long GateAgeMs => gateAge.ElapsedMilliseconds;
        internal int Writes { get; private set; }
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.Method != HttpMethod.Get) { Writes++; return new HttpResponseMessage(HttpStatusCode.Forbidden); }
            var route = request.RequestUri!.AbsolutePath;
            if (Armed && route == path)
            {
                if (Entered.TrySetResult()) gateAge.Start();
                using var registration = cancellationToken.Register(() => Cancelled.TrySetResult());
                // Dans la première recette le transport simulé reste non coopératif :
                // une lecture réellement en vol, même lorsqu'un jeton d'annulation est
                // signalé, empêche toute dépendance du geste à la vitesse du serveur.
                // Le second scénario coopératif vérifie le vrai délai et son annulation.
                if (honorCancellation) await Release.Task.WaitAsync(cancellationToken);
                else await Release.Task;
            }
            var payload = route switch
            {
                "/api/etablissement/promotions" or "/api/etablissement/sections" or "/api/etablissement/annees" or "/api/deliberation/mes-cours" => "[]",
                "/api/apprenants" => "{\"items\":[],\"total\":0,\"page\":1,\"pageSize\":50,\"sum\":null}",
                _ => null
            };
            return new HttpResponseMessage(payload is null ? HttpStatusCode.BadRequest : HttpStatusCode.OK)
            { Content = new StringContent(payload ?? "{\"message\":\"Recette locale : endpoint non requis\"}", Encoding.UTF8, "application/json") };
        }
    }
}
