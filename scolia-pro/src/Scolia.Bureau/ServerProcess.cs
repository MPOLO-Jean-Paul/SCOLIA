using System.Diagnostics;

namespace Scolia.Bureau;

/// <summary>Serveur SCOLIA livré dans le même dossier que l'application native. Démarré seulement s'il n'est pas déjà actif.</summary>
public sealed class ServerProcess(int port, string? executablePath = null, Func<bool>? serviceInstalled = null) : Infrastructure.ILocalServer
{
    private readonly object gate = new();
    private Process? process;
    private System.Threading.Timer? watchdog;
    private bool keepServing;
    private string? startError;
    private string? serviceDiagnostic;
    private string Executable => executablePath ?? Infrastructure.PosteAdmin.ServerExecutable;
    private bool ManagedByService() => serviceInstalled?.Invoke() ??
        (OperatingSystem.IsWindows() && Infrastructure.PosteAdmin.ServiceInstalled());

    public string? StartFailure
    {
        get
        {
            lock (gate)
            {
                if (startError is not null) return startError;
                if (keepServing && process is { HasExited: true })
                    return $"SCOLIA-Serveur.exe s'est arrêté (code {process.ExitCode}). Vérifiez les journaux Windows.";
                return null;
            }
        }
    }

    public string? Diagnostic
    {
        get { lock (gate) return StartFailure ?? serviceDiagnostic; }
    }

    /// <summary>La disponibilité du serveur ne dépend pas de l'état visuel de la fenêtre.</summary>
    public static bool ShouldRestore(bool configuredAsServer, bool intentionalStop, bool processAlive)
        => configuredAsServer && !intentionalStop && !processAlive;

    public void Start()
    {
        lock (gate)
        {
            keepServing = true;
            startError = null;
            serviceDiagnostic = null;
            try
            {
                // Le service installé doit rester l'unique propriétaire de la base.
                if (ManagedByService())
                {
                    serviceDiagnostic = "Le service Windows SCOLIA est installé. Vérifiez son état dans Services (services.msc).";
                    return;
                }
                LaunchIfMissing();
                if (startError is not null) return;
            }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception
                or IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                startError = $"Impossible de lancer SCOLIA-Serveur.exe ({ex.GetType().Name}). Vérifiez l'installation et les autorisations.";
                Trace.WriteLine($"SCOLIA : {startError}");
                return;
            }
            // Le contrôleur est indépendant de la fenêtre : réduire SCOLIA ne suspend
            // pas la supervision du serveur. Un service Windows installé assure lui-même
            // sa reprise via le gestionnaire de services.
            watchdog ??= new System.Threading.Timer(_ => CheckInBackground(), null,
                TimeSpan.FromSeconds(15), TimeSpan.FromSeconds(15));
        }
    }

    private void LaunchIfMissing()
    {
        var exe = Executable;
        if (process is { HasExited: false }) return;
        if (!File.Exists(exe))
        {
            startError = "SCOLIA-Serveur.exe est introuvable. Utilisez l'installation Windows complète du poste principal, pas le client seul.";
            return;
        }
        process?.Dispose();
        process = null;
        var info = new ProcessStartInfo(exe)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = AppContext.BaseDirectory,
        };
        info.Environment["Scolia__Reseau__Port"] = port.ToString(System.Globalization.CultureInfo.InvariantCulture);
        info.Environment["Scolia__OuvrirNavigateur"] = "false";
        info.Environment["Scolia__Icone"] = "false";
        process = Process.Start(info);
        startError = process is null ? "Windows n'a pas créé le processus SCOLIA-Serveur.exe." : null;
    }

    private void CheckInBackground()
    {
        lock (gate)
        {
            var saved = Infrastructure.ConnectionStore.Load();
            var locallyConfigured = saved?.Mode == Infrastructure.ConnectionSettings.Local
                || (saved is null && Infrastructure.ConnectionStore.HasLocalData());
            if (!ShouldRestore(locallyConfigured, !keepServing, process is { HasExited: false })) return;
            try
            {
                // Ne pas démarrer un second hébergeur si Windows supervise le service.
                if (ManagedByService()) return;
                LaunchIfMissing();
            }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception
                or IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                startError = $"Impossible de relancer SCOLIA-Serveur.exe ({ex.GetType().Name}).";
                Trace.WriteLine($"SCOLIA : {startError}");
            }
        }
    }

    /// <summary>
    /// Relance le serveur de ce dossier pour qu'il prenne un nouveau réglage réseau tout de suite.
    /// Un serveur lancé par une autre session de SCOLIA sur ce poste est relancé aussi.
    /// </summary>
    public void Restart()
    {
        Stop();
        var exe = Executable;
        foreach (var other in Process.GetProcessesByName("SCOLIA-Serveur"))
        {
            try
            {
                if (string.Equals(other.MainModule?.FileName, exe, StringComparison.OrdinalIgnoreCase))
                {
                    other.Kill(entireProcessTree: true);
                    other.WaitForExit(10000);
                }
            }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { }
            finally { other.Dispose(); }
        }
        process?.WaitForExit(10000);
        process = null;
        Start();
    }

    /// <summary>Arrête le serveur seulement s'il a été lancé par cette application.</summary>
    public void Stop()
    {
        lock (gate)
        {
            // Seul l'arrêt explicite de SCOLIA ou la sortie du mode serveur coupe
            // le processus. La réduction ou le verrouillage de Windows ne l'appelle pas.
            keepServing = false;
            watchdog?.Dispose();
            watchdog = null;
            if (process is { HasExited: false }) process.Kill(entireProcessTree: true);
        }
    }
}
