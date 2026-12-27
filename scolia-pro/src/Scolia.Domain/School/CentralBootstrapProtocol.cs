using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Scolia.Domain.School;

public enum BootstrapOperationKind { SchoolCreated, ConfigurationChanged, AccountCreated, AccountChanged }
public enum BootstrapResultKind { Staged, Duplicate, Conflict, Rejected, Unavailable }

/// <summary>Institutional configuration only. No pupil data, password, verifier, token or secret.</summary>
public sealed record BootstrapSchoolProfile(string Name, string ShortName, string InstitutionType, string Governance,
    string CurrencyCode, string CurrencySymbol, string YearLabel, int StartMonth, int MonthCount, int LastOnTimeDay);
/// <summary>A reference to a locally created account, not an active central login.</summary>
public sealed record BootstrapAccount(Guid AccountId, string UserName, string DisplayName, string Role, bool Active,
    bool MustChangePassword, long CredentialRevision,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] Guid? StaffMemberId = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool JuryAccess = false);
public sealed record BootstrapOperation(Guid SchoolId, Guid InstallationId, long AuthorityGeneration,
    Guid OperationId, long Sequence, DateTimeOffset CreatedUtc, BootstrapOperationKind Kind,
    BootstrapSchoolProfile? Profile = null, BootstrapAccount? Account = null);
public sealed record SignedBootstrapOperation(BootstrapOperation Operation, string Signature);
public sealed record BootstrapAcknowledgment(Guid SchoolId, Guid InstallationId, long AuthorityGeneration,
    Guid OperationId, long Sequence, string Digest, BootstrapResultKind Result);

/// <summary>
/// Canonical v1 packet payload. A proof of possession is not an authority grant: the receiver must
/// independently bind the public key to the school/installation/generation and validated enrollment.
/// </summary>
public static class CentralBootstrapProtocol
{
    public const int MaximumPayload = 16 * 1024;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.Never, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    public static byte[] CanonicalBytes(BootstrapOperation operation)
    {
        Validate(operation);
        return JsonSerializer.SerializeToUtf8Bytes(new { protocol = "SCOLIA-BOOTSTRAP-V1", operation }, Json);
    }

    public static string Digest(BootstrapOperation operation) => Convert.ToHexString(SHA256.HashData(CanonicalBytes(operation)));

    public static SignedBootstrapOperation Sign(BootstrapOperation operation, ECDsa privateKey)
    {
        if (privateKey.KeySize != 256) throw new ArgumentException("Clé P-256 requise.", nameof(privateKey));
        var bytes = CanonicalBytes(operation);
        var signature = privateKey.SignData(bytes, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        return new(operation, Convert.ToBase64String(signature));
    }

    public static bool Verify(SignedBootstrapOperation packet, byte[] approvedPublicKey)
    {
        try
        {
            if (approvedPublicKey.Length is < 80 or > 256 || packet.Signature is not { Length: 88 }) return false;
            using var key = ECDsa.Create();
            key.ImportSubjectPublicKeyInfo(approvedPublicKey, out var read);
            if (read != approvedPublicKey.Length || key.KeySize != 256) return false;
            var signature = Convert.FromBase64String(packet.Signature);
            return signature.Length == 64 && key.VerifyData(CanonicalBytes(packet.Operation), signature,
                HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        }
        catch (Exception ex) when (ex is ArgumentException or FormatException or CryptographicException or InvalidOperationException)
        { return false; }
    }

    public static void Validate(BootstrapOperation value)
    {
        if (value.SchoolId == Guid.Empty || value.InstallationId == Guid.Empty || value.OperationId == Guid.Empty ||
            value.AuthorityGeneration <= 0 || value.Sequence <= 0 || value.CreatedUtc == default ||
            !Enum.IsDefined(value.Kind)) throw new ArgumentException("Identité ou séquence de bootstrap invalide.");
        if (value.Kind is BootstrapOperationKind.SchoolCreated or BootstrapOperationKind.ConfigurationChanged)
        {
            if (value.Profile is not { } profile || value.Account is not null ||
                string.IsNullOrWhiteSpace(profile.Name) || profile.Name.Length > 200 ||
                string.IsNullOrWhiteSpace(profile.ShortName) || profile.ShortName.Length > 40 ||
                !InstitutionProfiles.IsKnown(profile.InstitutionType) ||
                profile.Governance is not ("Prive" or "Public") ||
                profile.CurrencyCode is not { Length: 3 } || !profile.CurrencyCode.All(char.IsAsciiLetter) ||
                string.IsNullOrWhiteSpace(profile.CurrencySymbol) || profile.CurrencySymbol.Length > 8 ||
                string.IsNullOrWhiteSpace(profile.YearLabel) || profile.YearLabel.Length > 20 ||
                profile.StartMonth is < 1 or > 12 || profile.MonthCount is < 1 or > 12 || profile.LastOnTimeDay is < 1 or > 28)
                throw new ArgumentException("Profil scolaire limité et explicite requis.");
            if ((value.Sequence == 1) != (value.Kind == BootstrapOperationKind.SchoolCreated))
                throw new ArgumentException("La création doit constituer la première opération, et une seule fois.");
        }
        else
        {
            if (value.Account is not { } account || value.Profile is not null || value.Sequence == 1 ||
                account.AccountId == Guid.Empty || account.CredentialRevision < 1 || account.StaffMemberId == Guid.Empty ||
                account.UserName is not { Length: >= 3 and <= 40 } ||
                !account.UserName.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_') ||
                string.IsNullOrWhiteSpace(account.DisplayName) || account.DisplayName.Length > 160 ||
                account.Role is not ("Secretariat" or "Comptabilite" or "Promoteur" or "Enseignant"))
                throw new ArgumentException("Référence de compte local invalide.");
        }
    }
}
