using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Scolia.Bureau.Api;
using Scolia.Bureau.Infrastructure;
using Scolia.Bureau.ViewModels;
using Scolia.Bureau.Views;

namespace Scolia.Bureau;

public partial class App : Avalonia.Application
{
    public override void Initialize()
    {
        FluentGlyphs.Install();
        NativeInput.Install();
        FluentGlyphs.DeviceArtwork = MobileArtwork.ForDevice;
        AvaloniaXamlLoader.Load(this);
        // Défilement à la molette amorti, au rythme de macOS (ordinateur seulement).
        Infrastructure.SmoothScroll.Install();
        PlatformTheme.Apply(Preferences.MobileLayout);
        PhoneFit.Install();
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            DataTemplates.Add(new ViewLocator());
            // Le serveur réel (ce poste ou celui de l'établissement) est choisi au démarrage du shell.
            var api = new ScoliaClient(ConnectionStore.LocalAddress);
            var server = Platform.IsStoreBuild ? null : new ServerProcess(ConnectionStore.LocalAddress.Port);
            // Le shell vérifie et démarre le serveur après l'affichage de la fenêtre.
            var shell = new ShellViewModel(api, Preferences.Load());
            var mainWindow = new MainWindow { DataContext = shell };
            DesktopAppUpdates.Attach(mainWindow);
            desktop.MainWindow = mainWindow;
            desktop.ShutdownRequested += (_, _) =>
            {
                shell.Prefs.Save();
                server?.Stop();
            };
            // Laisser Avalonia afficher la fenêtre avant toute opération serveur.
            mainWindow.Opened += async (_, _) =>
            {
                try { await shell.StartAsync(server); }
                catch (Exception ex)
                {
                    System.Diagnostics.Trace.WriteLine($"SCOLIA : échec du démarrage ({ex.GetType().Name}).");
                    shell.ReturnToPairingChooser(Platform.IsStoreBuild
                        ? "Le démarrage de SCOLIA a échoué. Vérifiez la connexion au serveur de l’établissement, puis réessayez."
                        : "Le démarrage de SCOLIA a échoué. Réessayez la configuration ou vérifiez le service SCOLIA dans Windows.");
                }
            };
        }
        else if (ApplicationLifetime is ISingleViewApplicationLifetime phone)
        {
            // Téléphone : une seule vue, en plein écran. Il rejoint le serveur de l'établissement sur le Wi-Fi, ou l'est lui-même.
            DataTemplates.Add(new ViewLocator());
            var saved = ConnectionStore.Load();
            var api = new ScoliaClient(saved?.Url is { } url ? new Uri(url) : ConnectionStore.LocalAddress);
            var shell = new ShellViewModel(api, Preferences.Load());
            phone.MainView = new MainView { DataContext = shell };
            // Android observe cette tâche : aucun écran blanc entre le logo et la configuration ou la connexion.
            // Une erreur reste visible et peut être réessayée, au lieu de perdre l'exception d'une tâche détachée.
            Platform.RetryStartup = () => Platform.StartupTask = shell.StartAsync(Platform.LocalServer);
            _ = Platform.RetryStartup();
        }
        base.OnFrameworkInitializationCompleted();
    }
}
