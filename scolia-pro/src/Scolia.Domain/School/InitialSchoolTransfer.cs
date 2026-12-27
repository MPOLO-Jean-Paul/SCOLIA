using System.Security.Cryptography;
using System.Text.Json;

namespace Scolia.Domain.School;

public sealed record InitialPeriodIdentity(Guid Id, int Order, int Month, int CalendarYear, DateOnly DueDate);
public sealed record InitialSectionIdentity(Guid Id, string Code, string Name);
public sealed record InitialCycleIdentity(Guid Id, Guid FeePolicyId, string Kind);

/// <summary>Manifest of a NEW school's initial setup only, not an archive or a claim of authority.
/// Existing learner/financial/course records are intentionally not represented by this manifest.</summary>
public sealed record InitialSchoolTransferManifest(Guid SchoolId, Guid InstallationId, long Generation, Guid OperationId,
    Guid AcademicYearId, BootstrapSchoolProfile Profile, BootstrapAccount Secretary,
    IReadOnlyList<InitialPeriodIdentity> Periods, IReadOnlyList<InitialSectionIdentity> Sections,
    IReadOnlyList<InitialCycleIdentity> Cycles, DateTimeOffset ExpiresUtc,
    string? Motto = null, string? City = null, string? Phone = null);
public sealed record SignedInitialSchoolTransfer(InitialSchoolTransferManifest Manifest, string Signature);

public sealed class CentralInitialSchoolReceipt
{
    public Guid OperationId { get; set; }
    public Guid SchoolId { get; set; }
    public Guid InstallationId { get; set; }
    public Guid AccountId { get; set; }
    public Guid AcademicYearId { get; set; }
    public long Generation { get; set; }
    public long CredentialRevision { get; set; }
    public string Digest { get; set; } = string.Empty;
    public DateTime AppliedUtc { get; set; }
}

/// <summary>Signed v1 initial school manifest. Caller binds the source key through independently approved enrollment.</summary>
public static class InitialSchoolTransferProtocol
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    public static byte[] Canonical(InitialSchoolTransferManifest manifest)
    {
        if (manifest.SchoolId == Guid.Empty || manifest.InstallationId == Guid.Empty || manifest.OperationId == Guid.Empty ||
            manifest.AcademicYearId == Guid.Empty || manifest.Generation <= 0 || manifest.ExpiresUtc == default ||
            manifest.Profile is null || manifest.Secretary is null || manifest.Profile.Name is not { Length: <= 160 } ||
            manifest.Secretary.Role != "Secretariat" || !manifest.Secretary.Active || manifest.Secretary.JuryAccess ||
            manifest.Secretary.StaffMemberId is not null || manifest.Secretary.DisplayName is not { Length: <= 120 } ||
            manifest.Periods is not { Count: >= 1 and <= 12 } || manifest.Sections is not { Count: <= 16 } ||
            manifest.Cycles is not { Count: <= 3 } || manifest.Motto is { Length: > 200 } ||
            manifest.City is { Length: > 80 } || manifest.Phone is { Length: > 32 })
            throw new ArgumentException("Manifeste initial invalide.");
        CentralBootstrapProtocol.Validate(new BootstrapOperation(manifest.SchoolId, manifest.InstallationId, manifest.Generation,
            manifest.OperationId, 1, manifest.ExpiresUtc, BootstrapOperationKind.SchoolCreated, manifest.Profile));
        CentralBootstrapProtocol.Validate(new BootstrapOperation(manifest.SchoolId, manifest.InstallationId, manifest.Generation,
            manifest.OperationId, 2, manifest.ExpiresUtc, BootstrapOperationKind.AccountCreated, Account: manifest.Secretary));
        var ids = new[] { manifest.SchoolId, manifest.AcademicYearId, manifest.Secretary.AccountId }.Concat(manifest.Periods.Select(x => x.Id))
            .Concat(manifest.Sections.Select(x => x.Id)).Concat(manifest.Cycles.SelectMany(x => new[] { x.Id, x.FeePolicyId })).ToArray();
        if (ids.Any(x => x == Guid.Empty) || ids.Distinct().Count() != ids.Length ||
            manifest.Periods.Count != manifest.Profile.MonthCount ||
            manifest.Periods.Select(x => x.Order).Distinct().Count() != manifest.Periods.Count ||
            manifest.Sections.Any(s => string.IsNullOrWhiteSpace(s.Code) || s.Code.Length > 16 || string.IsNullOrWhiteSpace(s.Name) || s.Name.Length > 120) ||
            manifest.Sections.Select(x => x.Code).Distinct(StringComparer.Ordinal).Count() != manifest.Sections.Count ||
            manifest.Cycles.Any(x => string.IsNullOrWhiteSpace(x.Kind)) ||
            manifest.Cycles.Select(x => x.Kind).Distinct(StringComparer.Ordinal).Count() != manifest.Cycles.Count)
            throw new ArgumentException("Identités initiales non uniques ou incomplètes.");
        var data = JsonSerializer.SerializeToUtf8Bytes(new { protocol = "SCOLIA-INITIAL-SCHOOL-V1", manifest }, Json);
        if (data.Length > CentralBootstrapProtocol.MaximumPayload) throw new ArgumentException("Manifeste trop volumineux.");
        return data;
    }

    public static SignedInitialSchoolTransfer Sign(InitialSchoolTransferManifest manifest, ECDsa source)
    {
        if (source.KeySize != 256 || source.ExportParameters(false).Curve.Oid.Value != ECCurve.NamedCurves.nistP256.Oid.Value)
            throw new CryptographicException("P-256 requis.");
        return new(manifest, Convert.ToBase64String(source.SignData(Canonical(manifest), HashAlgorithmName.SHA256,
            DSASignatureFormat.IeeeP1363FixedFieldConcatenation)));
    }

    public static bool Verify(SignedInitialSchoolTransfer packet, byte[] approvedPublicKey, DateTimeOffset now)
    {
        try
        {
            if (packet.Manifest.ExpiresUtc <= now || packet.Manifest.ExpiresUtc > now.AddMinutes(10) ||
                packet.Signature is not { Length: 88 } || approvedPublicKey.Length is < 80 or > 256) return false;
            using var signer = ECDsa.Create();
            signer.ImportSubjectPublicKeyInfo(approvedPublicKey, out var read);
            return read == approvedPublicKey.Length && signer.KeySize == 256 &&
                signer.ExportParameters(false).Curve.Oid.Value == ECCurve.NamedCurves.nistP256.Oid.Value &&
                signer.VerifyData(Canonical(packet.Manifest), Convert.FromBase64String(packet.Signature), HashAlgorithmName.SHA256,
                    DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        }
        catch (Exception ex) when (ex is ArgumentException or CryptographicException or FormatException)
        { return false; }
    }
}
