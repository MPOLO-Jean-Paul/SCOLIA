using System.Text.Json;
using Scolia.Bureau.Infrastructure;
using Scolia.Domain.School;

namespace Scolia.Bureau.Api;

/// <summary>Créations d'années centrales en attente dans SQLite.</summary>
public sealed class CentralAcademicYearOutbox(OfflineStore store, string account, string schoolId, Uri origin)
{
    // La clé de stockage comprend aussi le compte. Retirer l'accès au cache
    // de lecture ne doit pas supprimer les opérations à rejouer.
    private readonly string scope = JsonSerializer.Serialize(new[] { schoolId, CentralPairingClient.RequireTrustedHttps(origin).AbsoluteUri });
    private readonly long generation = store.ReadGeneration;

    public IReadOnlyList<CentralAcademicYearCreation> Read()
    {
        VerifyScope();
        var operations = Decode(store.ReadCentralYearQueue(account, scope));
        VerifyScope();
        return operations;
    }

    public bool HasPending() => Read().Any(operation => operation.Error is null);

    public void Enqueue(string label, int startMonth, int endMonth, int lastOnTimeDay)
    {
        label = AcademicYear.NormalizeLabel(label);
        _ = AcademicPeriod.CountBetween(startMonth, endMonth);
        if (lastOnTimeDay is < 1 or > 28)
            throw new ApiException("Le dernier jour sans retard doit être compris entre 1 et 28.");
        Update(operations =>
        {
            if (operations.Any(operation => operation.Label == label))
                throw new ApiException("Cette année figure déjà dans les créations centrales sur cet appareil.");
            operations.Add(new CentralAcademicYearCreation(Guid.NewGuid(), label, startMonth, endMonth, lastOnTimeDay));
        });
    }

    public void DiscardConflict(Guid id)
    {
        Update(operations =>
        {
            if (operations.RemoveAll(item => item.OperationId == id && item.Error is not null) == 0)
                throw new ApiException("Cette création refusée n’est plus dans la file locale.");
        });
    }

    public Task SendPendingAsync(CentralAcademicCatalogClient client, string token,
        Action guard, CancellationToken ct) => SendPendingAsync(client, token, guard, () => true, ct);

    public async Task<bool> SendPendingAsync(CentralAcademicCatalogClient client, string token,
        Action guard, Func<bool> canWrite, CancellationToken ct)
    {
        foreach (var item in Read().Where(operation => operation.Error is null).Take(8))
        {
            guard();
            ct.ThrowIfCancellationRequested();
            if (!canWrite()) return false;
            string? error = null;
            try { await client.CreateYearAsync(origin, schoolId, token, item, ct); }
            catch (CentralPairingException ex) when (ex.Status is 400 or 409)
            {
                error = ex.Status == 409 ? "Une année ou une opération concurrente existe." : "Le calendrier a été refusé.";
            }
            guard();
            Update(operations =>
            {
                var index = operations.FindIndex(operation => operation.OperationId == item.OperationId);
                if (index == -1) return;
                if (error is null) operations.RemoveAt(index);
                else operations[index] = operations[index] with { Error = error };
            });
        }
        guard();
        return canWrite() && HasPending();
    }

    private void VerifyScope()
    {
        if (store.User != account || store.ReadGeneration != generation)
            throw new InvalidOperationException("Le compte ou ses autorisations ont changé.");
    }

    private void Update(Action<List<CentralAcademicYearCreation>> update)
    {
        VerifyScope();
        store.UpdateCentralYearQueue(account, scope, saved =>
        {
            VerifyScope();
            var operations = Decode(saved);
            update(operations);
            VerifyScope();
            return JsonSerializer.Serialize(operations);
        });
    }

    private static List<CentralAcademicYearCreation> Decode(string? saved) =>
        string.IsNullOrEmpty(saved) ? [] : JsonSerializer.Deserialize<List<CentralAcademicYearCreation>>(saved)
            ?? throw new InvalidDataException("La file du calendrier central est incohérente.");
}

public sealed record CentralAcademicYearCreation(
    Guid OperationId, string Label, int StartMonth, int EndMonth, int LastOnTimeDay, string? Error = null);
