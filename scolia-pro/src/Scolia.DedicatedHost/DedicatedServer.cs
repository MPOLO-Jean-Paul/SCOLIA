using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Scolia.Api;
using Scolia.Api.Security;
using Scolia.Domain.Security;
using Scolia.Infrastructure.Persistence;
using Scolia.Transport;

namespace Scolia.DedicatedHost;

/// <summary>Un seul serveur métier SCOLIA complet sur un hôte indépendant, derrière
/// les mêmes relais chiffrés et les mêmes permissions que le téléphone historique.
/// Aucune base de secours concurrente, aucune confirmation de paiement en cache.</summary>
public sealed class DedicatedServer : IAsyncDisposable
{
    private readonly WebApplication app;
    private RemoteHost[] relays = [];
    private readonly CancellationTokenSource stop = new();
    private Task policyWatch = Task.CompletedTask;
    private DedicatedServer(WebApplication app) => this.app = app;
    public bool Connected => Volatile.Read(ref relays).Any(x => x.Connected);

    /// <summary>Création exclusive du fichier, sans afficher ni passer les clés sur la ligne de commande.
    /// Linux est la cible du service autonome ; les ACL Windows exigent une configuration différente.</summary>
    public static void CreateLink(string path, string relay)
    {
        if (!OperatingSystem.IsLinux()) throw new PlatformNotSupportedException("Le service dédié fourni cible Linux.");
        if (!Path.IsPathFullyQualified(path)) throw new ArgumentException("Fichier de liaison absolu requis.", nameof(path));
        var link = RemoteLink.Create(relay);
        using var file = new FileStream(path, new FileStreamOptions
        {
            Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None,
            UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite,
        });
        JsonSerializer.Serialize(file, link);
        file.Flush(flushToDisk: true);
    }

    public static async Task<DedicatedServer> StartAsync(string directory, int port, Guid schoolId,
        string linkPath, bool automaticRegistration = true, CancellationToken ct = default)
    {
        if (automaticRegistration)
        {
            var zone = Environment.GetEnvironmentVariable("TZ");
            if (string.IsNullOrWhiteSpace(zone)) throw new InvalidOperationException("Indiquez le fuseau horaire vérifié de l'établissement dans TZ.");
            try
            {
                if (TimeZoneInfo.FindSystemTimeZoneById(zone).Id != TimeZoneInfo.Local.Id)
                    throw new InvalidOperationException("Le fuseau système du serveur diffère du fuseau scolaire déclaré.");
            }
            catch (TimeZoneNotFoundException ex) { throw new InvalidOperationException("Fuseau horaire scolaire invalide.", ex); }
        }
        if (!Path.IsPathFullyQualified(directory) || !Directory.Exists(directory) || schoolId == Guid.Empty ||
            !File.Exists(Path.Combine(directory, "scolia.db")) || port is < 1024 or > 65535)
            throw new ArgumentException("Dossier scolaire existant, identifiant de l'école et port local requis.");
        if (AuthorityHandoff.WasRetired(directory))
            throw new InvalidOperationException("Dossier de l'ancien serveur retiré : restaurez sur un nouveau volume.");
        if (!Path.IsPathFullyQualified(linkPath) || !File.Exists(linkPath)) throw new ArgumentException("Liaison privée absente.", nameof(linkPath));
        if (OperatingSystem.IsLinux() && (File.GetUnixFileMode(linkPath) & (UnixFileMode.GroupRead | UnixFileMode.GroupWrite |
            UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherWrite | UnixFileMode.OtherExecute)) != 0)
            throw new InvalidOperationException("Le fichier de liaison doit être réservé au compte système du serveur (0600).");
        RemoteLink link;
        await using (var file = File.OpenRead(linkPath))
            link = (await JsonSerializer.DeserializeAsync<RemoteLink>(file, cancellationToken: ct) ?? throw new FormatException("Liaison absente."));
        link = link.Validate();
        if (!link.CanHost) throw new FormatException("La liaison doit appartenir à cet hôte, non être une invitation cliente.");
        if (!automaticRegistration && (!new Uri(link.Relay).IsLoopback ||
            link.EffectiveBackupRelay is { } testBackup && !new Uri(testBackup).IsLoopback))
            throw new InvalidOperationException("Les relais sans licence commerciale sont limités aux tests sur la boucle locale.");
        // Première vérification en lecture seule, avant que les migrations EF ne
        // touchent une base qui appartiendrait à un autre établissement.
        await using (var db = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = Path.Combine(directory, "scolia.db"), Mode = SqliteOpenMode.ReadOnly, Pooling = false,
        }.ToString()))
        {
            await db.OpenAsync(ct);
            await using var command = db.CreateCommand();
            command.CommandText = "SELECT Id FROM Etablissement LIMIT 2";
            await using var reader = await command.ExecuteReaderAsync(ct);
            if (!await reader.ReadAsync(ct) || !Guid.TryParse(reader.GetString(0), out var actual) || actual != schoolId || await reader.ReadAsync(ct))
                throw new InvalidOperationException("Le stockage n'appartient pas à l'école attendue.");
        }
        var local = new Uri($"http://127.0.0.1:{port}/");
        var app = await ScoliaHost.CreateAsync([
            "--Scolia:Stockage:DataDirectory", directory, "--Scolia:Reseau:Port", port.ToString(System.Globalization.CultureInfo.InvariantCulture),
            "--Scolia:Reseau:ServeurDedie", "true", "--Scolia:Reseau:AccesReseauLocal", "false", "--Scolia:Reseau:Https:Actif", "false",
            "--Scolia:OuvrirNavigateur", "false", "--Scolia:Icone", "false",
            "--Scolia:Licence:AutomaticRegistration", automaticRegistration ? "true" : "false",
            "--Scolia:Central:CaptureBootstrapOutbox", automaticRegistration ? "false" : "true",
            "--urls", local.AbsoluteUri.TrimEnd('/'),
        ]) ?? throw new InvalidOperationException("Le serveur n'a pas été préparé.");
        var result = new DedicatedServer(app);
        try
        {
            // Ne jamais connecter le relais à un fichier vierge, un autre établissement,
            // ou une base multi-écoles. Cette identité est donnée explicitement par l'opérateur.
            using (var scope = app.Services.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<ScoliaDbContext>();
                var ids = await db.Schools.Select(school => school.Id).Take(2).ToListAsync(ct);
                if (ids.Count != 1 || ids[0] != schoolId)
                    throw new InvalidOperationException("L'identité du stockage n'est pas celle de l'école attendue.");
            }
            app.MapGet("/api/serveur-dedie/etat", (HttpContext context) =>
            {
                context.Response.Headers.CacheControl = "no-store";
                return Results.Ok(new { connected = result.Connected });
            }).RequireAuthorization();
            // En production l'hôte ne contourne pas l'inscription commerciale existante
            // ni le consentement scolaire ni la validation du relais par JP-Services.
            // L'opérateur termine la restauration et l'inscription en local avant démarrage.
            var license = app.Services.GetRequiredService<SchoolLicenseService>();
            if (automaticRegistration)
            {
                if (!license.IsRegistered) throw new InvalidOperationException("Enregistrez la licence de cette école restaurée en local, puis approuvez l'accès Internet.");
                await license.RefreshAsync(ct);
                if (!await RelayApprovedAsync(license, link, ct))
                    throw new InvalidOperationException("Licence ou relais non approuvé pour cet établissement.");
            }
            // Seul un compte déjà authentifié et gérant les utilisateurs obtient l'invitation
            // cliente ; la clé d'hébergement et l'identité du volume restent sur le serveur.
            app.MapGet("/api/serveur-dedie/liaison", (HttpContext context) =>
            {
                context.Response.Headers.CacheControl = "no-store";
                return Results.Ok(new { invitation = link.Invitation(), connected = result.Connected });
            }).RequireAuthorization(Permissions.UsersManage).RequireRateLimiting("connexion");
            await app.StartAsync(ct);
            result.OpenRelays(link, local);
            if (automaticRegistration) result.policyWatch = result.WatchPolicyAsync(license, link, local);
            return result;
        }
        catch
        {
            await result.DisposeAsync();
            throw;
        }
    }

    private void OpenRelays(RemoteLink link, Uri local)
    {
        if (Volatile.Read(ref relays).Length != 0) return;
        var started = new List<RemoteHost> { new(link, local) };
        if (link.EffectiveBackupRelay is { } backup) started.Add(new RemoteHost(link.Via(backup), local));
        Volatile.Write(ref relays, started.ToArray());
    }
    private async Task CloseRelaysAsync()
    {
        var ended = Interlocked.Exchange(ref relays, []);
        foreach (var relay in ended) relay.Dispose();
        await Task.WhenAll(ended.Select(relay => relay.Completion));
    }
    private async Task WatchPolicyAsync(SchoolLicenseService license, RemoteLink link, Uri local)
    {
        var lastConfirmed = DateTimeOffset.UtcNow;
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(2));
        try
        {
            while (await timer.WaitForNextTickAsync(stop.Token))
            {
                try
                {
                    if (!license.IsRegistered || !await RelayApprovedAsync(license, link, stop.Token))
                    {
                        await CloseRelaysAsync();
                        continue;
                    }
                    lastConfirmed = DateTimeOffset.UtcNow;
                    OpenRelays(link, local);
                }
                catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException or InvalidOperationException or JsonException)
                {
                    // Une panne centrale brève n'interrompt pas une autorisation déjà confirmée.
                    // Après la fenêtre bornée, aucune autorisation indéfinie sur des données périmées.
                    if (ex is HttpRequestException { StatusCode: System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden }
                        || DateTimeOffset.UtcNow - lastConfirmed > TimeSpan.FromMinutes(15))
                        await CloseRelaysAsync();
                }
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
    }

    private static async Task<bool> RelayApprovedAsync(SchoolLicenseService license, RemoteLink link, CancellationToken ct)
    {
        var settings = await license.RelayAsync(ct);
        return settings.TryGetProperty("remote_relay_allowed", out var allowed) && allowed.ValueKind == JsonValueKind.True &&
            settings.TryGetProperty("remote_relay_enabled", out var enabled) && enabled.ValueKind == JsonValueKind.True &&
            settings.TryGetProperty("approval_required", out var approval) && approval.ValueKind == JsonValueKind.False &&
            settings.TryGetProperty("relay", out var relay) && relay.ValueKind == JsonValueKind.Object &&
            relay.TryGetProperty("endpoint_wss", out var endpoint) && endpoint.ValueKind == JsonValueKind.String &&
            string.Equals(endpoint.GetString(), link.Relay, StringComparison.OrdinalIgnoreCase);
    }

    public Task WaitForShutdownAsync(CancellationToken ct = default) => app.WaitForShutdownAsync(ct);

    public async ValueTask DisposeAsync()
    {
        await stop.CancelAsync();
        await policyWatch;
        await CloseRelaysAsync();
        stop.Dispose();
        try { await app.StopAsync(); }
        finally { await app.DisposeAsync(); }
    }
}
