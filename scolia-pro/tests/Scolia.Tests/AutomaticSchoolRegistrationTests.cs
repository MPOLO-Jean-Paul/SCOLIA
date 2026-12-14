using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Scolia.Api.Security;
using Scolia.Infrastructure.Backup;

namespace Scolia.Tests;

public sealed class AutomaticSchoolRegistrationTests
{
    [Fact]
    public async Task Configurer_met_en_file_sans_appel_reseau_et_chiffre_la_cle_de_reprise()
    {
        using var test = new RegistrationCase();
        using var service = test.Service();
        await service.QueueAutomaticRegistrationAsync(test.Identity);
        Assert.Empty(test.Owner.Requests);
        Assert.True(service.Current.RegistrationPending);
        Assert.False(service.Current.ReadOnly);
        var local = File.ReadAllText(Path.Combine(test.Directory, "proprietaire-licence.sec"));
        Assert.DoesNotContain(test.Identity.Name, local, StringComparison.Ordinal);
        await service.RefreshAsync();
        Assert.True(service.Current.Managed);
        Assert.False(service.Current.RegistrationPending);
        Assert.Equal(test.Owner.SchoolId.ToString("D"), service.Current.SchoolId);
        Assert.False(service.Current.ReadOnly);
        Assert.False(service.Current.BillingEnabled);
        var registration = Assert.Single(test.Owner.Requests, item => item.Path.EndsWith("/register", StringComparison.Ordinal));
        Assert.DoesNotContain(registration.Body.GetProperty("registration_key").GetString()!, local, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Une_invitation_manuelle_remplace_la_file_automatique_et_survit_au_redemarrage()
    {
        using var test = new RegistrationCase();
        using (var service = test.Service())
        {
            await service.QueueAutomaticRegistrationAsync(test.Identity);
            Assert.True(service.Current.RegistrationPending);
            await service.EnrollAsync(test.Identity.Name, "invitation-fictive-longue-de-32-caracteres", true, CancellationToken.None);
            Assert.True(service.Current.Managed);
            Assert.False(service.Current.RegistrationPending);
            Assert.Equal(test.Owner.SchoolId.ToString("D"), service.Current.SchoolId);
        }
        using var restarted = test.Service();
        await restarted.RefreshAsync();
        Assert.True(restarted.Current.Managed);
        var registration = Assert.Single(test.Owner.Requests, item => item.Path.EndsWith("/register", StringComparison.Ordinal));
        Assert.Equal("invitation-fictive-longue-de-32-caracteres", registration.Body.GetProperty("invite_code").GetString());
        Assert.False(registration.Body.TryGetProperty("registration_key", out _));
        using var saved = JsonDocument.Parse(test.Protector.CreateProtector("SCOLIA.Pro.OwnerLicensing.v1")
            .Unprotect(File.ReadAllBytes(Path.Combine(test.Directory, "proprietaire-licence.sec"))));
        Assert.Equal(JsonValueKind.Null, saved.RootElement.GetProperty("pendingRegistration").ValueKind);
    }

    [Fact]
    public async Task Une_reponse_perdue_puis_un_redemarrage_reprennent_la_meme_identite()
    {
        using var test = new RegistrationCase();
        test.Owner.LoseFirstResponse = true;
        using (var first = test.Service())
        {
            await first.QueueAutomaticRegistrationAsync(test.Identity);
            await first.RefreshAsync();
            Assert.True(first.Current.RegistrationPending);
            Assert.False(first.Current.ReadOnly);
        }
        test.Time.Now = test.Time.Now.AddSeconds(20);
        using (var restarted = test.Service())
        {
            Assert.True(restarted.Current.RegistrationPending);
            await restarted.RefreshAsync();
            Assert.True(restarted.Current.Managed);
        }
        var requests = test.Owner.Requests.Where(item => item.Path.EndsWith("/register", StringComparison.Ordinal)).ToList();
        Assert.Equal(2, requests.Count);
        Assert.Equal(requests[0].Body.GetProperty("registration_key").GetString(), requests[1].Body.GetProperty("registration_key").GetString());
        Assert.Equal(requests[0].Body.GetProperty("installation_id").GetString(), requests[1].Body.GetProperty("installation_id").GetString());
        Assert.Single(test.Owner.RegisteredKeys);
    }

    [Fact]
    public async Task Le_delai_demande_par_la_console_est_conserve_apres_redemarrage()
    {
        using var test = new RegistrationCase();
        test.Owner.RejectWithQuota = true;
        using (var first = test.Service())
        {
            await first.QueueAutomaticRegistrationAsync(test.Identity);
            await first.RefreshAsync();
        }
        using (var restarted = test.Service())
        {
            await restarted.RefreshAsync();
            Assert.Single(test.Owner.Requests);
            Assert.True(restarted.Current.RegistrationPending);
            test.Time.Now = test.Time.Now.AddHours(1).AddSeconds(1);
            test.Owner.RejectWithQuota = false;
            await restarted.RefreshAsync();
            Assert.True(restarted.Current.Managed);
        }
    }

    [Fact]
    public async Task Les_versions_des_postes_lies_sont_dedupliquees_sans_identite_de_compte()
    {
        using var test = new RegistrationCase();
        using var service = test.Service();
        await service.QueueAutomaticRegistrationAsync(test.Identity);
        var id = Guid.NewGuid().ToString("N");
        await service.RecordClientInstallationAsync(id, "Téléphone fictif", "1.3.21", "Android");
        await service.RecordClientInstallationAsync(id, "Téléphone fictif", "1.3.21", "Android");
        await service.RefreshAsync();
        var client = Assert.Single(test.Owner.Requests, item => item.Body.TryGetProperty("device_role", out var role) && role.GetString() == "client");
        Assert.Equal("1.3.21", client.Body.GetProperty("app_version").GetString());
        Assert.Equal(id, client.Body.GetProperty("installation_id").GetString());
        var serialized = JsonSerializer.Serialize(test.Owner.Requests.Select(item => item.Body));
        foreach (var field in new[] { "password", "userName", "students", "users" })
            Assert.DoesNotContain("\"" + field + "\"", serialized, StringComparison.Ordinal);
        await service.RecordClientInstallationAsync(Guid.NewGuid().ToString("N"), "Ancien poste", null, null);
        await service.RefreshAsync();
        var older = Assert.Single(test.Owner.Requests, item => item.Body.TryGetProperty("server_device_name", out var name) && name.GetString() == "Ancien poste");
        Assert.Equal(JsonValueKind.Null, older.Body.GetProperty("app_version").ValueKind);
    }

    [Theory]
    [InlineData("Testing", false)]
    [InlineData("Production", true)]
    public async Task Le_registre_automatique_n_envoie_pas_les_installations_fictives_des_tests(string environment, bool expected)
    {
        using var test = new RegistrationCase();
        using var service = new SchoolLicenseService(Options.Create(new ScoliaStorageOptions { DataDirectory = test.Directory }),
            test.Protector, new ConfigurationBuilder().Build(), NullLogger<SchoolLicenseService>.Instance,
            environment: new TestEnvironment(environment), registrationTimeProvider: test.Time)
            { OwnerHandler = test.Owner };
        await service.QueueAutomaticRegistrationAsync(test.Identity);
        Assert.Equal(expected, service.Current.RegistrationPending);
        Assert.Empty(test.Owner.Requests);
    }

    private sealed class RegistrationCase : IDisposable
    {
        public string Directory { get; } = System.IO.Directory.CreateTempSubdirectory("scolia-registration-tests-").FullName;
        public IDataProtectionProvider Protector { get; } = new EphemeralDataProtectionProvider();
        public MutableTime Time { get; } = new();
        public FakeOwner Owner { get; } = new();
        public SchoolLicenseService.AutomaticSchoolIdentity Identity { get; } = new(Guid.NewGuid(),
            "École fictive de test", "TEST-243", Country: "Pays fictif", Email: "ecole@example.org");
        public SchoolLicenseService Service() => new(Options.Create(new ScoliaStorageOptions { DataDirectory = Directory }),
            Protector, new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            { ["Scolia:Licence:AutomaticRegistration"] = "true", ["Scolia:Licence:ServiceUrl"] = "https://owner.example.org/" }).Build(),
            NullLogger<SchoolLicenseService>.Instance, registrationTimeProvider: Time) { OwnerHandler = Owner };
        public void Dispose() { Owner.Dispose(); System.IO.Directory.Delete(Directory, true); }
    }

    private sealed class MutableTime : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class TestEnvironment(string name) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = name;
        public string ApplicationName { get; set; } = "Scolia.Tests";
        public string ContentRootPath { get; set; } = Path.GetTempPath();
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }

    private sealed class FakeOwner : HttpMessageHandler
    {
        public Guid SchoolId { get; } = Guid.NewGuid();
        public bool LoseFirstResponse { get; set; }
        public bool RejectWithQuota { get; set; }
        public List<(string Path, JsonElement Body)> Requests { get; } = [];
        public HashSet<string> RegisteredKeys { get; } = [];
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = await request.Content!.ReadFromJsonAsync<JsonElement>(cancellationToken);
            var path = request.RequestUri!.AbsolutePath;
            Requests.Add((path, body));
            if (path.EndsWith("/register", StringComparison.Ordinal))
            {
                if (RejectWithQuota)
                {
                    var limited = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
                    limited.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromHours(1));
                    return limited;
                }
                var key = body.TryGetProperty("registration_key", out var registrationKey)
                    ? registrationKey.GetString()! : "jeton-fictif-de-32-caracteres-pour-invitation";
                RegisteredKeys.Add(key);
                if (LoseFirstResponse) { LoseFirstResponse = false; throw new HttpRequestException("Réponse fictive perdue après inscription."); }
                return new HttpResponseMessage(HttpStatusCode.Created)
                { Content = JsonContent.Create(new { school_id = SchoolId, school_token = key }) };
            }
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(new
            { license_status = "free", access_mode = "full", @readonly = false, billing_enabled = false }) };
        }
    }
}
