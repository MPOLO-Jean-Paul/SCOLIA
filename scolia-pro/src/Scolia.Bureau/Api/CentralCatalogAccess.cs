using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Scolia.Bureau.Infrastructure;

namespace Scolia.Bureau.Api;

/// <summary>Le refus d'accès central invalide ensemble les copies informatives
/// du même compte, école et origine, sans toucher aux opérations à transmettre.
/// Un nouvel accès réussi ne réhabilite pas les anciennes copies.</summary>
internal static class CentralCatalogAccess
{
    internal const string KeyPrefix = "central:catalog:access:v1:";

    internal static string Key(string account, string schoolId, Uri origin) =>
        KeyPrefix + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
            JsonSerializer.Serialize(new[] { origin.AbsoluteUri, schoolId, account }))));

    public static string? Epoch(OfflineStore store, string account, string schoolId, Uri origin) =>
        store.ReadPage(Key(account, schoolId, origin))?.Json;

    public static void Revoke(OfflineStore store, string account, string schoolId, Uri origin, long generation)
    {
        if (!string.Equals(store.User, account, StringComparison.Ordinal) || store.ReadGeneration != generation)
            throw new InvalidOperationException("Compte ou autorisations modifiés.");
        store.SaveReadSnapshotFor(account, Key(account, schoolId, origin),
            JsonSerializer.Serialize(Guid.NewGuid().ToString("N")), false, generation);
    }
}
