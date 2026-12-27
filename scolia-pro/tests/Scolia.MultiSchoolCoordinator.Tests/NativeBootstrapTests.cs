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
using Microsoft.Data.Sqlite;
using Scolia.Application.Dtos;
using Scolia.Application.Services;
using Scolia.Application.Abstractions;
using Scolia.Api;
using Scolia.Domain.Common;
using Scolia.Domain.School;
using Scolia.Domain.Security;
using Scolia.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using System.Security.Cryptography;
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
        Assert.Equal(new[] { 1, 6, 3 }, ReadMutations(a).Select(x => x.Kind));
        Assert.Equal(new[] { 1, 6, 3 }, ReadMutations(b).Select(x => x.Kind));
        Assert.All(ReadMutations(a), row => Assert.Equal(a.SchoolId, row.School));
        Assert.All(ReadMutations(b), row => Assert.Equal(b.SchoolId, row.School));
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

        var promotionA = await MakePromotion(apiA, "SYN-A");
        var promotionB = await MakePromotion(apiB, "SYN-B");
        var teacherA = await MakeTeacher(apiA, a, "Modele_A2026!");
        var teacherB = await MakeTeacher(apiB, b, "Modele_B2026!");
        Assert.Equal(teacherA.Login, teacherB.Login);
        Assert.Equal(new[] { 3, 4 }, ReadMutations(a).Where(x => x.Subject == teacherA.Id).Select(x => x.Kind));
        Assert.Equal(new[] { 3, 4 }, ReadMutations(b).Where(x => x.Subject == teacherB.Id).Select(x => x.Kind));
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

        // Actual read and write through the gateway's fixed business routes, from the native contract.
        await using var secretaryA = NativeMultiSchoolSignInClient.CreateRecipe(origin);
        await using var secretaryB = NativeMultiSchoolSignInClient.CreateRecipe(origin);
        Assert.Equal(CentralSchoolConnectionState.Connected,
            await secretaryA.SignInAsync(a.LoginCode!, "secretariat", "Recette_A2026!"));
        Assert.Equal(CentralSchoolConnectionState.Connected,
            await secretaryB.SignInAsync(b.LoginCode!, "secretariat", "Recette_B2026!"));
        var catalogA = await secretaryA.ReadPromotionsAsync();
        var catalogB = await secretaryB.ReadPromotionsAsync();
        Assert.True(catalogA.Confirmed);
        Assert.True(catalogB.Confirmed);
        Assert.Contains("SYN-A", catalogA.Json!);
        Assert.DoesNotContain("SYN-B", catalogA.Json!);
        Assert.Contains("SYN-B", catalogB.Json!);
        Assert.DoesNotContain("SYN-A", catalogB.Json!);
        Assert.Equal(403, (await nativeA.ReadFirstLearnersAsync()).Status);
        Assert.True((await nativeA.ReadOwnCoursesAsync()).Confirmed);
        var operation = Guid.NewGuid();
        var identityA = Learner("RECETTE-A", promotionA);
        var identityB = Learner("RECETTE-B", promotionB);
        Assert.Equal(403, (await nativeA.RegisterLearnerAsync(identityA, Guid.NewGuid())).Status);
        var createdA = await secretaryA.RegisterLearnerAsync(identityA, operation);
        var createdB = await secretaryB.RegisterLearnerAsync(identityB, operation);
        Assert.True(createdA.Confirmed, $"A status {createdA.Status}");
        Assert.True(createdB.Confirmed, $"B status {createdB.Status}");
        Assert.Contains("RECETTE-A", createdA.Json!);
        Assert.Contains("RECETTE-B", createdB.Json!);
        var replay = await secretaryA.RegisterLearnerAsync(identityA, operation);
        Assert.True(replay.Confirmed);
        Assert.True(replay.Replayed);
        using var first = JsonDocument.Parse(createdA.Json!);
        using var replayed = JsonDocument.Parse(replay.Json!);
        Assert.Equal(first.RootElement.GetProperty("id").GetGuid(), replayed.RootElement.GetProperty("id").GetGuid());
        var conflict = await secretaryA.RegisterLearnerAsync(identityA with { Identity = identityA.Identity with { FirstName = "AUTRE" } }, operation);
        Assert.Equal(409, conflict.Status);
        Assert.False((await secretaryA.RegisterLearnerAsync(identityA with { PromotionId = promotionB }, Guid.NewGuid())).Confirmed);
        var listA = await secretaryA.ReadFirstLearnersAsync();
        var listB = await secretaryB.ReadFirstLearnersAsync();
        Assert.True(listA.Confirmed);
        Assert.True(listB.Confirmed);
        Assert.Contains("RECETTE-A", listA.Json!);
        Assert.DoesNotContain("RECETTE-B", listA.Json!);
        Assert.Contains("RECETTE-B", listB.Json!);
        Assert.DoesNotContain("RECETTE-A", listB.Json!);
        using var pageA = JsonDocument.Parse(listA.Json!);
        using var pageB = JsonDocument.Parse(listB.Json!);
        Assert.Single(pageA.RootElement.GetProperty("items").EnumerateArray());
        Assert.Single(pageB.RootElement.GetProperty("items").EnumerateArray());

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
        Assert.Equal(new[] { 3, 4, 4 }, ReadMutations(b).Where(x => x.Subject == teacherB.Id).Select(x => x.Kind));
        Assert.Equal(new[] { 3, 4 }, ReadMutations(a).Where(x => x.Subject == teacherA.Id).Select(x => x.Kind));
        Assert.False(nativeB.HasSession);
        Assert.Equal(401, (await nativeB.ReadOwnCoursesAsync()).Status);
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

    [Fact]
    public async Task Authorized_recipe_account_import_is_atomic_and_native_login_is_revoked_after_rotation()
    {
        if (!OperatingSystem.IsLinux()) return;
        var registry = Registry();
        var bootstrap = new NewSchoolBootstrap(registry);
        var a = await bootstrap.PrepareAsync(School("TRANSFER-A", "Recette_A2026!"), "Africa/Lubumbashi");
        var b = await bootstrap.PrepareAsync(School("TRANSFER-B", "Recette_B2026!"), "Africa/Lubumbashi");
        a = registry.Accept(a.SchoolId, registry.IssueInvitation(a.SchoolId));
        b = registry.Accept(b.SchoolId, registry.IssueInvitation(b.SchoolId));
        using var sourceA = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var sourceB = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var destinationA = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        using var destinationB = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        var installationA = Guid.NewGuid();
        var installationB = Guid.NewGuid();
        var accountA = Guid.NewGuid();
        var accountB = Guid.NewGuid();
        var verifierA = new PasswordService().Hash("Recette_CompteA2026!");
        var verifierB = new PasswordService().Hash("Recette_CompteB2026!");
        var firstA = MakeTransfer(a.SchoolId, installationA, accountA, 1, true, verifierA, sourceA, destinationA);
        var firstB = MakeTransfer(b.SchoolId, installationB, accountB, 1, true, verifierB, sourceB, destinationB);
        // Real central account transaction includes receipt. A forced receipt failure rolls both back.
        await using (var host = await OpenImportRecipe(a))
        {
            using (var s = host.Services.CreateScope())
                await s.ServiceProvider.GetRequiredService<ScoliaDbContext>().Database.ExecuteSqlRawAsync("""
                    CREATE TRIGGER fail_applied_account BEFORE INSERT ON CentralAppliedAccounts
                    BEGIN SELECT RAISE(ABORT,'panne synthétique'); END;
                    """);
            await Assert.ThrowsAsync<DbUpdateException>(() => Apply(host.Services, firstA, destinationA));
            using (var s = host.Services.CreateScope())
            {
                var db = s.ServiceProvider.GetRequiredService<ScoliaDbContext>();
                Assert.False(await db.Users.AnyAsync(x => x.Id == accountA));
                Assert.Empty(await db.CentralAppliedAccounts.ToListAsync());
                await db.Database.ExecuteSqlRawAsync("DROP TRIGGER fail_applied_account");
            }
            Assert.Equal(CentralAccountApplyResult.Applied, await Apply(host.Services, firstA, destinationA));
            Assert.Equal(CentralAccountApplyResult.Duplicate, await Apply(host.Services, firstA, destinationA));
        }
        await using (var host = await OpenImportRecipe(b))
        {
            await Assert.ThrowsAsync<ForbiddenException>(() => Apply(host.Services, firstA, destinationA));
            Assert.Equal(CentralAccountApplyResult.Applied, await Apply(host.Services, firstB, destinationB));
        }
        // No source account server is started. Both synthetic central instances are still prohibited by the
        // production registry writer gate; the explicitly loopback-only DedicatedServer test mode is used.
        await using var relayServer = RelayApplication.Build(["--urls", "http://127.0.0.1:0"]);
        await relayServer.StartAsync();
        var relayAddress = relayServer.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
        var relayUri = new UriBuilder(relayAddress) { Scheme = "ws" }.Uri.ToString();
        MakeTestLink(a, relayUri);
        MakeTestLink(b, relayUri);
        await using var serverA = await DedicatedServer.StartAsync(a.DataDirectory, a.LoopbackPort, a.SchoolId, a.PrivateLinkPath, automaticRegistration: false);
        DedicatedServer? serverB = await DedicatedServer.StartAsync(b.DataDirectory, b.LoopbackPort, b.SchoolId, b.PrivateLinkPath, automaticRegistration: false);
        try
        {
            using var auth = new GatewayAuth([
                new(a.LoginCode!, a.SchoolId, new Uri($"http://127.0.0.1:{a.LoopbackPort}/")),
                new(b.LoginCode!, b.SchoolId, new Uri($"http://127.0.0.1:{b.LoopbackPort}/"))
            ]);
            await using var gateway = RecipeGateway.Build(auth);
            await gateway.StartAsync();
            var origin = new Uri(gateway.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single() + "/");
            await using var nativeA = NativeMultiSchoolSignInClient.CreateRecipe(origin);
            await using var nativeB = NativeMultiSchoolSignInClient.CreateRecipe(origin);
            Assert.Equal(CentralSchoolConnectionState.LoginRequired,
                await nativeA.SignInAsync(a.LoginCode!, "caisse.recette", "Recette_CompteB2026!"));
            Assert.Equal(CentralSchoolConnectionState.Connected,
                await nativeA.SignInAsync(a.LoginCode!, "caisse.recette", "Recette_CompteA2026!"));
            Assert.Equal(CentralSchoolConnectionState.Connected,
                await nativeB.SignInAsync(b.LoginCode!, "caisse.recette", "Recette_CompteB2026!"));
            Assert.Equal(accountA, nativeA.Identity!.AccountId);
            Assert.Equal(accountB, nativeB.Identity!.AccountId);
            Assert.Equal("Comptabilite", nativeA.Identity.Role);
            await serverB.DisposeAsync();
            serverB = null;
            var revokedB = MakeTransfer(b.SchoolId, installationB, accountB, 2, false, verifierB, sourceB, destinationB);
            await using (var host = await OpenImportRecipe(b))
            {
                Assert.Equal(CentralAccountApplyResult.Applied, await Apply(host.Services, revokedB, destinationB));
                Assert.Equal(CentralAccountApplyResult.Duplicate, await Apply(host.Services, revokedB, destinationB));
                var stale = MakeTransfer(b.SchoolId, installationB, accountB, 1, true, verifierB, sourceB, destinationB);
                await Assert.ThrowsAsync<ConflictException>(() => Apply(host.Services, stale, destinationB));
            }
            serverB = await DedicatedServer.StartAsync(b.DataDirectory, b.LoopbackPort, b.SchoolId, b.PrivateLinkPath, automaticRegistration: false);
            Assert.Equal(CentralSchoolConnectionState.LoginRequired, await nativeB.VerifyAsync());
            Assert.Equal(CentralSchoolConnectionState.LoginRequired,
                await nativeB.SignInAsync(b.LoginCode!, "caisse.recette", "Recette_CompteB2026!"));
            Assert.Equal(CentralSchoolConnectionState.Connected, await nativeA.VerifyAsync());
            Assert.Equal(0, Registry().Health().ActiveCentralAuthorities);
        }
        finally { if (serverB is not null) await serverB.DisposeAsync(); }
    }

    [Fact]
    public async Task Real_offline_setup_import_keeps_school_calendar_sections_cycles_and_first_secretary_ids()
    {
        if (!OperatingSystem.IsLinux()) return;
        var sourceRegistry = new SchoolRegistry(Path.Combine(root, "source-control"), Path.Combine(root, "source-tenants"));
        sourceRegistry.Initialize();
        var sourceBootstrap = new NewSchoolBootstrap(sourceRegistry);
        var sourceA = await sourceBootstrap.PrepareAsync(School("OFFLINE-A", "Recette_OfflineA2026!") with { InitialItmSections = true }, "Africa/Lubumbashi");
        var sourceB = await sourceBootstrap.PrepareAsync(School("OFFLINE-B", "Recette_OfflineB2026!") with
        {
            InstitutionType = InstitutionProfiles.ComplexeScolaire,
            InitialSchoolCycles = new[] { "Primaire", "Secondaire" }
        }, "Africa/Lubumbashi");
        using var sourceKeyA = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var sourceKeyB = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var destA = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        using var destB = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        var packetA = await ReadInitialPacket(sourceA, sourceKeyA, destA);
        var packetB = await ReadInitialPacket(sourceB, sourceKeyB, destB);
        await using (var failureHost = await OpenImportRecipe(Path.Combine(root, "failure-initial-transfer")))
        {
            using (var s = failureHost.Services.CreateScope())
                await s.ServiceProvider.GetRequiredService<ScoliaDbContext>().Database.ExecuteSqlRawAsync("""
                    CREATE TRIGGER fail_initial_receipt BEFORE INSERT ON CentralInitialSchoolReceipts
                    BEGIN SELECT RAISE(ABORT,'panne synthétique'); END;
                    """);
            using (var s = failureHost.Services.CreateScope())
            {
                var setup = s.ServiceProvider.GetRequiredService<SetupService>();
                await Assert.ThrowsAsync<DbUpdateException>(() => setup.InitializeTransferredRecipeAsync(packetA.Packet,
                    packetA.Envelope, packetA.Scope, packetA.SourcePublic, packetA.ManifestDigest, destA));
            }
            using (var s = failureHost.Services.CreateScope())
            {
                var db = s.ServiceProvider.GetRequiredService<ScoliaDbContext>();
                Assert.Empty(await db.Schools.ToListAsync());
                Assert.Empty(await db.AcademicYears.ToListAsync());
                Assert.Empty(await db.Users.ToListAsync());
                Assert.Empty(await db.CentralInitialSchoolReceipts.ToListAsync());
            }
        }
        var central = Registry();
        var destination = new NewSchoolBootstrap(central);
        // A different tenant scope prevents staging before any volume is created.
        await Assert.ThrowsAsync<InvalidOperationException>(() => destination.PrepareTransferredRecipeAsync(packetA.Packet,
            packetA.Envelope, packetB.Scope, packetA.SourcePublic, packetA.ManifestDigest, destA, "Africa/Lubumbashi"));
        Assert.Equal(0, central.Health().Schools);
        var a = await destination.PrepareTransferredRecipeAsync(packetA.Packet, packetA.Envelope, packetA.Scope,
            packetA.SourcePublic, packetA.ManifestDigest, destA, "Africa/Lubumbashi");
        var b = await destination.PrepareTransferredRecipeAsync(packetB.Packet, packetB.Envelope, packetB.Scope,
            packetB.SourcePublic, packetB.ManifestDigest, destB, "Africa/Lubumbashi");
        Assert.Equal(sourceA.SchoolId, a.SchoolId);
        Assert.Equal(sourceB.SchoolId, b.SchoolId);
        Assert.NotEqual(sourceA.DataDirectory, a.DataDirectory);
        Assert.NotEqual(sourceB.DataDirectory, b.DataDirectory);
        Assert.Equal(SchoolOrigin.OfflineCreated, a.Origin);
        Assert.Equal(AuthorityStatus.ExternalPhone, a.Authority);
        Assert.Equal(AuthorityStatus.ExternalPhone, b.Authority);
        Assert.False(a.MayStart);
        Assert.Throws<InvalidOperationException>(() => central.RequireWriterAuthorization(a.SchoolId));
        var replay = await destination.PrepareTransferredRecipeAsync(packetA.Packet, packetA.Envelope, packetA.Scope,
            packetA.SourcePublic, packetA.ManifestDigest, destA, "Africa/Lubumbashi");
        Assert.Equal(a.DataDirectory, replay.DataDirectory);
        Assert.Equal(2, central.Health().Schools);
        await VerifyInitialIdentity(a, packetA.Packet.Manifest);
        await VerifyInitialIdentity(b, packetB.Packet.Manifest);
        // Source was never started as a listening server. Only the two synthetic destinations now
        // run via the explicitly loopback-only test mode; production is still blocked by registry.
        a = central.Accept(a.SchoolId, central.IssueInvitation(a.SchoolId));
        b = central.Accept(b.SchoolId, central.IssueInvitation(b.SchoolId));
        await using var relayServer = RelayApplication.Build(["--urls", "http://127.0.0.1:0"]);
        await relayServer.StartAsync();
        var relayAddress = relayServer.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
        var relayUri = new UriBuilder(relayAddress) { Scheme = "ws" }.Uri.ToString();
        MakeTestLink(a, relayUri);
        MakeTestLink(b, relayUri);
        await using var serverA = await DedicatedServer.StartAsync(a.DataDirectory, a.LoopbackPort, a.SchoolId, a.PrivateLinkPath, automaticRegistration: false);
        await using var serverB = await DedicatedServer.StartAsync(b.DataDirectory, b.LoopbackPort, b.SchoolId, b.PrivateLinkPath, automaticRegistration: false);
        using var auth = new GatewayAuth([
            new(a.LoginCode!, a.SchoolId, new Uri($"http://127.0.0.1:{a.LoopbackPort}/")),
            new(b.LoginCode!, b.SchoolId, new Uri($"http://127.0.0.1:{b.LoopbackPort}/"))
        ]);
        await using var gateway = RecipeGateway.Build(auth);
        await gateway.StartAsync();
        var origin = new Uri(gateway.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single() + "/");
        await using var nativeA = NativeMultiSchoolSignInClient.CreateRecipe(origin);
        await using var nativeB = NativeMultiSchoolSignInClient.CreateRecipe(origin);
        Assert.Equal(CentralSchoolConnectionState.LoginRequired,
            await nativeA.SignInAsync(a.LoginCode!, "secretariat", "Recette_OfflineB2026!"));
        Assert.Equal(CentralSchoolConnectionState.Connected,
            await nativeA.SignInAsync(a.LoginCode!, "secretariat", "Recette_OfflineA2026!"));
        Assert.Equal(CentralSchoolConnectionState.Connected,
            await nativeB.SignInAsync(b.LoginCode!, "secretariat", "Recette_OfflineB2026!"));
        Assert.Equal(packetA.Packet.Manifest.Secretary.AccountId, nativeA.Identity!.AccountId);
        Assert.Equal(packetB.Packet.Manifest.Secretary.AccountId, nativeB.Identity!.AccountId);
        Assert.Equal(0, central.Health().ActiveCentralAuthorities);
    }

    private sealed record TestInitialTransfer(SignedInitialSchoolTransfer Packet, CredentialTransferEnvelope Envelope,
        CredentialTransferScope Scope, byte[] SourcePublic, string ManifestDigest);

    private static async Task<TestInitialTransfer> ReadInitialPacket(SchoolPlan plan, ECDsa sourceKey, ECDiffieHellman destination)
    {
        await using var host = await OpenImportRecipe(plan);
        using var scope = host.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ScoliaDbContext>();
        var school = await db.Schools.AsNoTracking().SingleAsync();
        var year = await db.AcademicYears.AsNoTracking().Include(x => x.Periods).SingleAsync();
        var secretary = await db.Users.AsNoTracking().SingleAsync();
        Assert.Empty(await db.Students.ToListAsync());
        Assert.Empty(await db.Promotions.ToListAsync());
        Assert.Empty(await db.Receipts.ToListAsync());
        var periods = year.Periods.OrderBy(x => x.Order).Select(x => new InitialPeriodIdentity(x.Id, x.Order, x.Month, x.CalendarYear, x.DueDate)).ToArray();
        var sections = await db.Sections.AsNoTracking().OrderBy(x => x.Code).Select(x => new InitialSectionIdentity(x.Id, x.Code, x.Name)).ToArrayAsync();
        var cycleRows = await db.SchoolCycles.AsNoTracking().ToListAsync();
        var policies = await db.SchoolCycleFeePolicies.AsNoTracking().ToListAsync();
        var cycles = cycleRows.Select(x => new InitialCycleIdentity(x.Id, policies.Single(y => y.SchoolCycleId == x.Id).Id, x.Kind.ToString())).ToArray();
        var now = DateTimeOffset.UtcNow;
        var manifest = new InitialSchoolTransferManifest(school.Id, Guid.NewGuid(), 1, Guid.NewGuid(), year.Id,
            new BootstrapSchoolProfile(school.Name, school.ShortName, school.InstitutionType, school.Governance.ToString(),
                school.CurrencyCode, school.CurrencySymbol, year.Label, periods[0].Month, periods.Length, 5),
            new BootstrapAccount(secretary.Id, secretary.UserName, secretary.DisplayName, secretary.Role.ToString(),
                secretary.IsActive, secretary.MustChangePassword, secretary.Version + 1), periods, sections, cycles, now.AddMinutes(9),
            school.Motto, school.City, school.Phone);
        var packet = InitialSchoolTransferProtocol.Sign(manifest, sourceKey);
        var credentialScope = new CredentialTransferScope(school.Id, manifest.InstallationId, 1, secretary.Id,
            manifest.Secretary.CredentialRevision, manifest.OperationId, now.AddMinutes(9),
            CentralCredentialEnvelope.PublicKeyId(destination.ExportSubjectPublicKeyInfo()));
        return new(packet, CentralCredentialEnvelope.Seal(credentialScope, secretary.PasswordHash, sourceKey,
            destination.ExportSubjectPublicKeyInfo(), now), credentialScope, sourceKey.ExportSubjectPublicKeyInfo(),
            Convert.ToHexString(SHA256.HashData(InitialSchoolTransferProtocol.Canonical(manifest))));
    }

    private static async Task VerifyInitialIdentity(SchoolPlan plan, InitialSchoolTransferManifest manifest)
    {
        await using var host = await OpenImportRecipe(plan);
        using var scope = host.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ScoliaDbContext>();
        var school = await db.Schools.AsNoTracking().SingleAsync();
        var year = await db.AcademicYears.AsNoTracking().Include(x => x.Periods).SingleAsync();
        Assert.Equal(manifest.SchoolId, school.Id);
        Assert.Equal(manifest.AcademicYearId, year.Id);
        Assert.Equal(manifest.Periods.Select(x => x.Id), year.Periods.OrderBy(x => x.Order).Select(x => x.Id));
        Assert.Equal(manifest.Sections.Select(x => x.Id).Order(), (await db.Sections.Select(x => x.Id).ToArrayAsync()).Order());
        Assert.Equal(manifest.Cycles.Select(x => x.Id).Order(), (await db.SchoolCycles.Select(x => x.Id).ToArrayAsync()).Order());
        Assert.Equal(manifest.Cycles.Select(x => x.FeePolicyId).Order(), (await db.SchoolCycleFeePolicies.Select(x => x.Id).ToArrayAsync()).Order());
        Assert.Equal(manifest.Secretary.AccountId, (await db.Users.SingleAsync()).Id);
        Assert.Equal(manifest.OperationId, (await db.CentralInitialSchoolReceipts.SingleAsync()).OperationId);
    }

    private sealed record TestTransfer(SignedBootstrapOperation Packet, CredentialTransferEnvelope Envelope, ApprovedAccountTransfer Approval);

    private static TestTransfer MakeTransfer(Guid school, Guid installation, Guid account, long revision, bool active, string verifier,
        ECDsa source, ECDiffieHellman destination)
    {
        var now = DateTimeOffset.UtcNow;
        var operation = new BootstrapOperation(school, installation, 1, Guid.NewGuid(), revision + 1, now,
            revision == 1 ? BootstrapOperationKind.AccountCreated : BootstrapOperationKind.AccountChanged, Account:
            new BootstrapAccount(account, "caisse.recette", "Compte de caisse synthétique", "Comptabilite", active, false, revision));
        var scope = new CredentialTransferScope(school, installation, 1, account, revision, operation.OperationId,
            now.AddMinutes(9), CentralCredentialEnvelope.PublicKeyId(destination.ExportSubjectPublicKeyInfo()));
        return new TestTransfer(CentralBootstrapProtocol.Sign(operation, source),
            CentralCredentialEnvelope.Seal(scope, verifier, source, destination.ExportSubjectPublicKeyInfo(), now),
            new ApprovedAccountTransfer(scope, source.ExportSubjectPublicKeyInfo(), Role.Comptabilite, now.AddMinutes(9)));
    }

    private static Task<Microsoft.AspNetCore.Builder.WebApplication> OpenImportRecipe(SchoolPlan plan) => OpenImportRecipe(plan.DataDirectory);

    private static async Task<Microsoft.AspNetCore.Builder.WebApplication> OpenImportRecipe(string directory) =>
        await ScoliaHost.CreateAsync([
            "--Scolia:Stockage:DataDirectory", directory, "--Scolia:Reseau:ServeurDedie", "true",
            "--Scolia:Reseau:Port", "5080", "--Scolia:Reseau:AccesReseauLocal", "false", "--Scolia:Reseau:Https:Actif", "false",
            "--Scolia:Licence:AutomaticRegistration", "false", "--Scolia:Licence:ServiceUrl", "",
            "--Scolia:Central:Origin", "", "--Scolia:Central:CaptureBootstrapOutbox", "false",
            "--Scolia:OuvrirNavigateur", "false", "--Scolia:Icone", "false", "--urls", "http://127.0.0.1:5080"
        ]) ?? throw new InvalidOperationException("Hôte de recette absent.");

    private static async Task<CentralAccountApplyResult> Apply(IServiceProvider services, TestTransfer transfer, ECDiffieHellman destination)
    {
        using var scope = services.CreateScope();
        var sp = scope.ServiceProvider;
        var recipe = new CentralAccountApplyRecipe(sp.GetRequiredService<ScoliaDbContext>(), sp.GetRequiredService<IWriteGate>(),
            sp.GetRequiredService<IAuditLog>(), sp.GetRequiredService<IClock>());
        return await recipe.ApplyAsync(transfer.Packet, transfer.Envelope, transfer.Approval, destination);
    }

    private sealed record Mutation(long Sequence, Guid Operation, Guid School, Guid Subject, long Revision, int Kind);

    private static IReadOnlyList<Mutation> ReadMutations(SchoolPlan plan)
    {
        using var db = new SqliteConnection(new SqliteConnectionStringBuilder
        { DataSource = Path.Combine(plan.DataDirectory, "scolia.db"), Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString());
        db.Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT Sequence,OperationId,SchoolId,SubjectId,Revision,Kind FROM CentralBootstrapOutbox ORDER BY Sequence";
        using var reader = cmd.ExecuteReader();
        var result = new List<Mutation>();
        while (reader.Read())
            result.Add(new Mutation(reader.GetInt64(0), Guid.Parse(reader.GetString(1)), Guid.Parse(reader.GetString(2)),
                Guid.Parse(reader.GetString(3)), reader.GetInt64(4), reader.GetInt32(5)));
        Assert.Equal(result.Count, result.Select(x => x.Operation).Distinct().Count());
        Assert.Equal(Enumerable.Range(1, result.Count).Select(x => (long)x), result.Select(x => x.Sequence));
        return result;
    }

    private static CentralSchoolStudentRegistration Learner(string lastName, Guid promotion) => new(
        new CentralSchoolStudentIdentity(lastName, "FICTIF", "DEMO", "F", new DateOnly(2007, 3, 14), "Lubumbashi",
            "Parent fictif", "0810000000"), promotion);

    private static async Task<Guid> MakePromotion(HttpClient administrator, string code)
    {
        using var response = await administrator.PostAsJsonAsync("/api/etablissement/promotions", new
        {
            code, name = "Promotion de recette " + code, level = 1, isActive = true, monthlyFee = 50000m,
            oneTimeFees = Array.Empty<object>()
        });
        Assert.True(response.IsSuccessStatusCode);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return document.RootElement.GetProperty("id").GetGuid();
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
