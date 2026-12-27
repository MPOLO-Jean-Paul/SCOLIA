using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Scolia.Bureau.Api;
using Scolia.Bureau.Controls;
using Scolia.Bureau.Infrastructure;
using Scolia.Bureau.Ribbon;
using Scolia.Bureau.ViewModels;
using Scolia.Bureau.Views;

namespace Scolia.Bureau.Captures;

/// <summary>Captures et vérifications de l'installation et du carrousel par profil, entièrement hors réseau.</summary>
internal static class SchoolProfileCapture
{
    public static void Run(string output, bool mobile)
    {
        Directory.CreateDirectory(output);
        Platform.IsMobile = mobile;
        Preferences.MobileLayout = mobile;
        PhoneLayout.Set(mobile);
        PlatformTheme.Apply(mobile);
        Application.Current!.DataTemplates.Add(new ViewLocator());
        var report = new List<string>();
        var failures = new List<string>();
        void Check(string label, bool valid)
        {
            var line = $"{(valid ? "OK" : "ECHEC")} {label}";
            report.Add(line);
            Console.WriteLine(line);
            if (!valid) failures.Add(label);
        }
        void Pump()
        {
            for (var i = 0; i < 10; i++)
            {
                Dispatcher.UIThread.RunJobs();
                AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                Thread.Sleep(25);
            }
        }
        void Wait(Task task)
        {
            var limit = DateTime.UtcNow.AddSeconds(35);
            while (!task.IsCompleted && DateTime.UtcNow < limit) Pump();
            if (!task.IsCompleted) throw new TimeoutException("Une étape de recette a dépassé 35 secondes.");
            task.GetAwaiter().GetResult();
        }
        void Save(Window window, string name)
        {
            Pump();
            using var bitmap = new RenderTargetBitmap(new PixelSize((int)window.Bounds.Width, (int)window.Bounds.Height), new Vector(96, 96));
            bitmap.Render(window);
            bitmap.Save(Path.Combine(output, name + ".png"));
        }
        using var api = new ScoliaClient(new Uri("http://127.0.0.1:1/"));
        var prefs = Preferences.Load();
        prefs.Animations = false; prefs.Tips = false; prefs.LockMinutes = 0; prefs.Theme = "light"; prefs.Accent = "bleu";
        var shell = new ShellViewModel(api, prefs);
        shell.ApplyInstallationStatus(configured: false);
        var window = new MainWindow { DataContext = shell, MinWidth = 0, MinHeight = 0,
            Width = mobile ? 390 : 1024, Height = mobile ? 844 : 768 };
        var opening = ShellViewModel.MinimumOpening;
        try
        {
            window.Show(); window.Activate(); Pump();
            Check("Installation : écran initial neutre", !window.GetVisualDescendants().OfType<InstitutionProfileIllustration>().Any(c => c.IsEffectivelyVisible));
            Save(window, "installation-neutre");
            string[] profiles = ["ItmIm", "Primaire", "Secondaire", "ComplexeScolaire", "Maternelle", "SuperieurLmd"];
            foreach (var profile in profiles)
            {
                shell.Setup.SelectInstitution.Execute(profile);
                Pump();
                var visible = window.GetVisualDescendants().OfType<InstitutionProfileIllustration>().FirstOrDefault(c => c.IsEffectivelyVisible);
                Check($"Installation : {profile}, vignette exacte après choix", visible?.Child is Image image && image.Source is not null
                    && AutomationProperties.GetName(image)?.Contains(SchoolArtCatalog.PreviewFor(profile)!.Caption, StringComparison.Ordinal) == true);
                Save(window, $"installation-{profile}");
                shell.Setup.Back.Execute(null); Pump();
                Check($"Installation : retour {profile}, aucun profil supposé", !window.GetVisualDescendants().OfType<InstitutionProfileIllustration>().Any(c => c.IsEffectivelyVisible));
            }
            if (mobile)
            {
                window.Width = 320; window.Height = 640;
                shell.Setup.SelectInstitution.Execute("ItmIm"); Pump();
                Save(window, "installation-ItmIm-320");
                shell.Setup.Back.Execute(null); Pump();
                window.Width = 390; window.Height = 844;
                shell.ApplyInstallationStatus(configured: true);
                ShellViewModel.MinimumOpening = TimeSpan.Zero;
                // Un changement de compte/profil réel dans le même cadre ne doit
                // jamais conserver les photos, le badge ou l'index du précédent.
                string?[] all = [null, "ItmIm", "Primaire", "Secondaire", "ComplexeScolaire", "SuperieurLmd", "Maternelle"];
                foreach (var profile in all)
                {
                    prefs.Animations = false; prefs.Theme = "light"; window.Width = 390; window.Height = 844;
                    Wait(shell.OpenSessionAsync(Fake(profile))); shell.Sync.Stop(); Pump();
                    var context = profile ?? "Legacy";
                    SchoolCarouselCapture.Verify(window, shell,
                        (label, valid) => Check($"{context} · {label}", valid),
                        name => Save(window, $"{context}-{name}"), Wait);
                    var carousel = window.GetVisualDescendants().OfType<SchoolIllustrationCarousel>().Single();
                    if (!carousel.HasSlides) continue;
                    prefs.Theme = "dark"; window.Width = 320; window.Height = 640; Pump();
                    var scroll = window.GetVisualDescendants().OfType<ScrollViewer>().Single(e => e.Name == "PhoneScroll");
                    if (carousel.TranslatePoint(default, scroll) is { } point)
                        scroll.Offset = new Vector(0, Math.Clamp(scroll.Offset.Y + point.Y - 8, 0, Math.Max(0, scroll.Extent.Height - scroll.Viewport.Height)));
                    Pump();
                    Check($"{context} · 320 dp sombre, image du même profil", carousel.LoadedImageCount > 0
                        && SchoolArtCatalog.For(profile).Any(a => SchoolArtCatalog.AssetUri(a) == carousel.ActiveAsset));
                    Save(window, $"{context}-320-sombre");
                }
            }
        }
        finally
        {
            ShellViewModel.MinimumOpening = opening;
            window.Close(); shell.Sync.Stop();
            File.WriteAllLines(Path.Combine(output, "profils-verifies.txt"), report);
        }
        Console.WriteLine($"Profils : {report.Count - failures.Count}/{report.Count} vérifications réussies.");
        if (failures.Count > 0) throw new InvalidOperationException(string.Join("; ", failures));
    }

    private static SessionDto Fake(string? profile)
    {
        // Aucun identifiant, secret, apprenant ou établissement réel.
        var dto = new SessionDto(Guid.NewGuid(), "admin", "Compte de recette", "Secretariat", "Secrétariat",
            [Perm.StudentsRead, Perm.StudentsWrite, Perm.AcademicsRead, Perm.AcademicsWrite, Perm.PaymentsRead, Perm.PaymentsCreate,
             Perm.PaymentsCancel, Perm.ReportsRead, Perm.ExpensesWrite, Perm.CashClose, Perm.StaffManage, Perm.StaffRead,
             Perm.DeliberationManage, Perm.SettingsWrite, Perm.UsersManage, Perm.BackupManage, Perm.AuditRead],
            false, "École fictive", "Recette", "2026-2027", "FC", "+243", InstitutionType: profile ?? "ItmIm", PermissionPolicyVersion: 2);
        var raw = JsonSerializer.SerializeToNode(dto, Api.Json.Options)!.AsObject();
        if (profile is null) raw.Remove("institutionType");
        return ScoliaClient.ReadSession(raw.ToJsonString())!;
    }
}
