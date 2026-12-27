using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Scolia.Bureau.Api;

namespace Scolia.Bureau.Infrastructure;

/// <summary>Opération faite hors ligne, en attente d'envoi à l'ordinateur principal.</summary>
public sealed class OutboxItem
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    /// <summary>Clé d'idempotence : le serveur n'applique l'opération qu'une fois, même renvoyée après une coupure.</summary>
    public string Key { get; set; } = string.Empty;
    public string Method { get; set; } = "POST";
    public string Path { get; set; } = string.Empty;
    public string Body { get; set; } = "{}";
    public string Label { get; set; } = string.Empty;
    public string User { get; set; } = string.Empty;
    public DateTime CreatedAt { get; set; } = DateTime.Now;
    /// <summary>Motif du refus du serveur, pour une opération passée en conflit.</summary>
    public string? Error { get; set; }
    /// <summary>Copie chiffrée déposée en ligne : le serveur l'appliquera même si cet appareil ne le revoit pas.</summary>
    public bool Deposited { get; set; }
    /// <summary>Une copie restaurée peut être antérieure à une opération déjà encaissée; ne jamais la rejouer.</summary>
    public bool RecoveryReviewRequired { get; set; }
}

/// <summary>Session gardée pour se connecter sans réseau : le compte, ses droits et l'empreinte du mot de passe.</summary>
public sealed class OfflineCredential
{
    public string UserName { get; set; } = string.Empty;
    public string Salt { get; set; } = string.Empty;
    public string Hash { get; set; } = string.Empty;
    public string Session { get; set; } = string.Empty;
    public DateTime SavedAt { get; set; }
    public string SessionCookie { get; set; } = string.Empty;
}

/// <summary>
/// Données de l'établissement gardées sur cet appareil, pour continuer à travailler quand l'ordinateur principal
/// est éteint ou hors de portée du Wi-Fi :
/// les dernières pages lues (par utilisateur), les opérations faites hors ligne dans l'ordre, celles que le
/// serveur a refusées au retour, et de quoi se reconnecter sans réseau.
/// Tout est rangé par serveur : un appareil relié à deux établissements ne mélange rien.
/// </summary>
public sealed class OfflineStore
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = false };
    private readonly object gate = new();
    private readonly string root;
    private readonly OfflineDatabase database;

    public OfflineStore(Uri server, string? baseFolder = null)
    {
        var name = $"{server.Host}_{server.Port}".Replace(':', '_');
        root = Path.Combine(baseFolder ?? DefaultFolder, name);
        Directory.CreateDirectory(root);
        database = new OfflineDatabase(root);
        MigrateJournal();
    }

    // Marque de l'ancienne salle/autorité, persistante pour le moteur de fond.
    // Ne supprime jamais les opérations : elles restent à rapprocher manuellement.
    private const string RetiredAuthorityKey = "authority:retired:v1";
    public bool IsAuthorityRetired => database.Read(RetiredAuthorityKey) == "1";
    public void MarkAuthorityRetired() => database.Write(RetiredAuthorityKey, "1");

    public static string DefaultFolder { get; set; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SCOLIA", "hors-ligne");

    /// <summary>Utilisateur dont les pages sont gardées : chaque compte ne relit que ce qu'il a lui-même consulté.</summary>
    private string currentUser = string.Empty;
    private long searchRevision;
    private readonly object readSnapshotSync = new();
    private long readGeneration;
    public long ReadGeneration => System.Threading.Interlocked.Read(ref readGeneration);
    public string User
    {
        get => System.Threading.Volatile.Read(ref currentUser);
        set
        {
            var previous = System.Threading.Interlocked.Exchange(ref currentUser, value ?? string.Empty);
            if (!string.Equals(previous, value, StringComparison.Ordinal))
            {
                System.Threading.Interlocked.Increment(ref readGeneration);
                System.Threading.Interlocked.Increment(ref searchRevision);
            }
        }
    }

    /// <summary>
    /// Révision locale du registre, utilisée pour ne pas reparcourir 10 000
    /// apprenants à chaque frappe. Tout changement de compte invalide l'index.
    /// </summary>
    // Dernière décision de lecture seule reçue du serveur de l'établissement.
    // Un poste hors ligne ne peut pas contourner une restriction déjà connue.
    private static string LicenceKeyFor(string account) =>
        "license:read-only:" + Convert.ToHexString(SHA256.HashData(
            Encoding.UTF8.GetBytes(account.Trim().ToUpperInvariant())));
    public bool IsLicenseReadOnlyFor(string account) =>
        !string.IsNullOrWhiteSpace(account) &&
        database.Read(LicenceKeyFor(account)) == "1";
    public void SaveLicenseReadOnlyFor(string account, bool restricted)
    {
        if (string.IsNullOrWhiteSpace(account)) return;
        database.Write(LicenceKeyFor(account), restricted ? "1" : "0");
    }

    public long SearchRevision => System.Threading.Interlocked.Read(ref searchRevision);

    private string OutboxFile => "envois.json";
    private string ConflictFile => "conflits.json";
    private string CredentialFile => "session.json";
    private const string LastAccountKey = "dernier-compte";
    private const string KnownAccountsKey = "comptes-connus:v1";
    private const string ForgottenAccountsKey = "comptes-retires:v1";
    private static string CredentialKeyFor(string account) =>
        "session:" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(account.Trim().ToUpperInvariant())));
    // Autorisation de reprise du pilote central liée à la session LOCALE.
    // Une fermeture volontaire la désactive sans effacer le jumelage ECDSA
    // ni les opérations en attente. L'absence de clé vaut toujours false.
    private static string CentralBackgroundKeyFor(string account) =>
        "central:background:authorized:" + Convert.ToHexString(
            SHA256.HashData(Encoding.UTF8.GetBytes(account.Trim().ToUpperInvariant())));

    public bool CanSyncCentralInBackgroundFor(string account) =>
        !string.IsNullOrWhiteSpace(account) &&
        database.Read(CentralBackgroundKeyFor(account)) == "1";

    /// <summary>Le travail de fond ne se fie pas au seul drapeau de reprise :
    /// la session locale enregistrée doit aussi autoriser les catalogues de gestion.
    /// Le serveur central revérifie ensuite les droits actuels.</summary>
    public bool CanRefreshCentralCatalogInBackgroundFor(string account)
    {
        if (!CanSyncCentralInBackgroundFor(account)) return false;
        var credential = ReadCredentialFor(account);
        if (credential is null) return false;
        var session = JsonSerializer.Deserialize<SessionDto>(credential.Session, Api.Json.Options);
        return session is { MustChangePassword: false } &&
            string.Equals(session.UserName, account, StringComparison.OrdinalIgnoreCase) &&
            session.Role.ToLowerInvariant() is ("secretariat" or "administrateur" or "direction") &&
            session.Permissions.Contains(Scolia.Bureau.Ribbon.Perm.SettingsWrite);
    }

    public void SetCentralBackgroundAllowedFor(string account, bool allowed)
    {
        if (string.IsNullOrWhiteSpace(account))
            throw new ArgumentException("Compte de synchronisation requis.", nameof(account));
        database.Write(CentralBackgroundKeyFor(account), allowed ? "1" : "0");
    }


    private sealed record SavedPage(string Json, DateTime SavedAt, string? Path = null);

    // Point de reprise propre au compte et à cet établissement, conservé dans SQLite chiffré.
    // L'époque change au redémarrage du serveur : aucune révision ne peut être confondue.
    private static string SyncKeyFor(string user) =>
        "sync:revision:" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(user.ToUpperInvariant())));
    public string? ReadSyncCheckpointFor(string user) =>
        string.IsNullOrWhiteSpace(user) ? null : database.Read(SyncKeyFor(user));
    public void SaveSyncCheckpointFor(string user, string checkpoint)
    {
        if (string.IsNullOrWhiteSpace(user)) return;
        database.Write(SyncKeyFor(user), checkpoint);
    }

    // Dernière vérification authentifiée de la file, distincte du téléchargement
    // complet des dossiers. Jamais mise à jour par une simple sonde réseau.
    private static string QueueVerificationKeyFor(string user) =>
        "sync:queue-verified:" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(user)));

    public DateTime? ReadQueueVerificationFor(string user)
    {
        if (string.IsNullOrWhiteSpace(user)) return null;
        return DateTime.TryParseExact(database.Read(QueueVerificationKeyFor(user)), "O",
            System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.RoundtripKind, out var verified) ? verified : null;
    }

    public void MarkQueueVerifiedFor(string user, DateTime utc)
    {
        if (string.IsNullOrWhiteSpace(user) || utc.Kind != DateTimeKind.Utc) return;
        var key = QueueVerificationKeyFor(user);
        // La vérification et la lecture de la file sont atomiques même avec
        // plusieurs instances du journal : un dépôt concurrent reste en attente.
        lock (gate) database.Update([OutboxFile, key], values =>
        {
            if (Decode(values[OutboxFile]).Any(i => i.User == user)) return;
            var previous = values[key];
            if (!DateTime.TryParseExact(previous, "O", System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.RoundtripKind, out var time) || utc > time)
                values[key] = utc.ToString("O", System.Globalization.CultureInfo.InvariantCulture);
        });
    }

    // Curseur de préparation indépendant du flux "api/revision" et de l'outbox.
    // Portée : emplacement du serveur (root), compte (haché), révision et droits.
    // Seules les ressources obtenues intégralement sont marquées, APRÈS la
    // sauvegarde réussie dans SQLite chiffré. Aucune liste d'élèves n'est exportée.
    // Cloisonner les révisions de préparation par usage : une session disposant
    // à la fois de droits scolaires et enseignants doit pouvoir répliquer ses
    // deux espaces sans invalider le curseur de l'autre.
    // v4 démarre une validation fraîche, sans effacer aucun cliché ni journal.
    private static string PreparedScopeFor(string revision) =>
        revision.EndsWith("|enseignant", StringComparison.Ordinal) ? "enseignant" :
        revision.EndsWith("|finances", StringComparison.Ordinal) ? "finances" : "dossiers";

    private static string PreparedPrefixFor(string user, string revision) =>
        "preparation:v4:" + Convert.ToHexString(
            SHA256.HashData(Encoding.UTF8.GetBytes(user.Trim().ToUpperInvariant()))) +
        ":" + PreparedScopeFor(revision) + ":";

    private static string PreparedRevisionKeyFor(string user, string revision) =>
        PreparedPrefixFor(user, revision) + "revision";

    private static string PreparedResourceKeyFor(string user, string revision, string path) =>
        PreparedPrefixFor(user, revision) + "done:" + Convert.ToHexString(
            SHA256.HashData(Encoding.UTF8.GetBytes(path)));

    /// <summary>
    /// Lorsqu'un nouvel état serveur arrive, repartir sur une validation complète
    /// mais uniquement pour cette révision. Ne pas modifier le contenu du cache :
    /// les GET/304 ne récupèrent pas à nouveau les JSON identiques.
    /// </summary>
    public void BeginPreparationFor(string user, string revision)
    {
        if (string.IsNullOrWhiteSpace(user) || string.IsNullOrWhiteSpace(revision))
            throw new ArgumentException("Compte et révision de préparation requis.");
        lock (gate)
        {
            if (database.Read(PreparedRevisionKeyFor(user, revision)) == revision) return;
            database.DeletePrefix(PreparedPrefixFor(user, revision));
            database.Write(PreparedRevisionKeyFor(user, revision), revision);
        }
    }

    /// <summary>Vrai seulement si cette ressource a déjà été vérifiée pour cette
    /// révision ET demeure physiquement dans le cache du compte.</summary>
    public bool WasPreparedFor(string user, string revision, string path)
    {
        if (string.IsNullOrWhiteSpace(user) || string.IsNullOrWhiteSpace(path) ||
            string.IsNullOrWhiteSpace(revision)) return false;
        return database.Read(PreparedRevisionKeyFor(user, revision)) == revision
            && database.Read(PreparedResourceKeyFor(user, revision, path)) == "ok";
    }

    /// <summary>Écriture durable après réception complète ; l'arrêt du programme,
    /// une perte réseau ou un nouveau login conservent cette marque.</summary>
    public void MarkPreparedFor(string user, string revision, string path)
    {
        if (string.IsNullOrWhiteSpace(user) || string.IsNullOrWhiteSpace(revision) ||
            string.IsNullOrWhiteSpace(path)) return;
        lock (gate)
        {
            if (database.Read(PreparedRevisionKeyFor(user, revision)) == revision)
                database.Write(PreparedResourceKeyFor(user, revision, path), "ok");
        }
    }

    /// <summary>Une réponse HTTP 304 confirme la fraîcheur, sans réécrire l'index ni re-télécharger.</summary>
    public void TouchPageFor(string user, string path, string json)
    {
        if (string.IsNullOrWhiteSpace(user)) return;
        database.Write(PageKeyFor(user, path),
            JsonSerializer.Serialize(new SavedPage(json, DateTime.Now, path), Json));
    }
    private static string PagePrefixFor(string account) =>
        "page:" + Convert.ToHexString(SHA256.HashData(
            Encoding.UTF8.GetBytes(account.Trim().ToUpperInvariant()))) + ":";
    private string PagePrefix => PagePrefixFor(User);

    /// <summary>Retire les copies de consultation après une modification des droits, sans toucher aux opérations à envoyer.</summary>
    public void InvalidateReadSnapshotsFor(string account)
    {
        if (string.IsNullOrWhiteSpace(account)) return;
        lock (readSnapshotSync)
        {
            System.Threading.Interlocked.Increment(ref readGeneration);
            var prefix = PagePrefixFor(account);
            // La réplique des sections contient aussi sa file durable. Elle
            // reste cloisonnée et ses lectures passent par les droits actuels.
            database.DeletePrefixExcept(prefix, value =>
            {
                try
                {
                    var path = JsonSerializer.Deserialize<SavedPage>(value, Json)?.Path;
                    return path is not null &&
                        (path.StartsWith(CentralSectionReplica.CachePathPrefix, StringComparison.Ordinal) ||
                         path.StartsWith(CentralCatalogAccess.KeyPrefix, StringComparison.Ordinal));
                }
                catch (JsonException) { return false; }
            });
            // Une révision déjà synchronisée ne suffit plus après la suppression
            // des copies : même si le serveur n'a pas changé, il faut les préparer
            // de nouveau avec les permissions actuelles de ce compte.
            database.Delete(SyncKeyFor(account));
            foreach (var scope in new[] { "droits|dossiers", "droits|finances", "droits|enseignant" })
                database.DeletePrefix(PreparedPrefixFor(account, scope));
            var legacy = Path.Combine(root, "pages", Safe(account));
            if (Directory.Exists(legacy)) Directory.Delete(legacy, recursive: true);
            System.Threading.Interlocked.Increment(ref searchRevision);
        }
    }

    /// <summary>Une réponse commencée avec les anciens droits ne recrée pas les copies retirées.</summary>
    public void SaveReadSnapshotFor(string account, string path, string json, bool unchanged, long generation)
    {
        lock (readSnapshotSync)
        {
            if (generation != ReadGeneration) return;
            if (unchanged) TouchPageFor(account, path, json);
            else SavePageFor(account, path, json);
        }
    }
    private static string PageKeyFor(string user, string path) =>
        "page:" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(user.ToUpperInvariant()))) +
        ":" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(path)));
    /// <summary>
    /// Pages locales à réactualiser, les plus anciennes d'abord. Un classement par hash SQLite
    /// retraitait toujours les mêmes 32 pages et laissait les autres périmées indéfiniment.
    /// La lecture reste bornée aux 2048 chemins du compte courant ; le travail réseau est
    /// limité séparément (24 pages par exécution WorkManager).
    /// </summary>
    public IReadOnlyList<string> CachedPaths(int limit = 32)
    {
        if (string.IsNullOrWhiteSpace(User) || limit <= 0) return [];
        return database.ReadPrefix(PagePrefix, 2048)
            .Select(text =>
            {
                try { return JsonSerializer.Deserialize<SavedPage>(text, Json); }
                catch (JsonException) { return null; }
            })
            .OfType<SavedPage>()
            .Where(p => p.Path is { Length: > 0 } path &&
                path.StartsWith("api/", StringComparison.Ordinal) &&
                path != "api/etablissement/logo")
            .OrderBy(p => p.SavedAt)
            .ThenBy(p => p.Path!, StringComparer.Ordinal)
            .Take(Math.Min(limit, 128))
            .Select(p => p.Path!)
            .ToList();
    }

    /// <summary>Pages chiffrées dans SQLite ; les anciennes pages sont migrées à leur première lecture.</summary>
    public void SavePage(string path, string json) => SavePageFor(User, path, json);

    /// <summary>
    /// Récupère des pages de registre en une requête SQLite puis reconstitue
    /// uniquement les clés du compte courant. Compatible avec l'ancien cache
    /// JSON individuel encore présent après une migration non destructive.
    /// </summary>
    public IReadOnlyDictionary<string, string> ReadPages(IReadOnlyList<string> paths)
    {
        var account = User;
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        if (account.Length == 0 || paths.Count == 0) return result;
        var keys = paths.Select(path => (Path: path, Key: PageKeyFor(account, path))).ToArray();
        var saved = database.ReadMany(keys.Select(x => x.Key).ToArray());
        foreach (var item in keys)
        {
            if (!string.Equals(account, User, StringComparison.Ordinal)) break;
            if (saved.TryGetValue(item.Key, out var stored))
            {
                var page = JsonSerializer.Deserialize<SavedPage>(stored, Json)
                    ?? throw new InvalidDataException("Cache local invalide.");
                result[item.Path] = page.Json;
                continue;
            }
            // Migration à la demande, uniquement si la page existait réellement.
            var file = Path.Combine(root, "pages", Safe(account),
                Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(item.Path)))[..32] + ".json");
            if (!File.Exists(file)) continue;
            var json = File.ReadAllText(file);
            SavePageFor(account, item.Path, json);
            ArchiveLegacy(file);
            result[item.Path] = json;
        }
        return result;
    }

    /// <summary>
    /// Écrit sous le compte qui a déclenché la requête HTTP. Une connexion à
    /// un autre compte pendant l'attente réseau ne peut pas transférer ses données.
    /// </summary>
    public void SavePageFor(string user, string path, string json)
    {
        if (string.IsNullOrWhiteSpace(user)) return;
        database.Write(PageKeyFor(user, path),
            JsonSerializer.Serialize(new SavedPage(json, DateTime.Now, path), Json));
        if (string.Equals(user, User, StringComparison.Ordinal) &&
            (path.StartsWith("api/apprenants", StringComparison.Ordinal) ||
             path == "api/etablissement/promotions"))
            System.Threading.Interlocked.Increment(ref searchRevision);
    }

    /// <summary>
    /// Lecture-modification-écriture atomique d'une page JSON chiffrée.
    /// SQLite sérialise les transactions même si deux instances du client
    /// utilisent le même fichier hors-ligne.db. Une relève réseau ne peut
    /// donc pas écraser une opération ajoutée pendant une attente HTTP.
    /// Le callback doit rester synchrone et ne doit pas effectuer de réseau.
    /// </summary>
    public string UpdatePageFor(string user, string path, Func<string?, string> change)
    {
        if (string.IsNullOrWhiteSpace(user) || string.IsNullOrWhiteSpace(path))
            throw new ArgumentException("Compte et chemin de cache obligatoires.");
        ArgumentNullException.ThrowIfNull(change);
        var key = PageKeyFor(user, path);
        string? updated = null;
        database.Update([key], values =>
        {
            string? previous = null;
            if (values[key] is { Length: > 0 } stored)
            {
                var page = JsonSerializer.Deserialize<SavedPage>(stored, Json)
                    ?? throw new InvalidDataException("Cache local invalide.");
                previous = page.Json;
            }
            updated = change(previous)
                ?? throw new InvalidDataException("Mise à jour du cache invalide.");
            values[key] = JsonSerializer.Serialize(
                new SavedPage(updated, DateTime.Now, path), Json);
        });
        if (string.Equals(user, User, StringComparison.Ordinal) &&
            (path.StartsWith("api/apprenants", StringComparison.Ordinal) ||
             path == "api/etablissement/promotions"))
            System.Threading.Interlocked.Increment(ref searchRevision);
        return updated ?? throw new InvalidDataException("Cache local non enregistré.");
    }

    public (string Json, DateTime SavedAt)? ReadPage(string path) =>
        ReadSnapshotFor(User, path, ReadGeneration);

    /// <summary>Lecture capturée avant de quitter l'UI : ne lit ni ne migre une page dans un autre compte.</summary>
    internal (string Json, DateTime SavedAt)? ReadSnapshotFor(string account, string path, long generation)
    {
        lock (readSnapshotSync)
        {
            bool SameScope() => account.Length > 0 && string.Equals(account, User, StringComparison.Ordinal)
                && generation == ReadGeneration;
            if (!SameScope()) return null;
            var key = PageKeyFor(account, path);
            if (database.Read(key) is { } text)
            {
                var page = JsonSerializer.Deserialize<SavedPage>(text, Json) ?? throw new InvalidDataException("Cache local invalide.");
                return SameScope() ? (page.Json, page.SavedAt) : null;
            }
            var file = Path.Combine(root, "pages", Safe(account),
                Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(path)))[..32] + ".json");
            if (!File.Exists(file)) return null;
            var json = File.ReadAllText(file);
            var savedAt = File.GetLastWriteTime(file);
            if (!SameScope()) return null;
            database.Write(key, JsonSerializer.Serialize(new SavedPage(json, savedAt, path), Json));
            ArchiveLegacy(file);
            return SameScope() ? (json, savedAt) : null;
        }
    }

    /// <summary>
    /// Un 403/404 du serveur invalide la copie locale de cette ressource :
    /// la conservation hors ligne ne doit pas contourner une révocation explicite.
    /// Le compte d'origine est conservé pour éviter d'effacer la copie d'un autre utilisateur.
    /// </summary>
    public void RemovePageFor(string user, string path)
    {
        if (string.IsNullOrWhiteSpace(user) || string.IsNullOrWhiteSpace(path)) return;
        database.Delete(PageKeyFor(user, path));
        if (string.Equals(user, User, StringComparison.Ordinal) &&
            path.StartsWith("api/apprenants", StringComparison.Ordinal))
            System.Threading.Interlocked.Increment(ref searchRevision);
        // Éviter la réimportation de l'ancien cache JSON après une suppression serveur.
        var legacy = Path.Combine(root, "pages", Safe(user),
            Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(path)))[..32] + ".json");
        if (File.Exists(legacy)) File.Delete(legacy);
    }

    public IReadOnlyList<OutboxItem> Outbox() => Load(OutboxFile).Where(i => i.User == User).ToList();
    public IReadOnlyList<OutboxItem> OutboxFor(string user) => Load(OutboxFile).Where(i => i.User == user).ToList();

    /// <summary>
    /// Comptes possédant des opérations non déposées ET un accès de dépôt
    /// déjà remis par le serveur. Une seule lecture du journal partagé évite
    /// de manquer les opérations d'un collègue lorsque l'écran est fermé.
    /// Ce résultat n'accorde aucun droit supplémentaire : le dépôt valide
    /// encore la délégation existante et le serveur revalide les permissions.
    /// </summary>
    public IReadOnlyList<string> AccountsAwaitingCloudDeposit()
    {
        return Load(OutboxFile)
            .Where(item => !item.Deposited && !string.IsNullOrWhiteSpace(item.User))
            .Select(item => item.User)
            .Distinct(StringComparer.Ordinal)
            .Where(account => !string.IsNullOrWhiteSpace(ReadCloudAccessFor(account)))
            .ToArray();
    }

    /// <summary>
    /// Comptes dont la boîte cloud contient des opérations DÉJÀ déposées,
    /// dont on peut lire l'issue indépendamment de l'ancien PC. Le filtre de
    /// délégation valide est appliqué ensuite par ScoliaClient.
    /// </summary>
    public IReadOnlyList<string> AccountsAwaitingCloudOutcome() =>
        Load(OutboxFile)
            .Where(item => item.Deposited && !string.IsNullOrWhiteSpace(item.User))
            .Select(item => item.User)
            .Distinct(StringComparer.Ordinal)
            .Where(account => !string.IsNullOrWhiteSpace(ReadCloudAccessFor(account)))
            .ToArray();

    /// <summary>L'opération est en sécurité en ligne : elle reste dans la file jusqu'à son issue.</summary>
    public void MarkDepositedFor(string user, string id) => Change((pending, _) =>
    {
        foreach (var item in pending.Where(i => i.Id == id && i.User == user)) item.Deposited = true;
    });

    // Accès de dépôt en ligne remis par le serveur au compte (jeton, clé de dépôt, délégation signée),
    // gardé dans la base locale chiffrée et propre à chaque compte.
    private static string CloudKeyFor(string user) =>
        "nuage:depot:" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(user.Trim().ToUpperInvariant())));
    public string? ReadCloudAccessFor(string user) =>
        string.IsNullOrWhiteSpace(user) ? null : database.Read(CloudKeyFor(user));
    public void SaveCloudAccessFor(string user, string json)
    {
        if (string.IsNullOrWhiteSpace(user)) return;
        database.Write(CloudKeyFor(user), json);
    }
    public IReadOnlyList<OutboxItem> Conflicts() => Load(ConflictFile).Where(i => i.User == User).ToList();

    public void Enqueue(OutboxItem item)
    {
        if (string.IsNullOrEmpty(item.User)) item.User = User;
        Change((pending, _) =>
        {
            if (pending.Any(i => i.Id == item.Id)) return;
            // Deux tentatives locales de la même opération doivent conserver
            // le même identifiant de journal et le même reçu provisoire.
            // Ne jamais assimiler deux comptes ou deux contenus différents.
            var existing = string.IsNullOrWhiteSpace(item.Key) ? null :
                pending.FirstOrDefault(i => i.User == item.User && i.Key == item.Key &&
                    i.Method == item.Method && i.Path == item.Path && i.Body == item.Body);
            if (existing is not null)
            {
                item.Id = existing.Id;
                return;
            }
            pending.Add(item);
        });
    }

    public void Sent(string id) => SentFor(User, id);

    /// <summary>Ne jamais solder la file du compte B lorsque l'envoi appartenait au compte A.</summary>
    public void SentFor(string user, string id) =>
        Change((pending, _) => pending.RemoveAll(i => i.Id == id && i.User == user));

    public void Refused(string id, string error) => RefusedFor(User, id, error);
    public void RefusedFor(string user, string id, string error) => Change((pending, conflicts) =>
    {
        var item = pending.FirstOrDefault(i => i.Id == id && i.User == user);
        if (item is null) return;
        item.Error = error;
        pending.Remove(item);
        conflicts.Add(item);
    });

    public void Retry(string id) => Change((pending, conflicts) =>
    {
        var item = conflicts.FirstOrDefault(i => i.Id == id && i.User == User);
        if (item is null || item.RecoveryReviewRequired) return;
        conflicts.Remove(item);
        item.Error = null;
        pending.Add(item);
        pending.Sort((a, b) => a.CreatedAt.CompareTo(b.CreatedAt));
    });

    public void Discard(string id) => Change((_, conflicts) => conflicts.RemoveAll(i => i.Id == id && i.User == User));

    private void Change(Action<List<OutboxItem>, List<OutboxItem>> change)
    {
        lock (gate) database.Update([OutboxFile, ConflictFile], values =>
        {
            var pending = Decode(values[OutboxFile]);
            var conflicts = Decode(values[ConflictFile]);
            change(pending, conflicts);
            values[OutboxFile] = JsonSerializer.Serialize(pending, Json);
            values[ConflictFile] = JsonSerializer.Serialize(conflicts, Json);
        });
        System.Threading.Interlocked.Increment(ref searchRevision);
    }

    /// <summary>
    /// Mois déjà encaissés hors ligne pour cette inscription, en attente d'envoi : ils ne se proposent plus,
    /// pour ne pas être payés deux fois depuis cet appareil.
    /// </summary>
    public IReadOnlySet<Guid> PendingFeeItems(Guid enrollmentId)
    {
        var ids = new HashSet<Guid>();
        foreach (var item in Outbox().Where(i => i.Path == "api/paiements"))
        {
            try
            {
                using var body = JsonDocument.Parse(item.Body);
                if (!body.RootElement.TryGetProperty("enrollmentId", out var e) || e.GetGuid() != enrollmentId) continue;
                if (body.RootElement.TryGetProperty("feeItemIds", out var fees))
                    foreach (var fee in fees.EnumerateArray()) ids.Add(fee.GetGuid());
            }
            catch (Exception ex) when (ex is JsonException or FormatException or InvalidOperationException) { }
        }
        return ids;
    }

    /// <summary>Les empreintes des comptes restent cloisonnées par utilisateur dans le SQLite chiffré.</summary>
    private static OfflineCredential? DecodeCredential(string? value) =>
        string.IsNullOrEmpty(value) ? null : JsonSerializer.Deserialize<OfflineCredential>(value, Json);

    private OfflineCredential? ReadCredentialFor(string account)
    {
        if (string.IsNullOrWhiteSpace(account)) return null;
        var scoped = DecodeCredential(database.Read(CredentialKeyFor(account)));
        if (scoped is not null && string.Equals(scoped.UserName, account.Trim(), StringComparison.OrdinalIgnoreCase))
            return scoped;
        // Anciennes installations : conserver la session historique sans écraser ni croiser les comptes.
        var legacy = DecodeCredential(database.Read(CredentialFile));
        return legacy is not null && string.Equals(legacy.UserName, account.Trim(), StringComparison.OrdinalIgnoreCase)
            ? legacy : null;
    }

    // Une adresse IP peut être réattribuée à un autre établissement. Ne jamais
    // convertir automatiquement le magasin historique en celui du nouveau serveur.
    private const string SchoolIdentityKey = "school:authenticated-id:v1";

    internal bool IsBoundToSchool(Guid id) => id != Guid.Empty && Guid.TryParse(database.Read(SchoolIdentityKey), out var bound) && bound == id;

    // Les files réelles sont créées pour un compte mémorisé ou authentifié.
    // Les magasins de transport de recette sans session ni compte ne sont pas
    // des profils scolaires ; leur validation protocolaire reste indépendante.
    internal bool RequiresVerifiedReplay(string user) =>
        Guid.TryParse(database.Read(SchoolIdentityKey), out _) || ReadCredentialFor(user) is not null ||
        KnownAccounts.Contains(user, StringComparer.OrdinalIgnoreCase);

    internal bool MatchesReplaySession(SessionDto session)
    {
        var saved = SavedSessionFor(session.UserName);
        return saved is not null && MatchesSchoolSession(session) && !session.RecoveryPending &&
            string.Equals(saved.RecoveryGeneration, session.RecoveryGeneration, StringComparison.Ordinal);
    }

    private SessionDto? SavedSessionFor(string account)
    {
        try
        {
            return ReadCredentialFor(account) is { } credential
                ? JsonSerializer.Deserialize<SessionDto>(credential.Session, Api.Json.Options) : null;
        }
        catch (JsonException) { return null; }
    }

    // Seul le magasin du compte provisoire d'une installation de reprise, sans données à renvoyer,
    // peut être réassocié au profil restauré. Les autres changements d'identité restent refusés.
    private bool CanRebindRecovery(SessionDto session)
    {
        if (session.RecoveryPending || session.RecoveryGeneration is null || session.SchoolId is null ||
            SavedCredential is not { } credential || KnownAccounts.Count > 1 ||
            Load(OutboxFile).Count != 0 || Load(ConflictFile).Count != 0 || HasPendingCentralSectionsFor(credential.UserName))
            return false;
        try
        {
            var old = JsonSerializer.Deserialize<SessionDto>(credential.Session, Api.Json.Options);
            return old?.RecoveryPending == true && old.SchoolId != session.SchoolId && old.SchoolId is { } id && IsBoundToSchool(id);
        }
        catch (JsonException) { return false; }
    }

    public bool MatchesSchoolSession(SessionDto session)
    {
        var bound = database.Read(SchoolIdentityKey);
        if (Guid.TryParse(bound, out var schoolId) && session.SchoolId != schoolId) return CanRebindRecovery(session);
        var prior = ReadCredentialFor(session.UserName);
        if (prior is null)
        {
            if (KnownAccounts.Contains(session.UserName, StringComparer.OrdinalIgnoreCase) && OutboxFor(session.UserName).Count > 0)
                return false; // File historique sans identité démontrable : conserver, ne pas réattribuer.
            // Migration de l'ancien cache non identifié : seul un compte déjà
            // enregistré peut établir la première identité, sans renommer le dossier.
            if (bound is null && session.SchoolId is not null && SavedCredential is { } old)
            {
                try { return JsonSerializer.Deserialize<SessionDto>(old.Session, Api.Json.Options)?.SchoolId == session.SchoolId; }
                catch (JsonException) { return false; }
            }
            return true;
        }
        try
        {
            var saved = JsonSerializer.Deserialize<SessionDto>(prior.Session, Api.Json.Options);
            return saved is not null && saved.Id == session.Id &&
                (saved.SchoolId is null || saved.SchoolId == session.SchoolId);
        }
        catch (JsonException) { return false; }
    }

    /// <summary>Sauvegarde une preuve locale par compte, après connexion réussie au serveur.</summary>
    public void SaveCredential(string userName, string password, SessionDto session, string sessionCookie = "")
    {
        if (!MatchesSchoolSession(session))
            throw new ApiException("Ce magasin appartient à un autre établissement ou compte. Utilisez une autre adresse vérifiée ; les données et envois précédents restent conservés.", 409);
        if (CanRebindRecovery(session) && SavedCredential is { } temporary)
        {
            // Le premier compte provisoire ne possède aucune opération métier. Ses pages ne doivent
            // pas se mélanger à l'école restaurée, même si son identifiant de connexion est identique.
            InvalidateReadSnapshotsFor(temporary.UserName);
            if (!ForgetKnownAccount(temporary.UserName))
                throw new ApiException("Des opérations provisoires doivent encore être rapprochées : aucune réassociation automatique.", 409);
            database.Delete(SchoolIdentityKey);
        }
        var priorSession = SavedSessionFor(session.UserName);
        if (priorSession is not null && !string.Equals(priorSession.RecoveryGeneration, session.RecoveryGeneration, StringComparison.Ordinal))
        {
            Change((pending, conflicts) =>
            {
                foreach (var item in conflicts.Where(i => string.Equals(i.User, session.UserName, StringComparison.OrdinalIgnoreCase)))
                {
                    item.RecoveryReviewRequired = true;
                    item.Error = "Serveur restauré : rapprochement manuel obligatoire. Motif précédent : " + item.Error;
                }
                foreach (var item in pending.Where(i => string.Equals(i.User, session.UserName, StringComparison.OrdinalIgnoreCase)).ToList())
                {
                    item.Error = "Serveur restauré : vérifiez le registre et le reçu ou la cote avant une nouvelle saisie. Aucun renvoi automatique.";
                    item.RecoveryReviewRequired = true;
                    pending.Remove(item);
                    conflicts.Add(item);
                }
            });
            database.Delete(CloudKeyFor(session.UserName));
            InvalidateReadSnapshotsFor(session.UserName);
        }
        if (sessionCookie.Length == 0 && ReadCredentialFor(session.UserName) is { } previous)
            sessionCookie = previous.SessionCookie;
        var salt = RandomNumberGenerator.GetBytes(16);
        var credential = new OfflineCredential
        {
            UserName = session.UserName,
            Salt = Convert.ToBase64String(salt),
            Hash = Convert.ToBase64String(Derive(password, salt)),
            Session = JsonSerializer.Serialize(session, Api.Json.Options),
            SavedAt = DateTime.Now,
            SessionCookie = sessionCookie,
        };
        var serialized = JsonSerializer.Serialize(credential, Json);
        // Garder la clé historique pour la compatibilité, et l'empreinte propre au compte
        // afin qu'un nouvel utilisateur ne remplace pas le cache d'un collègue.
        database.Update([CredentialFile, CredentialKeyFor(session.UserName), SchoolIdentityKey], values =>
        {
            if (Guid.TryParse(values[SchoolIdentityKey], out var bound) && session.SchoolId != bound)
                throw new ApiException("L'établissement du magasin a changé ; aucune donnée locale modifiée.", 409);
            if (session.SchoolId is { } id && id != Guid.Empty)
                values[SchoolIdentityKey] = id.ToString("D");
            values[CredentialFile] = serialized;
            values[CredentialKeyFor(session.UserName)] = serialized;
        });
    }

    /// <summary>Hors ligne : uniquement le compte demandé avec le bon secret ; jamais une autre identité.</summary>
    public SessionDto? OfflineLogin(string userName, string password)
    {
        try
        {
            var credential = ReadCredentialFor(userName);
            if (credential is null) return null;
            var expected = Convert.FromBase64String(credential.Hash);
            var actual = Derive(password, Convert.FromBase64String(credential.Salt));
            if (!CryptographicOperations.FixedTimeEquals(expected, actual)) return null;
            return JsonSerializer.Deserialize<SessionDto>(credential.Session, Api.Json.Options);
        }
        catch (Exception ex) when (ex is IOException or JsonException or FormatException) { return null; }
    }

    // Métadonnées uniquement. Aucune connexion ne doit être ouverte à partir
    // de cette fiche avant validation du mot de passe par le serveur central.
    internal SessionDto? ReadCentralLoginCandidate(string account) =>
        ReadCredentialFor(account) is { } credential
            ? JsonSerializer.Deserialize<SessionDto>(credential.Session, Api.Json.Options)
            : null;

    private static string CentralYearQueueKey(string account, string scope) =>
        "central:outbox:academic-years:" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
            JsonSerializer.Serialize(new[] { account.Trim().ToUpperInvariant(), scope }))));

    internal string? ReadCentralYearQueue(string account, string scope) =>
        database.Read(CentralYearQueueKey(account, scope));

    internal void UpdateCentralYearQueue(string account, string scope, Func<string?, string> update)
    {
        var key = CentralYearQueueKey(account, scope);
        database.Update([key], values => values[key] = update(values[key]));
    }

    private static string CentralLoginDenialKey(string account, Uri origin, string school) =>
        "central:login:denied:" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
            JsonSerializer.Serialize(new[] { account.Trim().ToUpperInvariant(), origin.AbsoluteUri, school }))));

    public bool IsCentralLoginDenied(string account, Uri origin, string school) =>
        database.Read(CentralLoginDenialKey(account, origin, school)) == "1";

    public void SetCentralLoginDenied(string account, Uri origin, string school, bool denied)
    {
        var key = CentralLoginDenialKey(account, origin, school);
        var path = CentralCatalogAccess.Key(account, school, origin);
        var epoch = PageKeyFor(account, path);
        database.Update([key, epoch], values =>
        {
            // Une ancienne version pouvait mémoriser un refus sans invalider
            // les copies. La première réautorisation doit les écarter aussi.
            if (denied || values[key] == "1" && string.IsNullOrEmpty(values[epoch]))
                values[epoch] = JsonSerializer.Serialize(
                    new SavedPage(JsonSerializer.Serialize(Guid.NewGuid().ToString("N")), DateTime.Now, path), Json);
            else values.Remove(epoch);
            values[key] = denied ? "1" : null;
        });
    }

    /// <summary>Dernière session de l'appareil, sans droit automatique d'entrée.</summary>
    public OfflineCredential? SavedCredential =>
        ReadCredentialFor(LastAccount ?? string.Empty) ?? DecodeCredential(database.Read(CredentialFile));

    public void ClearBackgroundSession()
    {
        string[] keys = string.IsNullOrWhiteSpace(User) ? [CredentialFile] : [CredentialFile, CredentialKeyFor(User)];
        database.Update(keys, values =>
        {
            foreach (var key in keys)
            {
                var saved = DecodeCredential(values[key]);
                if (saved is null || (User.Length > 0 &&
                    !string.Equals(saved.UserName, User, StringComparison.OrdinalIgnoreCase))) continue;
                saved.SessionCookie = string.Empty;
                values[key] = JsonSerializer.Serialize(saved, Json);
            }
        });
    }

    /// <summary>
    /// Fin de session explicite : désactive la reprise D1 et retire les
    /// cookies HTTP persistants du compte dans UNE transaction SQLite.
    /// Le compte hors ligne, les mots de passe dérivés et l'outbox demeurent.
    /// Ne dépend jamais de User, qui peut déjà viser le compte suivant au
    /// moment d'un changement rapide de session.
    /// </summary>
    public void SuspendBackgroundAccessFor(string account)
    {
        if (string.IsNullOrWhiteSpace(account))
            throw new ArgumentException("Compte de déconnexion requis.", nameof(account));
        var normalized = account.Trim();
        var flag = CentralBackgroundKeyFor(normalized);
        var keys = new[] { flag, CredentialFile, CredentialKeyFor(normalized) };
        database.Update(keys, values =>
        {
            values[flag] = "0";
            foreach (var key in keys.Skip(1))
            {
                var credential = DecodeCredential(values[key]);
                if (credential is null ||
                    !string.Equals(credential.UserName, normalized,
                        StringComparison.OrdinalIgnoreCase))
                    continue;
                credential.SessionCookie = string.Empty;
                values[key] = JsonSerializer.Serialize(credential, Json);
            }
        });
    }

    /// <summary>Le dernier identifiant utilisé, pas un jeton ni un mot de passe.</summary>
    public string? LastAccount => database.Read(LastAccountKey) is { Length: > 0 } user
        ? user : DecodeCredential(database.Read(CredentialFile))?.UserName;

    /// <summary>Comptes déjà utilisés sur ce poste pour ce serveur, sans divulguer les comptes du serveur.</summary>
    public IReadOnlyList<string> KnownAccounts
    {
        get
        {
            List<string> accounts;
            try
            {
                var saved = database.Read(KnownAccountsKey);
                accounts = string.IsNullOrWhiteSpace(saved)
                    ? [] : JsonSerializer.Deserialize<List<string>>(saved, Json) ?? [];
            }
            catch (JsonException) { accounts = []; }
            if (LastAccount is { Length: > 0 } last)
                accounts.Insert(0, last);
            return accounts.Where(name => !string.IsNullOrWhiteSpace(name))
                .Distinct(StringComparer.OrdinalIgnoreCase).Take(10).ToArray();
        }
    }

    public void RememberAccount(string userName)
    {
        if (string.IsNullOrWhiteSpace(userName)) return;
        var account = userName.Trim();
        database.Update([LastAccountKey, KnownAccountsKey, ForgottenAccountsKey], values =>
        {
            List<string> accounts;
            try { accounts = JsonSerializer.Deserialize<List<string>>(values[KnownAccountsKey] ?? "[]", Json) ?? []; }
            catch (JsonException) { accounts = []; }
            var known = new[] { account }.Concat(accounts)
                .Where(name => !string.IsNullOrWhiteSpace(name))
                .Distinct(StringComparer.OrdinalIgnoreCase).Take(10).ToArray();
            values[LastAccountKey] = account;
            values[KnownAccountsKey] = JsonSerializer.Serialize(known, Json);
            values[ForgottenAccountsKey] = JsonSerializer.Serialize(
                DeserializeAccounts(values[ForgottenAccountsKey])
                    .Where(x => !string.Equals(x, account, StringComparison.OrdinalIgnoreCase)).ToArray(), Json);
        });
    }

    private static List<string> DeserializeAccounts(string? json)
    {
        try { return JsonSerializer.Deserialize<List<string>>(json ?? "[]", Json) ?? []; }
        catch (JsonException) { return []; }
    }

    /// <summary>Empêche une proposition automatique du compte local déjà retiré.</summary>
    public bool WasForgottenAccount(string userName) =>
        !string.IsNullOrWhiteSpace(userName) &&
        DeserializeAccounts(database.Read(ForgottenAccountsKey))
            .Contains(userName.Trim(), StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Inclut les opérations du nouveau pilote D1 dans la vérification de
    /// retrait d'un compte. Le chemin de chaque page est dans son enveloppe
    /// SQLite chiffrée : il faut donc les déchiffrer uniquement à la demande,
    /// jamais dans un index public. Les anciennes répliques v1 restent prises
    /// en compte pour ne pas orpheliner une saisie non migrée.
    /// </summary>
    private bool HasPendingCentralSectionsFor(string account)
    {
        const int scanLimit = 4096;
        var pages = database.ReadPrefix(PagePrefixFor(account), scanLimit);
        // Si le compte dépasse cette borne, refuser le retrait plutôt que
        // supposer à tort que la suite du cache n'a pas de modifications.
        if (pages.Count == scanLimit) return true;
        foreach (var stored in pages)
        {
            SavedPage? page;
            try { page = JsonSerializer.Deserialize<SavedPage>(stored, Json); }
            catch (JsonException) { return true; } // Cache illisible : refuser le retrait.
            if (page is null) return true;
            if (page.Path?.StartsWith("central:sections:v", StringComparison.Ordinal) != true)
                continue;
            try
            {
                using var doc = JsonDocument.Parse(page.Json);
                if (doc.RootElement.ValueKind != JsonValueKind.Object ||
                    !doc.RootElement.TryGetProperty("Pending", out var pending) ||
                    pending.ValueKind != JsonValueKind.Array)
                    return true;
                if (pending.GetArrayLength() > 0) return true;
            }
            catch (JsonException) { return true; }
        }
        return false;
    }

    /// <summary>
    /// Oublie un compte sur cet appareil, et seulement lui : plus de suggestion ni de
    /// connexion avec son ancienne preuve hors ligne. Les écritures en attente
    /// interdisent ce retrait pour éviter de perdre leur auteur et leur reprise.
    /// Le compte reste intact sur le serveur de l'établissement.
    /// </summary>
    public bool ForgetKnownAccount(string userName)
    {
        if (string.IsNullOrWhiteSpace(userName)) return false;
        var account = userName.Trim();
        if (Load(OutboxFile).Any(item =>
                string.Equals(item.User, account, StringComparison.OrdinalIgnoreCase)) ||
            Load(ConflictFile).Any(item =>
                string.Equals(item.User, account, StringComparison.OrdinalIgnoreCase)) ||
            HasPendingCentralSectionsFor(account))
            return false;
        ForgetCredential(account);
        database.Update([LastAccountKey, KnownAccountsKey, ForgottenAccountsKey], values =>
        {
            List<string> accounts;
            try { accounts = JsonSerializer.Deserialize<List<string>>(values[KnownAccountsKey] ?? "[]", Json) ?? []; }
            catch (JsonException) { accounts = []; }
            var forgotten = DeserializeAccounts(values[ForgottenAccountsKey]);
            values[ForgottenAccountsKey] = JsonSerializer.Serialize(
                new[] { account }.Concat(forgotten).Distinct(StringComparer.OrdinalIgnoreCase).Take(20).ToArray(), Json);
            var remaining = accounts.Where(x => !string.Equals(x, account, StringComparison.OrdinalIgnoreCase))
                .Where(x => !string.IsNullOrWhiteSpace(x))
                .Distinct(StringComparer.OrdinalIgnoreCase).Take(10).ToList();
            values[KnownAccountsKey] = JsonSerializer.Serialize(remaining, Json);
            if (string.Equals(values[LastAccountKey], account, StringComparison.OrdinalIgnoreCase))
                values[LastAccountKey] = remaining.FirstOrDefault() ?? string.Empty;
        });
        return true;
    }

    /// <summary>Une récupération invalide uniquement l'empreinte du compte concerné, sans effacer les autres.</summary>
    public void ForgetCredential(string? userName = null)
    {
        var account = string.IsNullOrWhiteSpace(userName) ? (User.Length > 0 ? User : LastAccount) : userName.Trim();
        if (string.IsNullOrWhiteSpace(account)) return;
        var scopedKey = CredentialKeyFor(account);
        // Réinitialiser un compte retire aussi son droit de travailler en
        // arrière-plan jusqu'à une nouvelle authentification réussie.
        database.Update([CredentialFile, scopedKey, CentralBackgroundKeyFor(account)], values =>
        {
            values[CentralBackgroundKeyFor(account)] = "0";
            values[scopedKey] = string.Empty;
            var previous = DecodeCredential(values[CredentialFile]);
            if (previous is not null && string.Equals(previous.UserName, account, StringComparison.OrdinalIgnoreCase))
                values[CredentialFile] = string.Empty;
        });
    }

    public bool HasCredential => (database.Read(CredentialFile) is { Length: > 0 }) ||
        database.ReadPrefix("session:", 1).Count > 0;

    private static byte[] Derive(string password, byte[] salt) =>
        Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(password), salt, 100_000, HashAlgorithmName.SHA256, 32);

    private static string Safe(string text) =>
        string.Concat(text.Select(c => char.IsLetterOrDigit(c) ? char.ToLowerInvariant(c) : '_'));

    private List<OutboxItem> Load(string key) => Decode(database.Read(key));
    private static List<OutboxItem> Decode(string? text) =>
        text is null ? [] : JsonSerializer.Deserialize<List<OutboxItem>>(text, Json) ?? throw new InvalidDataException("Journal local invalide : restauration nécessaire, aucune opération abandonnée.");

    private void MigrateJournal()
    {
        var files = new[] { OutboxFile, ConflictFile, CredentialFile };
        database.Update(["migration:v1", .. files], values =>
        {
            if (values["migration:v1"] == "done") return;
            foreach (var file in files.Where(name => File.Exists(Path.Combine(root, name))))
            {
                var text = File.ReadAllText(Path.Combine(root, file));
                // Refuse une ancienne file corrompue plutôt que la remplacer silencieusement par une file vide.
                if (file == CredentialFile) _ = JsonSerializer.Deserialize<OfflineCredential>(text, Json) ?? throw new InvalidDataException("Session locale invalide.");
                else _ = Decode(text);
                values[file] ??= text;
            }
            values[OutboxFile] ??= "[]";
            values[ConflictFile] ??= "[]";
            values[CredentialFile] ??= string.Empty;
            values["migration:v1"] = "done";
        });
        foreach (var file in files.Where(name => File.Exists(Path.Combine(root, name)))) ArchiveLegacy(Path.Combine(root, file));
    }

    private static void ArchiveLegacy(string file)
    {
        // L'original reste récupérable, mais n'est plus conservé en clair dans le dossier privé.
        SecretStore.Save(file + ".avant-sqlite.enc", File.ReadAllBytes(file));
        File.Delete(file);
    }
}
