using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Scolia.Application.Abstractions;
using Scolia.Domain.Common;
using Scolia.Domain.School;
using Scolia.Domain.Security;

namespace Scolia.Infrastructure.Persistence;

public enum CentralAccountApplyResult { Applied, Duplicate }

/// <summary>Grant assembled by the trusted recipe operator, not a request DTO. This scope does not establish
/// a production enrollment, license, writer lease, or trust merely by possession of a key.</summary>
public sealed record ApprovedAccountTransfer(CredentialTransferScope Scope, byte[] ApprovedSourcePublicKey,
    Role ExactRole, DateTimeOffset GrantExpiresUtc);

/// <summary>Receipts are committed together with AppUser, never with a separate acknowledgement.
/// No raw verifier/token/stamp in this table. Source revision is independent of local Entity.Version.</summary>
public sealed class CentralAppliedAccountReceipt
{
    public Guid OperationId { get; set; }
    public Guid SchoolId { get; set; }
    public Guid InstallationId { get; set; }
    public Guid AccountId { get; set; }
    public long Generation { get; set; }
    public long Revision { get; set; }
    public string Digest { get; set; } = string.Empty;
    public DateTime AppliedUtc { get; set; }
}

/// <summary>In-process recipe only, deliberately not registered as a network endpoint or public import DTO.
/// The caller must already have independently approved the exact grant, scope and source authority.
/// Native login is not changed: the destination AppUser uses the native verifier and a fresh SecurityStamp.</summary>
public sealed class CentralAccountApplyRecipe(ScoliaDbContext db, IWriteGate gate, IAuditLog audit, IClock clock)
{
    public Task<CentralAccountApplyResult> ApplyAsync(SignedBootstrapOperation packet, CredentialTransferEnvelope envelope,
        ApprovedAccountTransfer approved, ECDiffieHellman destination, CancellationToken ct = default) => gate.RunAsync(async () =>
    {
        var now = new DateTimeOffset(DateTime.SpecifyKind(clock.UtcNow, DateTimeKind.Utc));
        var scope = approved.Scope;
        var op = packet.Operation;
        var account = op.Account;
        if (approved.GrantExpiresUtc <= now || approved.ExactRole is not (Role.Comptabilite or Role.Promoteur or Role.Enseignant) ||
            op.Kind is not (BootstrapOperationKind.AccountCreated or BootstrapOperationKind.AccountChanged) || account is null || op.SchoolId != scope.SchoolId ||
            op.InstallationId != scope.InstallationId || op.AuthorityGeneration != scope.AuthorityGeneration ||
            op.OperationId != scope.OperationId || account.AccountId != scope.AccountId || account.CredentialRevision != scope.Revision ||
            account.Role != approved.ExactRole.ToString() || account.DisplayName is not { Length: > 0 and <= 120 } || account.JuryAccess ||
            !CentralBootstrapProtocol.Verify(packet, approved.ApprovedSourcePublicKey))
            throw new ForbiddenException("Autorisation de transfert non reconnue.");
        var actual = await db.Schools.AsNoTracking().Select(x => x.Id).Take(2).ToListAsync(ct);
        if (actual.Count != 1 || actual[0] != scope.SchoolId)
            throw new ForbiddenException("L'établissement de destination ne correspond pas.");
        var bytes = CentralCredentialEnvelope.Open(envelope, scope, approved.ApprovedSourcePublicKey, destination, now);
        try
        {
            var digest = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new { packet, envelope })));
            var previous = await db.CentralAppliedAccounts.AsNoTracking().SingleOrDefaultAsync(x => x.OperationId == op.OperationId, ct);
            if (previous is not null)
            {
                if (previous.Digest != digest || previous.SchoolId != op.SchoolId || previous.AccountId != account.AccountId)
                    throw new ConflictException("Identifiant de transfert utilisé pour une autre mutation.");
                return CentralAccountApplyResult.Duplicate;
            }
            var last = await db.CentralAppliedAccounts.AsNoTracking().Where(x => x.SchoolId == scope.SchoolId && x.AccountId == scope.AccountId)
                .OrderByDescending(x => x.Generation).ThenByDescending(x => x.Revision).FirstOrDefaultAsync(ct);
            if (last is not null && (last.InstallationId != scope.InstallationId || scope.AuthorityGeneration < last.Generation ||
                scope.Revision <= last.Revision))
                throw new ConflictException("Révision d'origine en conflit ou obsolète.");
            if (approved.ExactRole == Role.Enseignant && account.StaffMemberId is null ||
                account.StaffMemberId is { } staff && (!await db.Staff.AnyAsync(x => x.Id == staff && (!account.Active || x.IsActive), ct) ||
                    account.Active && await db.Users.AnyAsync(x => x.StaffMemberId == staff && x.Id != account.AccountId && x.IsActive, ct)))
                throw new ConflictException("Fiche du personnel exacte requise avant le compte.");
            var name = account.UserName.Trim().ToLowerInvariant();
            var normalized = TextKey.Normalize(name);
            if (await db.Users.AnyAsync(x => x.NormalizedUserName == normalized && x.Id != account.AccountId, ct))
                throw new ConflictException("Identifiant déjà attribué.");
            var user = await db.Users.SingleOrDefaultAsync(x => x.Id == account.AccountId, ct);
            if (user is not null && (last is null || user.Role != approved.ExactRole))
                throw new ConflictException("Compte local existant sans provenance ou rôle modifié.");
            if (user is null && (last is not null || op.Kind != BootstrapOperationKind.AccountCreated)) throw new ConflictException("Réconciliation du compte requise.");
            if (user is not null && op.Kind == BootstrapOperationKind.AccountCreated)
                throw new ConflictException("Création répétée avec un autre identifiant d'opération.");
            if (user is null)
            {
                user = new AppUser { Id = account.AccountId };
                db.Users.Add(user);
            }
            user.UserName = name;
            user.NormalizedUserName = normalized;
            user.DisplayName = account.DisplayName.Trim();
            user.Role = approved.ExactRole;
            user.StaffMemberId = account.StaffMemberId;
            user.StudentId = null;
            user.JuryAccess = false;
            user.IsActive = account.Active;
            user.MustChangePassword = account.MustChangePassword;
            user.PasswordHash = Encoding.ASCII.GetString(bytes);
            user.SecurityStamp = Guid.NewGuid().ToString("N");
            // Lockout and login history are not imported from the source; do not reset a destination lockout.
            db.CentralAppliedAccounts.Add(new CentralAppliedAccountReceipt
            {
                OperationId = op.OperationId, SchoolId = op.SchoolId, InstallationId = op.InstallationId,
                AccountId = account.AccountId, Generation = scope.AuthorityGeneration, Revision = scope.Revision,
                Digest = digest, AppliedUtc = now.UtcDateTime
            });
            audit.Record("central.compte.applique", "Utilisateur", user.Id.ToString(), "Compte rapproché selon une autorisation de recette.");
            await db.SaveChangesAsync(ct);
            return CentralAccountApplyResult.Applied;
        }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }, ct);
}
