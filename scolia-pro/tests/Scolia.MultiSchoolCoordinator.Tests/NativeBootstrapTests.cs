extern alias dedicated;
extern alias relay;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using Scolia.Application.Dtos;
using Scolia.MultiSchoolCoordinator;
using DedicatedServer = dedicated::Scolia.DedicatedHost.DedicatedServer;
using RemoteLink = dedicated::Scolia.Transport.RemoteLink;
using RelayApplication = relay::Scolia.Relay.RelayApplication;

namespace Scolia.MultiSchoolCoordinator.Tests;

/// <summary>Two independent real native APIs, synthetic data only; network is loopback and never commercial.</summary>
public sealed class NativeBootstrapTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "scolia-bootstrap-native-" + Guid.NewGuid().ToString("N"));

    public NativeBootstrapTests()
    {
        Directory.CreateDirectory(root);
        if (OperatingSystem.IsLinux()) File.SetUnixFileMode(root, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }

    private SchoolRegistry Registry()
    {
        var registry = new SchoolRegistry(Path.Combine(root, "control"), Path.Combine(root, "tenants"));
        registry.Initialize();
        return registry;
    }

    private static SetupRequest School(string label, string password) => new(
        "École synthétique " + label, label, null, "Lubumbashi", null, "CDF", "FC", "2026-2027", 9, 10,
        "secretariat", "Responsable fictif " + label, password, false, LastOnTimeDay: 5);

    [Fact]
    public async Task Two_new_schools_get_native_guids_and_independent_exact_school_apis()
    {
        if (!OperatingSystem.IsLinux()) return;
        var registry = Registry();
        var bootstrap = new NewSchoolBootstrap(registry);
        var a = await bootstrap.PrepareAsync(School("MODELE-A", "Recette_A2026!"), "Africa/Lubumbashi");
        var b = await bootstrap.PrepareAsync(School("MODELE-B", "Recette_B2026!"), "Africa/Lubumbashi");
        Assert.NotEqual(a.SchoolId, b.SchoolId);
        Assert.NotEqual(a.DataDirectory, b.DataDirectory);
        Assert.NotEqual(a.LoopbackPort, b.LoopbackPort);
        Assert.True(a.DatabasePrepared);
        Assert.True(b.DatabasePrepared);
        Assert.False(a.MayStart);
        Assert.False(b.MayStart);
        Assert.Equal(2, Registry().Health().PreparedDatabases);
        Assert.Equal(0, Registry().Health().ActiveCentralAuthorities);
        Assert.Throws<InvalidOperationException>(() => registry.RequireWriterAuthorization(a.SchoolId));
        Assert.Throws<InvalidOperationException>(() => registry.RequireWriterAuthorization(b.SchoolId));
        // Test only: the existing DedicatedServer explicitly restricts automaticRegistration=false
        // to local loopback relay URLs. This test creates no license, no internet relay,
        // no real account and does not alter the coordinator authorization state.
        await using var relayServer = RelayApplication.Build(["--urls", "http://127.0.0.1:0"]);
        await relayServer.StartAsync();
        var relayAddress = relayServer.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
        var relayUri = new UriBuilder(relayAddress) { Scheme = "ws" }.Uri.ToString();
        MakeTestLink(a, relayUri);
        MakeTestLink(b, relayUri);
        // A mismatched school cannot activate even the synthetic instance.
        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
        {
            await using var denied = await DedicatedServer.StartAsync(a.DataDirectory, a.LoopbackPort, b.SchoolId,
                a.PrivateLinkPath, automaticRegistration: false);
        });
        await using var serverA = await DedicatedServer.StartAsync(a.DataDirectory, a.LoopbackPort, a.SchoolId,
            a.PrivateLinkPath, automaticRegistration: false);
        await using var serverB = await DedicatedServer.StartAsync(b.DataDirectory, b.LoopbackPort, b.SchoolId,
            b.PrivateLinkPath, automaticRegistration: false);
        for (var i = 0; i < 50 && (!serverA.Connected || !serverB.Connected); i++) await Task.Delay(100);
        Assert.True(serverA.Connected);
        Assert.True(serverB.Connected);
        using var apiA = Client(a);
        using var apiB = Client(b);
        Assert.Equal(HttpStatusCode.OK, (await apiA.GetAsync("/api/sante")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await apiB.GetAsync("/api/sante")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await apiA.GetAsync("/api/session")).StatusCode);
        // Same login string, different passwords. Each school has a separate user store.
        Assert.False((await apiA.PostAsJsonAsync("/api/session", new { userName = "secretariat", password = "Recette_B2026!" })).IsSuccessStatusCode);
        Assert.False((await apiB.PostAsJsonAsync("/api/session", new { userName = "secretariat", password = "Recette_A2026!" })).IsSuccessStatusCode);
        Assert.True((await apiA.PostAsJsonAsync("/api/session", new { userName = "secretariat", password = "Recette_A2026!" })).IsSuccessStatusCode);
        Assert.True((await apiB.PostAsJsonAsync("/api/session", new { userName = "secretariat", password = "Recette_B2026!" })).IsSuccessStatusCode);
        using var sessionA = JsonDocument.Parse(await apiA.GetStringAsync("/api/session"));
        using var sessionB = JsonDocument.Parse(await apiB.GetStringAsync("/api/session"));
        Assert.Equal(a.SchoolId, sessionA.RootElement.GetProperty("schoolId").GetGuid());
        Assert.Equal(b.SchoolId, sessionB.RootElement.GetProperty("schoolId").GetGuid());
        Assert.Equal(0, Registry().Health().ActiveCentralAuthorities);
    }

    [Fact]
    public async Task Bootstrap_refuses_demo_or_recovery_without_preparing_school()
    {
        if (!OperatingSystem.IsLinux()) return;
        var registry = Registry();
        var bootstrap = new NewSchoolBootstrap(registry);
        var setup = School("MODELE-C", "Recette_C2026!");
        await Assert.ThrowsAsync<ArgumentException>(() => bootstrap.PrepareAsync(setup with { RecoveryMode = true }, "Africa/Lubumbashi"));
        await Assert.ThrowsAsync<ArgumentException>(() => bootstrap.PrepareAsync(setup with { LoadDemoData = true }, "Africa/Lubumbashi"));
        Assert.Equal(0, registry.Health().Schools);
        Assert.Empty(Directory.EnumerateFileSystemEntries(Path.Combine(root, "tenants")));
    }

    private static void MakeTestLink(SchoolPlan plan, string relay)
    {
        var link = RemoteLink.Create(relay);
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None };
        if (OperatingSystem.IsLinux()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        using var file = new FileStream(plan.PrivateLinkPath, options);
        JsonSerializer.Serialize(file, link);
    }

    private static HttpClient Client(SchoolPlan plan)
    {
        var handler = new HttpClientHandler { AllowAutoRedirect = false, UseProxy = false, UseCookies = true };
        var http = new HttpClient(handler) { BaseAddress = new Uri($"http://127.0.0.1:{plan.LoopbackPort}") };
        http.DefaultRequestHeaders.Add("X-Scolia", "1");
        return http;
    }

    public void Dispose()
    {
        if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
    }
}
