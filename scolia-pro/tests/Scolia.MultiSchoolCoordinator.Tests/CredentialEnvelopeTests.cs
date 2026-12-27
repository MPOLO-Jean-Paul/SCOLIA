using System.Security.Cryptography;
using System.Text;
using Scolia.Domain.Security;
using Scolia.Infrastructure.Persistence;
using Scolia.MultiSchoolGateway;

namespace Scolia.MultiSchoolCoordinator.Tests;

public sealed class CredentialEnvelopeTests
{
    [Fact]
    public void Authentic_destination_can_use_exact_native_verifier_without_new_password()
    {
        var source = new PasswordService();
        var password = "Recette-synthetique-123!";
        var verifier = source.Hash(password);
        Assert.True(CentralCredentialEnvelope.IsSupportedVerifier(verifier));
        Assert.False(CentralCredentialEnvelope.IsSupportedVerifier(password));
        using var signing = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var destination = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        using var wrongDestination = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        var now = DateTimeOffset.UtcNow;
        var scope = new CredentialTransferScope(Guid.NewGuid(), Guid.NewGuid(), 1, Guid.NewGuid(), 1, Guid.NewGuid(),
            now.AddMinutes(5), CentralCredentialEnvelope.PublicKeyId(destination.ExportSubjectPublicKeyInfo()));
        var envelope = CentralCredentialEnvelope.Seal(scope, verifier, signing, destination.ExportSubjectPublicKeyInfo(), now);
        Assert.DoesNotContain(verifier, System.Text.Json.JsonSerializer.Serialize(envelope), StringComparison.Ordinal);
        Assert.DoesNotContain(password, System.Text.Json.JsonSerializer.Serialize(envelope), StringComparison.Ordinal);
        var recovered = CentralCredentialEnvelope.Open(envelope, scope, signing.ExportSubjectPublicKeyInfo(), destination, now);
        try
        {
            var central = new PasswordService();
            Assert.True(central.Verify(Encoding.ASCII.GetString(recovered), password, out _));
            Assert.False(central.Verify(Encoding.ASCII.GetString(recovered), "Autre-recette!", out _));
        }
        finally { CryptographicOperations.ZeroMemory(recovered); }
        Assert.Throws<CryptographicException>(() => CentralCredentialEnvelope.Open(envelope,
            scope with { SchoolId = Guid.NewGuid() }, signing.ExportSubjectPublicKeyInfo(), destination, now));
        Assert.Throws<CryptographicException>(() => CentralCredentialEnvelope.Open(envelope,
            scope with { Revision = 2 }, signing.ExportSubjectPublicKeyInfo(), destination, now));
        Assert.Throws<CryptographicException>(() => CentralCredentialEnvelope.Open(envelope,
            scope, signing.ExportSubjectPublicKeyInfo(), wrongDestination, now));
        Assert.Throws<CryptographicException>(() => CentralCredentialEnvelope.Open(envelope,
            scope, signing.ExportSubjectPublicKeyInfo(), destination, now.AddMinutes(6)));
        var tampered = Convert.FromBase64String(envelope.Ciphertext);
        tampered[0] ^= 1;
        Assert.Throws<CryptographicException>(() => CentralCredentialEnvelope.Open(envelope with
            { Ciphertext = Convert.ToBase64String(tampered) }, scope, signing.ExportSubjectPublicKeyInfo(), destination, now));
        using var otherSource = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        Assert.Throws<CryptographicException>(() => CentralCredentialEnvelope.Open(envelope,
            scope, otherSource.ExportSubjectPublicKeyInfo(), destination, now));
        Assert.Throws<CryptographicException>(() => CentralCredentialEnvelope.Seal(scope, password, signing,
            destination.ExportSubjectPublicKeyInfo(), now));
        var invalidKdf = Convert.FromBase64String(verifier);
        try
        {
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(invalidKdf.AsSpan(5, 4), uint.MaxValue);
            Assert.False(CentralCredentialEnvelope.IsSupportedVerifier(Convert.ToBase64String(invalidKdf)));
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(invalidKdf.AsSpan(5, 4), 1);
            Assert.False(CentralCredentialEnvelope.IsSupportedVerifier(Convert.ToBase64String(invalidKdf)));
        }
        finally { CryptographicOperations.ZeroMemory(invalidKdf); }
    }
    [Fact]
    public void Durable_revision_receipts_reject_disabled_stale_and_cross_school_transfers()
    {
        if (!OperatingSystem.IsLinux()) return;
        var root = Path.Combine(Path.GetTempPath(), "scolia-credential-envelope-" + Guid.NewGuid().ToString("N"));
        try
        {
            using var source = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            using var destination = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
            var sourcePublic = source.ExportSubjectPublicKeyInfo();
            var destinationPublic = destination.ExportSubjectPublicKeyInfo();
            var now = DateTimeOffset.UtcNow;
            var scope = new CredentialTransferScope(Guid.NewGuid(), Guid.NewGuid(), 1, Guid.NewGuid(), 1, Guid.NewGuid(),
                now.AddMinutes(5), CentralCredentialEnvelope.PublicKeyId(destinationPublic));
            var verifier = new PasswordService().Hash("Synthese-recette-123!");
            var envelope = CentralCredentialEnvelope.Seal(scope, verifier, source, destinationPublic, now);
            var ledger = new CredentialRevisionLedger(root);
            Assert.Equal(CredentialStageResult.Rejected, ledger.ValidateAndRecord(envelope, scope, false, sourcePublic, destination, now));
            Assert.Equal(CredentialStageResult.Accepted, ledger.ValidateAndRecord(envelope, scope, true, sourcePublic, destination, now));
            ledger = new CredentialRevisionLedger(root);
            Assert.Equal(CredentialStageResult.Duplicate, ledger.ValidateAndRecord(envelope, scope, true, sourcePublic, destination, now));
            Assert.Equal(CredentialStageResult.Rejected, ledger.ValidateAndRecord(envelope, scope with { SchoolId = Guid.NewGuid() }, true, sourcePublic, destination, now));
            Assert.Equal(CredentialStageResult.Rejected, ledger.ValidateAndRecord(envelope, scope, false, sourcePublic, destination, now));
            var rotated = scope with { Revision = 2, OperationId = Guid.NewGuid() };
            var next = CentralCredentialEnvelope.Seal(rotated, new PasswordService().Hash("Autre-recette-456!"), source, destinationPublic, now);
            Assert.Equal(CredentialStageResult.Accepted, ledger.ValidateAndRecord(next, rotated, true, sourcePublic, destination, now));
            var stale = scope with { OperationId = Guid.NewGuid() };
            Assert.Equal(CredentialStageResult.Conflict, ledger.ValidateAndRecord(
                CentralCredentialEnvelope.Seal(stale, verifier, source, destinationPublic, now), stale, true, sourcePublic, destination, now));
            Assert.All(Directory.EnumerateFiles(root), f => Assert.DoesNotContain(verifier, Encoding.UTF8.GetString(File.ReadAllBytes(f)), StringComparison.Ordinal));
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }
}
