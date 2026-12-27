using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Scolia.Application.Abstractions;
using Scolia.Domain.Common;
using Scolia.Domain.Security;
using Scolia.Infrastructure.Backup;
using Scolia.Infrastructure.Persistence;
using Scolia.Api.Endpoints;

namespace Scolia.Api.Security;

/// <summary>Retrait volontaire d'une autorité locale avant son transfert. Ce n'est
/// ni un bail distribué ni une révocation à distance d'un téléphone perdu. La
/// marque reste hors SQLite afin qu'une restauration locale ne réactive pas le poste.</summary>
public sealed class AuthorityHandoff(string directory)
{
    private const string MarkerName = "autorite-retiree.json";
    private const string ArchiveName = "SCOLIA-transfert-final.scolia-enc";
    private readonly object gate = new();
    private int active;
    private bool freezing;
    private TaskCompletionSource? drained;
    private string MarkerPath => Path.Combine(directory, MarkerName);
    private string ArchivePath => Path.Combine(directory, ArchiveName);
    public bool IsRetired => File.Exists(MarkerPath);
    public static bool WasRetired(string directory) => File.Exists(Path.Combine(directory, MarkerName));

    private sealed class Activity(AuthorityHandoff owner) : IDisposable
    {
        public void Dispose() => owner.Leave();
    }

    // Enregistre les appels actifs sans sérialiser les lectures ou paiements.
    // Pendant la courte remise de l'autorité, aucun nouvel appel métier ne part.
    public IDisposable? Enter()
    {
        lock (gate)
        {
            if (freezing || IsRetired) return null;
            active++;
            return new Activity(this);
        }
    }
    private void Leave()
    {
        lock (gate)
        {
            active--;
            if (active == 0) drained?.TrySetResult();
        }
    }

    public async Task<byte[]> RetireAsync(BackupService backups, Guid school, string passphrase, CancellationToken ct)
    {
        Task wait;
        lock (gate)
        {
            if (IsRetired || freezing) throw new DomainException("transfert", "Ce serveur est déjà retiré ou en transfert.");
            freezing = true;
            drained = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            if (active == 0) drained.TrySetResult();
            wait = drained.Task;
        }
        try
        {
            await wait.WaitAsync(TimeSpan.FromSeconds(45), ct);
            var snapshot = await backups.SnapshotAsync(ct: ct);
            byte[] archive;
            try
            {
                if (new FileInfo(snapshot).Length > BackupProtection.MaximumPlainBytes)
                    throw new DomainException("transfert", "Base supérieure à la limite de l'archive chiffrée : aucun retrait effectué.");
                var clear = await File.ReadAllBytesAsync(snapshot, ct);
                try { archive = BackupProtection.Encrypt(clear, passphrase); }
                finally { CryptographicOperations.ZeroMemory(clear); }
            }
            finally { File.Delete(snapshot); }
            // L'archive finale doit survivre à une coupure avant que le responsable
            // réussisse à l'enregistrer sur son support externe.
            var digest = Convert.ToHexString(SHA256.HashData(archive));
            WritePrivate(ArchivePath, archive);
            ct.ThrowIfCancellationRequested();
            await using (var written = File.OpenRead(ArchivePath))
            {
                if (Convert.ToHexString(await SHA256.HashDataAsync(written, ct)) != digest)
                    throw new IOException("Archive finale écrite mais empreinte incorrecte. Aucun retrait effectué.");
            }
            WritePrivate(MarkerPath, JsonSerializer.SerializeToUtf8Bytes(new
            {
                schoolId = school, at = DateTimeOffset.UtcNow, sha256 = digest,
            }));
            return archive;
        }
        catch (TimeoutException)
        {
            throw new DomainException("transfert", "Des opérations sont encore en cours. Aucun retrait effectué ; synchronisez et réessayez.");
        }
        finally
        {
            lock (gate) { freezing = false; drained = null; }
        }
    }

    private static void WritePrivate(string destination, byte[] bytes)
    {
        var temporary = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None };
            if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            using (var file = new FileStream(temporary, options)) { file.Write(bytes); file.Flush(flushToDisk: true); }
            File.Move(temporary, destination, overwrite: true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    public string? FinalArchive => IsRetired && File.Exists(ArchivePath) ? ArchivePath : null;
    public async Task<string?> VerifiedFinalArchiveAsync(CancellationToken ct)
    {
        if (FinalArchive is not { } path) return null;
        using var marker = JsonDocument.Parse(await File.ReadAllBytesAsync(MarkerPath, ct));
        await using var stream = File.OpenRead(path);
        var digest = Convert.ToHexString(await SHA256.HashDataAsync(stream, ct));
        if (!marker.RootElement.TryGetProperty("sha256", out var expected) || expected.GetString() != digest)
            throw new DomainException("transfert", "L'archive finale ne correspond plus à son empreinte. Utilisez votre autre copie vérifiée.");
        return path;
    }

    public static bool RecoveryOnly(HttpContext http) => LicenseEndpoints.IsServerLocal(http) &&
        ((HttpMethods.IsGet(http.Request.Method) || HttpMethods.IsHead(http.Request.Method)) ||
         http.Request.Path == "/api/session" && (HttpMethods.IsPost(http.Request.Method) || HttpMethods.IsDelete(http.Request.Method)));
}

public static class AuthorityHandoffEndpoints
{
    private sealed record RetirementInput(Guid SchoolId, string Password, string Passphrase, bool Confirm);

    public static void MapAuthorityHandoff(this IEndpointRouteBuilder routes)
    {
        var group = routes.MapGroup("/api/serveur-transfert").RequireAuthorization(Permissions.SettingsWrite)
            .RequireAuthorization(Permissions.BackupManage);
        group.MapGet("/etat", (AuthorityHandoff handoff, HttpContext http) => LicenseEndpoints.IsServerLocal(http)
            ? Results.Ok(new { retired = handoff.IsRetired, archiveAvailable = handoff.FinalArchive is not null }) : Results.Forbid());
        group.MapGet("/archive", async Task<IResult> (AuthorityHandoff handoff, HttpContext http, CancellationToken ct) =>
        {
            if (!LicenseEndpoints.IsServerLocal(http)) return Results.Forbid();
            return await handoff.VerifiedFinalArchiveAsync(ct) is { } path ? Results.File(path, "application/octet-stream", "SCOLIA-transfert-final.scolia-enc") : Results.NotFound();
        });
        group.MapPost("/retirer", async Task<IResult> (RetirementInput input, AuthorityHandoff handoff,
            HttpContext http, ICurrentUser current, ScoliaDbContext db, IPasswordService passwords,
            BackupService backups, IHostApplicationLifetime lifetime, CancellationToken ct) =>
        {
            if (!LicenseEndpoints.IsServerLocal(http)) return Results.Forbid();
            if (!input.Confirm || input.SchoolId == Guid.Empty || input.Passphrase is not { Length: >= 12 and <= 512 } ||
                input.Password is not { Length: > 0 and <= 512 })
                return Results.BadRequest(new { title = "Confirmez le retrait, le code actuel et une phrase secrète de sauvegarde (12 caractères minimum)." });
            var school = await db.Schools.AsNoTracking().Select(x => x.Id).SingleOrDefaultAsync(ct);
            var owner = await db.Users.AsNoTracking().FirstOrDefaultAsync(x => x.Id == current.Id && x.IsActive, ct);
            if (school != input.SchoolId || owner is null || !passwords.Verify(owner.PasswordHash, input.Password, out _))
                return Results.Forbid();
            var archive = await handoff.RetireAsync(backups, school, input.Passphrase, ct);
            // Arrêter ce processus après l'envoi : les tâches périodiques et
            // relais de l'ancien serveur ne doivent pas continuer comme autorité.
            http.Response.OnCompleted(() => { lifetime.StopApplication(); return Task.CompletedTask; });
            // Même si le client coupe la connexion avant OnCompleted, ne jamais
            // laisser les anciens services tourner indéfiniment après le retrait.
            _ = Task.Run(async () =>
            {
                await Task.Delay(TimeSpan.FromMinutes(1), lifetime.ApplicationStopping);
                lifetime.StopApplication();
            }, lifetime.ApplicationStopping);
            return Results.File(archive, "application/octet-stream", "SCOLIA-transfert-final.scolia-enc");
        }).RequireRateLimiting("connexion");
    }
}
