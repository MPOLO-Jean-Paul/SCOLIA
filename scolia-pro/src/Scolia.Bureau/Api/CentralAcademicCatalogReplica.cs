using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Scolia.Bureau.Infrastructure;

namespace Scolia.Bureau.Api;

/// <summary>Copie informative du calendrier central. Le code appelant doit
/// avoir authentifié le compte local et vérifié ses droits de consultation.
/// Ne remplace jamais la base métier ni ses règles de facturation.</summary>
public sealed class CentralAcademicCatalogReplica : IDisposable
{
    private readonly OfflineStore store;
    private readonly string account;
    private readonly string schoolId;
    private readonly Uri origin;
    private readonly string cacheKey;
    private readonly CentralAcademicCatalogClient client;
    private readonly SemaphoreSlim gate = new(1, 1);

    public CentralAcademicCatalogReplica(OfflineStore store, string account, string schoolId,
        Uri trustedOrigin, HttpMessageHandler? handler = null)
    {
        this.store = store ?? throw new ArgumentNullException(nameof(store));
        if (string.IsNullOrWhiteSpace(account) || string.IsNullOrWhiteSpace(schoolId) || schoolId.Length > 128)
            throw new ArgumentException("Compte et établissement requis.");
        this.account = account;
        this.schoolId = schoolId;
        origin = CentralPairingClient.RequireTrustedHttps(trustedOrigin);
        var scope = JsonSerializer.Serialize(new[] { origin.AbsoluteUri, schoolId, account });
        cacheKey = "central:academic:v1:" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(scope)));
        client = new CentralAcademicCatalogClient(handler);
    }

    private void CheckAccount(long generation)
    {
        if (!string.Equals(account, store.User, StringComparison.Ordinal) || generation != store.ReadGeneration)
            throw new InvalidOperationException("Le compte local ou ses autorisations ont changé.");
    }

    /// <summary>Retire uniquement la copie du calendrier après un refus d'identité
    /// central explicite, sans toucher aux autres ressources ou aux écritures.</summary>
    public void Forget(long generation)
    {
        CheckAccount(generation);
        CentralCatalogAccess.Revoke(store, account, schoolId, origin, generation);
        CheckAccount(generation);
    }

    public CentralAcademicSnapshot? Local()
    {
        var generation = store.ReadGeneration;
        CheckAccount(generation);
        var page = store.ReadPage(cacheKey);
        CheckAccount(generation);
        if (page is null) return null;
        var saved = JsonSerializer.Deserialize<CentralAcademicSnapshot>(page.Value.Json);
        if (saved is not null && !string.Equals(saved.SchoolId, schoolId, StringComparison.Ordinal))
            throw new InvalidDataException("Copie centrale d'un autre établissement.");
        var epoch = CentralCatalogAccess.Epoch(store, account, schoolId, origin);
        CheckAccount(generation);
        return saved?.AccessEpoch == epoch ? saved : null;
    }

    /// <summary>Ne publie que les pages complètes d'une même révision.</summary>
    public Task<CentralAcademicSnapshot?> RefreshAsync(string sessionJwt, CancellationToken ct = default) =>
        RefreshAsync(sessionJwt, null, ct);

    public async Task<CentralAcademicSnapshot?> RefreshAsync(string sessionJwt, Action? verifyAccess,
        CancellationToken ct = default)
    {
        await gate.WaitAsync(ct);
        try
        {
            var generation = store.ReadGeneration;
            CheckAccount(generation);
            var epoch = CentralCatalogAccess.Epoch(store, account, schoolId, origin);
            (IReadOnlyList<CentralAcademicYear> rows, long? revision) snapshotData;
            try
            {
                snapshotData = await CentralAcademicCatalogClient.ReadSnapshotAsync<CentralAcademicYear>(async cursor =>
                {
                    CheckAccount(generation);
                    if (CentralCatalogAccess.Epoch(store, account, schoolId, origin) != epoch)
                        throw new InvalidOperationException("Accès central modifié pendant la lecture.");
                    verifyAccess?.Invoke();
                    var page = await client.ReadAsync(origin, sessionJwt, cursor, 50, ct);
                    if (page.SchoolId != schoolId)
                        throw new InvalidDataException("Catalogue hors périmètre.");
                    return (page.Years, page.Next, page.HasMore, page.Revision);
                }, ct);
            }
            catch (CentralPairingException ex) when (ex.Status is 401 or 403)
            {
                // Un refus explicite n'est pas une panne réseau. Ne pas
                // continuer à proposer cette copie centrale au compte refusé.
                Forget(generation);
                throw;
            }
            ct.ThrowIfCancellationRequested();
            CheckAccount(generation);
            if (CentralCatalogAccess.Epoch(store, account, schoolId, origin) != epoch)
                throw new InvalidOperationException("Accès central modifié pendant la lecture.");
            var (rows, revision) = snapshotData;
            // Une liste vide révisionnée reflète les suppressions centrales.
            if (rows.Count == 0 && revision is null) return null;
            if (rows.Count(y => y.IsCurrent) > 1 ||
                rows.Select(y => y.Label).Distinct(StringComparer.Ordinal).Count() != rows.Count)
                throw new InvalidDataException("Calendrier central incohérent.");

            var snapshot = new CentralAcademicSnapshot(schoolId, DateTimeOffset.UtcNow, rows, epoch);
            verifyAccess?.Invoke();
            ct.ThrowIfCancellationRequested();
            store.SaveReadSnapshotFor(account, cacheKey, JsonSerializer.Serialize(snapshot), false, generation);
            CheckAccount(generation);
            if (CentralCatalogAccess.Epoch(store, account, schoolId, origin) != epoch)
                throw new InvalidOperationException("Accès central modifié pendant l'enregistrement.");
            return snapshot;
        }
        finally { gate.Release(); }
    }

    public void Dispose()
    {
        client.Dispose();
        gate.Dispose();
    }
}

public sealed record CentralAcademicSnapshot(string SchoolId, DateTimeOffset SavedAt,
    IReadOnlyList<CentralAcademicYear> Years, string? AccessEpoch = null);
