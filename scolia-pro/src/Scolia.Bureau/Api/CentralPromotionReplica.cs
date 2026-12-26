using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Scolia.Bureau.Infrastructure;

namespace Scolia.Bureau.Api;

/// <summary>Projection informative, isolée par compte, école, origine et année.
/// Le moteur d'inscription et de facturation ne lit jamais cette copie.</summary>
public sealed class CentralPromotionReplica : IDisposable
{
    private readonly OfflineStore store;
    private readonly string account;
    private readonly string schoolId;
    private readonly Guid yearId;
    private readonly Uri origin;
    private readonly string cacheKey;
    private readonly CentralAcademicCatalogClient client;
    private readonly SemaphoreSlim gate = new(1, 1);

    public CentralPromotionReplica(OfflineStore store, string account, string schoolId,
        Guid yearId, Uri trustedOrigin, HttpMessageHandler? handler = null)
    {
        this.store = store ?? throw new ArgumentNullException(nameof(store));
        if (string.IsNullOrWhiteSpace(account) || string.IsNullOrWhiteSpace(schoolId) ||
            schoolId.Length > 128 || yearId == Guid.Empty)
            throw new ArgumentException("Compte, école et année obligatoires.");
        this.account = account;
        this.schoolId = schoolId;
        this.yearId = yearId;
        origin = CentralPairingClient.RequireTrustedHttps(trustedOrigin);
        var scope = JsonSerializer.Serialize(new[] { origin.AbsoluteUri, schoolId, account, yearId.ToString("D") });
        cacheKey = "central:promotions:v1:" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(scope)));
        client = new CentralAcademicCatalogClient(handler);
    }

    private void Check(long generation)
    {
        if (!string.Equals(account, store.User, StringComparison.Ordinal) || generation != store.ReadGeneration)
            throw new InvalidOperationException("Compte ou autorisations modifiés.");
    }

    public void Forget(long generation)
    {
        Check(generation);
        CentralCatalogAccess.Revoke(store, account, schoolId, origin, generation);
        Check(generation);
    }

    public CentralPromotionSnapshot? Local()
    {
        var generation = store.ReadGeneration;
        Check(generation);
        var page = store.ReadPage(cacheKey);
        Check(generation);
        if (page is null) return null;
        var snapshot = JsonSerializer.Deserialize<CentralPromotionSnapshot>(page.Value.Json);
        if (snapshot is not null && (snapshot.SchoolId != schoolId || snapshot.YearId != yearId))
            throw new InvalidDataException("Copie des promotions hors périmètre.");
        var epoch = CentralCatalogAccess.Epoch(store, account, schoolId, origin);
        Check(generation);
        return snapshot?.AccessEpoch == epoch ? snapshot : null;
    }

    /// <summary>Ne publie que les pages complètes d'une même révision.</summary>
    public Task<CentralPromotionSnapshot?> RefreshAsync(string sessionJwt, CancellationToken ct = default) =>
        RefreshAsync(sessionJwt, null, ct);

    public async Task<CentralPromotionSnapshot?> RefreshAsync(string sessionJwt, Action? verifyAccess,
        CancellationToken ct = default)
    {
        await gate.WaitAsync(ct);
        try
        {
            var generation = store.ReadGeneration;
            Check(generation);
            var epoch = CentralCatalogAccess.Epoch(store, account, schoolId, origin);
            (IReadOnlyList<CentralPromotionRow> rows, long? revision) snapshotData;
            try
            {
                snapshotData = await CentralAcademicCatalogClient.ReadSnapshotAsync<CentralPromotionRow>(async cursor =>
                {
                    Check(generation);
                    if (CentralCatalogAccess.Epoch(store, account, schoolId, origin) != epoch)
                        throw new InvalidOperationException("Accès central modifié pendant la lecture.");
                    verifyAccess?.Invoke();
                    var page = await client.ReadPromotionsAsync(origin, sessionJwt, yearId, cursor, 100, ct);
                    if (page.SchoolId != schoolId || page.YearId != yearId)
                        throw new InvalidDataException("Catalogue hors périmètre.");
                    return (page.Promotions, page.Next, page.HasMore, page.Revision);
                }, ct);
            }
            catch (CentralPairingException ex) when (ex.Status is 401 or 403)
            {
                Forget(generation);
                throw;
            }
            ct.ThrowIfCancellationRequested();
            Check(generation);
            if (CentralCatalogAccess.Epoch(store, account, schoolId, origin) != epoch)
                throw new InvalidOperationException("Accès central modifié pendant la lecture.");
            var (rows, revision) = snapshotData;
            // Une liste vide révisionnée reflète les suppressions centrales.
            if (rows.Count == 0 && revision is null) return null;
            if (rows.Select(row => row.Code).Distinct(StringComparer.Ordinal).Count() != rows.Count)
                throw new InvalidDataException("Codes de promotion dupliqués.");
            var snapshot = new CentralPromotionSnapshot(schoolId, yearId, DateTimeOffset.UtcNow, rows, epoch);
            verifyAccess?.Invoke();
            ct.ThrowIfCancellationRequested();
            store.SaveReadSnapshotFor(account, cacheKey, JsonSerializer.Serialize(snapshot), false, generation);
            Check(generation);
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

public sealed record CentralPromotionSnapshot(string SchoolId, Guid YearId, DateTimeOffset SavedAt,
    IReadOnlyList<CentralPromotionRow> Promotions, string? AccessEpoch = null);
