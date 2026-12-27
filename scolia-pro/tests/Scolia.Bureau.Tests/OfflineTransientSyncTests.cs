using System.Net;
using System.Net.Sockets;
using System.Text;
using Scolia.Bureau.Api;
using Scolia.Bureau.Infrastructure;
using Xunit;

namespace Scolia.Bureau.Tests;

/// <summary>
/// Une limitation de débit, une redirection Access ou une indisponibilité
/// provisoire ne doit JAMAIS transférer une écriture locale vers les conflits.
/// Les tests utilisent uniquement un serveur HTTP loopback temporaire.
/// </summary>
public sealed class OfflineTransientSyncTests
{
    [Theory]
    [InlineData(202)] // Simple dépôt côté serveur, pas une validation financière.
    [InlineData(302)] // Redirection Cloudflare Access / changement de route.
    [InlineData(408)] // Délai de requête dépassé.
    [InlineData(425)] // Too Early.
    [InlineData(429)] // Quota Cloudflare momentanément atteint.
    [InlineData(503)] // Panne de service temporaire.
    public async Task Reponse_temporaire_conserve_la_meme_operation_apres_redemarrage(int status)
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var server = new Uri($"http://127.0.0.1:{port}/");
        var root = Path.Combine(Path.GetTempPath(), "scolia-retry", Guid.NewGuid().ToString("N"));

        try
        {
            var store = new OfflineStore(server, root) { User = "secretariat" };
            var item = new OutboxItem
            {
                User = "secretariat",
                Key = Guid.NewGuid().ToString("N"),
                Path = "api/paiements",
                Method = "POST",
                Body = """{"montant":25000}"""
            };
            store.Enqueue(item);

            using var api = new ScoliaClient(server) { Offline = store };
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var serverTask = RespondOnceAsync(listener, status, timeout.Token);
            var result = await api.FlushAsync(timeout.Token);
            await serverTask;

            Assert.Equal(0, result.Sent);
            Assert.Equal(0, result.Refused);
            Assert.Empty(store.Conflicts());
            Assert.Equal(item.Key, Assert.Single(store.Outbox()).Key);

            // Le journal SQLite chiffré garde la même clé d'idempotence après
            // la fermeture du client : aucune opération n'est perdue ni dupliquée.
            var reopened = new OfflineStore(server, root) { User = "secretariat" };
            Assert.Equal(item.Key, Assert.Single(reopened.Outbox()).Key);
            Assert.Empty(reopened.Conflicts());
        }
        finally
        {
            listener.Stop();
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    [Theory]
    [InlineData(202)]
    [InlineData(302)]
    [InlineData(408)]
    [InlineData(425)]
    [InlineData(429)]
    public async Task Ecriture_immediate_temporairement_refusee_reste_persistante(int status)
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var server = new Uri($"http://127.0.0.1:{port}/");
        var root = Path.Combine(Path.GetTempPath(), "scolia-retry", Guid.NewGuid().ToString("N"));

        try
        {
            var store = new OfflineStore(server, root) { User = "secretariat" };
            using var api = new ScoliaClient(server) { Offline = store };
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var serverTask = RespondOnceAsync(listener, status, timeout.Token);

            await Assert.ThrowsAsync<OfflineQueuedException>(() =>
                api.SendAsync(HttpMethod.Post, "api/depenses",
                    new { amount = 25000m, reason = "Achat de fournitures" }, timeout.Token));
            await serverTask;

            Assert.Empty(store.Conflicts());
            var queued = Assert.Single(store.Outbox());
            Assert.Equal("api/depenses", queued.Path);
            Assert.False(string.IsNullOrWhiteSpace(queued.Key));

            // La réponse n'a pas validé l'écriture ; même après redémarrage,
            // le compte pourra la renvoyer sous le même identifiant.
            var reopened = new OfflineStore(server, root) { User = "secretariat" };
            Assert.Equal(queued.Key, Assert.Single(reopened.Outbox()).Key);
        }
        finally
        {
            listener.Stop();
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    [Theory]
    [InlineData(302)]
    [InlineData(408)]
    [InlineData(429)]
    public async Task Lecture_temporairement_limitee_utilise_une_copie_locale(int status)
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var server = new Uri($"http://127.0.0.1:{port}/");
        var root = Path.Combine(Path.GetTempPath(), "scolia-retry", Guid.NewGuid().ToString("N"));
        const string path = "api/rapports/tableau-de-bord";

        try
        {
            var store = new OfflineStore(server, root) { User = "secretariat" };
            store.SavePage(path, """{"count":131}""");
            using var api = new ScoliaClient(server) { Offline = store };
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var serverTask = RespondOnceAsync(listener, status, timeout.Token);

            var page = await api.GetAsync<System.Text.Json.JsonElement>(path, timeout.Token);
            await serverTask;
            Assert.Equal(131, page.GetProperty("count").GetInt32());
            Assert.NotNull(store.ReadPage(path));
            Assert.Empty(store.Conflicts());
        }
        finally
        {
            listener.Stop();
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    [Theory]
    [InlineData(302)]
    [InlineData(429)]
    public async Task Preparation_ne_confirme_pas_une_ancienne_copie_sur_reponse_temporaire(int status)
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var server = new Uri($"http://127.0.0.1:{port}/");
        var root = Path.Combine(Path.GetTempPath(), "scolia-fresh-cache", Guid.NewGuid().ToString("N"));
        const string path = "api/rapports/tableau-de-bord";
        try
        {
            var store = new OfflineStore(server, root) { User = "secretariat" };
            store.SavePage(path, """{"count":131}""");
            var before = store.ReadPage(path);
            using var api = new ScoliaClient(server) { Offline = store };
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var reply = RespondOnceAsync(listener, status, timeout.Token);
            await Assert.ThrowsAsync<ApiException>(() =>
                api.GetFreshAsync<System.Text.Json.JsonElement>(path, timeout.Token));
            await reply;
            Assert.Equal(before, store.ReadPage(path));
        }
        finally
        {
            listener.Stop();
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task Interdiction_expresse_ne_doit_pas_restituer_le_cache_perime()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var server = new Uri($"http://127.0.0.1:{port}/");
        var root = Path.Combine(Path.GetTempPath(), "scolia-retry", Guid.NewGuid().ToString("N"));
        const string path = "api/rapports/tableau-de-bord";

        try
        {
            var store = new OfflineStore(server, root) { User = "secretariat" };
            store.SavePage(path, """{"count":131}""");
            using var api = new ScoliaClient(server) { Offline = store };
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var serverTask = RespondOnceAsync(listener, 403, timeout.Token);

            await Assert.ThrowsAsync<ApiException>(() =>
                api.GetAsync<System.Text.Json.JsonElement>(path, timeout.Token));
            await serverTask;

            Assert.Null(store.ReadPage(path));
        }
        finally
        {
            listener.Stop();
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    [Theory]
    [InlineData(200, 1, 0)]
    [InlineData(422, 0, 1)]
    public async Task Accuse_valide_supprime_la_file_et_refus_metier_devient_conflit(
        int status, int expectedSent, int expectedRefused)
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var server = new Uri($"http://127.0.0.1:{port}/");
        var root = Path.Combine(Path.GetTempPath(), "scolia-retry", Guid.NewGuid().ToString("N"));

        try
        {
            var store = new OfflineStore(server, root) { User = "secretariat" };
            store.Enqueue(new OutboxItem
            {
                User = "secretariat",
                Key = "operation-validee-ou-refusee",
                Path = "api/paiements",
                Body = "{}"
            });

            using var api = new ScoliaClient(server) { Offline = store };
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var serverTask = RespondOnceAsync(listener, status, timeout.Token);
            var result = await api.FlushAsync(timeout.Token);
            await serverTask;

            Assert.Equal(expectedSent, result.Sent);
            Assert.Equal(expectedRefused, result.Refused);
            Assert.Empty(store.Outbox());
            Assert.Equal(expectedRefused, store.Conflicts().Count);
        }
        finally
        {
            listener.Stop();
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task Reponse_tronquee_ne_solde_pas_une_operation_locale()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var server = new Uri($"http://127.0.0.1:{port}/");
        var root = Path.Combine(Path.GetTempPath(), "scolia-interrupted-response", Guid.NewGuid().ToString("N"));
        try
        {
            var store = new OfflineStore(server, root) { User = "secretariat" };
            var pending = new OutboxItem { User = store.User, Key = Guid.NewGuid().ToString("N"), Path = "api/depenses", Body = "{}" };
            store.Enqueue(pending);
            using var api = new ScoliaClient(server) { Offline = store };
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var reply = RespondOnceAsync(listener, 200, true, timeout.Token);
            var result = await api.FlushAsync(timeout.Token);
            await reply;
            Assert.Equal(0, result.Sent);
            Assert.Equal(0, result.Refused);
            Assert.Empty(store.Conflicts());
            var reopened = new OfflineStore(server, root) { User = store.User };
            Assert.Equal(pending.Key, Assert.Single(reopened.Outbox()).Key);
        }
        finally
        {
            listener.Stop();
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    [Theory]
    [InlineData("api/rapports/tableau-de-bord?sort=code")]
    [InlineData("api/pilotage/synthese?sort=code")]
    [InlineData("api/pilotage/filtres")]
    [InlineData("api/rapports/tableau-de-bord/filtres")]
    public async Task Sonde_initiale_courte_permet_la_lecture_locale_sans_serveur(string path)
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var server = new Uri($"http://127.0.0.1:{port}/");
        var root = Path.Combine(Path.GetTempPath(), "scolia-offline-start", Guid.NewGuid().ToString("N"));
        try
        {
            var store = new OfflineStore(server, root) { User = "secretariat" };
            store.SavePage(path, """{"count":131}""");
            using var api = new ScoliaClient(server) { Offline = store };
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            // Le serveur accepte TCP, mais ne répond à aucune requête HTTP.
            var pendingConnection = listener.AcceptTcpClientAsync(deadline.Token).AsTask();
            Assert.False(await api.IsRunningAsync(TimeSpan.FromMilliseconds(200), deadline.Token));
            using var silent = await pendingConnection;
            Assert.False(api.IsOnline);
            var result = await api.GetAsync<System.Text.Json.JsonElement>(path, deadline.Token);
            Assert.Equal(131, result.GetProperty("count").GetInt32());
        }
        finally
        {
            listener.Stop();
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task Pointage_et_portail_restent_accessibles_au_compte_apres_l_arret_du_serveur()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var server = new Uri($"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}/");
        listener.Stop();
        var temp = Directory.CreateTempSubdirectory("scolia-pointage-hors-ligne-");
        try
        {
            var initial = new OfflineStore(server, temp.FullName) { User = "secretaire" };
            initial.SavePage(ScoliaClient.StaffRegisterPath,
                """{"date":"2026-12-11","capturedAtUtc":"2026-12-11T13:10:00Z","members":[],"currentMonth":[],"previousMonth":[]}""");
            initial.SavePage("api/etablissement/portail-web", """{"origin":"https://portail.ecole.example/"}""");

            var reopened = new OfflineStore(server, temp.FullName) { User = "secretaire" };
            using var api = new ScoliaClient(server) { Offline = reopened };
            var snapshot = await api.GetAsync<StaffRegisterDto>(ScoliaClient.StaffRegisterPath);
            Assert.Equal(new DateOnly(2026, 12, 11), snapshot.Date);
            Assert.False(api.IsOnline);
            Assert.Equal(new Uri("https://portail.ecole.example/"), await api.ReadSchoolPortalAsync());

            reopened.User = "enseignant";
            Assert.Null(await api.ReadSchoolPortalAsync());
            await Assert.ThrowsAsync<OfflineException>(() => api.GetAsync<StaffRegisterDto>(ScoliaClient.StaffRegisterPath));
        }
        finally { temp.Delete(recursive: true); }
    }

    [Fact]
    public async Task Une_signature_historique_n_est_plus_rejouee_sur_la_date_du_retour_du_serveur()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var server = new Uri($"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}/");
        var temp = Directory.CreateTempSubdirectory("scolia-pointage-conflit-");
        try
        {
            var path = $"api/personnel/{Guid.NewGuid():D}/signature/Entree";
            var store = new OfflineStore(server, temp.FullName) { User = "secretaire" };
            store.Enqueue(new OutboxItem { User = store.User, Key = Guid.NewGuid().ToString("N"), Path = path,
                Method = "POST", Body = "{}" });
            Assert.False(ScoliaClient.Queueable(HttpMethod.Post, path));
            using var api = new ScoliaClient(server) { Offline = store };
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            var result = await api.FlushAsync(deadline.Token);
            Assert.Equal((0, 1), result);
            Assert.False(listener.Pending());
            Assert.Empty(store.Outbox());
            Assert.Equal(path, Assert.Single(store.Conflicts()).Path);
        }
        finally { temp.Delete(recursive: true); }
    }

    [Fact]
    public async Task Cahier_de_matieres_est_journalise_sans_autoriser_les_autres_routes_enseignant()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var server = new Uri($"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}/");
        var temp = Directory.CreateTempSubdirectory("scolia-cahier-reprise-");
        try
        {
            var path = $"api/enseignant/cours/{Guid.NewGuid():D}/cahier";
            Assert.True(ScoliaClient.Queueable(HttpMethod.Post, path));
            Assert.False(ScoliaClient.Queueable(HttpMethod.Put, path));
            Assert.False(ScoliaClient.Queueable(HttpMethod.Post, path + "/annulation"));
            Assert.False(ScoliaClient.Queueable(HttpMethod.Post, "api/enseignant/cours/invalide/cahier"));
            Assert.False(ScoliaClient.Queueable(HttpMethod.Post, "api/enseignant/mes-elements"));
            var store = new OfflineStore(server, temp.FullName) { User = "enseignant" };
            using var api = new ScoliaClient(server) { Offline = store };
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            var first = listener.AcceptTcpClientAsync(limit.Token).AsTask();
            var requestId = Guid.NewGuid();
            var writing = api.SendAsync(HttpMethod.Post, path,
                new { requestId, date = new DateOnly(2026, 12, 23), minutes = 60, topic = "Séance synthétique" }, limit.Token);
            using (var silent = await first)
                await Assert.ThrowsAsync<OfflineQueuedException>(() => writing);
            var item = Assert.Single(store.Outbox());
            Assert.Contains(requestId.ToString(), item.Body, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(path, item.Path);
            Assert.False(api.IsOnline);
            var reopened = new OfflineStore(server, temp.FullName) { User = "enseignant" };
            Assert.Equal(item.Body, Assert.Single(reopened.Outbox()).Body);
            reopened.User = "autre";
            Assert.Empty(reopened.Outbox());
        }
        finally { temp.Delete(recursive: true); }
    }

    [Fact]
    public async Task Serveur_silencieux_ne_bloque_pas_l_encodage_et_la_meme_cle_est_rejouee()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var server = new Uri($"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}/");
        var temp = Directory.CreateTempSubdirectory("scolia-encodage-reprise-");
        try
        {
            var store = new OfflineStore(server, temp.FullName) { User = "enseignant" };
            using var api = new ScoliaClient(server) { Offline = store };
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            var first = listener.AcceptTcpClientAsync(limit.Token).AsTask();
            var elapsed = System.Diagnostics.Stopwatch.StartNew();
            var writing = api.SendAsync(HttpMethod.Post, "api/deliberation/cotes-par-code",
                new { code = "A01B2C", courseId = Guid.NewGuid(), kind = "S1", value = 15m }, limit.Token);
            using (var silent = await first)
            {
                await Assert.ThrowsAsync<OfflineQueuedException>(() => writing);
                Assert.True(elapsed.Elapsed < TimeSpan.FromSeconds(10));
                Assert.False(api.IsOnline);
            }
            var queued = Assert.Single(store.Outbox());
            Assert.Empty(store.Conflicts());

            // Relance du client : le journal conserve la clé et la note.
            var reopened = new OfflineStore(server, temp.FullName) { User = "enseignant" };
            using var resumed = new ScoliaClient(server) { Offline = reopened };
            Assert.Equal(queued.Key, Assert.Single(reopened.Outbox()).Key);
            var replay = resumed.FlushAsync(limit.Token);
            using (var recovered = await listener.AcceptTcpClientAsync(limit.Token))
            {
                using var stream = recovered.GetStream();
                using var reader = new StreamReader(stream, Encoding.ASCII, false, 1024, leaveOpen: true);
                var headers = new List<string>();
                while (await reader.ReadLineAsync(limit.Token) is { Length: > 0 } line)
                    headers.Add(line);
                Assert.Contains(headers, line => line.Equals($"Idempotency-Key: {queued.Key}", StringComparison.OrdinalIgnoreCase));
                await stream.WriteAsync(Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"), limit.Token);
            }
            Assert.Equal((1, 0), await replay);
            Assert.Empty(reopened.Outbox());
            Assert.Empty(reopened.Conflicts());
        }
        finally { temp.Delete(recursive: true); }
    }

    private static Task RespondOnceAsync(TcpListener listener, int status, CancellationToken cancellationToken) =>
        RespondOnceAsync(listener, status, false, cancellationToken);

    private static async Task RespondOnceAsync(TcpListener listener, int status, bool truncated, CancellationToken cancellationToken)
    {
        using var client = await listener.AcceptTcpClientAsync(cancellationToken);
        using var stream = client.GetStream();
        using var reader = new StreamReader(stream, Encoding.ASCII, false, 1024, leaveOpen: true);
        while (await reader.ReadLineAsync(cancellationToken) is { Length: > 0 }) { }

        var location = status == 302 ? "Location: /access/login\r\n" : string.Empty;
        var response = Encoding.ASCII.GetBytes(
            $"HTTP/1.1 {status} Test\r\n{location}Content-Length: {(truncated ? 32 : 0)}\r\nConnection: close\r\n\r\n");
        await stream.WriteAsync(response, cancellationToken);
    }
}
