using System.Text.Json;
using Scolia.Transport;

namespace Scolia.Bureau.Infrastructure;

public sealed record RemoteConfiguration(RemoteLink Link, bool Host, string School, bool Enabled = true);

/// <summary>Configuration privée, séparée des paramètres LAN. Désactiver Internet ne coupe pas le Wi-Fi.</summary>
public static class RemoteConnection
{
    private static readonly string FilePath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SCOLIA", "liaison-distante.enc");
    private static RemoteHost? host;
    private static RemoteHost? backupHost;
    private static readonly object HostGate = new();
    public static bool Hosting { get { lock (HostGate) return host?.Connected == true || backupHost?.Connected == true; } }
    public static bool PrimaryHosting { get { lock (HostGate) return host?.Connected == true; } }
    public static bool BackupHosting { get { lock (HostGate) return backupHost?.Connected == true; } }
    /// <summary>Hôte lancé (connecté ou en reprise).</summary>
    public static bool HostRunning { get { lock (HostGate) return host is { Completion.IsCompleted: false } || backupHost is { Completion.IsCompleted: false }; } }
    /// <summary>Dernière raison d'échec de la connexion au relais, sans secret.</summary>
    public static string? HostFailure { get { lock (HostGate) return Hosting ? null : host?.LastConnectionFailure ?? backupHost?.LastConnectionFailure; } }
    public static int HostAttempts { get { lock (HostGate) return host?.Attempts ?? 0; } }
    /// <summary>Connexion au relais établie ou perdue (appelé hors du fil de l'interface).</summary>
    public static event Action? HostStateChanged;
    public static RemoteConfiguration? Load()
    {
        if (!File.Exists(FilePath)) return null;
        var saved = JsonSerializer.Deserialize<RemoteConfiguration>(SecretStore.Unprotect(File.ReadAllBytes(FilePath)));
        if (saved is not null && saved.Link.MigrateOfficialRelay() is { } migrated && migrated != saved.Link)
        {
            saved = saved with { Link = migrated };
            Save(saved);
        }
        if (saved is { Host: false, Enabled: true } && saved.Link.ExpiresUtc <= DateTime.UtcNow &&
            DevicePairingStore.Read(saved.Link.VirtualServer) is not null)
        {
            // L'ancien lien a une date limite, contrairement au poste déjà
            // autorisé. Réutiliser exactement la même salle et les mêmes clés.
            saved = saved with { Link = saved.Link with { ExpiresUtc = DateTime.MaxValue } };
            Save(saved);
        }
        return saved;
    }

    public static void Save(RemoteConfiguration configuration) => SecretStore.Save(FilePath, JsonSerializer.SerializeToUtf8Bytes(configuration));

    /// <summary>Retire uniquement la liaison cliente mémorisée ; ne touche jamais au relais hébergé par le serveur principal.</summary>
    public static bool ForgetClient()
    {
        try
        {
            if (Load() is { Host: true }) return false;
            if (File.Exists(FilePath)) File.Delete(FilePath);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException
            or JsonException) { return false; }
    }

    public static void StartHost(Uri localServer)
    {
        lock (HostGate)
        {
            StopHost();
            StartHostIfMissing(localServer);
        }
    }

    /// <summary>Restaure le relais sortant après un redémarrage, sans interrompre
    /// une connexion déjà en cours de reprise.</summary>
    public static void StartHostIfMissing(Uri localServer)
    {
        lock (HostGate)
        {
            // Une tâche terminée ne se reconnectera plus seule. Ne jamais redémarrer
            // l'autre voie lorsqu'elle est encore active ou en train de se rétablir.
            if (host is { Completion.IsCompleted: false } &&
                backupHost is { Completion.IsCompleted: false }) return;
            if (Load() is not { Host: true, Enabled: true } configuration) return;
            var link = configuration.Link.ExpiresUtc <= DateTime.UtcNow
                ? configuration.Link.Resume() : configuration.Link;
            if (link != configuration.Link) Save(configuration with { Link = link });
            if (host is null || host.Completion.IsCompleted)
            {
                host?.Dispose();
                host = new RemoteHost(link, localServer);
                host.StateChanged += () => HostStateChanged?.Invoke();
            }
            if (link.EffectiveBackupRelay is { } backup &&
                (backupHost is null || backupHost.Completion.IsCompleted))
            {
                backupHost?.Dispose();
                backupHost = new RemoteHost(link.Via(backup), localServer);
                backupHost.StateChanged += () => HostStateChanged?.Invoke();
            }
        }
    }

    /// <summary>Le changement de réseau accélère les reprises, sans remplacer les connexions saines.</summary>
    public static void NotifyNetworkAvailable()
    {
        lock (HostGate)
        {
            host?.RequestReconnect();
            backupHost?.RequestReconnect();
        }
    }

    public static void StopHost()
    {
        lock (HostGate)
        {
            host?.Dispose();
            backupHost?.Dispose();
            host = null;
            backupHost = null;
        }
    }
    public static void Disable()
    {
        StopHost();
        if (Load() is { } current) Save(current with { Enabled = false });
    }
}
