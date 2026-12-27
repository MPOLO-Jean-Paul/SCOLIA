extern alias bureau;
extern alias relay;
extern alias dedicated;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using Scolia.Api;
using Scolia.Infrastructure.Backup;
using bureau::Scolia.Bureau.Api;
using bureau::Scolia.Bureau.Infrastructure;
using bureau::Scolia.Transport;
using DedicatedServer = dedicated::Scolia.DedicatedHost.DedicatedServer;
using RelayApplication = relay::Scolia.Relay.RelayApplication;

namespace Scolia.Tests;

/// <summary>Vraie API native sur un nouvel hôte indépendant de l'ancien processus
/// scolaire, avec le vrai client natif et le vrai relais local. Aucun trafic de production.</summary>
public sealed class DedicatedContinuityTests
{
    [Fact]
    public async Task Dedicated_authority_after_old_host_shutdown_survives_restarts_and_deduplicates_receipts()
    {
        var directory = Path.Combine(Path.GetTempPath(), "scolia-dedie-test", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            Guid school;
            string enrollmentId;
            string oldReceipt;
            decimal oldAmount;
            Uri oldAddress;
            // Construire puis arrêter réellement l'ancien serveur scolaire. La copie
            // cohérente est prélevée avec SQLite Backup, jamais par copie brute du WAL.
            using (var old = new ScoliaApp())
            {
                old.Settings["Scolia:Licence:AutomaticRegistration"] = "false";
                old.UseKestrel(0);
                old.StartServer();
                oldAddress = new Uri(old.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First());
                old.ClientOptions.BaseAddress = oldAddress;
                using var secretary = await old.InstalledAdmin();
                var session = await secretary.GetAsync("/api/session").Ok();
                school = session.GetProperty("schoolId").GetGuid();
                var promotion = await secretary.Post("/api/etablissement/promotions", new
                { code = "DED1", name = "Première démo", level = 1, isActive = true, monthlyFee = 50000m, oneTimeFees = Array.Empty<object>() }).Ok();
                var student = await secretary.Post("/api/apprenants", new
                {
                    identity = new { lastName = "TESTDEDIE", middleName = "DEMO", firstName = "A", birthPlace = "Lubumbashi", birthDate = new DateOnly(2007, 3, 14), gender = "F", guardianPhone = "0810000000", guardianName = "DEMO" },
                    promotionId = promotion.GetProperty("id").GetString(), confirmDuplicate = false,
                }).Ok();
                enrollmentId = student.GetProperty("enrollments")[0].GetProperty("id").GetString()!;
                var months = await secretary.OpenMonths(enrollmentId, 1);
                oldAmount = months.Total;
                var paid = await secretary.PayMonths(enrollmentId, key: "dedie-avant-transfert");
                oldReceipt = paid.GetProperty("id").GetString()!;
                _ = await secretary.Post("/api/utilisateurs", new { userName = "compta", displayName = "Comptabilité de test", role = "Comptabilite", password = "Provisoire1" }).Ok();
                // Un mauvais code ne retire ni la base ni le serveur.
                var refused = await secretary.Post("/api/serveur-transfert/retirer", new { schoolId = school, password = "incorrect", passphrase = "Archive-demo-seulement", confirm = true });
                Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
                Assert.False(Scolia.Api.Security.AuthorityHandoff.WasRetired(old.DataDirectory));
                using var retired = await secretary.Post("/api/serveur-transfert/retirer", new { schoolId = school, password = "Scolia2026!", passphrase = "Archive-demo-seulement", confirm = true });
                Assert.Equal(HttpStatusCode.OK, retired.StatusCode);
                var archive = await retired.Content.ReadAsByteArrayAsync();
                Assert.True(Scolia.Api.Security.AuthorityHandoff.WasRetired(old.DataDirectory));
                Assert.True(File.Exists(Path.Combine(old.DataDirectory, "SCOLIA-transfert-final.scolia-enc")));
                var snapshot = BackupProtection.Decrypt(archive, "Archive-demo-seulement");
                try { File.WriteAllBytes(Path.Combine(directory, "scolia.db"), snapshot); }
                finally { System.Security.Cryptography.CryptographicOperations.ZeroMemory(snapshot); }
            }
            using (var stopped = new ScoliaClient(oldAddress)) Assert.False(await stopped.IsRunningAsync());
            await using var relayServer = RelayApplication.Build(["--urls", "http://127.0.0.1:0"]);
            await relayServer.StartAsync();
            var relayAddress = relayServer.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
            var link = RemoteLink.Create(new UriBuilder(relayAddress) { Scheme = "ws" }.Uri.ToString());
            var linkPath = Path.Combine(directory, "liaison-privee.json");
            File.WriteAllText(linkPath, JsonSerializer.Serialize(link));
            if (OperatingSystem.IsLinux()) File.SetUnixFileMode(linkPath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            var port = FreePort();
            await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            {
                await using var forbidden = await DedicatedServer.StartAsync(directory, port, Guid.NewGuid(), linkPath, automaticRegistration: false);
            });
            DedicatedServer? server = await DedicatedServer.StartAsync(directory, port, school, linkPath, automaticRegistration: false);
            try
            {
                await WaitReady(server);
                // Même stockage ne peut pas héberger une seconde instance, même si un autre port est libre.
                await Assert.ThrowsAsync<InvalidOperationException>(async () =>
                {
                    await using var concurrent = await DedicatedServer.StartAsync(directory, FreePort(), school, linkPath, automaticRegistration: false);
                });
                using var local = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{port}/") };
                local.DefaultRequestHeaders.Add("X-Scolia", "1");
                _ = await local.Post("/api/session", new { userName = "admin", password = "Scolia2026!" }).Ok();
                var invite = await local.Post("/api/jumelage/inviter", new { }).Ok();
                using var native = new ScoliaClient(link.VirtualServer);
                native.UseRemote(RemoteLink.Parse(link.Invitation()));
                Assert.True(await native.IsRunningAsync());
                Assert.Equal(401, (await Assert.ThrowsAsync<ApiException>(() => native.GetAsync<JsonElement>("api/serveur-dedie/etat"))).Status);
                _ = await native.AcceptDeviceInvitationAsync(invite.GetProperty("token").GetString()!);
                var loggedIn = await native.LoginAsync("admin", "Scolia2026!");
                Assert.Equal(school, loggedIn.SchoolId);
                var route = await native.GetFreshAsync<JsonElement>("api/serveur-dedie/liaison");
                Assert.True(route.GetProperty("connected").GetBoolean());
                Assert.False(RemoteLink.Parse(route.GetProperty("invitation").GetString()!).CanHost);
                // La connexion au serveur indépendant ne révèle pas d'identifiants via la route d'installation locale.
                Assert.Equal(403, (await Assert.ThrowsAsync<ApiException>(() => native.GetFreshAsync<JsonElement>("api/installation/compte-local"))).Status);
                var original = await native.GetFreshAsync<JsonElement>($"api/inscriptions/{enrollmentId}/compte");
                Assert.Equal(oldAmount, original.GetProperty("totalPaid").GetDecimal());
                var monthsAfter = original.GetProperty("lines").EnumerateArray()
                    .Where(row => row.GetProperty("kind").GetString() == "Mensualite" && row.GetProperty("remaining").GetDecimal() > 0).Take(1).ToArray();
                Assert.Single(monthsAfter);
                var amount = monthsAfter[0].GetProperty("remaining").GetDecimal();
                var body = new { enrollmentId, amount, feeItemIds = new[] { monthsAfter[0].GetProperty("feeItemId").GetString()! }, method = "Especes", idempotencyKey = "dedie-nouveau-reglement" };
                var received = await native.SendAsync<JsonElement>(HttpMethod.Post, "api/paiements", body);
                var receivedId = received.GetProperty("id").GetString();
                Assert.NotEqual(oldReceipt, receivedId);
                // Le téléphone ancien reste éteint. Le serveur dédié peut redémarrer sans perdre
                // sa base, son identité, le cookie utilisateur ni les autorisations d'appareils.
                // Préparer la copie de travail de ce poste déjà autorisé (pas une nouvelle autorité).
                native.Offline = new OfflineStore(native.Server, Path.Combine(directory, "client-test")) { User = loggedIn.UserName };
                var promotions = await native.GetFreshAsync<JsonElement>("api/etablissement/promotions");
                var promotionId = promotions.EnumerateArray().First(x => x.GetProperty("code").GetString() == "DED1").GetProperty("id").GetString();
                await server.DisposeAsync();
                server = null;
                Assert.False(await native.IsRunningAsync());
                var pendingBody = new
                {
                    identity = new { lastName = "TESTHORSRESEAU", middleName = "DEMO", firstName = "B", birthPlace = "Lubumbashi", birthDate = new DateOnly(2008, 3, 14), gender = "F", guardianPhone = "0810000000", guardianName = "DEMO" },
                    promotionId, confirmDuplicate = false,
                };
                await Assert.ThrowsAsync<OfflineQueuedException>(() => native.SendAsync<JsonElement>(HttpMethod.Post, "api/apprenants", pendingBody));
                var pending = Assert.Single(native.Offline.Outbox());
                server = await DedicatedServer.StartAsync(directory, port, school, linkPath, automaticRegistration: false);
                await WaitReady(server);
                Assert.True(await native.IsRunningAsync());
                Assert.Equal((1, 0), await native.FlushAsync());
                native.Offline.Enqueue(pending);
                Assert.Equal((1, 0), await native.FlushAsync());
                var listed = await native.GetFreshAsync<JsonElement>("api/apprenants?q=TESTHORSRESEAU");
                Assert.Equal(1, listed.GetProperty("total").GetInt32());
                var replay = await native.SendAsync<JsonElement>(HttpMethod.Post, "api/paiements", body);
                Assert.Equal(receivedId, replay.GetProperty("id").GetString());
                var after = await native.GetFreshAsync<JsonElement>($"api/inscriptions/{enrollmentId}/compte");
                Assert.Equal(oldAmount + amount, after.GetProperty("totalPaid").GetDecimal());
                // Le même poste physique peut ouvrir le compte comptable (sans héritage de droits).
                await native.LogoutAsync();
                native.Offline = null; // Le Shell choisit un magasin propre au compte suivant.
                _ = await native.LoginAsync("compta", "Provisoire1");
                _ = await native.GetFreshAsync<JsonElement>("api/paiements");
                Assert.Equal(403, (await Assert.ThrowsAsync<ApiException>(() => native.GetFreshAsync<JsonElement>("api/serveur-dedie/liaison"))).Status);
                Assert.Equal(403, (await Assert.ThrowsAsync<ApiException>(() => native.GetFreshAsync<JsonElement>("api/utilisateurs"))).Status);
            }
            finally { if (server is not null) await server.DisposeAsync(); await relayServer.StopAsync(); }
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public void Same_data_directory_has_one_process_lease()
    {
        var directory = Path.Combine(Path.GetTempPath(), "scolia-lease-test", Guid.NewGuid().ToString("N"));
        try
        {
            using (var first = new DataDirectoryLease(directory))
                Assert.Throws<InvalidOperationException>(() => new DataDirectoryLease(directory));
            using var next = new DataDirectoryLease(directory);
        }
        finally { Directory.Delete(directory, true); }
    }

    [Fact]
    public void Observed_retired_authority_preserves_local_file_across_process_sessions()
    {
        var directory = Path.Combine(Path.GetTempPath(), "scolia-retired-cache-test", Guid.NewGuid().ToString("N"));
        try
        {
            var room = new Uri("http://ancienne-autorite.scolia.invalid/");
            var store = new OfflineStore(room, directory) { User = "demo" };
            store.Enqueue(new OutboxItem { User = "demo", Method = "POST", Path = "api/paiements", Key = "pending-test", Body = "{}" });
            store.MarkAuthorityRetired();
            var reopened = new OfflineStore(room, directory) { User = "demo" };
            Assert.True(reopened.IsAuthorityRetired);
            Assert.Single(reopened.Outbox());
            Assert.False(ScoliaClient.HasPendingDelegatedMailboxWork(reopened));
            using var client = new ScoliaClient(room) { Offline = reopened };
            Assert.True(client.AuthorityRetired);
            var other = new OfflineStore(new Uri("http://nouvelle-autorite.scolia.invalid/"), directory) { User = "demo" };
            Assert.False(other.IsAuthorityRetired);
            Assert.Empty(other.Outbox());
        }
        finally { Directory.Delete(directory, true); }
    }

    private static int FreePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try { return ((IPEndPoint)listener.LocalEndpoint).Port; }
        finally { listener.Stop(); }
    }
    private static async Task WaitReady(DedicatedServer server)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        while (!server.Connected) await Task.Delay(50, timeout.Token);
    }
}
