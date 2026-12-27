namespace Scolia.Bureau.Api;

public sealed partial class ScoliaClient
{
    /// <summary>Diagnostic volontaire de recette, sans modifier l'état en ligne,
    /// la session, l'école, les routes jumelées ou la file de synchronisation.</summary>
    public async Task<bool> CheckNativeControlRecipeAsync(CancellationToken ct = default)
    {
        var paired = remoteLink;
        if (paired is null) return false;
        return await NativeControlDirectory.CheckRecipeAsync(paired, ct) && ReferenceEquals(remoteLink, paired);
    }

    /// <summary>Valide un document de contrôle déjà reçu sans effet sur le client métier.</summary>
    public bool MatchesNativeControlRecipe(ReadOnlyMemory<byte> document) =>
        remoteLink is { } paired && NativeControlDirectory.Matches(document, paired);
}
