using System.Text.Json;

namespace Scolia.Bureau.Infrastructure;

/// <summary>
/// Connexion de ce poste : il est lui-même le serveur de l'établissement (« local »), ou il est relié au serveur
/// d'un autre ordinateur (« distant »). L'établissement est mémorisé : si l'adresse du serveur change, il est retrouvé.
/// </summary>
public sealed record ConnectionSettings(string Mode, string? Url = null, string? SchoolId = null, string? School = null, string? Machine = null,
    bool LanPromptDone = false, string? CacheUrl = null)
{
    public const string Local = "local";
    public const string Remote = "distant";
    public const string Internet = "internet";

    public bool IsRemote => Mode == Remote && Url is not null;
}

/// <summary>Enregistre la connexion du poste dans le dossier de l'utilisateur.</summary>
public static class ConnectionStore
{
    private static readonly string DefaultFilePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SCOLIA", "connexion.json");
    private static readonly AsyncLocal<string?> ScopedPath = new();
    private static string FilePath => ScopedPath.Value ?? DefaultFilePath;

    // Les tests d'intégration peuvent isoler leur configuration, sans toucher au
    // fichier personnel ni aux tests exécutés en parallèle.
    internal static IDisposable UseIsolatedFile(string filePath)
    {
        var previous = ScopedPath.Value;
        ScopedPath.Value = filePath;
        return new RestorePath(previous);
    }

    private sealed class RestorePath(string? previous) : IDisposable
    {
        public void Dispose() => ScopedPath.Value = previous;
    }

    public static ConnectionSettings? Load()
    {
        try
        {
            return File.Exists(FilePath) ? JsonSerializer.Deserialize<ConnectionSettings>(File.ReadAllText(FilePath)) : null;
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { return null; }
    }

    // Métadonnées LAN uniquement. Aucun secret, cookie ou invitation ne figure
    // dans ce catalogue ; le droit de jumelage reste protégé séparément.
    private static readonly object ProfilesGate = new();
    private static string ProfilesPath => Path.Combine(Path.GetDirectoryName(FilePath)!, "etablissements-memorises.json");

    internal static IReadOnlyList<ConnectionSettings> RememberedSchools()
    {
        lock (ProfilesGate)
        {
            try
            {
                var rows = File.Exists(ProfilesPath)
                    ? JsonSerializer.Deserialize<List<ConnectionSettings>>(File.ReadAllText(ProfilesPath)) : [];
                return (rows ?? []).Where(IsValidProfile).ToArray();
            }
            catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { return []; }
        }
    }

    private static bool IsValidProfile(ConnectionSettings settings) =>
        settings is { IsRemote: true } && Guid.TryParse(settings.SchoolId, out var id) && id != Guid.Empty &&
        Uri.TryCreate(settings.Url, UriKind.Absolute, out var endpoint) && endpoint.Scheme == "http" &&
        !endpoint.IsLoopback && endpoint.UserInfo.Length == 0 && endpoint.AbsolutePath == "/" &&
        endpoint.Query.Length == 0 && endpoint.Fragment.Length == 0 &&
        PairingCode.IsAllowed(endpoint.Host) && !TailscaleEndpoint.IsTailnetAddress(endpoint);

    internal static bool RememberAuthenticatedLan(ConnectionSettings settings)
    {
        if (!IsValidProfile(settings)) return false;
        lock (ProfilesGate)
        {
            var profiles = RememberedSchools().ToList();
            // Un autre établissement au même endpoint ne doit ni remplacer
            // son historique ni hériter de ses autorisations.
            if (profiles.Any(p => p.Url == settings.Url && p.SchoolId != settings.SchoolId ||
                p.SchoolId != settings.SchoolId && (p.CacheUrl ?? p.Url) == (settings.CacheUrl ?? settings.Url))) return false;
            profiles.RemoveAll(p => p.SchoolId == settings.SchoolId);
            profiles.Add(settings);
            string? temporary = null;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(ProfilesPath)!);
                temporary = ProfilesPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
                File.WriteAllText(temporary, JsonSerializer.Serialize(profiles));
                File.Move(temporary, ProfilesPath, overwrite: true);
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
            finally
            {
                if (temporary is not null)
                    try { File.Delete(temporary); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
        }
    }

    public static void Save(ConnectionSettings settings) => _ = TrySave(settings);

    /// <summary>Oublie seulement la connexion enregistrée sur ce poste ; ne détruit aucune base scolaire.</summary>
    public static bool TryForget()
    {
        try { if (File.Exists(FilePath)) File.Delete(FilePath); return true; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>
    /// Écriture atomique du serveur mémorisé : éviter qu'une coupure pendant l'écriture
    /// tronque le fichier et fasse perdre la connexion de l'établissement au redémarrage.
    /// La connexion Tailscale avertit l'utilisateur si la sauvegarde n'a pas abouti.
    /// </summary>
    public static bool TrySave(ConnectionSettings settings)
    {
        string? temporary = null;
        try
        {
            var folder = Path.GetDirectoryName(FilePath)!;
            Directory.CreateDirectory(folder);
            temporary = Path.Combine(folder, $"connexion-{Guid.NewGuid():N}.tmp");
            File.WriteAllText(temporary, JsonSerializer.Serialize(settings));
            File.Move(temporary, FilePath, overwrite: true);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
        finally
        {
            if (temporary is not null)
                try { File.Delete(temporary); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    /// <summary>
    /// Les clients historiques programment leur reprise en mode distant ou
    /// Internet. En mode local (ou sans route héritée), seule une autorisation
    /// centrale déjà vérifiée peut déclencher le travail de fond.
    /// Un mode inconnu ne doit pas créer une nouvelle route réseau.
    /// </summary>
    /// <summary>
    /// Une tâche locale peut être programmée sans PC principal lorsque
    /// l'appareil possède soit une session D1 approuvée, soit des opérations
    /// chiffrées et une délégation de dépôt cloud encore utilisable.
    /// Une configuration inconnue ne déclenche jamais de trafic réseau.
    /// </summary>
    public static bool ShouldScheduleBackgroundSync(string? mode,
        bool approvedCentralSession, bool delegatedMailboxPending = false) =>
        mode is ConnectionSettings.Remote or ConnectionSettings.Internet ||
        ((approvedCentralSession || delegatedMailboxPending) &&
         (mode is null or ConnectionSettings.Local));

    /// <summary>Vrai si ce poste porte déjà la base d'un établissement : il en est le serveur.</summary>
    public static bool HasLocalData() => File.Exists(Path.Combine(PosteAdmin.DataFolder(), "scolia.db"));

    /// <summary>Une IP peut changer ; l'identité du cache local reste celle du premier jumelage prouvé.</summary>
    public static Uri CacheAddress(Uri current)
    {
        var saved = Load();
        return saved is { IsRemote: true, CacheUrl: { Length: > 0 } url } &&
               Uri.TryCreate(url, UriKind.Absolute, out var original) ? original : current;
    }

    /// <summary>Adresse du serveur de ce poste.</summary>
    public static Uri LocalAddress => new($"http://localhost:{PosteAdmin.Port()}/");
}
