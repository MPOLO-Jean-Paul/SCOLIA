using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Scolia.Domain.Security;

/// <summary>Explicit, short-lived authority binding authenticated independently by the owner.
/// No credential grant is inferred from ordinary user sessions or from a self-generated public key.</summary>
public sealed record CredentialTransferScope(Guid SchoolId, Guid InstallationId, long AuthorityGeneration,
    Guid AccountId, long Revision, Guid OperationId, DateTimeOffset ExpiresUtc, string DestinationKeyId);
public sealed record CredentialTransferEnvelope(CredentialTransferScope Scope, string EphemeralPublicKey,
    string Nonce, string Ciphertext, string Tag, string Signature);

/// <summary>Recipe cryptographic primitive, not an endpoint or an account importer. Only Identity V3 verifiers
/// with strict algorithm and work bounds are accepted. No password, old token, security stamp or session exported.</summary>
public static class CentralCredentialEnvelope
{
    public const int MinIterations = 100_000;
    public const int MaxIterations = 600_000;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static string PublicKeyId(byte[] publicKey)
    {
        using var key = ECDiffieHellman.Create();
        key.ImportSubjectPublicKeyInfo(publicKey, out var consumed);
        if (consumed != publicKey.Length || key.KeySize != 256 ||
            key.ExportParameters(false).Curve.Oid.Value != ECCurve.NamedCurves.nistP256.Oid.Value)
            throw new CryptographicException("Clé destinataire P-256 invalide.");
        return Convert.ToHexString(SHA256.HashData(key.ExportSubjectPublicKeyInfo()));
    }

    public static bool IsSupportedVerifier(string? value)
    {
        if (value is not { Length: >= 80 and <= 256 }) return false;
        byte[] decoded;
        try { decoded = Convert.FromBase64String(value); }
        catch (FormatException) { return false; }
        try
        {
            if (decoded.Length < 61 || decoded[0] != 1) return false;
            var algorithm = BinaryPrimitives.ReadUInt32BigEndian(decoded.AsSpan(1, 4));
            var iterations = BinaryPrimitives.ReadUInt32BigEndian(decoded.AsSpan(5, 4));
            var saltLength = BinaryPrimitives.ReadUInt32BigEndian(decoded.AsSpan(9, 4));
            return algorithm == 2 && iterations is >= MinIterations and <= MaxIterations &&
                saltLength == 16 && decoded.Length == 13 + 16 + 32;
        }
        finally { CryptographicOperations.ZeroMemory(decoded); }
    }

    public static CredentialTransferEnvelope Seal(CredentialTransferScope scope, string verifier,
        ECDsa sourceSigningKey, byte[] attestedDestinationPublicKey, DateTimeOffset now)
    {
        ValidateScope(scope, now);
        if (!IsSupportedVerifier(verifier) || sourceSigningKey.KeySize != 256 ||
            sourceSigningKey.ExportParameters(false).Curve.Oid.Value != ECCurve.NamedCurves.nistP256.Oid.Value ||
            PublicKeyId(attestedDestinationPublicKey) != scope.DestinationKeyId)
            throw new CryptographicException("Vérificateur ou liaison d'autorité invalide.");
        using var destination = ECDiffieHellman.Create();
        destination.ImportSubjectPublicKeyInfo(attestedDestinationPublicKey, out _);
        using var ephemeral = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        var ephemeralBytes = ephemeral.ExportSubjectPublicKeyInfo();
        var aad = Context(scope, ephemeralBytes);
        var key = ephemeral.DeriveKeyFromHash(destination.PublicKey, HashAlgorithmName.SHA256, aad, null);
        var plaintext = Encoding.ASCII.GetBytes(verifier);
        var nonce = RandomNumberGenerator.GetBytes(12);
        var ciphertext = new byte[plaintext.Length];
        var tag = new byte[16];
        try
        {
            using var aes = new AesGcm(key, 16);
            aes.Encrypt(nonce, plaintext, ciphertext, tag, aad);
            var unsigned = new CredentialTransferEnvelope(scope, Convert.ToBase64String(ephemeralBytes),
                Convert.ToBase64String(nonce), Convert.ToBase64String(ciphertext), Convert.ToBase64String(tag), "");
            return unsigned with
            {
                Signature = Convert.ToBase64String(sourceSigningKey.SignData(Transcript(unsigned), HashAlgorithmName.SHA256,
                    DSASignatureFormat.IeeeP1363FixedFieldConcatenation))
            };
        }
        finally { CryptographicOperations.ZeroMemory(key); CryptographicOperations.ZeroMemory(plaintext); }
    }

    /// <summary>Caller has independently authenticated the exact scope and source key, and must reserve
    /// revision/operation transactionally before importing. No authority is conferred by successful decryption.</summary>
    public static byte[] Open(CredentialTransferEnvelope envelope, CredentialTransferScope approvedExactScope,
        byte[] approvedSourceSigningKey, ECDiffieHellman destinationPrivateKey, DateTimeOffset now)
    {
        ValidateScope(envelope.Scope, now);
        if (envelope.Scope != approvedExactScope ||
            PublicKeyId(destinationPrivateKey.ExportSubjectPublicKeyInfo()) != envelope.Scope.DestinationKeyId ||
            envelope.EphemeralPublicKey is not { Length: >= 100 and <= 256 } ||
            envelope.Nonce is not { Length: 16 } || envelope.Tag is not { Length: 24 } ||
            envelope.Ciphertext is not { Length: >= 100 and <= 352 } || envelope.Signature is not { Length: 88 })
            throw new CryptographicException("Enveloppe invalide.");
        using var signer = ECDsa.Create();
        signer.ImportSubjectPublicKeyInfo(approvedSourceSigningKey, out var signingBytes);
        if (signingBytes != approvedSourceSigningKey.Length || signer.KeySize != 256 || signer.ExportParameters(false).Curve.Oid.Value != ECCurve.NamedCurves.nistP256.Oid.Value ||
            !signer.VerifyData(Transcript(envelope), Convert.FromBase64String(envelope.Signature), HashAlgorithmName.SHA256,
                DSASignatureFormat.IeeeP1363FixedFieldConcatenation)) throw new CryptographicException("Signature source invalide.");
        var ephemeralBytes = Convert.FromBase64String(envelope.EphemeralPublicKey);
        _ = PublicKeyId(ephemeralBytes);
        using var ephemeral = ECDiffieHellman.Create();
        ephemeral.ImportSubjectPublicKeyInfo(ephemeralBytes, out _);
        var aad = Context(envelope.Scope, ephemeralBytes);
        var key = destinationPrivateKey.DeriveKeyFromHash(ephemeral.PublicKey, HashAlgorithmName.SHA256, aad, null);
        var ciphertext = Convert.FromBase64String(envelope.Ciphertext);
        var plaintext = new byte[ciphertext.Length];
        try
        {
            using var aes = new AesGcm(key, 16);
            aes.Decrypt(Convert.FromBase64String(envelope.Nonce), ciphertext, Convert.FromBase64String(envelope.Tag), plaintext, aad);
            if (!IsSupportedVerifier(Encoding.ASCII.GetString(plaintext))) throw new CryptographicException("Vérificateur hors politique.");
            return plaintext;
        }
        catch { CryptographicOperations.ZeroMemory(plaintext); throw; }
        finally { CryptographicOperations.ZeroMemory(key); }
    }

    private static void ValidateScope(CredentialTransferScope scope, DateTimeOffset now)
    {
        if (scope.SchoolId == Guid.Empty || scope.InstallationId == Guid.Empty || scope.AccountId == Guid.Empty ||
            scope.OperationId == Guid.Empty || scope.AuthorityGeneration <= 0 || scope.Revision <= 0 ||
            scope.ExpiresUtc <= now || scope.ExpiresUtc > now.AddMinutes(10) ||
            scope.DestinationKeyId is not { Length: 64 } || !scope.DestinationKeyId.All(Uri.IsHexDigit))
            throw new CryptographicException("Portée de transfert invalide ou expirée.");
    }

    private static byte[] Context(CredentialTransferScope scope, byte[] ephemeralPublicKey) =>
        JsonSerializer.SerializeToUtf8Bytes(new { protocol = "SCOLIA-CREDENTIAL-ECDH-P256-AESGCM-V1", scope, ephemeralPublicKey }, Json);
    private static byte[] Transcript(CredentialTransferEnvelope envelope) =>
        JsonSerializer.SerializeToUtf8Bytes(new { protocol = "SCOLIA-CREDENTIAL-TRANSFER-SIGN-V1",
            envelope.Scope, envelope.EphemeralPublicKey, envelope.Nonce, envelope.Ciphertext, envelope.Tag }, Json);
}
