using System.Buffers.Text;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Scolia.Domain.Cloud;

namespace Scolia.Bureau.Api;

/// <summary>
/// Relève en ligne : quand l'ordinateur principal ne répond pas, chaque opération gardée sur l'appareil
/// est aussi déposée, chiffrée pour le serveur, dans la boîte de l'établissement (console JP-Services).
/// L'opération est alors en sécurité même si l'appareil est perdu ; le serveur l'applique à son retour et
/// l'appareil, informé de l'issue, ne la renvoie pas une seconde fois.
/// </summary>
public sealed partial class ScoliaClient
{
    private static readonly HttpClient CloudHttp = new(new SocketsHttpHandler
    {
        UseCookies = false, AllowAutoRedirect = false, ConnectTimeout = TimeSpan.FromSeconds(8),
    })
    { Timeout = TimeSpan.FromSeconds(20) };

    private readonly SemaphoreSlim depositGate = new(1, 1);

    // La sonde d'un poste Windows peut rester active alors que son ordinateur
    // principal est éteint. Retenter le dépôt cloud sans monopoliser le réseau,
    // ni déclencher un dépôt à chaque battement de l'interface.
    private long lastCloudProbeDepositTicks;

    private void RetryCloudDepositWhileHostUnavailable()
    {
        if (Offline is not { User.Length: > 0 } store) return;
        var now = DateTime.UtcNow.Ticks;
        var previous = Interlocked.Read(ref lastCloudProbeDepositTicks);
        if (now - previous < TimeSpan.FromMinutes(2).Ticks ||
            Interlocked.CompareExchange(ref lastCloudProbeDepositTicks, now, previous) != previous)
            return;
        if (store.Outbox().Any(item => !item.Deposited))
            DepositSoon();
    }

    /// <summary>Dépôt en arrière-plan juste après la mise en file : la saisie n'attend jamais Internet.</summary>
    private void DepositSoon()
    {
        // Ne pas démarrer de travail de fond lorsque ce compte ne possède
        // pas d'autorisation cloud utilisable. Cela évite les lectures différées
        // d'une base locale qui pourrait déjà avoir été fermée et accélère
        // les opérations hors ligne sans liaison cloud activée.
        var store = Offline;
        var user = store?.User ?? string.Empty;
        if (store is null || user.Length == 0 || !Usable(ReadAccess(store, user))) return;
        _ = Task.Run(async () =>
        {
            try { await DepositPendingAsync(); }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                System.Diagnostics.Trace.WriteLine($"SCOLIA : dépôt en ligne différé ({ex.GetType().Name}).");
            }
        });
    }

    /// <summary>Nombre d'opérations de ce compte déjà en sécurité en ligne.</summary>
    public int DepositedCount => Offline is { } store && store.User.Length > 0 ? store.Outbox().Count(i => i.Deposited) : 0;

    /// <summary>Après une connexion au serveur : renouvelle l'accès de dépôt du compte (30 jours).</summary>
    public async Task RefreshCloudAccessAsync(CancellationToken ct = default)
    {
        var store = Offline;
        var user = store?.User ?? string.Empty;
        if (store is null || user.Length == 0 || !IsOnline) return;
        try
        {
            // Lecture directe, hors cache des pages : l'accès n'est gardé qu'à un seul endroit, chiffré.
            using var response = await http.GetAsync("api/nuage/depot", ct);
            if (!response.IsSuccessStatusCode) return;
            var access = await response.Content.ReadFromJsonAsync<CloudDepositAccess>(Json.Options, ct);
            if (access is null) return;
            await Task.Run(() => store.SaveCloudAccessFor(user, JsonSerializer.Serialize(access, Json.Options)), ct);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException) { }
    }

    private static CloudDepositAccess? ReadAccess(Infrastructure.OfflineStore store, string user)
    {
        try
        {
            return store.ReadCloudAccessFor(user) is { Length: > 0 } text
                ? JsonSerializer.Deserialize<CloudDepositAccess>(text, Json.Options) : null;
        }
        // Ne jamais déclencher de dépôt si la délégation chiffrée est
        // illisible ou altérée. L'outbox est conservée pour une reconnexion
        // personnelle et une nouvelle autorisation de l'établissement.
        catch (Exception ex) when (ex is JsonException or InvalidDataException
            or IOException or UnauthorizedAccessException or
            System.Security.Cryptography.CryptographicException)
        {
            System.Diagnostics.Trace.WriteLine(
                $"SCOLIA cloud : délégation illisible ({ex.GetType().Name}).");
            return null;
        }
    }

    private static bool Usable(CloudDepositAccess? access) =>
        access is { Enabled: true, ServiceUrl.Length: > 0, DepositToken.Length: > 0, DepositKey.Length: > 0, Delegation.Length: > 0 }
        && (access.ExpiresUtc is null || access.ExpiresUtc > DateTime.UtcNow)
        && Uri.TryCreate(access.ServiceUrl, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps;

    /// <summary>
    /// Indique si au moins une opération non déposée dispose d'une délégation
    /// cloud encore valable. Ne dépend pas d'une connexion au PC principal.
    /// Aucun accès n'est accordé par la simple présence d'une opération.
    /// </summary>
    public static bool HasPendingDelegatedDeposits(Infrastructure.OfflineStore store)
    {
        ArgumentNullException.ThrowIfNull(store);
        return store.AccountsAwaitingCloudDeposit()
            .Any(account => Usable(ReadAccess(store, account)));
    }

    /// <summary>
    /// Reprendre les dépôts chiffrés, dans chaque compte ayant déjà reçu sa
    /// délégation signée. Cette méthode ne valide JAMAIS les paiements :
    /// l'accusé de dépôt conserve l'outbox jusqu'à validation métier.
    /// </summary>
    public async Task<bool> DepositDelegatedAccountsAsync(CancellationToken ct = default)
    {
        var store = Offline;
        if (store is null) return false;
        var originalUser = store.User;
        try
        {
            foreach (var account in store.AccountsAwaitingCloudDeposit())
            {
                ct.ThrowIfCancellationRequested();
                if (!Usable(ReadAccess(store, account))) continue;
                store.User = account;
                await DepositPendingAsync(ct);
            }
        }
        finally
        {
            // Évite de faire passer la prochaine opération d'un utilisateur
            // pour celle d'un autre si le même ScoliaClient reste vivant.
            store.User = originalUser;
        }
        return HasPendingDelegatedDeposits(store);
    }

    /// <summary>
    /// Le moteur local doit aussi relever les issues des dépôts antérieurs
    /// même si aucune nouvelle opération ne doit partir.
    /// </summary>
    public static bool HasPendingDelegatedMailboxWork(Infrastructure.OfflineStore store)
    {
        ArgumentNullException.ThrowIfNull(store);
        return HasPendingDelegatedDeposits(store) ||
            store.AccountsAwaitingCloudOutcome()
                .Any(account => Usable(ReadAccess(store, account)));
    }

    /// <summary>
    /// Relever l'issue de chaque dépôt déjà autorisé sans connexion au PC.
    /// Seule la réponse métier « applied » retire l'opération de l'outbox.
    /// Une réponse « pending » ou « refused » reste disponible pour arbitrage.
    /// </summary>
    public async Task<int> ReconcileDelegatedAccountsAsync(CancellationToken ct = default)
    {
        var store = Offline;
        if (store is null) return 0;
        var originalUser = store.User;
        var confirmed = 0;
        try
        {
            foreach (var account in store.AccountsAwaitingCloudOutcome())
            {
                ct.ThrowIfCancellationRequested();
                if (!Usable(ReadAccess(store, account))) continue;
                store.User = account;
                confirmed += await ReconcileCloudAsync(ct);
            }
        }
        finally
        {
            store.User = originalUser;
        }
        return confirmed;
    }

    /// <summary>
    /// Dépose, dans l'ordre, les opérations du compte pas encore en sécurité en ligne. S'arrête à la première
    /// difficulté pour ne jamais inverser l'ordre ; tout reste gardé sur l'appareil.
    /// </summary>
    public async Task<int> DepositPendingAsync(CancellationToken ct = default)
    {
        var store = Offline;
        var user = store?.User ?? string.Empty;
        if (store is null || user.Length == 0) return 0;
        var access = ReadAccess(store, user);
        if (!Usable(access)) return 0;
        if (!await depositGate.WaitAsync(0, ct)) return 0;
        try
        {
            var key = Convert.FromBase64String(access!.DepositKey!);
            var target = new Uri(new Uri(access.ServiceUrl!), "api/v1/device/mailbox");
            var deposited = 0;
            foreach (var item in store.OutboxFor(user).Where(i => !i.Deposited).OrderBy(i => i.CreatedAt))
            {
                var operation = new CloudOperation(item.Key, item.Method, item.Path, item.Body, item.Label,
                    access.Delegation!, item.CreatedAt.ToUniversalTime(), Infrastructure.DeviceIdentity.Id);
                var payload = Base64Url.EncodeToString(CloudSeal.Seal(JsonSerializer.SerializeToUtf8Bytes(operation, Json.Options), key, CloudSeal.OperationContext));
                using var request = new HttpRequestMessage(HttpMethod.Post, target)
                {
                    Content = JsonContent.Create(new
                    {
                        op_id = item.Key, device_id = Infrastructure.DeviceIdentity.Id,
                        sequence = new DateTimeOffset(item.CreatedAt.ToUniversalTime()).ToUnixTimeMilliseconds(), payload,
                    }),
                };
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", access.DepositToken);
                using var response = await CloudHttp.SendAsync(
                    request, HttpCompletionOption.ResponseHeadersRead, ct);
                if (!response.IsSuccessStatusCode) break;
                // Refuser un HTTP 2xx sans vraie confirmation de stockage :
                // ne jamais solder un paiement pour une réponse vide/illisible.
                var body = await CentralBoundedJson.ReadAsync(response, 16_384, ct);
                var receipt = CloudMailboxReceiptPolicy.Parse(body);
                if (receipt == CloudMailboxReceipt.Refused) break;
                if (receipt == CloudMailboxReceipt.Applied)
                    await Task.Run(() => store.SentFor(user, item.Id), ct);
                else
                    await Task.Run(() => store.MarkDepositedFor(user, item.Id), ct);
                deposited++;
            }
            return deposited;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or FormatException
            or InvalidOperationException or System.Security.Cryptography.CryptographicException
            or PlatformNotSupportedException or InvalidDataException) { return 0; }
        finally { depositGate.Release(); }
    }

    /// <summary>
    /// Demande l'issue des opérations déposées : celles que le serveur a déjà appliquées quittent la file
    /// (aucun renvoi en double). Une opération refusée reste : son renvoi direct montrera le motif.
    /// </summary>
    public async Task<int> ReconcileCloudAsync(CancellationToken ct = default)
    {
        var store = Offline;
        var user = store?.User ?? string.Empty;
        if (store is null || user.Length == 0) return 0;
        var access = ReadAccess(store, user);
        if (!Usable(access)) return 0;
        try
        {
            var deposited = store.OutboxFor(user).Where(i => i.Deposited).Take(200).ToList();
            if (deposited.Count == 0) return 0;
            using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(new Uri(access!.ServiceUrl!), "api/v1/device/mailbox/outcomes"))
            {
                Content = JsonContent.Create(new { op_ids = deposited.Select(i => i.Key).Distinct().ToArray() }),
            };
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", access.DepositToken);
            using var response = await CloudHttp.SendAsync(
                request, HttpCompletionOption.ResponseHeadersRead, ct);
            if (response.StatusCode != HttpStatusCode.OK) return 0;
            var body = await CentralBoundedJson.ReadAsync(response, 96_000, ct);
            // Un seul champ inconnu ou invalide doit être détecté AVANT tout
            // effacement d'opération : aucune confirmation partielle implicite.
            var applied = CloudMailboxReceiptPolicy.AppliedOutcomes(
                body, deposited.Select(item => item.Key));
            var done = 0;
            foreach (var item in deposited)
                if (applied.Contains(item.Key))
                {
                    await Task.Run(() => store.SentFor(user, item.Id), ct);
                    done++;
                }
            return done;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or InvalidOperationException
            or KeyNotFoundException or InvalidDataException)
        {
            return 0;
        }
    }

    /// <summary>
    /// Point d'entrée partagé par SCOLIA Windows et Android pour la future
    /// activation centrale. Nécessite une origine HTTPS approuvée, une
    /// invitation délivrée par le secrétariat et le mot de passe du titulaire.
    /// La confirmation n'est PAS une session et n'autorise PAS de données.
    /// </summary>
    public async Task<CentralPairingResult> PairCentralDeviceAsync(
        Uri trustedCentralOrigin, Guid invitationId, string token,
        string userName, string password, CancellationToken ct = default)
    {
        using var central = new CentralPairingClient();
        return await central.PairAsync(trustedCentralOrigin, invitationId,
            token, userName, password, Infrastructure.DeviceIdentity.Id, ct);
    }

    internal sealed record ConfiguredCentralOrigin(string Origin, Guid SchoolId);

    internal Task<ConfiguredCentralOrigin> ReadConfiguredCentralOriginAsync(CancellationToken ct) =>
        GetFreshAsync<ConfiguredCentralOrigin>("api/organisation/serveur-central", ct);

    internal async Task PairCurrentCentralAccountAsync(SessionDto account, ConfiguredCentralOrigin approved,
        Uri confirmedOrigin, Guid invitationId, string token, string password, CancellationToken ct)
    {
        var endpoint = CentralPairingClient.RequireTrustedHttps(confirmedOrigin);
        if (Offline is not { } store || !IsOnline || approved.SchoolId == Guid.Empty ||
            endpoint.AbsoluteUri != approved.Origin || store.User != account.UserName ||
            !store.CanRefreshCentralCatalogInBackgroundFor(account.UserName))
            throw new ApiException("Le compte ou l’adresse centrale configurée ne correspond pas.");

        var server = Server;
        var generation = store.ReadGeneration;
        bool StillActive() => ReferenceEquals(Offline, store) && Server == server &&
            store.ReadGeneration == generation && store.User == account.UserName &&
            store.ReadCentralLoginCandidate(account.UserName)?.Id == account.Id &&
            store.CanSyncCentralInBackgroundFor(account.UserName);

        // Relire l'adresse authentifiée avant de demander un mot de passe au service central.
        if (await ReadConfiguredCentralOriginAsync(ct) != approved || !StillActive())
            throw new ApiException("Le serveur central ou le compte a changé.");
        if (ReadActiveCentralSections(account.UserName) is { } sections && sections.Origin != endpoint &&
            (sections.State.PendingCount > 0 || ActiveCentralYearOutbox(account.UserName)?.Read().Count > 0))
            throw new ApiException("Des modifications attendent encore sur le serveur central précédent.");
        using var central = new CentralPairingClient();
        var device = Infrastructure.DeviceIdentity.Id;
        var result = await central.PairExistingAccountAsync(endpoint, invitationId, token, account.UserName, password, device,
            new CentralPairingClient.ExistingAccount(approved.SchoolId, account.Id, StillActive), ct);
        if (!StillActive() || result.SchoolId is null)
            throw new ApiException("La session locale a changé pendant le jumelage.");
        store.SetCentralLoginDenied(account.UserName, endpoint, result.SchoolId, denied: false);
        RequestCentralBackgroundSync();
    }

    /// <summary>
    /// Consulte les métadonnées D1 depuis Windows ou Android. Cette route ne
    /// contient pas encore les données scolaires et n'avance aucun checkpoint.
    /// Le JWT fourni doit être une session centrale et NON le JWT de jumelage.
    /// </summary>
    public async Task<CentralJournalPage> ReadCentralJournalPreviewAsync(
        Uri trustedCentralOrigin, string centralSessionJwt,
        long afterRevision = 0, CancellationToken ct = default)
    {
        using var journal = new CentralJournalClient();
        return await journal.ReadMetadataAsync(trustedCentralOrigin,
            centralSessionJwt, afterRevision, ct: ct);
    }

    /// <summary>Session de 15 minutes obtenue par la clé de l'appareil déjà
    /// appairé, sans stocker de JWT ni réenvoyer un mot de passe.</summary>
    public async Task<CentralSession> OpenCentralSessionAsync(
        Uri trustedCentralOrigin, string schoolId, string userName,
        CancellationToken ct = default)
    {
        using var central = new CentralPairingClient();
        return await central.OpenSessionAsync(trustedCentralOrigin, schoolId,
            userName, Infrastructure.DeviceIdentity.Id, ct);
    }

    /// <summary>
    /// Parcours complet d'identité native : ouvrir une session par ECDSA,
    /// puis lire UNIQUEMENT le journal informatif D1. Aucun accusé de
    /// réception ni écriture scolaire n'est exécuté.
    /// </summary>
    public async Task<CentralJournalPage> CheckCentralJournalAsync(
        Uri trustedCentralOrigin, string schoolId, string userName,
        long afterRevision = 0, CancellationToken ct = default)
    {
        var session = await OpenCentralSessionAsync(
            trustedCentralOrigin, schoolId, userName, ct);
        return await ReadCentralJournalPreviewAsync(
            trustedCentralOrigin, session.AccessToken, afterRevision, ct);
    }

    /// <summary>Connexion d'un titulaire déjà connu quand le serveur scolaire ne répond plus.</summary>
    public async Task<(SessionDto? Session, bool CentralConfirmed)> OpenCachedAccountAsync(
        Infrastructure.OfflineStore store, string userName, string password, CancellationToken ct = default)
    {
        var account = store.ReadCentralLoginCandidate(userName);
        if (account is null) return (null, false);
        using var central = new CentralPairingClient();
        var device = Infrastructure.DeviceIdentity.Id;
        var origin = central.ReadActiveOrigin(account.UserName, device, account.Id);
        if (origin is null) return (store.OfflineLogin(userName, password), false);
        var school = central.ReadSavedSchoolId(origin, account.UserName, device) ??
            throw new ApiException("L’autorisation du serveur central doit être renouvelée.");

        using var budget = CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(TimeSpan.FromSeconds(5));
        var deviceConfirmed = false;
        try
        {
            var session = await central.OpenSavedSessionAsync(origin, account.UserName, device, budget.Token);
            deviceConfirmed = true;
            await central.ConfirmAccountAsync(origin, session, account, password, budget.Token);
            if (central.ReadActiveOrigin(account.UserName, device, account.Id) != origin ||
                central.ReadSavedSchoolId(origin, account.UserName, device) != school)
                throw new ApiException("Le jumelage central a changé. Reconnectez-vous.");
            store.SetCentralLoginDenied(account.UserName, origin, school, denied: false);
            return (account, true);
        }
        catch (CentralPairingException refusal) when (refusal.Status is 401 or 403 or 409)
        {
            if (!deviceConfirmed || refusal.Status != 401 || store.OfflineLogin(userName, password) is not null)
            {
                store.SetCentralLoginDenied(account.UserName, origin, school, denied: true);
                store.SuspendBackgroundAccessFor(account.UserName);
            }
            throw new ApiException(deviceConfirmed && refusal.Status == 401
                ? "Mot de passe refusé par le serveur central."
                : "Accès central refusé. Vérifiez votre autorisation auprès du secrétariat.", refusal.Status);
        }
        catch (Exception ex) when (ex is HttpRequestException
                    { HttpRequestError: HttpRequestError.NameResolutionError or HttpRequestError.ConnectionError }
                || ex is OperationCanceledException && !ct.IsCancellationRequested
                || ex is CentralPairingException { Status: 502 or 503 or 504 }
                // Un Worker plus ancien peut autoriser l’appareil et ignorer
                // la route de confirmation du mot de passe. Le cache ne
                // s’ouvre alors qu’avec le secret local et sans refus antérieur.
                || deviceConfirmed && ex is CentralPairingException { Status: 404 })
        {
            if (store.IsCentralLoginDenied(account.UserName, origin, school))
                throw new ApiException("Ce compte a été refusé précédemment. Une confirmation centrale est nécessaire.");
            return (store.OfflineLogin(userName, password), false);
        }
        catch (CentralPairingException ex)
        {
            throw new ApiException(ex.Status == 429
                ? "Trop de tentatives auprès du serveur central. Réessayez dans quelques instants."
                : "Le serveur central n’a pas confirmé cette connexion.", ex.Status);
        }
    }

    /// <summary>Restaurer la session centrale à partir de l'école mémorisée
    /// sous une enveloppe protégée par le système, sans mot de passe.</summary>
    public async Task<CentralSession> OpenSavedCentralSessionAsync(
        Uri trustedCentralOrigin, string userName, CancellationToken ct = default)
    {
        using var central = new CentralPairingClient();
        return await central.OpenSavedSessionAsync(trustedCentralOrigin, userName,
            Infrastructure.DeviceIdentity.Id, ct);
    }

    /// <summary>Enregistre une modification de section dans SQLite, sans
    /// aucune attente du réseau. La clé d'idempotence est créée une seule fois
    /// et reste persistante jusqu'à confirmation métier D1.</summary>
    public Task<string> QueueCentralSectionAsync(Uri trustedCentralOrigin, string userName,
        Guid sectionId, string code, string name, bool active, CancellationToken ct = default) =>
        QueueCentralSectionAsync(trustedCentralOrigin, userName, sectionId, code, name, active,
            expectedRevision: null, ct);

    public async Task<string> QueueCentralSectionAsync(Uri trustedCentralOrigin, string userName,
        Guid sectionId, string code, string name, bool active, long? expectedRevision, CancellationToken ct = default)
    {
        if (Offline is not { } store || store.User != userName ||
            !store.CanRefreshCentralCatalogInBackgroundFor(userName) || LicenseReadOnly)
            throw new InvalidOperationException("Ce compte n’est pas autorisé à modifier les sections centrales.");
        using var central = new CentralPairingClient();
        var origin = CentralPairingClient.RequireTrustedHttps(trustedCentralOrigin);
        var activeOrigin = central.ReadActiveOrigin(
            store, userName, Infrastructure.DeviceIdentity.Id);
        // Une ancienne préproduction peut rester jumelée. Ne pas créer de
        // nouvelles opérations pour une destination désactivée qui ne sera
        // jamais reprise par WorkManager ni par la minuterie Windows.
        if (activeOrigin is null ||
            !string.Equals(activeOrigin.AbsoluteUri, origin.AbsoluteUri,
                StringComparison.Ordinal))
            throw new InvalidOperationException(
                "Cette adresse n'est pas le serveur central actif de ce compte.");
        var schoolId = central.ReadSavedSchoolId(origin,
            userName, Infrastructure.DeviceIdentity.Id) ??
            throw new InvalidOperationException("Cet appareil n'est pas jumelé à l'école centrale.");
        using var replica = new CentralSectionReplica(store, userName, schoolId, origin);
        if (store.IsCentralLoginDenied(userName, origin, schoolId))
            throw new ApiException("Le serveur central a retiré cet accès. Reconnectez-vous.");
        var operation = await replica.QueueUpsertAsync(sectionId, code, name, active, expectedRevision, ct);
        RequestCentralBackgroundSync();
        return operation;
    }

    private static void RequestCentralBackgroundSync()
    {
        // Sur Android, WorkManager reprend la file lorsque le réseau revient.
        try { Infrastructure.Platform.RequestBackgroundSync?.Invoke(); }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // Une erreur de WorkManager ne doit jamais faire croire que la
            // saisie n'a pas été enregistrée, ni provoquer un second envoi.
            System.Diagnostics.Trace.WriteLine(
                $"SCOLIA central : planification différée ({ex.GetType().Name}).");
        }
    }

    public (Uri Origin, CentralSectionLocalState State, IReadOnlyList<CentralSectionPendingChange> Conflicts)?
        ReadActiveCentralSections(string account)
    {
        if (Offline is not { } store || store.User != account ||
            !store.CanRefreshCentralCatalogInBackgroundFor(account))
            return null;
        using var central = new CentralPairingClient();
        var device = Infrastructure.DeviceIdentity.Id;
        var origin = central.ReadActiveOrigin(store, account, device);
        if (origin is null) return null;
        var school = central.ReadSavedSchoolId(origin, account, device);
        if (school is null || store.IsCentralLoginDenied(account, origin, school)) return null;
        using var replica = new CentralSectionReplica(store, account, school, origin);
        return (origin, replica.Local(), replica.Conflicts());
    }

    public async Task DiscardActiveCentralSectionConflictAsync(string account, Uri expectedOrigin,
        Guid sectionId, string operationId, CancellationToken ct = default)
    {
        if (Offline is not { } store || store.User != account ||
            !store.CanRefreshCentralCatalogInBackgroundFor(account))
            throw new ApiException("Ce compte ne peut pas résoudre le conflit central.");
        using var central = new CentralPairingClient();
        var device = Infrastructure.DeviceIdentity.Id;
        var origin = central.ReadActiveOrigin(store, account, device);
        var school = origin is null ? null : central.ReadSavedSchoolId(origin, account, device);
        if (origin is null || origin != expectedOrigin || school is null ||
            store.IsCentralLoginDenied(account, origin, school))
            throw new ApiException("L’accès ou le jumelage central a changé.");
        using var replica = new CentralSectionReplica(store, account, school, origin);
        await replica.DiscardConflictedSectionAsync(sectionId, operationId, ct);
    }

    /// <summary>
    /// Synchronisation facultative de l'origine réellement approuvée par le
    /// titulaire et ce poste. Fonctionne avec D1 même si l'ancien serveur PC
    /// ne répond plus ; ne synchronise que les sections du pilote.
    /// Null signifie qu'aucun jumelage central n'a été activé.
    /// </summary>
    public async Task<CentralSectionLocalState?> SyncActiveCentralSectionsAsync(
        string userName, CancellationToken ct = default)
    {
        if (Offline is not { } store ||
            !string.Equals(store.User, userName, StringComparison.Ordinal))
            throw new InvalidOperationException("Session locale différente du compte demandé.");
        using var central = new CentralPairingClient();
        var origin = central.ReadActiveOrigin(store, userName, Infrastructure.DeviceIdentity.Id);
        if (origin is null) return null;
        return await SyncCentralSectionsAsync(origin, userName, ct);
    }

    private readonly SemaphoreSlim centralCatalogGate = new(1, 1);

    public CentralAcademicYearOutbox? ActiveCentralYearOutbox(string account)
    {
        if (Offline is not { } store || store.User != account ||
            !store.CanRefreshCentralCatalogInBackgroundFor(account))
            return null;
        using var central = new CentralPairingClient();
        var device = Infrastructure.DeviceIdentity.Id;
        var origin = central.ReadActiveOrigin(store, account, device);
        var school = origin is null ? null : central.ReadSavedSchoolId(origin, account, device);
        if (origin is null || school is null || store.IsCentralLoginDenied(account, origin, school)) return null;
        return new CentralAcademicYearOutbox(store, account, school, origin);
    }

    public void QueueCentralYear(string account, string label, int startMonth, int endMonth, int lastOnTimeDay)
    {
        if (LicenseReadOnly || Offline?.IsLicenseReadOnlyFor(account) == true)
            throw new ApiException("La licence de cet établissement autorise uniquement la consultation.");
        var outbox = ActiveCentralYearOutbox(account) ??
            throw new ApiException("Vérifiez le jumelage et les droits du compte.");
        outbox.Enqueue(label, startMonth, endMonth, lastOnTimeDay);
        RequestCentralBackgroundSync();
    }

    /// <summary>Lecture informative du calendrier pour la session locale autorisée.
    /// Aucune connexion au serveur scolaire, aucune écriture dans son calendrier.</summary>
    public async Task<CentralAcademicSnapshot?> ReadActiveCentralAcademicCatalogAsync(
        string userName, bool refresh = false, CancellationToken ct = default)
    {
        // La consultation SQLite ne doit jamais attendre un appel HTTPS.
        if (!refresh) return await ReadActiveCentralAcademicCatalogAsyncCore(userName, refresh, ct);
        await centralCatalogGate.WaitAsync(ct);
        try { return await ReadActiveCentralAcademicCatalogAsyncCore(userName, refresh, ct); }
        finally { centralCatalogGate.Release(); }
    }

    private async Task<CentralAcademicSnapshot?> ReadActiveCentralAcademicCatalogAsyncCore(
        string userName, bool refresh = false, CancellationToken ct = default)
    {
        if (Offline is not { } store ||
            !string.Equals(store.User, userName, StringComparison.Ordinal) ||
            !store.CanSyncCentralInBackgroundFor(userName))
            throw new InvalidOperationException("Session locale autorisée requise.");
        using var central = new CentralPairingClient();
        var device = Infrastructure.DeviceIdentity.Id;
        var origin = central.ReadActiveOrigin(store, userName, device);
        if (origin is null) return null;
        var schoolId = central.ReadSavedSchoolId(origin, userName, device) ??
            throw new InvalidOperationException("Cet appareil n'est pas jumelé à l'école centrale.");
        if (store.IsCentralLoginDenied(userName, origin, schoolId)) return null;
        var generation = store.ReadGeneration;
        void Guard()
        {
            ct.ThrowIfCancellationRequested();
            if (!ReferenceEquals(Offline, store) || store.User != userName ||
                store.ReadGeneration != generation || !store.CanSyncCentralInBackgroundFor(userName) ||
                store.IsCentralLoginDenied(userName, origin, schoolId) ||
                central.ReadActiveOrigin(store, userName, device) != origin ||
                central.ReadSavedSchoolId(origin, userName, device) != schoolId)
                throw new InvalidOperationException("La session ou le jumelage central a changé.");
        }

        using var replica = new CentralAcademicCatalogReplica(store, userName, schoolId, origin);
        Guard();
        if (!refresh)
        {
            var local = replica.Local();
            Guard();
            return local;
        }
        CentralSession session;
        try
        {
            session = await central.OpenSavedSessionAsync(origin, userName, device, ct);
        }
        catch (CentralPairingException ex) when (ex.Status is 401 or 403)
        {
            Guard();
            replica.Forget(generation);
            throw;
        }
        Guard();
        if (store.CanRefreshCentralCatalogInBackgroundFor(userName) && !store.IsLicenseReadOnlyFor(userName))
        {
            var outbox = new CentralAcademicYearOutbox(store, userName, schoolId, origin);
            using var writer = new CentralAcademicCatalogClient();
            void GuardWrite()
            {
                Guard();
                if (!store.CanRefreshCentralCatalogInBackgroundFor(userName) || store.IsLicenseReadOnlyFor(userName))
                    throw new InvalidOperationException("Les droits d’écriture du compte ont changé.");
            }
            try { await outbox.SendPendingAsync(writer, session.AccessToken, GuardWrite, ct); }
            catch (CentralPairingException ex) when (ex.Status is 401 or 403)
            {
                Guard();
                replica.Forget(generation);
                store.SetCentralLoginDenied(userName, origin, schoolId, denied: true);
                throw;
            }
        }
        var snapshot = await replica.RefreshAsync(session.AccessToken, Guard, ct);
        Guard();
        return snapshot;
    }

    /// <summary>Consultation informative des promotions de l'année centrale sélectionnée.</summary>
    public async Task<CentralPromotionSnapshot?> ReadActiveCentralPromotionsAsync(
        string userName, Guid yearId, bool refresh = false, CancellationToken ct = default)
    {
        // La consultation SQLite ne doit jamais attendre un appel HTTPS.
        if (!refresh) return await ReadActiveCentralPromotionsAsyncCore(userName, yearId, refresh, ct);
        await centralCatalogGate.WaitAsync(ct);
        try { return await ReadActiveCentralPromotionsAsyncCore(userName, yearId, refresh, ct); }
        finally { centralCatalogGate.Release(); }
    }

    private async Task<CentralPromotionSnapshot?> ReadActiveCentralPromotionsAsyncCore(
        string userName, Guid yearId, bool refresh = false, CancellationToken ct = default)
    {
        if (Offline is not { } store ||
            !string.Equals(store.User, userName, StringComparison.Ordinal) ||
            !store.CanSyncCentralInBackgroundFor(userName))
            throw new InvalidOperationException("Session locale autorisée requise.");
        using var central = new CentralPairingClient();
        var device = Infrastructure.DeviceIdentity.Id;
        var origin = central.ReadActiveOrigin(store, userName, device);
        if (origin is null) return null;
        var schoolId = central.ReadSavedSchoolId(origin, userName, device) ??
            throw new InvalidOperationException("Cet appareil n'est pas jumelé à l'école centrale.");
        if (store.IsCentralLoginDenied(userName, origin, schoolId)) return null;
        var generation = store.ReadGeneration;
        void Guard()
        {
            ct.ThrowIfCancellationRequested();
            if (!ReferenceEquals(Offline, store) || store.User != userName ||
                store.ReadGeneration != generation || !store.CanSyncCentralInBackgroundFor(userName) ||
                store.IsCentralLoginDenied(userName, origin, schoolId) ||
                central.ReadActiveOrigin(store, userName, device) != origin ||
                central.ReadSavedSchoolId(origin, userName, device) != schoolId)
                throw new InvalidOperationException("La session ou le jumelage central a changé.");
        }

        using var replica = new CentralPromotionReplica(store, userName, schoolId, yearId, origin);
        Guard();
        if (!refresh)
        {
            var local = replica.Local();
            Guard();
            return local;
        }
        CentralSession session;
        try
        {
            session = await central.OpenSavedSessionAsync(origin, userName, device, ct);
        }
        catch (CentralPairingException ex) when (ex.Status is 401 or 403)
        {
            Guard();
            replica.Forget(generation);
            throw;
        }
        Guard();
        var snapshot = await replica.RefreshAsync(session.AccessToken, Guard, ct);
        Guard();
        return snapshot;
    }

    /// <summary>
    /// Reprend les sections mises en attente puis leur journal, sans mot de
    /// passe ni clé stockée dans D1. Une coupure réseau conserve SQLite.
    /// Seules les sections/option sont couvertes : les autres fonctionnalités
    /// scolaires et financières conservent leur circuit serveur existant.
    /// </summary>
    public async Task<CentralSectionLocalState> SyncCentralSectionsAsync(
        Uri trustedCentralOrigin, string userName, CancellationToken ct = default)
    {
        if (Offline is not { } store || store.User != userName)
            throw new InvalidOperationException("Le cache du compte connecté n'est pas disponible.");
        using var central = new CentralPairingClient();
        var schoolId = central.ReadSavedSchoolId(trustedCentralOrigin,
            userName, Infrastructure.DeviceIdentity.Id) ??
            throw new InvalidOperationException("Cet appareil n'est pas jumelé à l'école centrale.");
        if (store.IsCentralLoginDenied(userName, trustedCentralOrigin, schoolId))
            throw new CentralPairingException(403, "Le serveur central a retiré cet accès. Reconnectez-vous.");
        using var replica = new CentralSectionReplica(store, userName, schoolId, trustedCentralOrigin);
        var catalogGeneration = store.ReadGeneration;
        try
        {
            var session = await central.OpenSavedSessionAsync(
                trustedCentralOrigin, userName, Infrastructure.DeviceIdentity.Id, ct);
            return await replica.CatchUpAsync(trustedCentralOrigin, session.AccessToken, ct: ct);
        }
        catch (CentralPairingException ex) when (ex.Status is 401 or 403)
        {
            if (ReferenceEquals(Offline, store) && store.User == userName &&
                store.ReadGeneration == catalogGeneration)
            {
                store.SetCentralLoginDenied(userName, trustedCentralOrigin, schoolId, denied: true);
                CentralCatalogAccess.Revoke(store, userName, schoolId,
                    CentralPairingClient.RequireTrustedHttps(trustedCentralOrigin), catalogGeneration);
            }
            throw;
        }
        catch (Exception ex) when (!ct.IsCancellationRequested &&
            ex is HttpRequestException or IOException or TaskCanceledException)
        {
            return replica.Local(); // réseau absent : état SQLite inchangé.
        }
    }
}
