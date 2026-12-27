using Microsoft.EntityFrameworkCore;
using System.Security.Cryptography;
using Scolia.Domain.School;
using Scolia.Domain.Security;
using Microsoft.Extensions.DependencyInjection;
using Scolia.Api;
using Scolia.Api.Security;
using Scolia.Application.Dtos;
using Scolia.Application.Services;
using Scolia.Infrastructure.Persistence;

namespace Scolia.MultiSchoolCoordinator;

/// <summary>
/// Real native school setup, without an HTTP listener in the bootstrap phase. Native SetupService
/// chooses the GUID and validates the data, account and calendar. No demo, no recovery, no remote claims.
/// Licensing and starting an authoritative server remain separate reviewed gates.
/// </summary>
public sealed class NewSchoolBootstrap(SchoolRegistry registry)
{
    public async Task<SchoolPlan> PrepareAsync(SetupRequest input, string timeZone, CancellationToken ct = default)
    {
        // Never turn this path into a recovery/import path. Initialize only a new school.
        if (input.LoadDemoData || input.RecoveryMode || input.Accounts is { Count: > 0 })
            throw new ArgumentException("Création nouvelle uniquement, sans démonstration ni comptes secondaires.");
        SchoolRegistry.ValidateTimeZone(timeZone);
        var stage = registry.CreateBootstrapStage();
        var data = Path.Combine(stage, "data");
        Guid school;
        // CreateAsync prepares storage and the actual native service container without opening sockets.
        // The temporary bootstrap cannot register any commercial account and cannot accept HTTP requests.
        await using (var host = await ScoliaHost.CreateAsync([
            "--Scolia:Stockage:DataDirectory", data, "--Scolia:Reseau:ServeurDedie", "true",
            "--Scolia:Reseau:Port", "5080", "--Scolia:Reseau:AccesReseauLocal", "false",
            "--Scolia:Reseau:Https:Actif", "false", "--urls", "http://127.0.0.1:5080",
            "--Scolia:Licence:AutomaticRegistration", "false", "--Scolia:Licence:ServiceUrl", "",
            "--Scolia:Central:Origin", "", "--Scolia:Central:CaptureBootstrapOutbox", "true", "--Scolia:OuvrirNavigateur", "false", "--Scolia:Icone", "false"
        ]) ?? throw new InvalidOperationException("Préparation native refusée."))
        {
            using var scope = host.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<ScoliaDbContext>();
            var setup = scope.ServiceProvider.GetRequiredService<SetupService>();
            var licenses = scope.ServiceProvider.GetRequiredService<SchoolLicenseService>();
            if ((await setup.StatusAsync(ct)).IsConfigured)
                throw new InvalidOperationException("Le dossier de préparation est déjà configuré.");
            await setup.InitializeAsync(input, ct);
            school = await db.Schools.AsNoTracking().Select(s => s.Id).SingleAsync(ct);
            if (licenses.Current.Managed || licenses.RecoveryPending)
                throw new InvalidOperationException("Licence/état de reprise inattendu durant la création isolée.");
            // Do not invoke automatic registration, do not issue a business session or open a socket.
        }
        // The native DataDirectoryLease is released by disposal. Only then can the directory be moved.
        return registry.AdoptBootstrapStage(stage, school, timeZone);
    }
    /// <summary>Imports only the signed initial setup into a separate stopped native instance.
    /// The registry records external origin/authority; the writer stays prohibited even after a durable receipt.</summary>
    public async Task<SchoolPlan> PrepareTransferredRecipeAsync(SignedInitialSchoolTransfer packet,
        CredentialTransferEnvelope envelope, CredentialTransferScope approvedScope, byte[] approvedSourcePublicKey,
        string approvedManifestDigest, ECDiffieHellman destination, string timeZone, CancellationToken ct = default)
    {
        var school = packet.Manifest.SchoolId;
        if (!InitialSchoolTransferProtocol.Verify(packet, approvedSourcePublicKey, DateTimeOffset.UtcNow) ||
            approvedManifestDigest != Convert.ToHexString(SHA256.HashData(InitialSchoolTransferProtocol.Canonical(packet.Manifest))) ||
            approvedScope.SchoolId != school || approvedScope.InstallationId != packet.Manifest.InstallationId ||
            approvedScope.AuthorityGeneration != packet.Manifest.Generation || approvedScope.OperationId != packet.Manifest.OperationId ||
            approvedScope.AccountId != packet.Manifest.Secretary.AccountId || approvedScope.Revision != packet.Manifest.Secretary.CredentialRevision)
            throw new InvalidOperationException("Manifeste initial non autorisé.");
        SchoolRegistry.ValidateTimeZone(timeZone);
        // An existing prepared school is only an idempotent receipt check. Never replace an existing volume.
        var existing = registry.FindPrepared(school);
        if (existing is not null && (existing.Origin != SchoolOrigin.OfflineCreated || !existing.DatabasePrepared ||
            existing.Authority != AuthorityStatus.ExternalPhone || existing.MayStart))
            throw new InvalidOperationException("Établissement existant non transférable par cette recette.");
        var stage = existing is null ? registry.CreateBootstrapStage() : null;
        var data = existing?.DataDirectory ?? Path.Combine(stage!, "data");
        await using (var host = await ScoliaHost.CreateAsync([
            "--Scolia:Stockage:DataDirectory", data, "--Scolia:Reseau:ServeurDedie", "true",
            "--Scolia:Reseau:Port", "5080", "--Scolia:Reseau:AccesReseauLocal", "false",
            "--Scolia:Reseau:Https:Actif", "false", "--urls", "http://127.0.0.1:5080",
            "--Scolia:Licence:AutomaticRegistration", "false", "--Scolia:Licence:ServiceUrl", "",
            "--Scolia:Central:Origin", "", "--Scolia:Central:CaptureBootstrapOutbox", "false",
            "--Scolia:OuvrirNavigateur", "false", "--Scolia:Icone", "false"
        ]) ?? throw new InvalidOperationException("Préparation native refusée."))
        {
            using var scope = host.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<ScoliaDbContext>();
            var setup = scope.ServiceProvider.GetRequiredService<SetupService>();
            var licenses = scope.ServiceProvider.GetRequiredService<SchoolLicenseService>();
            if (licenses.Current.Managed || licenses.RecoveryPending)
                throw new InvalidOperationException("Licence/état de reprise inattendu.");
            await setup.InitializeTransferredRecipeAsync(packet, envelope, approvedScope, approvedSourcePublicKey,
                approvedManifestDigest, destination, ct);
            if (await db.Schools.AsNoTracking().Select(x => x.Id).SingleAsync(ct) != school ||
                await db.CentralInitialSchoolReceipts.AsNoTracking().CountAsync(ct) != 1)
                throw new InvalidOperationException("Identité ou reçu initial non confirmé.");
        }
        return existing ?? registry.AdoptBootstrapStage(stage!, school, timeZone, importedOffline: true);
    }
}
