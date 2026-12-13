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

    /// <summary>Un seul instantané complet de 100 promotions au plus.
    /// Une pagination sans révision commune ne peut pas remplacer la copie.</summary>
    public async Task<CentralPromotionSnapshot?> RefreshAsync(string sessionJwt, CancellationToken ct = default)
    {
        await gate.WaitAsync(ct);
        try
        {
            var generation = store.ReadGeneration;
            Check(generation);
            var epoch = CentralCatalogAccess.Epoch(store, account, schoolId, origin);
            CentralPromotionPage page;
            try
            {
                page = await client.ReadPromotionsAsync(origin, sessionJwt, yearId, pageSize: 100, ct: ct);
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
            if (page.SchoolId != schoolId || page.YearId != yearId || page.HasMore)
                throw new InvalidDataException("Catalogue incomplet ou hors périmètre.");
            // Une absence de projection ne prouve pas une suppression métier.
            if (page.Promotions.Count == 0) return null;
            var snapshot = new CentralPromotionSnapshot(schoolId, yearId, DateTimeOffset.UtcNow, page.Promotions, epoch);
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
