using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using Scolia.Bureau.ViewModels;
using Scolia.Bureau.Api;
using Scolia.Bureau.Infrastructure;

namespace Scolia.Bureau.Tests;

public sealed class PairingTransitionTests
{
    [Theory]
    [InlineData(401)]
    [InlineData(403)]
    [InlineData(429)]
    public async Task Une_invitation_refusee_ne_change_jamais_la_connexion(int status)
    {
        var switched = false;
        var error = await Assert.ThrowsAsync<ApiException>(() =>
            PairingFlow.ValidateBeforeSwitchAsync(
                () => Task.FromException<ScoliaClient.PairedDevice>(new ApiException("Invitation refusée", status)),
                linked => { switched = true; return Task.FromResult(linked.SchoolName); }));
        Assert.Equal(status, error.Status);
        Assert.False(switched);
    }

    [Fact]
    public async Task La_connexion_change_une_seule_fois_apres_acceptation_du_ticket()
    {
        var grant = new ScoliaClient.PairedDevice(Guid.NewGuid(), "secret-fictif", DateTime.MaxValue, "École de test");
        var accepted = false;
        var switches = 0;
        var result = await PairingFlow.ValidateBeforeSwitchAsync(
            () => { accepted = true; return Task.FromResult(grant); },
            linked => { Assert.True(accepted); Assert.Same(grant, linked); switches++; return Task.FromResult(linked.SchoolName); });
        Assert.Equal("École de test", result);
        Assert.Equal(1, switches);
    }
    [Theory]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.Forbidden)]
    public async Task Le_parcours_QR_refuse_conserve_session_et_configuration(HttpStatusCode status)
    {
        var directory = Path.Combine(Path.GetTempPath(), "scolia-pairing-flow-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        using var scope = ConnectionStore.UseIsolatedFile(Path.Combine(directory, "connexion.json"));
        try
        {
            var current = new Uri("http://192.168.10.10:5080/");
            var target = new Uri("http://192.168.20.20:5080/");
            var config = new ConnectionSettings(ConnectionSettings.Remote, current.ToString(), School: "École actuelle");
            Assert.True(ConnectionStore.TrySave(config));
            using var api = new ScoliaClient(current);
            var shell = new ShellViewModel(api, new Preferences());
            var session = new SessionDto(Guid.NewGuid(), "test", "Compte de test", "Secretariat", "Secrétariat",
                [], false, "École actuelle", "TEST", "2026-2027", "FC", "243");
            var field = typeof(ShellViewModel).GetField("session", BindingFlags.NonPublic | BindingFlags.Instance)!;
            field.SetValue(shell, session);
            var attempted = 0;
            var qr = new PairingCode("École cible", "Poste", [target], AccessTicket: new string('A', 48)).Text();

            var result = await PairingFlow.JoinAsync(shell, qr, null, address =>
            {
                Assert.Equal(target, address);
                var client = new ScoliaClient(address);
                var http = typeof(ScoliaClient).GetField("http", BindingFlags.NonPublic | BindingFlags.Instance)!;
                ((HttpClient)http.GetValue(client)!).Dispose();
                http.SetValue(client, new HttpClient(new PairingHandler(status, () => attempted++)) { BaseAddress = address });
                return client;
            });

            Assert.Contains("connexion actuelle est conservée", result);
            Assert.Equal(1, attempted);
            Assert.Same(session, field.GetValue(shell));
            Assert.Equal(current, api.Server);
            Assert.Equal(config, ConnectionStore.Load());
            Assert.False(shell.DevicePairingSucceeded);
        }
        finally { Directory.Delete(directory, recursive: true); }
    }


    [Fact]
    public async Task Une_liaison_internet_non_memorisable_ne_ferme_pas_la_session()
    {
        var directory = Path.Combine(Path.GetTempPath(), "scolia-internet-flow-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var blockedPath = Path.Combine(directory, "connexion.json");
        Directory.CreateDirectory(blockedPath);
        using var scope = ConnectionStore.UseIsolatedFile(blockedPath);
        try
        {
            var current = new Uri("http://192.168.10.10:5080/");
            using var api = new ScoliaClient(current);
            var shell = new ShellViewModel(api, new Preferences());
            var session = new SessionDto(Guid.NewGuid(), "test", "Compte de test", "Secretariat", "Secrétariat",
                [], false, "École actuelle", "TEST", "2026-2027", "FC", "243");
            var field = typeof(ShellViewModel).GetField("session", BindingFlags.NonPublic | BindingFlags.Instance)!;
            field.SetValue(shell, session);
            var link = Scolia.Transport.RemoteLink.Parse(Scolia.Transport.RemoteLink.Create("wss://relay.example/").Invitation());

            await Assert.ThrowsAsync<IOException>(() => shell.JoinInternetAsync(link, "École cible"));
            Assert.Same(session, field.GetValue(shell));
            Assert.Equal(current, api.Server);
            Assert.True(Directory.Exists(blockedPath));
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    private sealed class PairingHandler(HttpStatusCode refusal, Action attempted) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path == "/api/jumelage/accepter")
            {
                attempted();
                return Task.FromResult(new HttpResponseMessage(refusal)
                    { Content = JsonContent.Create(new { title = "Invitation refusée" }) });
            }
            if (path == "/api/installation")
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                    { Content = JsonContent.Create(new SetupStatusDto(true, "École cible")) });
            Assert.Equal("/api/sante", path);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                { Content = JsonContent.Create(new { statut = "ok" }) });
        }
    }
}
