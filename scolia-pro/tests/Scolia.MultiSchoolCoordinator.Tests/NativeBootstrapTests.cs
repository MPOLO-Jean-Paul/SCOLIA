extern alias dedicated;
extern alias relay;
extern alias bureau;
using System.Net;
using System.Net.Http.Json;
using System.Net.Http.Headers;
using Scolia.MultiSchoolGateway;
using bureau::Scolia.Bureau.Api;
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
        a = registry.Accept(a.SchoolId, registry.IssueInvitation(a.SchoolId));
        b = registry.Accept(b.SchoolId, registry.IssueInvitation(b.SchoolId));
        Assert.NotNull(a.LoginCode);
        Assert.NotNull(b.LoginCode);
        Assert.NotEqual(a.LoginCode, b.LoginCode);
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
        DedicatedServer? serverB = await DedicatedServer.StartAsync(b.DataDirectory, b.LoopbackPort, b.SchoolId,
            b.PrivateLinkPath, automaticRegistration: false);
        try
        {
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

        var teacherA = await MakeTeacher(apiA, a, "Modele_A2026!");
        var teacherB = await MakeTeacher(apiB, b, "Modele_B2026!");
        Assert.Equal(teacherA.Login, teacherB.Login);
        using var gatewayAuth = new GatewayAuth([
            new(a.LoginCode!, a.SchoolId, new Uri($"http://127.0.0.1:{a.LoopbackPort}/")),
            new(b.LoginCode!, b.SchoolId, new Uri($"http://127.0.0.1:{b.LoopbackPort}/"))
        ]);
        await using var gateway = RecipeGateway.Build(gatewayAuth);
        await gateway.StartAsync();
        var origin = new Uri(gateway.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single() + "/");
        await using var nativeA = NativeMultiSchoolSignInClient.CreateRecipe(origin);
        await using var nativeB = NativeMultiSchoolSignInClient.CreateRecipe(origin);
        Assert.Equal(CentralSchoolConnectionState.LoginRequired,
            await nativeA.SignInAsync(a.LoginCode!, teacherA.Login, "Modele_B2026!"));
        Assert.Equal(CentralSchoolConnectionState.Connected,
            await nativeA.SignInAsync(a.LoginCode!, teacherA.Login, "Modele_A2026!"));
        Assert.Equal(CentralSchoolConnectionState.Connected,
            await nativeB.SignInAsync(b.LoginCode!, teacherB.Login, "Modele_B2026!"));
        Assert.Equal(a.SchoolId, nativeA.Identity!.SchoolId);
        Assert.Equal(b.SchoolId, nativeB.Identity!.SchoolId);
        Assert.Equal("Enseignant", nativeA.Identity!.Role);
        Assert.Equal(teacherA.Id, nativeA.Identity!.AccountId);
        Assert.Equal(teacherB.Id, nativeB.Identity!.AccountId);
        Assert.False(nativeA.Identity!.MustChangePassword);

        // Reconnection revalidates the same tenant/account; unavailable never yields a positive auth.
        await serverB.DisposeAsync();
        serverB = null;
        Assert.Equal(CentralSchoolConnectionState.Unavailable, await nativeB.VerifyAsync());
        Assert.Equal(CentralSchoolConnectionState.Connected, await nativeA.VerifyAsync());
        serverB = await DedicatedServer.StartAsync(b.DataDirectory, b.LoopbackPort, b.SchoolId,
            b.PrivateLinkPath, automaticRegistration: false);
        Assert.Equal(CentralSchoolConnectionState.Connected, await nativeB.VerifyAsync());
        Assert.Equal(b.SchoolId, nativeB.Identity!.SchoolId);

        using var gatewayHttp = new HttpClient { BaseAddress = origin };
        using var invalid = await gatewayHttp.PostAsJsonAsync("/v1/session/login", new
        { schoolCode = "00000000000000000000", userName = teacherA.Login, password = "Modele_A2026!" });
        Assert.Equal(HttpStatusCode.Unauthorized, invalid.StatusCode);
        using var wrong = await gatewayHttp.PostAsJsonAsync("/v1/session/login", new
        { schoolCode = a.LoginCode, userName = teacherA.Login, password = "Modele_B2026!" });
        Assert.Equal(HttpStatusCode.Unauthorized, wrong.StatusCode);
        Assert.Equal(await invalid.Content.ReadAsStringAsync(), await wrong.Content.ReadAsStringAsync());
        using var rawLogin = await gatewayHttp.PostAsJsonAsync("/v1/session/login", new
        { schoolCode = a.LoginCode, userName = teacherA.Login, password = "Modele_A2026!" });
        Assert.True(rawLogin.IsSuccessStatusCode);
        using var raw = JsonDocument.Parse(await rawLogin.Content.ReadAsStringAsync());
        var token = raw.RootElement.GetProperty("token").GetString()!;
        gatewayHttp.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        Assert.Equal(HttpStatusCode.NotFound, (await gatewayHttp.GetAsync("/api/apprenants")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await gatewayHttp.GetAsync("/v1/session?schoolCode=" + b.LoginCode)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await gatewayHttp.PostAsync("/v1/session/logout", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await gatewayHttp.GetAsync("/v1/session")).StatusCode);

        await nativeA.SignOutAsync();
        Assert.False(nativeA.HasSession);
        Assert.Equal(CentralSchoolConnectionState.LoginRequired, await nativeA.VerifyAsync());
        Assert.True((await apiB.PostAsJsonAsync("/api/session", new { userName = "secretariat", password = "Recette_B2026!" })).IsSuccessStatusCode);
        Assert.True((await apiB.PutAsJsonAsync($"/api/comptes-enseignants/{teacherB.Id}", new { isActive = false, juryAccess = false })).IsSuccessStatusCode);
        Assert.Equal(CentralSchoolConnectionState.LoginRequired, await nativeB.VerifyAsync());
        Assert.False(nativeB.HasSession);
        Assert.Equal(CentralSchoolConnectionState.LoginRequired,
            await nativeB.SignInAsync(b.LoginCode!, teacherB.Login, "Modele_B2026!"));
        Assert.Equal(CentralSchoolConnectionState.Connected,
            await nativeA.SignInAsync(a.LoginCode!, teacherA.Login, "Modele_A2026!"));
        Assert.Equal(a.SchoolId, nativeA.Identity!.SchoolId);
        }
        finally
        {
            if (serverB is not null) await serverB.DisposeAsync();
        }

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

    private static async Task<(string Login, Guid Id)> MakeTeacher(HttpClient administrator, SchoolPlan plan, string newPassword)
    {
        using var response = await administrator.PostAsJsonAsync("/api/comptes-enseignants/nouvel-enseignant", new
        {
            lastName = "SYNTHESE", middleName = "TEST", firstName = "MODELE", gender = "M", phone = "0810000000",
            email = (string?)null, createAccount = true, juryAccess = false
        });
        Assert.True(response.IsSuccessStatusCode);
        using var data = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var account = data.RootElement.GetProperty("account");
        var login = account.GetProperty("userName").GetString()!;
        var provisional = account.GetProperty("provisionalCode").GetString()!;
        var id = account.GetProperty("userId").GetGuid();
        using var teacher = Client(plan);
        Assert.True((await teacher.PostAsJsonAsync("/api/session", new { userName = login, password = provisional })).IsSuccessStatusCode);
        Assert.True((await teacher.PostAsJsonAsync("/api/session/mot-de-passe", new { currentPassword = provisional, newPassword })).IsSuccessStatusCode);
        return (login, id);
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
