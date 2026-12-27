using System.Net;
using System.Text.Json;

namespace Scolia.Tests;

/// <summary>
/// Travail à plusieurs postes : le direct annonce les écritures des autres, la présence et les verrous d'action,
/// et une écriture rejouée après une coupure n'est appliquée qu'une fois.
/// </summary>
public sealed class LiveTests : IDisposable
{
    private readonly ScoliaApp app = new();
    public void Dispose() => app.Dispose();

    private static HttpClient As(HttpClient client, string deviceId, string device)
    {
        client.DefaultRequestHeaders.Add("X-Scolia-Poste", deviceId);
        client.DefaultRequestHeaders.Add("X-Scolia-Appareil", Uri.EscapeDataString(device));
        return client;
    }

    private static object Promotion(string code) => new
    {
        code, name = "Promotion " + code, level = 1, isActive = true, monthlyFee = 50000m, oneTimeFees = Array.Empty<object>(),
    };

    /// <summary>Lit le flux en direct jusqu'à l'événement attendu, ou échoue au bout de dix secondes.</summary>
    private static async Task<JsonElement> NextEvent(StreamReader stream, string kind)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        string? current = null;
        while (true)
        {
            var line = await stream.ReadLineAsync(timeout.Token) ?? throw new InvalidOperationException("Flux fermé.");
            if (line.StartsWith("event: ", StringComparison.Ordinal)) current = line[7..];
            else if (line.StartsWith("data: ", StringComparison.Ordinal) && current == kind) return JsonDocument.Parse(line[6..]).RootElement.Clone();
        }
    }

    [Fact]
    public async Task A_write_on_one_device_is_announced_to_the_others_with_who_and_where()
    {
        var desk = As(await app.InstalledAdmin(), "poste-bureau", "PC Secrétariat");
        var phone = As(await app.Login("admin", "Scolia2026!"), "poste-telephone", "Téléphone Samsung");

        using var response = await phone.GetAsync("/api/direct", HttpCompletionOption.ResponseHeadersRead);
        Assert.Equal("text/event-stream", response.Content.Headers.ContentType?.MediaType);
        using var stream = new StreamReader(await response.Content.ReadAsStreamAsync());
        var state = await NextEvent(stream, "etat");
        Assert.True(state.TryGetProperty("revision", out _));

        await desk.Post("/api/etablissement/promotions", Promotion("DIR1")).Ok();

        var change = await NextEvent(stream, "donnees");
        Assert.Equal("poste-bureau", change.GetProperty("deviceId").GetString());
        Assert.Equal("PC Secrétariat", change.GetProperty("device").GetString());
        Assert.Equal("Administrateur", change.GetProperty("user").GetString());
        Assert.Contains("DIR1", change.GetProperty("summary").GetString());
        Assert.True(change.GetProperty("revision").GetInt64() > state.GetProperty("revision").GetInt64());
    }

    [Fact]
    public async Task Presence_lists_the_connected_devices_and_their_page()
    {
        var desk = As(await app.InstalledAdmin(), "poste-bureau", "PC Secrétariat");
        var phone = As(await app.Login("admin", "Scolia2026!"), "poste-telephone", "Téléphone");

        await desk.Post("/api/direct/presence", new { page = "Encaisser", activity = "Encaissement de MUKENDI", locks = Array.Empty<string>() }).Ok();
        var seen = await phone.Post("/api/direct/presence", new { page = "Accueil" }).Ok();

        var devices = seen.GetProperty("presence").EnumerateArray().ToDictionary(p => p.GetProperty("deviceId").GetString()!, p => p);
        Assert.Equal(2, devices.Count);
        Assert.Equal("Encaisser", devices["poste-bureau"].GetProperty("page").GetString());
        Assert.Equal("Encaissement de MUKENDI", devices["poste-bureau"].GetProperty("activity").GetString());

        await desk.DeleteAsync("/api/direct/presence");
        var after = await phone.GetAsync("/api/direct/etat").Ok();
        Assert.Single(after.GetProperty("presence").EnumerateArray());
    }

    [Fact]
    public async Task An_action_reserved_by_one_device_is_refused_to_the_others_until_released()
    {
        var desk = As(await app.InstalledAdmin(), "poste-bureau", "PC Secrétariat");
        var phone = As(await app.Login("admin", "Scolia2026!"), "poste-telephone", "Téléphone");
        var key = "encaissement:inscription-42";

        await desk.Post("/api/direct/verrous", new { key, label = "Encaissement de MUKENDI" }).Ok();
        // Le même poste peut redemander son verrou : il le prolonge.
        await desk.Post("/api/direct/verrous", new { key, label = "Encaissement de MUKENDI" }).Ok();

        var (status, body) = await phone.Post("/api/direct/verrous", new { key, label = "Encaissement de MUKENDI" }).Fail();
        Assert.Equal(HttpStatusCode.Conflict, status);
        Assert.Contains("PC Secrétariat", body.GetProperty("title").GetString());
        Assert.Equal("verrou", body.GetProperty("code").GetString());

        // Une écriture faite sous ce verrou par l'autre poste est refusée par le serveur lui-même.
        phone.DefaultRequestHeaders.Add("X-Scolia-Verrou", Uri.EscapeDataString(key));
        var (writeStatus, _) = await phone.Post("/api/etablissement/promotions", Promotion("VER1")).Fail();
        Assert.Equal(HttpStatusCode.Conflict, writeStatus);
        phone.DefaultRequestHeaders.Remove("X-Scolia-Verrou");

        await desk.DeleteAsync($"/api/direct/verrous?cle={Uri.EscapeDataString(key)}");
        await phone.Post("/api/direct/verrous", new { key, label = "Encaissement de MUKENDI" }).Ok();
    }

    [Theory]
    [InlineData("Promoteur")]
    [InlineData("Enseignant")]
    public async Task Restricted_roles_never_receive_named_live_activity_or_reserve_financial_locks(string role)
    {
        var admin = As(await app.InstalledAdmin(), "bureau-admin", "PC Secrétariat");
        string? staffMemberId = null;
        if (role == "Enseignant")
        {
            var staff = await admin.Post("/api/personnel", new
            {
                lastName = "PROF", middleName = "", firstName = "Test", gender = "M", function = "Enseignant",
                phone = "0812345678", email = (string?)null, hireDate = new DateOnly(2020, 1, 1),
                exitDate = (DateOnly?)null, baseSalary = 300000m, isActive = true,
            }).Ok();
            staffMemberId = staff.GetProperty("id").GetString();
        }
        await admin.Post("/api/utilisateurs", new
        {
            userName = "controle", displayName = "Compte limité", role, password = "Provisoire1", staffMemberId,
        }).Ok();
        var limited = As(await app.FirstLogin("controle", "Provisoire1", "Personnel2026!"), "bureau-admin", "Poste déclaré");
        const string key = "encaissement:demonstration";
        await admin.Post("/api/direct/presence", new { page = "Encaisser", activity = "Dossier NOMSYNTHETIQUE" }).Ok();
        await admin.Post("/api/direct/verrous", new { key, label = "Dossier NOMSYNTHETIQUE" }).Ok();

        // Les trois formes de consultation appliquent le même filtre, même si
        // l'identifiant déclaré correspond au poste autorisé.
        foreach (var snapshot in new[]
        {
            await limited.GetAsync("/api/direct/etat").Ok(),
            await limited.Post("/api/direct/presence", new { page = "Autre", locks = new[] { key } }).Ok(),
        })
        {
            Assert.Empty(snapshot.GetProperty("presence").EnumerateArray());
            Assert.Empty(snapshot.GetProperty("locks").EnumerateArray());
        }
        using var response = await limited.GetAsync("/api/direct", HttpCompletionOption.ResponseHeadersRead);
        using var stream = new StreamReader(await response.Content.ReadAsStreamAsync());
        var initial = await NextEvent(stream, "etat");
        Assert.Empty(initial.GetProperty("presence").EnumerateArray());
        Assert.Empty(initial.GetProperty("locks").EnumerateArray());
        await admin.Post("/api/etablissement/promotions", Promotion("DIR2")).Ok();
        var change = await NextEvent(stream, "donnees");
        Assert.Equal(JsonValueKind.Null, change.GetProperty("summary").ValueKind);
        Assert.Equal(JsonValueKind.Null, change.GetProperty("user").ValueKind);
        Assert.Equal(JsonValueKind.Null, change.GetProperty("deviceId").ValueKind);
        Assert.Empty(change.GetProperty("topics").EnumerateArray());

        Assert.Equal(HttpStatusCode.Forbidden, (await limited.Post("/api/direct/verrous", new { key, label = "Interdit" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await limited.DeleteAsync($"/api/direct/verrous?cle={Uri.EscapeDataString(key)}")).StatusCode);
        await limited.DeleteAsync("/api/direct/presence");
        var retained = await admin.GetAsync("/api/direct/etat").Ok();
        Assert.Single(retained.GetProperty("presence").EnumerateArray(), p =>
            p.GetProperty("activity").GetString() == "Dossier NOMSYNTHETIQUE");
        Assert.Single(retained.GetProperty("locks").EnumerateArray(), l => l.GetProperty("key").GetString() == key);
    }

    [Fact]
    public async Task Another_authorized_account_cannot_release_or_bypass_a_lock_by_reusing_the_device_id()
    {
        var admin = As(await app.InstalledAdmin(), "bureau-admin", "PC Secrétariat");
        await admin.Post("/api/utilisateurs", new
        {
            userName = "comptable", displayName = "Comptable", role = "Comptabilite", password = "Provisoire1",
        }).Ok();
        var accountant = As(await app.FirstLogin("comptable", "Provisoire1", "Personnel2026!"), "bureau-admin", "Autre poste");
        const string key = "encaissement:demonstration";
        await admin.Post("/api/direct/verrous", new { key, label = "Dossier fictif" }).Ok();
        var (status, _) = await accountant.Post("/api/direct/verrous", new { key, label = "Autre compte" }).Fail();
        Assert.Equal(HttpStatusCode.Conflict, status);
        accountant.DefaultRequestHeaders.Add("X-Scolia-Verrou", Uri.EscapeDataString(key));
        var (writeStatus, _) = await accountant.Post("/api/paiements", new { }).Fail();
        Assert.Equal(HttpStatusCode.Conflict, writeStatus);
        accountant.DefaultRequestHeaders.Remove("X-Scolia-Verrou");
        Assert.Equal(HttpStatusCode.NoContent, (await accountant.DeleteAsync($"/api/direct/verrous?cle={Uri.EscapeDataString(key)}")).StatusCode);
        await accountant.DeleteAsync("/api/direct/presence");
        var retained = await admin.GetAsync("/api/direct/etat").Ok();
        Assert.Single(retained.GetProperty("locks").EnumerateArray(), l => l.GetProperty("key").GetString() == key);
    }

    [Fact]
    public void Aggregated_or_mixed_live_events_do_not_expose_confidential_summary()
    {
        var teaching = new Scolia.Infrastructure.Live.LiveEvent("donnees", 1, "bureau", "PC", "Auteur",
            "Remise de cotes", ["RemiseCotes"], DateTime.UtcNow);
        var promoter = Scolia.Api.Endpoints.LiveEndpoints.ForRestricted(teaching, teaching: false)!;
        Assert.Null(promoter.Summary);
        Assert.Empty(promoter.Topics);
        var mixed = Scolia.Api.Endpoints.LiveEndpoints.ForRestricted(teaching with
        {
            Summary = "Remise de cotes et opérations confidentielles", Topics = ["RemiseCotes", "Recu"]
        })!;
        Assert.Null(mixed.Summary);
        Assert.Empty(mixed.Topics);
    }

    [Fact]
    public async Task Active_stream_closes_when_the_account_is_disabled()
    {
        var admin = As(await app.InstalledAdmin(), "bureau-admin", "Secrétariat");
        var account = await admin.Post("/api/utilisateurs", new
        {
            userName = "controle", displayName = "Compte limité", role = "Promoteur", password = "Provisoire1",
        }).Ok();
        var userId = account.GetProperty("id").GetString();
        var limited = As(await app.FirstLogin("controle", "Provisoire1", "Personnel2026!"), "poste-controle", "Poste");
        using var response = await limited.GetAsync("/api/direct", HttpCompletionOption.ResponseHeadersRead);
        using var stream = new StreamReader(await response.Content.ReadAsStreamAsync());
        await NextEvent(stream, "etat");

        await admin.Put($"/api/utilisateurs/{userId}", new { displayName = "Compte limité", role = "Promoteur", isActive = false }).Ok();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        while (await stream.ReadLineAsync(timeout.Token) is { } line)
            Assert.False(line.StartsWith("event: donnees", StringComparison.Ordinal));
        Assert.Equal(HttpStatusCode.Unauthorized, (await limited.GetAsync("/api/direct/etat")).StatusCode);
    }

    [Fact]
    public async Task A_write_replayed_with_the_same_key_is_applied_only_once()
    {
        var admin = As(await app.InstalledAdmin(), "poste-telephone", "Téléphone");
        var key = Guid.NewGuid().ToString("N");

        using var first = new HttpRequestMessage(HttpMethod.Post, "/api/etablissement/promotions") { Content = System.Net.Http.Json.JsonContent.Create(Promotion("REJ1"), options: Http.Json) };
        first.Headers.Add("Idempotency-Key", key);
        var created = await admin.SendAsync(first);
        Assert.True(created.IsSuccessStatusCode);
        var id = JsonDocument.Parse(await created.Content.ReadAsStringAsync()).RootElement.GetProperty("id").GetString();

        // Le téléphone n'a pas reçu la réponse (coupure) : il renvoie la même opération au retour du réseau.
        using var again = new HttpRequestMessage(HttpMethod.Post, "/api/etablissement/promotions") { Content = System.Net.Http.Json.JsonContent.Create(Promotion("REJ1"), options: Http.Json) };
        again.Headers.Add("Idempotency-Key", key);
        var replayed = await admin.SendAsync(again);
        Assert.True(replayed.IsSuccessStatusCode);
        Assert.True(replayed.Headers.Contains("Idempotent-Replayed"));
        Assert.Equal(id, JsonDocument.Parse(await replayed.Content.ReadAsStringAsync()).RootElement.GetProperty("id").GetString());

        var promotions = await admin.GetAsync("/api/etablissement/promotions").Ok();
        Assert.Single(promotions.EnumerateArray(), p => p.GetProperty("code").GetString() == "REJ1");
    }
}
