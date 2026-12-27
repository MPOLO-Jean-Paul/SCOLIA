using System.Buffers;
using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Scolia.Transport;
using Scolia.Domain.School;

namespace Scolia.Bureau.Api;

/// <summary>
/// Client HTTP du serveur SCOLIA : session par cookie et en-tête anti-CSRF, comme l'interface web.
/// Chaque requête présente le poste (identifiant et nom) ; chaque écriture porte une clé d'idempotence.
/// Hors ligne, les pages déjà lues sont rendues depuis l'appareil et les écritures sont mises en file,
/// puis envoyées dans l'ordre au retour de l'ordinateur principal.
/// </summary>
public sealed partial class ScoliaClient : IDisposable
{
    private CookieContainer cookies = new();
    private HttpClient http;
    private bool online = true;
    private RemoteLink? remoteLink;
    private readonly SemaphoreSlim flushGate = new(1, 1);
    public bool IsLongDistance => remoteLink is not null;
    public string SessionCookie => cookies.GetCookieHeader(Server);
    public void RestoreSessionCookie(string cookie) { if (!string.IsNullOrWhiteSpace(cookie)) cookies.SetCookies(Server, cookie); }

    /// <summary>Verrous d'action déclarés par l'écriture en cours : le serveur refuse si un autre poste les tient.</summary>
    private static readonly AsyncLocal<string?> CurrentLocks = new();

    /// <summary>Données gardées sur l'appareil ; null tant qu'aucune session n'est ouverte.</summary>
    private Infrastructure.OfflineStore? offline;
    public Infrastructure.OfflineStore? Offline
    {
        get => offline;
        set
        {
            offline = value;
            if (authorityRetired) RememberRetiredAuthority();
        }
    }

    /// <summary>L'ordinateur principal répond : faux après une coupure, jusqu'à la prochaine réponse.</summary>
    public bool IsOnline => online;
    /// <summary>Dernière décision vérifiée du serveur. Le serveur reste autorité
    /// pour tout poste ; le cache évite seulement les écritures hors ligne interdites.</summary>
    public bool LicenseReadOnly { get; set; }
    private bool authorityRetired;
    public bool AuthorityRetired => authorityRetired || Offline?.IsAuthorityRetired == true;
    private void ObserveAuthority(HttpResponseMessage response)
    {
        if (!authorityRetired && response.Headers.TryGetValues("X-Scolia-Authority-Retired", out var values) && values.Contains("1"))
        {
            authorityRetired = true;
            RememberRetiredAuthority();
        }
    }
    private void RememberRetiredAuthority()
    {
        // Un en-tête sur LAN HTTP non chiffré n'est pas une preuve durable ;
        // le relais chiffré, HTTPS ou ce poste local peuvent seuls la mémoriser.
        if (Offline is not { } store || !(IsLongDistance || Server.IsLoopback || Server.Scheme == Uri.UriSchemeHttps)) return;
        try { store.MarkAuthorityRetired(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException) { }
    }

    public event Action<bool>? ConnectivityChanged;

    /// <summary>Une écriture a été gardée hors ligne, pour envoi au retour du serveur.</summary>
    public event Action<Infrastructure.OutboxItem>? Queued;

    /// <summary>Déclare un verrou d'action pour les écritures faites jusqu'à la fin du bloc.</summary>
    public static IDisposable UnderLock(string key)
    {
        var previous = CurrentLocks.Value;
        CurrentLocks.Value = previous is null ? Uri.EscapeDataString(key) : $"{previous},{Uri.EscapeDataString(key)}";
        return new Restore(() => CurrentLocks.Value = previous);
    }

    private sealed class Restore(Action undo) : IDisposable
    {
        public void Dispose() => undo();
    }

    private void SetOnline(bool value)
    {
        if (online == value) return;
        online = value;
        ConnectivityChanged?.Invoke(value);
    }

    public ScoliaClient(Uri server)
    {
        Server = server;
        http = Create(server);
    }

    public Uri Server { get; private set; }

    /// <summary>Change de serveur (ce poste ou celui de l'établissement) : nouvelle connexion, sans session ouverte.</summary>
    public void Retarget(Uri server, bool sameVerifiedSchool = false)
    {
        if (server == Server && remoteLink is null) return;
        remoteLink = null;
        LicenseReadOnly = false;
        authorityRetired = false;
        // La copie locale n'est conservée que si une preuve cryptographique
        // a reconnu le même serveur malgré le changement d'adresse.
        if (!sameVerifiedSchool) Offline = null;
        var previous = http;
        cookies = new CookieContainer();
        http = Create(server);
        Server = server;
        // L'état de la précédente connexion ne doit pas rendre le nouveau
        // serveur artificiellement « hors ligne ». La sonde le vérifiera
        // sans bloquer les écrans lors de la prochaine interrogation.
        SetOnline(true);
        previous.Dispose();
    }

    internal void UseOfflineAddress(Uri schoolAddress)
    {
        Retarget(schoolAddress);
        SetOnline(false);
    }

    public void UseRemote(RemoteLink link)
    {
        link.Validate();
        var previous = http;
        remoteLink = link;
        LicenseReadOnly = false;
        authorityRetired = false;
        Offline = null;
        cookies = new CookieContainer();
        Server = link.VirtualServer;
        http = Create(Server);
        SetOnline(true);
        previous.Dispose();
    }

    // La rapidité des écrans ne doit pas dépendre du délai global des écritures (60 s).
    // La sonde du serveur relance ensuite la connexion sans bloquer la navigation.
    private TimeSpan ReadTimeout => IsLongDistance ? TimeSpan.FromSeconds(remoteLink?.EffectiveBackupRelay is null ? 6 : 38) : TimeSpan.FromMilliseconds(2500);
    // Par Internet, une sonde traverse le relais puis le serveur : 15 s couvrent un réseau mobile et un relais lent.
    private TimeSpan ProbeTimeout => IsLongDistance ? TimeSpan.FromSeconds(remoteLink?.EffectiveBackupRelay is null ? 15 : 38) : TimeSpan.FromMilliseconds(1800);
    private bool CanUseOfflineCache => Offline is { } store && !string.IsNullOrWhiteSpace(store.User);

    private static RemoteDeviceAccess? LinkedAccess(RemoteLink link)
    {
        var stored = Infrastructure.DevicePairingStore.Read(link.VirtualServer);
        return stored is null ? null : new RemoteDeviceAccess(stored.GrantId,
            Infrastructure.DeviceIdentity.Id, stored.DeviceSecret);
    }

    private HttpClient Create(Uri server)
    {
        // Délai de connexion court : un ordinateur principal éteint est détecté en quelques secondes, pas en vingt.
        HttpMessageHandler handler = remoteLink is { } link ? new RemoteHttpHandler(link, cookies, () => LinkedAccess(link))
            : new SocketsHttpHandler { CookieContainer = cookies, UseCookies = true, AllowAutoRedirect = false, ConnectTimeout = TimeSpan.FromMilliseconds(2500) };
        var client = new HttpClient(handler) { BaseAddress = server, Timeout = TimeSpan.FromSeconds(60) };
        client.DefaultRequestHeaders.Add("X-Scolia", "1");
        client.DefaultRequestHeaders.Add("X-Scolia-Poste", Infrastructure.DeviceIdentity.Id);
        client.DefaultRequestHeaders.Add("X-Scolia-Appareil", Uri.EscapeDataString(Infrastructure.DeviceIdentity.Name));
        DescribeInstallation(client);
        return client;
    }

    /// <summary>Client sans délai global, pour le flux en direct qui reste ouvert.</summary>
    public HttpClient CreateStreamClient()
    {
        HttpMessageHandler handler = remoteLink is { } link ? new RemoteHttpHandler(link, cookies, () => LinkedAccess(link))
            : new SocketsHttpHandler { CookieContainer = cookies, UseCookies = true, AllowAutoRedirect = false, ConnectTimeout = TimeSpan.FromSeconds(4) };
        var client = new HttpClient(handler) { BaseAddress = Server, Timeout = Timeout.InfiniteTimeSpan };
        client.DefaultRequestHeaders.Add("X-Scolia", "1");
        client.DefaultRequestHeaders.Add("X-Scolia-Poste", Infrastructure.DeviceIdentity.Id);
        client.DefaultRequestHeaders.Add("X-Scolia-Appareil", Uri.EscapeDataString(Infrastructure.DeviceIdentity.Name));
        DescribeInstallation(client);
        return client;
    }

    private static void DescribeInstallation(HttpClient client)
    {
        client.DefaultRequestHeaders.Add("X-Scolia-Version", Infrastructure.AboutInfo.Version);
        client.DefaultRequestHeaders.Add("X-Scolia-Plateforme", Infrastructure.Platform.IsMobile ? "Android"
            : OperatingSystem.IsWindows() ? "Windows" : OperatingSystem.IsMacOS() ? "macOS" : "Linux");
    }

    public async Task<SessionDto> LoginAsync(string userName, string password, CancellationToken ct = default)
    {
        var store = Offline;
        var generation = store?.ReadGeneration;
        var loginHttp = http;
        var loginCookies = cookies;
        var session = await SendAsync<SessionDto>(HttpMethod.Post, "api/session", new { userName, password }, ct);
        if (!ReferenceEquals(loginHttp, http) || !ReferenceEquals(store, Offline) || generation != store?.ReadGeneration)
            throw new ApiException("La liaison a changé pendant la connexion. Connectez-vous à nouveau.", 409);
        if (store is not null && !store.MatchesSchoolSession(session))
        {
            // Fermer uniquement le cookie nouvellement émis sur le transport
            // d'origine ; ne jamais effacer le compte historique ni celui
            // d'une autre école sélectionnée pendant la réponse.
            try { using var response = await loginHttp.DeleteAsync("api/session", ct); }
            catch (Exception ex) when (ex is HttpRequestException or IOException or TaskCanceledException or ObjectDisposedException) { }
            finally { loginCookies.GetAllCookies().Cast<Cookie>().ToList().ForEach(c => c.Expired = true); }
            throw new ApiException("Cet établissement ou compte diffère de celui enregistré. Les données et envois locaux sont conservés ; choisissez une autre adresse vérifiée.", 409);
        }
        ApplyRecoveryGeneration(loginHttp, session);
        return session;
    }

    /// <summary>Autorisation du poste et identité scolaire uniquement, sans compte utilisateur.</summary>
    public sealed record PairedDevice(Guid GrantId, string DeviceSecret, DateTime ExpiresUtc, string SchoolName,
        JsonElement? Session = null);

    public async Task<PairedDevice> AcceptDeviceInvitationAsync(string invitationToken, CancellationToken ct = default)
    {
        var linked = await SendAsync<PairedDevice>(HttpMethod.Post, "api/jumelage/accepter", new
        {
            invitationToken, deviceId = Infrastructure.DeviceIdentity.Id, deviceName = Infrastructure.DeviceIdentity.Name
        }, ct);
        // Un ancien serveur émettait directement un cookie et un compte administrateur
        // avec le QR. Ne jamais accepter silencieusement ce format : invalider le
        // cookie historique et imposer la mise à jour du serveur avant le jumelage.
        if (linked.Session is not null || string.IsNullOrWhiteSpace(linked.SchoolName)
            || linked.GrantId == Guid.Empty || string.IsNullOrWhiteSpace(linked.DeviceSecret))
        {
            try { await LogoutAsync(ct); }
            catch (Exception ex) when (ex is ApiException or HttpRequestException or TaskCanceledException or IOException) { }
            throw new InvalidOperationException(
                "Le serveur SCOLIA utilise un ancien jumelage donnant automatiquement des droits. Mettez à jour le serveur pour utiliser la connexion individuelle sécurisée.");
        }
        Infrastructure.DevicePairingStore.Save(Server, new Infrastructure.DevicePairingStore.Credential(
            linked.GrantId, linked.DeviceSecret, linked.ExpiresUtc, string.Empty));
        return linked;
    }

    private sealed record LinkedDeviceProof(DateTime ExpiresUtc);

    /// <summary>Rétablit uniquement la preuve d'appareil ; n'accorde jamais les droits d'un compte.</summary>
    public async Task<bool> VerifyLinkedDeviceAsync(CancellationToken ct = default)
    {
        var stored = Infrastructure.DevicePairingStore.Read(Server);
        if (stored is null) return false;
        try
        {
            var verified = await SendAsync<LinkedDeviceProof>(HttpMethod.Post, "api/jumelage/appareil/verifier", new
            {
                grantId = stored.GrantId, deviceId = Infrastructure.DeviceIdentity.Id, secret = stored.DeviceSecret
            }, ct);
            Infrastructure.DevicePairingStore.Save(Server, stored with { ExpiresUtc = verified.ExpiresUtc });
            return true;
        }
        catch (ApiException ex) when (ex.Status is 401 or 403)
        {
            Infrastructure.DevicePairingStore.Forget(Server);
            return false;
        }
        catch (ApiException ex) when (ex.Status == 404)
        {
            // Ne jamais retomber vers les anciennes routes qui ouvraient la session du secrétaire.
            return false;
        }
    }

    private sealed record DeviceProofReply(string Proof);
    private sealed record SelfDeviceGrant(Guid GrantId, string DeviceSecret, DateTime ExpiresUtc);

    /// <summary>Une session Promoteur authentifiée se souvient de cet appareil
    /// pour retrouver ensuite le même serveur sans réintroduire un QR.</summary>
    public async Task EnsurePromoterDeviceGrantAsync(string userName, CancellationToken ct = default)
    {
        if (Infrastructure.DevicePairingStore.Read(Server) is { } existing &&
            (string.IsNullOrEmpty(existing.UserName) ||
             string.Equals(existing.UserName, userName, StringComparison.OrdinalIgnoreCase)) &&
            existing.ExpiresUtc > DateTime.UtcNow.AddDays(7))
            return;
        var grant = await SendAsync<SelfDeviceGrant>(HttpMethod.Post, "api/jumelage/mon-appareil", new { }, ct);
        Infrastructure.DevicePairingStore.Save(Server, new Infrastructure.DevicePairingStore.Credential(
            grant.GrantId, grant.DeviceSecret, grant.ExpiresUtc, userName));
    }

    /// <summary>Confirme le serveur scolaire par défi HMAC avant de suivre une nouvelle IP annoncée en UDP.</summary>
    public async Task<bool> ProvesPairedServerAsync(
        Infrastructure.DevicePairingStore.Credential credential, CancellationToken ct = default)
    {
        var nonce = Convert.ToHexString(RandomNumberGenerator.GetBytes(24));
        try
        {
            var proof = await SendAsync<DeviceProofReply>(HttpMethod.Post, "api/jumelage/preuve-serveur",
                new { grantId = credential.GrantId, deviceId = Infrastructure.DeviceIdentity.Id, nonce }, ct);
            if (proof.Proof is null || proof.Proof.Length != 64 || !proof.Proof.All(char.IsAsciiHexDigit))
                return false;
            var key = SHA256.HashData(Encoding.UTF8.GetBytes(credential.DeviceSecret));
            var expected = HMACSHA256.HashData(key, Encoding.ASCII.GetBytes(nonce));
            return CryptographicOperations.FixedTimeEquals(expected, Convert.FromHexString(proof.Proof));
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) when (ex is ApiException or HttpRequestException or TaskCanceledException or IOException
            or FormatException or JsonException) { return false; }
    }

    public async Task LogoutAsync(CancellationToken ct = default)
    {
        try { await SendAsync(HttpMethod.Delete, "api/session", null, ct); }
        finally
        {
            cookies.GetAllCookies().Cast<Cookie>().ToList().ForEach(c => c.Expired = true);
            Offline?.ClearBackgroundSession();
        }
    }

    public Task<bool> IsRunningAsync(CancellationToken ct = default) => IsRunningAsync(null, ct);

    public async Task<bool> IsRunningAsync(TimeSpan? maximumWait, CancellationToken ct = default)
    {
        var sourceHttp = http;
        try
        {
            // Une sonde ne doit jamais attendre les 60 secondes du délai d'une écriture.
            using var probe = CancellationTokenSource.CreateLinkedTokenSource(ct);
            probe.CancelAfter(maximumWait is { } limit && limit < ProbeTimeout ? limit : ProbeTimeout);
            using var response = await sourceHttp.GetAsync("api/sante", probe.Token);
            if (!ReferenceEquals(http, sourceHttp)) return false;
            // Une sonde négative doit être annoncée à la synchronisation :
            // autrement le poste reste affiché « en ligne » après une coupure VPN.
            ObserveAuthority(response);
            SetOnline(response.IsSuccessStatusCode);
            if (!response.IsSuccessStatusCode && !AuthorityRetired) RetryCloudDepositWhileHostUnavailable();
            return response.IsSuccessStatusCode;
        }
        catch (ObjectDisposedException) when (!ReferenceEquals(http, sourceHttp)) { return false; }
        catch (HttpRequestException)
        {
            if (!ReferenceEquals(http, sourceHttp)) return false;
            SetOnline(false);
            RetryCloudDepositWhileHostUnavailable();
            return false;
        }
        catch (TaskCanceledException)
        {
            if (ReferenceEquals(http, sourceHttp) && !ct.IsCancellationRequested)
            {
                SetOnline(false);
                RetryCloudDepositWhileHostUnavailable();
            }
            return false;
        }
    }

    private static void ApplyRecoveryGeneration(HttpClient client, SessionDto session)
    {
        const string header = "X-Scolia-Recovery-Generation";
        var generation = session.RecoveryGeneration;
        if (client.DefaultRequestHeaders.TryGetValues(header, out var existing))
        {
            if (string.Equals(existing.SingleOrDefault(), generation, StringComparison.Ordinal)) return;
            client.DefaultRequestHeaders.Remove(header);
        }
        if (Guid.TryParse(generation, out _)) client.DefaultRequestHeaders.Add(header, generation);
    }

    /// <summary>
    /// Seul le profil de l'établissement explicitement reçu du serveur authentifié
    /// permet d'afficher une illustration. Le défaut historique du DTO métier
    /// (ItmIm) et un champ visuel injecté dans la réponse ne constituent pas une preuve.
    /// Les anciennes sessions du cache sont lues par leur désérialisation habituelle.
    /// </summary>
    internal static SessionDto? ReadSession(string rawJson)
    {
        using var document = JsonDocument.Parse(rawJson);
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object) return root.Deserialize<SessionDto>(Json.Options);

        string? profile = null;
        var profileCount = 0;
        // Exclure le champ dérivé de la désérialisation réseau, même si sa valeur
        // est d'un type inattendu; il est calculé uniquement depuis institutionType.
        var payload = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(payload))
        {
            writer.WriteStartObject();
            foreach (var field in root.EnumerateObject())
            {
                if (string.Equals(field.Name, "illustrationInstitutionType", StringComparison.OrdinalIgnoreCase))
                    continue;
                if (string.Equals(field.Name, "institutionType", StringComparison.OrdinalIgnoreCase))
                {
                    profileCount++;
                    profile = field.Value.ValueKind == JsonValueKind.String ? field.Value.GetString() : null;
                }
                field.WriteTo(writer);
            }
            writer.WriteEndObject();
        }
        var result = JsonSerializer.Deserialize<SessionDto>(payload.WrittenSpan, Json.Options);
        return result is null ? null : result with
        {
            IllustrationInstitutionType = profileCount == 1 && InstitutionProfiles.IsKnown(profile)
                ? InstitutionProfiles.Canonicalize(profile) : null,
        };
    }

    public async Task<SessionDto?> CurrentSessionAsync(CancellationToken ct = default)
    {
        var client = http;
        using var response = await client.GetAsync("api/session", ct);
        if (response.StatusCode == HttpStatusCode.Unauthorized) return null;
        if (!response.IsSuccessStatusCode) throw await ToException(response);
        var session = ReadSession(await response.Content.ReadAsStringAsync(ct));
        if (session is not null && ReferenceEquals(client, http) && (Offline is null || Offline.MatchesReplaySession(session)))
            ApplyRecoveryGeneration(client, session);
        return session;
    }

    /// <summary>
    /// Lit une ressource JSON. En ligne, la réponse est gardée sur l'appareil ; hors ligne, la dernière version
    /// gardée est rendue, ce qui permet de consulter les fiches, les reçus et les listes sans réseau.
    /// </summary>
    public Task<T> GetAsync<T>(string path, CancellationToken ct = default) =>
        ReadAsync<T>(path, requireFresh: false, ct);

    /// <summary>Préparation durable : seule une réponse du serveur confirme la révision.
    /// Une ancienne copie reste utilisable pour l'affichage, mais ne confirme pas le téléchargement.</summary>
    public Task<T> GetFreshAsync<T>(string path, CancellationToken ct = default) =>
        ReadAsync<T>(path, requireFresh: true, ct);

    private async Task<T> ReadAsync<T>(string path, bool requireFresh, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var sourceStore = Offline;
        var sourceUser = sourceStore?.User ?? string.Empty;
        var sourceGeneration = sourceStore?.ReadGeneration ?? 0;
        var canCache = typeof(T) != typeof(SessionDto) && Cacheable(path) && sourceUser.Length > 0;
        var sourceHttp = http;
        void VerifyReadScope()
        {
            if (!ReferenceEquals(http, sourceHttp) || (canCache || requireFresh) &&
                (!ReferenceEquals(sourceStore, Offline) || sourceUser != (sourceStore?.User ?? string.Empty) ||
                 sourceGeneration != (sourceStore?.ReadGeneration ?? 0)))
                throw new OfflineException("Le compte ou ses autorisations ont changé pendant la lecture.");
        }

        async Task<T> CachedAsync(string message)
        {
            VerifyReadScope();
            var result = await Task.Run(() =>
            {
                var saved = canCache ? sourceStore?.ReadSnapshotFor(sourceUser, path, sourceGeneration)?.Json : null;
                var local = sourceStore is null ? null : Infrastructure.OfflineReplica.Project(path, saved, sourceStore, allowNewAttendanceDate: true);
                if (local is null) throw new OfflineException(message);
                return JsonSerializer.Deserialize<T>(local, Json.Options)!;
            }, ct);
            VerifyReadScope();
            return result;
        }

        // Un accusé provisoire appartient uniquement à cet appareil. Il n'a
        // jamais été émis par l'API et ne doit pas générer un GET/404 réseau.
        if (!requireFresh && path.StartsWith("api/paiements/", StringComparison.Ordinal) &&
            sourceStore is not null &&
            Guid.TryParse(path["api/paiements/".Length..], out var localId))
        {
            var pendingReceipt = await Task.Run(() => Infrastructure.OfflineFinance.PendingReceipt(sourceStore, localId), ct);
            VerifyReadScope();
            if (pendingReceipt is not null)
                return JsonSerializer.Deserialize<T>(JsonSerializer.Serialize(pendingReceipt, Json.Options), Json.Options)!;
        }

        // CIRCUIT HORS LIGNE : une fois la coupure connue, aucun écran n'attend de
        // nouveau le DNS, un VPN ou un serveur absent. La boucle de synchronisation
        // contrôle la reprise indépendamment, toutes les 5 secondes.
        if (requireFresh && !IsOnline)
            throw new OfflineException("La préparation reprendra au retour du serveur.");
        if (!IsOnline && sourceStore is not null && sourceUser.Length > 0)
            return await CachedAsync("Cette rubrique n'a pas encore de données sur cet appareil. Reconnectez-vous à l'ordinateur principal pour la consulter.");

        string text;
        try
        {
            // Déchiffrement SQLite et empreinte ETag peuvent être coûteux ; aucun
            // de ces travaux ne doit geler le toucher avant la première requête.
            (string Json, DateTime SavedAt)? snapshot = null;
            string? etag = null;
            if (canCache && sourceStore is not null)
            {
                (snapshot, etag) = await Task.Run(() =>
                {
                    var saved = sourceStore.ReadSnapshotFor(sourceUser, path, sourceGeneration);
                    var hash = saved is { } old
                        ? "\"" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(old.Json))) + "\""
                        : null;
                    return (saved, hash);
                }, ct);
            }
            VerifyReadScope();
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
            deadline.CancelAfter(ReadTimeout);
            // Une lecture GET est idempotente : une courte coupure du relais WSS
            // pendant l'en-tête OU le corps de la réponse peut être retentée une
            // seule fois. Ne JAMAIS appliquer cette règle aux écritures POST/PUT.
            // Les délais existants (6 s en liaison distante) restent la limite ;
            // les droits 401/403 et toute erreur métier ne sont pas retentés.
            var sameSnapshot = false;
            for (var attempt = 0; ; attempt++)
            {
                try
                {
                    using var response = await ReadRawAsync(sourceHttp, path, etag, deadline.Token);
                    VerifyReadScope();
                    if (response.StatusCode == HttpStatusCode.NoContent) return default!;
                    if (response.StatusCode == HttpStatusCode.NotModified && snapshot is { } unchanged)
                    {
                        text = unchanged.Json;
                        sameSnapshot = true;
                    }
                    else
                    {
                        text = await response.Content.ReadAsStringAsync(deadline.Token);
                        sameSnapshot = string.Equals(snapshot?.Json, text, StringComparison.Ordinal);
                    }
                    break;
                }
                catch (Exception ex) when (attempt == 0 && IsLongDistance
                    && !deadline.IsCancellationRequested && !ct.IsCancellationRequested
                    && (ex is HttpRequestException or IOException
                        || ex is ApiException { Status: 502 or 503 or 504 }))
                {
                    // Éphémère : la première connexion WSS peut mourir entre
                    // deux trames. Réessayer avec un nouveau socket et le même
                    // cookie, sans faire disparaître l'outbox ni bloquer l'UI.
                    await Task.Delay(TimeSpan.FromMilliseconds(120), deadline.Token);
                }
            }
            if (canCache && sourceStore is not null)
            {
                // Le chiffrement SQLite, même pour une réponse 304, ne doit
                // pas monopoliser le thread graphique pendant un changement de page.
                await Task.Run(() =>
                {
                    sourceStore.SaveReadSnapshotFor(sourceUser, path, text, sameSnapshot, sourceGeneration);
                }, ct);
            }
        }
        catch (Exception ex) when (IsDisconnected(ex, ct))
        {
            VerifyReadScope();
            SetOnline(false);
            if (requireFresh) throw new OfflineException("Le serveur n'a pas confirmé cette ressource.");
            return await CachedAsync("Ordinateur principal injoignable : cette rubrique n'a pas encore été chargée sur cet appareil.");
        }
        catch (ApiException ex) when (IsTemporarySyncStatus(ex.Status))
        {
            // Réponse temporaire du cloud : conserver les copies locales déjà
            // autorisées ; aucune modification du cache sur ce simple incident.
            VerifyReadScope();
            if (requireFresh) throw;
            return await CachedAsync("Ces données ne sont pas encore disponibles sur cet appareil. Elles seront récupérées à la prochaine synchronisation.");
        }
        catch (ApiException ex) when (ex.Status is 403 or 404)
        {
            // Les accès retirés et dossiers supprimés ne doivent pas être conservés
            // dans le cache de l'ancien compte, même s'ils ont été préchargés.
            if (canCache && sourceStore is not null)
                sourceStore.RemovePageFor(sourceUser, path);
            throw;
        }
        // Une réponse réseau plus ancienne que les écritures encore en file
        // ne doit pas faire disparaître la saisie locale de l'utilisateur.
        VerifyReadScope();
        // Les lectures de session réseau ne sont jamais des instantanés métier.
        // Le chemin CachedAsync conserve expressément la désérialisation du cache.
        if (typeof(T) == typeof(SessionDto) && !canCache)
            return (T)(object)ReadSession(text)!;
        if (canCache || text.Length >= 16384)
        {
            var result = await Task.Run(() =>
            {
                var json = !requireFresh && canCache && sourceStore is not null
                    ? Infrastructure.OfflineReplica.Project(path, text, sourceStore) ?? text : text;
                return JsonSerializer.Deserialize<T>(json, Json.Options)!;
            }, ct);
            VerifyReadScope();
            return result;
        }
        return JsonSerializer.Deserialize<T>(text, Json.Options)!;
    }

    /// <summary>Envoie une requête avec un corps JSON et lit la réponse.</summary>
    public async Task<T> SendAsync<T>(HttpMethod method, string path, object? body = null, CancellationToken ct = default)
    {
        if (method == HttpMethod.Get) return await GetAsync<T>(path, ct);
        using var response = await WriteAsync(method, path, body, ct);
        if (response.StatusCode == HttpStatusCode.NoContent) return default!;
        if (typeof(T) == typeof(SessionDto))
            return (T)(object)ReadSession(await response.Content.ReadAsStringAsync(ct))!;
        return (await response.Content.ReadFromJsonAsync<T>(Json.Options, ct))!;
    }

    /// <summary>Envoie une requête sans lire de réponse.</summary>
    public async Task SendAsync(HttpMethod method, string path, object? body = null, CancellationToken ct = default)
    {
        using var response = await WriteAsync(method, path, body, ct);
    }

    /// <summary>
    /// Écriture : envoyée tout de suite si l'ordinateur principal répond. Sinon, une opération du quotidien
    /// (inscription, encaissement, dépense, présences, notes, discipline) est gardée pour envoi au retour ;
    /// les autres demandent le serveur et sont refusées avec une explication.
    /// </summary>
    private async Task<HttpResponseMessage> WriteAsync(HttpMethod method, string path, object? body, CancellationToken ct)
    {
        var key = Guid.NewGuid().ToString("N");
        if (method == HttpMethod.Post && (path is "api/paiements" or "api/paiements/lot") && body is not null)
        {
            var payload = JsonSerializer.SerializeToNode(body, Json.Options)!.AsObject();
            key = payload["idempotencyKey"]?.GetValue<string>() is { Length: > 0 } previousKey ? previousKey : key;
            payload["idempotencyKey"] = key;
            body = payload;
        }
        if (AuthorityRetired && Queueable(method, path))
            throw new ApiException("Ancien serveur retiré. Rejoignez le nouveau serveur ; les opérations en attente sont conservées pour rapprochement.", 410) { Code = "serveur_retire" };
        if (LicenseReadOnly && Queueable(method, path))
            throw new ApiException("Licence SCOLIA en lecture seule : cette modification est suspendue.", 423)
            { Code = "licence_lecture_seule" };
        var sourceStore = Offline;
        var sourceUser = sourceStore?.User ?? string.Empty;
        Infrastructure.OutboxItem? durable = null;
        if (sourceStore is not null && sourceUser.Length > 0 && Queueable(method, path))
        {
            durable = new Infrastructure.OutboxItem
            {
                Key = key, Method = method.Method, Path = path,
                Body = JsonSerializer.Serialize(body ?? new { }, Json.Options),
                Label = Describe(method, path), User = sourceUser,
            };
            // Enregistrement durable AVANT l'envoi. En cas de changement de
            // compte pendant l'attente, la source et son identité sont fixées.
            await Task.Run(() => sourceStore.Enqueue(durable), ct);
        }
        // Même principe que pour la lecture : lorsqu'une coupure est confirmée,
        // aucune validation ne doit attendre inutilement une nouvelle requête réseau.
        // L'opération a déjà été journalisée avec sa clé d'idempotence.
        if (!IsOnline && CanUseOfflineCache)
        {
            if (durable is null)
                throw new OfflineException("Cette action nécessite l'ordinateur principal. Reconnectez-vous pour la terminer.");
            Queued?.Invoke(durable);
            DepositSoon();
            throw new OfflineQueuedException($"{durable.Label} : enregistré sur cet appareil. Envoi automatique au retour de l'appareil principal.");
        }
        try
        {
            // Une écriture durable n'attend pas 60 secondes devant un serveur
            // silencieux. La reprise de fond conserve exactement la même clé.
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
            if (durable is not null)
                deadline.CancelAfter(IsLongDistance ? TimeSpan.FromSeconds(8) : TimeSpan.FromSeconds(3));
            var response = await SendRawAsync(method, path, body, deadline.Token, key);
            // HTTP 202 signifie « accepté pour traitement » et non « appliqué ».
            // Ne pas confirmer un paiement, une inscription ou une note si le
            // serveur a seulement placé la demande en attente.
            if (response.StatusCode == HttpStatusCode.Accepted && durable is not null)
            {
                response.Dispose();
                Queued?.Invoke(durable);
                DepositSoon();
                throw new OfflineQueuedException(
                    $"{durable.Label} : reçu par le serveur, validation définitive en attente.");
            }
            if (response.StatusCode == HttpStatusCode.Accepted && path.StartsWith("api/localisation/", StringComparison.Ordinal))
            {
                response.Dispose();
                throw new ApiException("Pointage non confirmé. Actualisez l'état auprès du serveur.", 202);
            }
            if (durable is not null && sourceStore is not null)
            {
                await ConfirmDailyAttendanceCacheAsync(sourceStore, sourceUser, durable, response, ct);
                await Task.Run(() => sourceStore.SentFor(sourceUser, durable.Id), ct);
            }
            return response;
        }
        catch (Exception ex) when (IsDisconnected(ex, ct))
        {
            SetOnline(false);
            if (durable is null) throw new OfflineException("Appareil principal injoignable : cette action demande la connexion. Elle sera possible dès son retour.");
            Queued?.Invoke(durable);
            DepositSoon();
            throw new OfflineQueuedException($"{durable.Label} : enregistré sur cet appareil. Envoi automatique au retour de l'appareil principal.");
        }
        catch (ApiException ex) when (durable is not null && IsTemporarySyncStatus(ex.Status))
        {
            // Réponse temporaire, opération déjà écrite durablement en SQLite.
            // Réutiliser l'ID d'opération lors de la reprise sans créer de conflit.
            Queued?.Invoke(durable);
            DepositSoon();
            throw new OfflineQueuedException(
                $"{durable.Label} : enregistré localement, synchronisation et validation en attente.");
        }
        catch (ApiException ex)
        {
            if (durable is not null && sourceStore is not null)
            {
                if (AuthorityRetired) { /* conserver l'opération : rapprochement humain sur le nouvel hôte. */ }
                else if (ex.Status == 423)
                {
                    // Action NOUVELLE refusée pour licence : ne pas créer un
                    // faux conflit ni une écriture que l'école n'a pas le droit de faire.
                    sourceStore.SentFor(sourceUser, durable.Id);
                    LicenseReadOnly = true;
                }
                else if (ex.Status != 401)
                    sourceStore.RefusedFor(sourceUser, durable.Id, ex.Message);
            }
            throw;
        }
    }

    /// <summary>
    /// Envoie les opérations gardées hors ligne, dans l'ordre où elles ont été faites. Chacune garde sa clé :
    /// le serveur ne l'applique qu'une fois, même si une première tentative avait abouti sans réponse.
    /// Une opération refusée (le mois a été payé entre-temps sur un autre poste) passe en conflit, avec le motif.
    /// </summary>
    public async Task<(int Sent, int Refused)> FlushAsync(CancellationToken ct = default)
    {
        if (Offline is null || AuthorityRetired) return (0, 0);
        await flushGate.WaitAsync(ct);
        try
        {
        int sent = 0, refused = 0;
        var connectionLost = false;
        var flushingStore = Offline;
        if (flushingStore is null || AuthorityRetired) return (0, 0);
        var flushingUser = flushingStore.User;
        if (string.IsNullOrWhiteSpace(flushingUser)) return (0, 0);
        var flushingGeneration = flushingStore.ReadGeneration;
        var flushingHttp = http;
        var pending = flushingStore.OutboxFor(flushingUser);
        if (pending.Count > 0 && flushingStore.RequiresVerifiedReplay(flushingUser))
        {
            var current = await CurrentSessionAsync(ct);
            if (current is null || !string.Equals(current.UserName, flushingUser, StringComparison.OrdinalIgnoreCase) ||
                !flushingStore.MatchesReplaySession(current) || !ReferenceEquals(Offline, flushingStore) ||
                flushingStore.ReadGeneration != flushingGeneration || !ReferenceEquals(http, flushingHttp)) return (0, 0);
        }
        foreach (var item in pending)
        {
            if (!ReferenceEquals(Offline, flushingStore) || !ReferenceEquals(http, flushingHttp) ||
                flushingStore.ReadGeneration != flushingGeneration ||
                !string.Equals(flushingStore.User, flushingUser, StringComparison.Ordinal))
                break; // Un autre compte a pris l'interface pendant l'envoi.
            if (Scolia.Domain.Cloud.CloudOperationRules.IsStaffSignature(item.Path))
            {
                flushingStore.RefusedFor(flushingUser, item.Id,
                    "Ancien pointage en attente. Vérifiez sa date auprès du secrétariat avant régularisation.");
                refused++;
                continue;
            }
            try
            {
                using var request = new HttpRequestMessage(new HttpMethod(item.Method), item.Path)
                {
                    Content = new StringContent(item.Body, System.Text.Encoding.UTF8, "application/json"),
                };
                request.Headers.Add("Idempotency-Key", item.Key);
                using var response = await flushingHttp.SendAsync(request, ct);
                if (ReferenceEquals(http, flushingHttp)) ObserveAuthority(response);
                if (AuthorityRetired) break; // Ancienne autorité retirée : conserver la file pour rapprochement humain.
                if (!ReferenceEquals(Offline, flushingStore) || !ReferenceEquals(http, flushingHttp) ||
                    flushingStore.ReadGeneration != flushingGeneration) break;
                if (response.StatusCode == HttpStatusCode.Accepted)
                    break; // Reçu mais pas encore confirmé par le moteur métier.
                if (response.IsSuccessStatusCode)
                {
                    await ConfirmDailyAttendanceCacheAsync(flushingStore, flushingUser, item, response, ct);
                    flushingStore.SentFor(flushingUser, item.Id);
                    sent++;
                    continue;
                }
                // 3xx (page Access), timeout/quota ou incident cloud : conserver
                // intégralement la file et la clé d'idempotence, puis réessayer.
                if (IsTemporarySyncStatus((int)response.StatusCode)) break;
                var error = await ToException(response);
                // Session expirée : l'opération attend la reconnexion, elle n'est pas en conflit.
                if (error.Status is 401 or 423) break; // Licence bloquée : garder les anciennes écritures intactes.
                flushingStore.RefusedFor(flushingUser, item.Id, error.Message);
                refused++;
            }
            catch (ObjectDisposedException) when (!ReferenceEquals(http, flushingHttp)) { break; }
            catch (Exception ex) when (IsDisconnected(ex, ct))
            {
                connectionLost = true;
                SetOnline(false);
                break;
            }
        }
        // Une première opération envoyée ne signifie pas que les suivantes ont
        // réussi : ne jamais repasser au vert après une coupure en plein lot.
        if (sent > 0 && !connectionLost) SetOnline(true);
        return (sent, refused);
        }
        finally { flushGate.Release(); }
    }

    private static async Task ConfirmDailyAttendanceCacheAsync(Infrastructure.OfflineStore store, string account,
        Infrastructure.OutboxItem item, HttpResponseMessage response, CancellationToken ct)
    {
        if (!Infrastructure.OfflineReplica.IsDailyAttendancePath(item.Path) || item.Method != "PUT" ||
            !string.Equals(store.User, account, StringComparison.Ordinal)) return;
        var generation = store.ReadGeneration;
        try
        {
            var input = JsonSerializer.Deserialize<DailyAttendanceInputDto>(item.Body, Json.Options);
            var receipt = JsonSerializer.Deserialize<DailyAttendanceReceiptDto>(await response.Content.ReadAsByteArrayAsync(ct), Json.Options);
            if (store.ReadGeneration != generation || store.User != account) return;
            var snapshot = store.ReadSnapshotFor(account,item.Path,generation)?.Json;
            var confirmed = input is not null && receipt is not null
                ? Infrastructure.OfflineReplica.ConfirmDailyAttendance(snapshot,input,receipt) : null;
            if (confirmed is null) store.RemovePageFor(account,item.Path);
            else store.SaveReadSnapshotFor(account,item.Path,confirmed,false,generation);
        }
        catch (Exception ex) when (ex is JsonException or IOException or HttpRequestException or NotSupportedException)
        {
            if (store.ReadGeneration == generation && store.User == account) store.RemovePageFor(account,item.Path);
        }
    }

    /// <summary>Réponses HTTP non définitives qui exigent une reprise sans perte.</summary>
    private static bool IsTemporarySyncStatus(int status) =>
        status is >= 300 and < 400 or 408 or 425 or 429 or >= 500;

    /// <summary>Coupure de l'ordinateur principal ou du Wi-Fi, par opposition à un refus du serveur.</summary>
    private static bool IsDisconnected(Exception ex, CancellationToken ct) => ex switch
    {
        HttpRequestException when !ct.IsCancellationRequested => true,
        IOException when !ct.IsCancellationRequested => true,
        OperationCanceledException when !ct.IsCancellationRequested => true,
        ApiException { Status: 502 or 503 or 504 } => true,
        _ => false,
    };

    /// <summary>Pages gardées sur l'appareil : les données métier, pas le direct ni la santé du serveur.</summary>
    private static bool Cacheable(string path) =>
        path.StartsWith("api/", StringComparison.Ordinal)
        && !path.StartsWith("api/direct", StringComparison.Ordinal)
        && !path.StartsWith("api/revision", StringComparison.Ordinal)
        && !path.StartsWith("api/sante", StringComparison.Ordinal)
        && !path.StartsWith("api/session", StringComparison.Ordinal)
        && !path.StartsWith("api/parent/", StringComparison.Ordinal)
        && !path.StartsWith("api/comptes-parents/", StringComparison.Ordinal)
        && !path.StartsWith("api/organisation", StringComparison.Ordinal)
        && !path.StartsWith("api/localisation", StringComparison.Ordinal) // Mesures et zone GPS : lecture fraîche exclusivement.
        // Invitation du relais et marque de transfert : jamais depuis une copie locale.
        && !path.StartsWith("api/serveur-dedie", StringComparison.Ordinal)
        && !path.StartsWith("api/serveur-transfert", StringComparison.Ordinal)
        // Les motifs personnels de justification ne sont consultables que sur le serveur.
        && !(path.StartsWith("api/personnel/", StringComparison.Ordinal) && path.Contains("/justifications", StringComparison.Ordinal))
        // État et code de secours de la sauvegarde en ligne : jamais gardés sur l'appareil.
        && !path.StartsWith("api/nuage", StringComparison.Ordinal);

    /// <summary>
    /// Écritures du quotidien qui peuvent attendre le retour du serveur. Les aperçus, les exports, les sauvegardes,
    /// les effacements et les réglages de l'établissement demandent le serveur, tout de suite.
    /// </summary>
    public static bool Queueable(HttpMethod method, string path) =>
        (method == HttpMethod.Post && path == "api/deliberation/cotes-par-code")
        || Scolia.Domain.Cloud.CloudOperationRules.Queueable(method.Method, path);

    private static string Describe(HttpMethod method, string path) => path switch
    {
        _ when path.StartsWith("api/paiements/lot", StringComparison.Ordinal) => "Encaissement par lot",
        _ when path.Contains("annulation", StringComparison.Ordinal) => "Annulation",
        _ when path.StartsWith("api/paiements", StringComparison.Ordinal) => "Encaissement",
        _ when path.StartsWith("api/apprenants", StringComparison.Ordinal) && method == HttpMethod.Post => "Inscription",
        _ when path.StartsWith("api/apprenants", StringComparison.Ordinal) || path.StartsWith("api/inscriptions", StringComparison.Ordinal) => "Dossier de l'apprenant",
        _ when path.StartsWith("api/depenses", StringComparison.Ordinal) => "Dépense",
        _ when path == "api/deliberation/cotes-par-code" => "Encodage d'une note anonyme",
        _ when method == HttpMethod.Post && path.StartsWith("api/enseignant/cours/", StringComparison.Ordinal)
            && path.EndsWith("/cahier", StringComparison.Ordinal) => "Séance du cahier de matières",
        _ when Infrastructure.OfflineReplica.IsDailyAttendancePath(path) => "Appel quotidien des apprenants",
        _ when path.StartsWith("api/scolarite/presences", StringComparison.Ordinal) => "Appel des présences",
        _ when path.StartsWith("api/scolarite/discipline", StringComparison.Ordinal) => "Discipline",
        _ when path.StartsWith("api/scolarite/evaluations", StringComparison.Ordinal) => "Notes",
        _ when path.StartsWith("api/personnel", StringComparison.Ordinal) => "Pointage",
        _ => "Opération",
    };

    /// <summary>Télécharge un document (PDF, Excel, CSV, sauvegarde) servi par l'API.</summary>
    public async Task<byte[]> DownloadAsync(string path, CancellationToken ct = default)
    {
        // Le logo de l'établissement est gardé sur l'appareil : il reste affiché
        // dès la connexion hors ligne, sans essayer un téléchargement de 60 s.
        var keep = path == "api/etablissement/logo";
        var logoStore = Offline;
        var logoUser = logoStore?.User ?? string.Empty;
        ct.ThrowIfCancellationRequested();
        if (!IsOnline && CanUseOfflineCache)
        {
            if (keep && Offline!.ReadPage(path) is { } cached)
                return Convert.FromBase64String(cached.Json);
            throw new OfflineException(keep
                ? "Le logo de l'établissement n'a pas encore été enregistré sur cet appareil."
                : "L'export ou le document demandé exige la connexion au serveur.");
        }

        try
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
            if (keep) deadline.CancelAfter(ReadTimeout);
            using var response = await http.GetAsync(path, deadline.Token);
            if (!response.IsSuccessStatusCode) throw await ToException(response);
            var bytes = await response.Content.ReadAsByteArrayAsync(deadline.Token);
            if (keep && logoStore is not null && logoUser.Length > 0)
                logoStore.SavePageFor(logoUser, path, Convert.ToBase64String(bytes));
            return bytes;
        }
        catch (Exception ex) when (keep && IsDisconnected(ex, ct))
        {
            SetOnline(false);
            if (Offline?.ReadPage(path) is { } saved)
                return Convert.FromBase64String(saved.Json);
            throw new OfflineException("Le logo de l'établissement n'a pas encore été enregistré sur cet appareil.");
        }
    }

    /// <summary>Demande un document (PDF) et lit l'en-tête X-Cartes-Ecartees : le nombre d'éléments écartés.</summary>
    public async Task<(byte[] Bytes, int Skipped)> PostDocumentAsync(string path, object body, CancellationToken ct = default)
    {
        using var response = await SendRawAsync(HttpMethod.Post, path, body, ct);
        var skipped = response.Headers.TryGetValues("X-Cartes-Ecartees", out var values)
            ? int.Parse(values.Single(), System.Globalization.CultureInfo.InvariantCulture) : 0;
        return (await response.Content.ReadAsByteArrayAsync(ct), skipped);
    }

    /// <summary>Envoie des fichiers en multipart (import Excel, logo).</summary>
    public Task<T> UploadAsync<T>(HttpMethod method, string path, IEnumerable<UploadedFile> files, CancellationToken ct = default) =>
        UploadFormAsync<T>(method, path, files, null, ct);

    /// <summary>Import de documents protégés : la phrase secrète va dans le corps POST, jamais l'URL.</summary>
    public Task<T> UploadWithFieldsAsync<T>(HttpMethod method, string path, IEnumerable<UploadedFile> files,
        IReadOnlyDictionary<string, string> fields, CancellationToken ct = default) =>
        UploadFormAsync<T>(method, path, files, fields, ct);

    private async Task<T> UploadFormAsync<T>(HttpMethod method, string path, IEnumerable<UploadedFile> files,
        IReadOnlyDictionary<string, string>? fields, CancellationToken ct)
    {
        using var content = new MultipartFormDataContent();
        if (fields is not null)
            foreach (var pair in fields) content.Add(new StringContent(pair.Value), pair.Key);
        foreach (var file in files)
        {
            // Le type du fichier accompagne l'envoi : le serveur et les journaux savent ce qu'ils reçoivent.
            var part = new ByteArrayContent(file.Data);
            part.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(MediaTypeOf(file.FileName));
            content.Add(part, file.Field, file.FileName);
        }
        using var request = new HttpRequestMessage(method, path) { Content = content };
        using var response = await http.SendAsync(request, ct);
        if (!response.IsSuccessStatusCode) throw await ToException(response);
        if (response.StatusCode == HttpStatusCode.NoContent) return default!;
        return (await response.Content.ReadFromJsonAsync<T>(Json.Options, ct))!;
    }

    private static string MediaTypeOf(string fileName) => Path.GetExtension(fileName).ToLowerInvariant() switch
    {
        ".png" => "image/png",
        ".jpg" or ".jpeg" or ".jpe" or ".jfif" => "image/jpeg",
        ".webp" => "image/webp",
        ".gif" => "image/gif",
        ".xlsx" => "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
        ".csv" => "text/csv",
        ".pdf" => "application/pdf",
        ".zip" => "application/zip",
        ".db" or ".sqlite" => "application/vnd.sqlite3",
        _ => "application/octet-stream",
    };

    /// <summary>Construit une chaîne de requête. Les valeurs vides sont omises.</summary>
    public static string Query(params (string Key, object? Value)[] parameters)
    {
        var parts = new List<string>();
        foreach (var (key, value) in parameters)
        {
            var text = value switch
            {
                null => null,
                DateOnly d => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                bool b => b ? "true" : "false",
                IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
                _ => value.ToString(),
            };
            if (!string.IsNullOrWhiteSpace(text)) parts.Add($"{Uri.EscapeDataString(key)}={Uri.EscapeDataString(text)}");
        }
        return parts.Count == 0 ? string.Empty : "?" + string.Join('&', parts);
    }

    private async Task<HttpResponseMessage> ReadRawAsync(HttpClient sourceHttp, string path, string? etag, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        if (etag is not null)
            request.Headers.TryAddWithoutValidation("If-None-Match", etag);
        var response = await sourceHttp.SendAsync(request, ct);
        if (ReferenceEquals(http, sourceHttp)) ObserveAuthority(response);
        if (response.IsSuccessStatusCode || response.StatusCode == HttpStatusCode.NotModified)
        {
            if (ReferenceEquals(http, sourceHttp)) SetOnline(true);
            return response;
        }
        var error = await ToException(response);
        response.Dispose();
        throw error;
    }

    private async Task<HttpResponseMessage> SendRawAsync(HttpMethod method, string path, object? body, CancellationToken ct, string? key = null)
    {
        using var request = new HttpRequestMessage(method, path);
        if (method != HttpMethod.Get)
        {
            request.Content = JsonContent.Create(body ?? new { }, options: Json.Options);
            request.Headers.Add("Idempotency-Key", key ?? Guid.NewGuid().ToString("N"));
            if (CurrentLocks.Value is { } locks) request.Headers.Add("X-Scolia-Verrou", locks);
        }
        var sourceHttp = http;
        var response = await sourceHttp.SendAsync(request, ct);
        if (ReferenceEquals(http, sourceHttp)) ObserveAuthority(response);
        if (response.IsSuccessStatusCode)
        {
            SetOnline(true);
            return response;
        }
        var error = await ToException(response);
        response.Dispose();
        throw error;
    }

    private static async Task<ApiException> ToException(HttpResponseMessage response)
    {
        var status = (int)response.StatusCode;
        try
        {
            using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            if (doc.RootElement.TryGetProperty("title", out var title) && title.GetString() is { Length: > 0 } text)
            {
                var code = doc.RootElement.TryGetProperty("code", out var c) ? c.GetString() : null;
                // Connexion verrouillée : le serveur donne le temps restant pour le compte à rebours.
                if (doc.RootElement.TryGetProperty("retryAfterSeconds", out var retry) && retry.TryGetInt32(out var seconds))
                    return new ApiException(text, status) { Code = code, RetryAfterSeconds = seconds };
                // Validation : le premier message de champ précise ce qui est incorrect.
                if (doc.RootElement.TryGetProperty("errors", out var errors) && errors.ValueKind == JsonValueKind.Object)
                    foreach (var field in errors.EnumerateObject())
                        if (field.Value.ValueKind == JsonValueKind.Array && field.Value.GetArrayLength() > 0)
                            return new ApiException($"{text} {field.Value[0].GetString()}", status);
                return new ApiException(text, status);
            }
        }
        catch (JsonException) { }
        return new ApiException(response.StatusCode switch
        {
            HttpStatusCode.Forbidden => "Vous n'avez pas les droits nécessaires pour cette action.",
            HttpStatusCode.Unauthorized => "Votre session a expiré. Reconnectez-vous.",
            (HttpStatusCode)429 => "Trop de tentatives. Patientez une minute.",
            _ => $"Erreur {status}",
        }, status);
    }

    public void Dispose() => http.Dispose();
}

/// <summary>Fichier joint à un envoi multipart.</summary>
public sealed record UploadedFile(string Field, string FileName, byte[] Data);

/// <summary>Ordinateur principal injoignable pour une action qui le demande : le message dit quoi faire.</summary>
public sealed class OfflineException(string message) : ApiException(message, 0);

/// <summary>Écriture gardée sur l'appareil pendant une coupure : ce n'est pas une erreur, l'envoi suivra.</summary>
public sealed class OfflineQueuedException(string message) : Exception(message);

/// <summary>Erreur renvoyée par le serveur (format RFC 9457), message lisible en français.</summary>
public class ApiException(string message, int status = 0) : Exception(message)
{
    public int Status { get; } = status;
    public string? Code { get; init; }
    public int? RetryAfterSeconds { get; init; }
}
