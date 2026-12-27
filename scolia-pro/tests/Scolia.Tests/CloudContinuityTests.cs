using System.Buffers.Text;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Scolia.Api.Cloud;
using Scolia.Api.Security;
using Scolia.Domain.Cloud;
using Scolia.Domain.Common;

namespace Scolia.Tests;

/// <summary>
/// Continuité en ligne de bout en bout, avec une fausse console JP-Services en mémoire :
/// activation, copie chiffrée par l'école puis récupérée, opérations déposées pendant une coupure
/// appliquées une seule fois au nom de leur auteur, et opérations frauduleuses refusées.
/// </summary>
public sealed class CloudContinuityTests : IDisposable
{
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);
    private readonly ScoliaApp app = new();

    public CloudContinuityTests() => app.Settings["Scolia:Licence:ServiceUrl"] = "https://console.example.org/";

    public void Dispose() => app.Dispose();

    /// <summary>Console JP-Services simulée : mêmes routes et mêmes contrôles d'empreinte que le Worker.</summary>
    private sealed class FakeConsole : HttpMessageHandler
    {
        public string SchoolToken { get; private set; } = Convert.ToHexString(RandomNumberGenerator.GetBytes(24));
        public Guid SchoolId { get; set; } = Guid.NewGuid();
        public bool Recovered { get; private set; }
        public bool SupportsRecoveryBoundary { get; set; }
        public string DepositToken { get; } = Convert.ToHexString(RandomNumberGenerator.GetBytes(24));
        public string? KeyFingerprint { get; private set; }
        public bool Enabled { get; private set; }
        /// <summary>Case « Activer la sauvegarde en ligne pour cette école » de la console.</summary>
        public bool CloudRequested { get; set; }
        public List<(Guid Id, byte[] Bytes, string Sha, string Key, long At)> Backups { get; } = [];
        public List<(string OpId, string Payload)> Mailbox { get; } = [];
        public Dictionary<string, string> Outcomes { get; } = [];
        public bool MirrorPaired { get; private set; }
        public bool DropNextMirrorAck { get; set; }
        public List<(string FrameId, string StreamId, long Revision, string Payload, string Sha)> Mirrors { get; } = [];


        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var path = request.RequestUri!.AbsolutePath;
            var auth = request.Headers.Authorization?.Parameter;
            static HttpResponseMessage Json(object body, HttpStatusCode status = HttpStatusCode.OK) =>
                new(status) { Content = JsonContent.Create(body) };
            if (path == "/api/v1/register")
            {
                var input = await request.Content!.ReadFromJsonAsync<JsonElement>(ct);
                if (input.TryGetProperty("recover_only", out var recover) && recover.GetBoolean())
                {
                    Recovered = true;
                    SchoolToken = Convert.ToHexString(RandomNumberGenerator.GetBytes(24));
                    Enabled = false;
                }
                return Json(new { school_id = SchoolId.ToString(), school_token = SchoolToken, recovered = Recovered }, HttpStatusCode.Created);
            }
            if (auth != SchoolToken) return Json(new { error = "jeton" }, HttpStatusCode.Unauthorized);
            if (path == "/api/v1/heartbeat")
                return Json(new
                {
                    license_status = "free", access_mode = "full", @readonly = false, billing_enabled = false, days_remaining = (int?)null,
                    expires_at = (long?)null, issued_at = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), reason = "facturation_desactivee",
                    offline_grace_seconds = 0, next_check_seconds = 900, cloud_requested = CloudRequested,
                });
            if (path == "/api/v1/server/cloud/enable")
            {
                var body = await request.Content!.ReadFromJsonAsync<JsonElement>(ct);
                Enabled = body.GetProperty("enabled").GetBoolean();
                if (!Enabled) return Json(new { enabled = false });
                KeyFingerprint = body.GetProperty("key_fingerprint").GetString();
                return Json(new { enabled = true, deposit_token = DepositToken }, HttpStatusCode.Created);
            }
            if (path == "/api/v1/server/cloud/mirror/pair" && request.Method == HttpMethod.Post)
            {
                var body = await request.Content!.ReadFromJsonAsync<JsonElement>(ct);
                if (!Enabled || body.GetProperty("consent_confirmed").ValueKind != JsonValueKind.True ||
                    body.GetProperty("key_fingerprint").GetString() != KeyFingerprint)
                    return Json(new { error = "non autorise" }, HttpStatusCode.Conflict);
                MirrorPaired = true;
                return Json(new { paired = true, cloud_authoritative = false });
            }
            if (path == "/api/v1/server/cloud/mirror/frames")
            {
                if (!MirrorPaired) return Json(new { error = "non jumele" }, HttpStatusCode.Conflict);
                if (request.Method == HttpMethod.Get)
                {
                    var after = long.Parse(System.Web.HttpUtility.ParseQueryString(request.RequestUri.Query)["after"] ?? "0",
                        System.Globalization.CultureInfo.InvariantCulture);
                    return Json(new { frames = Mirrors.Select((m, i) => new {
                        seq = i + 1, frame_id = m.FrameId, stream_id = m.StreamId,
                        revision = m.Revision, ciphertext = m.Payload, cipher_sha256 = m.Sha,
                    }).Where(m => m.seq > after).Take(20) });
                }
                if (request.Method == HttpMethod.Post)
                {
                    var frame = await request.Content!.ReadFromJsonAsync<JsonElement>(ct);
                    var id = frame.GetProperty("frame_id").GetString()!;
                    var stream = frame.GetProperty("stream_id").GetString()!;
                    var revision = frame.GetProperty("revision").GetInt64();
                    var payload = frame.GetProperty("ciphertext").GetString()!;
                    var sha = frame.GetProperty("cipher_sha256").GetString()!;
                    var bytes = Base64Url.DecodeFromChars(payload);
                    if (Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant() != sha)
                        return Json(new { error = "hachage incorrect" }, HttpStatusCode.UnprocessableEntity);
                    var found = Mirrors.FirstOrDefault(m => m.FrameId == id ||
                        (m.StreamId == stream && m.Revision == revision));
                    if (found.FrameId is not null && (found.Payload != payload ||
                        found.Sha != sha || found.StreamId != stream || found.Revision != revision))
                        return Json(new { error = "conflit" }, HttpStatusCode.Conflict);
                    if (found.FrameId is null) Mirrors.Add((id, stream, revision, payload, sha));
                    if (DropNextMirrorAck)
                    {
                        DropNextMirrorAck = false;
                        throw new HttpRequestException("Simulation : coupure après insertion D1");
                    }
                    return Json(new { stored = true, duplicate = found.FrameId is not null },
                        found.FrameId is null ? HttpStatusCode.Created : HttpStatusCode.OK);
                }
            }
            if (request.Method == HttpMethod.Put && path == "/api/v1/server/cloud/backups")
            {
                var bytes = await request.Content!.ReadAsByteArrayAsync(ct);
                var query = System.Web.HttpUtility.ParseQueryString(request.RequestUri.Query);
                var sha = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
                if (sha != query["sha256"]) return Json(new { error = "altéré" }, HttpStatusCode.UnprocessableEntity);
                var id = Guid.NewGuid();
                Backups.Add((id, bytes, sha, query["key"]!, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()));
                return Json(new { id, size_bytes = bytes.Length }, HttpStatusCode.Created);
            }
            if (request.Method == HttpMethod.Get && path == "/api/v1/server/cloud/backups")
                return Json(new { backups = Backups.Select(b => new { id = b.Id, size_bytes = b.Bytes.Length, sha256 = b.Sha, key_fingerprint = b.Key, created_at = b.At }) });
            if (request.Method == HttpMethod.Get && path.StartsWith("/api/v1/server/cloud/backups/", StringComparison.Ordinal))
            {
                var backup = Backups.Single(b => b.Id == Guid.Parse(path[(path.LastIndexOf('/') + 1)..]));
                var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(backup.Bytes) };
                response.Headers.Add("X-Scolia-Sha256", backup.Sha);
                response.Headers.Add("X-Scolia-Key", backup.Key);
                return response;
            }
            if (path == "/api/v1/server/cloud/mailbox")
            {
                if (SupportsRecoveryBoundary)
                    return Json(new { operations = Array.Empty<object>(), recovery_cutoff = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), review_pending = Mailbox.Count });
                return Json(new { operations = Mailbox.Select((m, i) => new { op_id = m.OpId, device_hash = "x", sequence = i, payload = m.Payload, created_at = i }) });
            }
            if (path == "/api/v1/server/cloud/mailbox/ack")
            {
                var body = await request.Content!.ReadFromJsonAsync<JsonElement>(ct);
                foreach (var item in body.GetProperty("outcomes").EnumerateArray())
                {
                    var opId = item.GetProperty("op_id").GetString()!;
                    Outcomes[opId] = item.GetProperty("outcome").GetString()!;
                    Mailbox.RemoveAll(m => m.OpId == opId);
                }
                return Json(new { acknowledged = Outcomes.Count });
            }
            return Json(new { error = "inconnu" }, HttpStatusCode.NotFound);
        }
    }

    private async Task<(HttpClient Admin, FakeConsole Console)> ConnectedAsync()
    {
        var admin = await app.InstalledAdmin();
        var console = new FakeConsole();
        var license = app.Services.GetRequiredService<SchoolLicenseService>();
        license.OwnerHandler = console;
        app.Services.GetRequiredService<CloudDispatcher>().HandlerFactory = () => app.Server.CreateHandler();
        await license.EnrollAsync("ITM Cœur de Dieu", "invitation-jp-services-2026-test", true, CancellationToken.None);
        return (admin, console);
    }

    private static object Staff(string lastName) => new
    {
        lastName, middleName = "", firstName = "Paul", gender = "M", function = "Enseignant", phone = "0812345678", email = (string?)null,
        hireDate = new DateOnly(2020, 1, 1), exitDate = (DateOnly?)null, baseSalary = 300000m, isActive = true,
    };

    [Fact]
    public async Task Online_backup_is_encrypted_by_the_school_and_recoverable_with_the_recovery_code()
    {
        var (admin, console) = await ConnectedAsync();
        var (refused, _) = await admin.Post("/api/nuage/activation", new { enabled = true, confirm = false }).Fail();
        Assert.Equal(HttpStatusCode.BadRequest, refused);
        var status = await admin.Post("/api/nuage/activation", new { enabled = true, confirm = true }).Ok();
        Assert.True(status.GetProperty("enabled").GetBoolean());
        Assert.False(status.GetProperty("recoveryConfirmed").GetBoolean());

        var code = (await admin.GetAsync("/api/nuage/code-secours").Ok()).GetProperty("code").GetString()!;
        var key = CloudSeal.ParseRecoveryCode(code);
        Assert.Equal(console.KeyFingerprint, CloudSeal.Fingerprint(key));
        await admin.Post("/api/nuage/code-secours/confirmation", new { }).Ok();

        await admin.Post("/api/personnel", Staff("MUKENDI")).Ok();
        status = await admin.Post("/api/nuage/sauvegarder", new { }).Ok();
        Assert.NotEqual(JsonValueKind.Null, status.GetProperty("lastBackupAt").ValueKind);
        var sent = Assert.Single(console.Backups);

        // Ce que reçoit la console est illisible sans la clé de l'école ; avec le code de secours, c'est la base.
        Assert.DoesNotContain("SQLite format 3", Encoding.ASCII.GetString(sent.Bytes), StringComparison.Ordinal);
        Assert.Throws<DomainException>(() => CloudSeal.Open(sent.Bytes, CloudSeal.NewKey(), CloudSeal.BackupContext));
        var database = CloudSeal.Decompress(CloudSeal.Open(sent.Bytes, key, CloudSeal.BackupContext), 1L << 30);
        Assert.StartsWith("SQLite format 3", Encoding.ASCII.GetString(database, 0, 15), StringComparison.Ordinal);

        // Récupération : copie vérifiée rangée parmi les sauvegardes locales, jamais restaurée d'office.
        var listed = await admin.GetAsync("/api/nuage/sauvegardes").Ok();
        Assert.True(listed[0].GetProperty("sameKey").GetBoolean());
        var (wrongCode, _) = await admin.Post($"/api/nuage/sauvegardes/{sent.Id}/recuperer", new { recoveryCode = "ABCD-EFGH" }).Fail();
        Assert.Equal(HttpStatusCode.BadRequest, wrongCode);
        var recovered = await admin.Post($"/api/nuage/sauvegardes/{sent.Id}/recuperer", new { recoveryCode = code }).Ok();
        var name = recovered.GetProperty("name").GetString()!;
        Assert.Contains("enligne", name, StringComparison.Ordinal);
        Assert.Contains((await admin.GetAsync("/api/sauvegardes").Ok()).EnumerateArray(), b => b.GetProperty("name").GetString() == name);

        // Arrêt : plus rien n'est envoyé.
        await admin.Post("/api/nuage/activation", new { enabled = false, confirm = true }).Ok();
        Assert.False(console.Enabled);
        var (stopped, _) = await admin.Post("/api/nuage/sauvegarder", new { }).Fail();
        Assert.Equal(HttpStatusCode.BadRequest, stopped);
    }

    [Fact]
    public async Task A_new_server_recovers_a_verified_school_after_total_loss_without_the_old_device()
    {
        var console = new FakeConsole();
        string code, oldToken;
        Guid backupId;
        Dictionary<string, (long Count, string Digest)> expected;
        string sourceSchool;
        using (var source = new ScoliaApp())
        {
            source.Settings["Scolia:Licence:ServiceUrl"] = "https://console.example.org/";
            using var admin = source.Client();
            await admin.Post("/api/installation", new
            {
                schoolName = "Institut de test", shortName = "IT", city = "Kinshasa", currencyCode = "CDF", currencySymbol = "FC",
                yearLabel = $"{DateTime.Now.Year - 2}-{DateTime.Now.Year - 1}", startMonth = 9, monthCount = 10,
                adminUserName = "admin", adminDisplayName = "Administrateur", adminPassword = "Scolia2026!",
                loadDemoData = true,
            }).Ok();
            var license = source.Services.GetRequiredService<SchoolLicenseService>();
            license.OwnerHandler = console;
            await license.EnrollAsync("Institut de test", "invitation-jp-services-source", true, CancellationToken.None);
            await admin.Post("/api/deliberation/codes/attribution", new { }).Ok();
            await admin.Post("/api/nuage/activation", new { enabled = true, confirm = true }).Ok();
            code = (await admin.GetAsync("/api/nuage/code-secours").Ok()).GetProperty("code").GetString()!;
            await admin.Post("/api/nuage/code-secours/confirmation", new { }).Ok();
            await admin.Post("/api/nuage/sauvegarder", new { }).Ok();
            backupId = Assert.Single(console.Backups).Id;
            oldToken = console.SchoolToken;
            (sourceSchool, expected) = await RecoveryCountsAsync(source.DataDirectory);
            Assert.All(expected.Values, record => Assert.True(record.Count > 0));
        }
        // Le premier serveur et son répertoire sont maintenant détruits par le fixture.
        using var replacement = new ScoliaApp();
        replacement.Settings["Scolia:Licence:ServiceUrl"] = "https://console.example.org/";
        replacement.Settings["Scolia:Licence:AutomaticRegistration"] = "true";
        var client = replacement.Client();
        var replacementLicense = replacement.Services.GetRequiredService<SchoolLicenseService>();
        replacementLicense.OwnerHandler = console;
        await client.Post("/api/installation", new
        {
            schoolName = "Institut de test", shortName = "IT", city = "Kinshasa", currencyCode = "CDF", currencySymbol = "FC",
            yearLabel = Http.Year(DateOnly.FromDateTime(DateTime.Now)), startMonth = 9, monthCount = 10,
            adminUserName = "admin", adminDisplayName = "Administrateur de reprise", adminPassword = "RepriseTest2026!",
            loadDemoData = false, recoveryMode = true,
        }).Ok();
        Assert.True(replacementLicense.RecoveryPending);
        await replacementLicense.RefreshAsync();
        Assert.False(replacementLicense.IsRegistered); // Aucune nouvelle école créée.
        Assert.False(console.Recovered);
        var (blocked, _) = await client.Post("/api/personnel", Staff("TEST")).Fail();
        Assert.Equal(HttpStatusCode.Locked, blocked);
        await replacementLicense.EnrollAsync("Institut de test", "invitation-reprise-ecole-test", true, CancellationToken.None);
        Assert.True(console.Recovered);
        Assert.NotEqual(oldToken, console.SchoolToken);
        Assert.True(replacementLicense.RecoveryPending);
        Assert.False((await client.GetAsync("/api/nuage/sauvegardes").Ok())[0].GetProperty("sameKey").GetBoolean());

        // Une copie provisoire ne peut pas remplacer les bonnes archives.
        await client.Post("/api/nuage/activation", new { enabled = true, confirm = true }).Fail();
        await client.Post("/api/nuage/sauvegarder", new { }).Fail();
        await client.Post($"/api/nuage/sauvegardes/{backupId}/recuperer", new { recoveryCode = CloudSeal.RecoveryCode(CloudSeal.NewKey()) }).Fail();

        // L'altération du chiffrement elle-même échoue même avec nouvelle empreinte de transport.
        var original = console.Backups.Single();
        var damaged = original.Bytes.ToArray();
        damaged[^1] ^= 1;
        console.Backups[0] = (original.Id, damaged, Convert.ToHexString(SHA256.HashData(damaged)).ToLowerInvariant(), original.Key, original.At);
        await client.Post($"/api/nuage/sauvegardes/{backupId}/recuperer", new { recoveryCode = code }).Fail();
        console.Backups[0] = original;
        // Le manifeste de la copie est dans le contenu authentifié : un autre établissement est rejeté.
        var plaintext = CloudSeal.Decompress(CloudSeal.Open(original.Bytes, CloudSeal.ParseRecoveryCode(code), CloudSeal.BackupContext), 1L << 30);
        var backups = replacement.Services.GetRequiredService<Scolia.Infrastructure.Backup.BackupService>();
        await Assert.ThrowsAsync<DomainException>(() => backups.ImportPlainAsync(plaintext, "enligne", ownerSchoolId: Guid.NewGuid()));
        Assert.Empty(backups.List());

        var retrieved = await client.Post($"/api/nuage/sauvegardes/{backupId}/recuperer", new { recoveryCode = code }).Ok();
        var name = retrieved.GetProperty("name").GetString();
        Assert.NotEqual(sourceSchool, (await RecoveryCountsAsync(replacement.DataDirectory)).School);
        await client.Post($"/api/sauvegardes/{name}/restauration", new { confirm = true, oldServerRetired = true, password = "incorrect" }).Fail();
        await client.Post($"/api/sauvegardes/{name}/restauration", new { confirm = true, password = "RepriseTest2026!" }).Fail();
        await client.Post($"/api/sauvegardes/{name}/restauration", new { confirm = true, oldServerRetired = true, password = "RepriseTest2026!" }).Ok();
        Assert.False(replacementLicense.RecoveryPending);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/utilisateurs")).StatusCode);
        using var restored = await replacement.Login("admin", "Scolia2026!");
        var actual = await RecoveryCountsAsync(replacement.DataDirectory);
        Assert.Equal(sourceSchool, actual.School);
        foreach (var (table, record) in expected) Assert.Equal(record, actual.Counts[table]);
        Assert.True((await restored.GetAsync("/api/audit/verification").Ok()).GetProperty("isIntact").GetBoolean());
        Assert.Contains((await restored.GetAsync("/api/sauvegardes").Ok()).EnumerateArray(), b => b.GetProperty("name").GetString()!.Contains("avantrestauration", StringComparison.Ordinal));

        // Les anciens clients 1.3.48 ne comprennent pas la génération de rapprochement:
        // ils peuvent consulter, mais un renvoi de paiement/cote ne doit rien écrire.
        var currentSession = await restored.GetAsync("/api/session").Ok();
        var generation = currentSession.GetProperty("recoveryGeneration").GetString();
        Assert.False(string.IsNullOrWhiteSpace(generation));
        var (oldClient, problem) = await restored.Post("/api/personnel", Staff("GARDE")).Fail();
        Assert.Equal(HttpStatusCode.Conflict, oldClient);
        Assert.Equal("reprise_generation", problem.GetProperty("code").GetString());
        restored.DefaultRequestHeaders.Add("X-Scolia-Recovery-Generation", generation);
        await restored.Post("/api/personnel", Staff("GARDE")).Ok();

        // Un ancien Worker qui ne connaît pas la limite de reprise ne reçoit aucun acquittement.
        console.Mailbox.Add(("ancienne-operation", "ancienne-enveloppe-chiffree-test"));
        await restored.Post("/api/nuage/activation", new { enabled = true, confirm = true }).Ok();
        var cloud = replacement.Services.GetRequiredService<CloudContinuityService>();
        Assert.True(cloud.Status.MailboxAwaitingBoundary);
        Assert.Equal(0, await cloud.DrainAsync(CancellationToken.None));
        Assert.Single(console.Mailbox);
        Assert.Empty(console.Outcomes);
        console.SupportsRecoveryBoundary = true;
        Assert.Equal(0, await cloud.DrainAsync(CancellationToken.None));
        Assert.False(cloud.Status.MailboxAwaitingBoundary);
        Assert.Equal(1, cloud.Status.MailboxReviewPending);
        Assert.Single(console.Mailbox);
    }

    private static async Task<(string School, Dictionary<string, (long Count, string Digest)> Counts)> RecoveryCountsAsync(string directory)
    {
        await using var db = new Microsoft.Data.Sqlite.SqliteConnection(new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder
        {
            DataSource = Path.Combine(directory, "scolia.db"), Mode = Microsoft.Data.Sqlite.SqliteOpenMode.ReadOnly, Pooling = false
        }.ToString());
        await db.OpenAsync();
        await using var command = db.CreateCommand();
        command.CommandText = "SELECT CAST(Id AS TEXT) FROM Etablissement;";
        var school = (string)(await command.ExecuteScalarAsync())!;
        var counts = new Dictionary<string, (long Count, string Digest)>(StringComparer.Ordinal);
        foreach (var name in new[] { "Apprenants", "Inscriptions", "Recus", "RecusAffectations", "Notes", "CodesAnonymes", "Presences" })
        {
            command.CommandText = $"SELECT * FROM \"{name}\" ORDER BY Id;";
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            long count = 0;
            await using var rows = await command.ExecuteReaderAsync();
            while (await rows.ReadAsync())
            {
                var row = new object[rows.FieldCount];
                rows.GetValues(row);
                hash.AppendData(JsonSerializer.SerializeToUtf8Bytes(row));
                count++;
            }
            counts.Add(name, (count, Convert.ToHexString(hash.GetHashAndReset())));
        }
        return (school, counts);
    }

    [Fact]
    public async Task A_management_mode_change_revokes_old_delegations_without_blocking_new_authorized_school_work()
    {
        var (admin, console) = await ConnectedAsync();
        await admin.Post("/api/utilisateurs", new { userName = "compta-mode", displayName = "Comptable", role = "Comptabilite", password = "Provisoire1" }).Ok();
        await admin.Post("/api/nuage/activation", new { enabled = true, confirm = true }).Ok();
        var before = await admin.GetAsync("/api/nuage/depot").Ok();
        await admin.Put("/api/organisation/gestion", new { mode = "Separee", currentPassword = "Scolia2026!" }).Ok();
        var after = await admin.GetAsync("/api/nuage/depot").Ok();
        string Deposit(string name, JsonElement access)
        {
            var key = Guid.NewGuid().ToString("N");
            var body = JsonSerializer.Serialize(new { lastName = name, middleName = "TEST", firstName = "Paul", gender = "M",
                function = "Enseignant", phone = "0812345678", hireDate = new DateOnly(2020, 1, 1), baseSalary = 0m, isActive = true }, Http.Json);
            var operation = new CloudOperation(key, "POST", "api/personnel", body, "Dossier administratif", access.GetProperty("delegation").GetString()!, DateTime.UtcNow, "telephone-mode");
            var sealedBytes = CloudSeal.Seal(JsonSerializer.SerializeToUtf8Bytes(operation, Web),
                Convert.FromBase64String(access.GetProperty("depositKey").GetString()!), CloudSeal.OperationContext);
            console.Mailbox.Add((key, Base64Url.EncodeToString(sealedBytes)));
            return key;
        }
        var old = Deposit("ANCIENNE", before);
        var fresh = Deposit("ACTUELLE", after);
        await admin.Post("/api/nuage/releve", new { }).Ok();
        Assert.Equal("refused", console.Outcomes[old]);
        Assert.Equal("applied", console.Outcomes[fresh]);
        var staff = await admin.GetAsync("/api/personnel").Ok();
        Assert.DoesNotContain(staff.EnumerateArray(), item => item.GetProperty("lastName").GetString() == "ANCIENNE");
        Assert.Contains(staff.EnumerateArray(), item => item.GetProperty("lastName").GetString() == "ACTUELLE");
    }

    [Fact]
    public async Task Operations_deposited_during_an_outage_are_applied_once_as_their_author()
    {
        var (admin, console) = await ConnectedAsync();
        await admin.Post("/api/nuage/activation", new { enabled = true, confirm = true }).Ok();
        var access = await admin.GetAsync("/api/nuage/depot").Ok();
        Assert.True(access.GetProperty("enabled").GetBoolean());
        Assert.Equal(console.DepositToken, access.GetProperty("depositToken").GetString());
        var depositKey = Convert.FromBase64String(access.GetProperty("depositKey").GetString()!);
        var delegation = access.GetProperty("delegation").GetString()!;

        string Deposit(string path, string body, string proof)
        {
            var key = Guid.NewGuid().ToString("N");
            var operation = new CloudOperation(key, "POST", path, body, "Pointage", proof, DateTime.UtcNow, "telephone-de-test");
            var sealedBytes = CloudSeal.Seal(JsonSerializer.SerializeToUtf8Bytes(operation, Web),
                depositKey, CloudSeal.OperationContext);
            console.Mailbox.Add((key, Base64Url.EncodeToString(sealedBytes)));
            return key;
        }
        var body = JsonSerializer.Serialize(Staff("KALENGA"), Http.Json);
        var good = Deposit("api/personnel", body, delegation);
        var forged = Deposit("api/personnel", JsonSerializer.Serialize(Staff("FRAUDE"), Http.Json), "preuve-inventee");
        var forbidden = Deposit("api/utilisateurs", "{\"userName\":\"pirate\",\"displayName\":\"Pirate\",\"role\":\"Secretariat\",\"password\":\"Pirate2026!\"}", delegation);
        console.Mailbox.Add((Guid.NewGuid().ToString("N"), "illisible-" + new string('x', 40)));

        var drained = await admin.Post("/api/nuage/releve", new { }).Ok();
        Assert.Equal(1, drained.GetProperty("applied").GetInt32());
        Assert.Empty(console.Mailbox);
        Assert.Equal("applied", console.Outcomes[good]);
        Assert.Equal("refused", console.Outcomes[forged]);
        Assert.Equal("refused", console.Outcomes[forbidden]);
        Assert.Equal(3, drained.GetProperty("status").GetProperty("refused").GetInt32());

        var staff = (await admin.GetAsync("/api/personnel").Ok()).EnumerateArray().ToList();
        Assert.Single(staff, s => s.GetProperty("lastName").GetString() == "KALENGA");
        Assert.DoesNotContain(staff, s => s.GetProperty("lastName").GetString() == "FRAUDE");
        Assert.DoesNotContain((await admin.GetAsync("/api/utilisateurs").Ok()).EnumerateArray(), u => u.GetProperty("userName").GetString() == "pirate");

        // Le téléphone revient et renvoie lui-même l'opération : même clé, même corps → aucun doublon.
        using var replay = new HttpRequestMessage(HttpMethod.Post, "/api/personnel") { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        replay.Headers.Add("Idempotency-Key", good);
        using var response = await admin.SendAsync(replay);
        Assert.True(response.IsSuccessStatusCode);
        Assert.True(response.Headers.Contains("Idempotent-Replayed"));
        Assert.Single((await admin.GetAsync("/api/personnel").Ok()).EnumerateArray(), s => s.GetProperty("lastName").GetString() == "KALENGA");

        // Les opérations rejouées en ligne exigent le secret du serveur : un en-tête deviné est refusé.
        using var guess = new HttpRequestMessage(HttpMethod.Post, "/api/personnel") { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        guess.Headers.Add(CloudDispatcher.SecretHeader, "devine");
        guess.Headers.Add(CloudDispatcher.UserHeader, Guid.NewGuid().ToString());
        Assert.Equal(HttpStatusCode.Unauthorized, (await app.Client().SendAsync(guess)).StatusCode);
    }

    [Fact]
    public async Task Activation_requested_from_the_console_runs_without_anyone_but_never_overrides_the_school()
    {
        var (admin, console) = await ConnectedAsync();
        var license = app.Services.GetRequiredService<SchoolLicenseService>();
        var cloud = app.Services.GetRequiredService<CloudContinuityService>();

        // Rien n'est demandé : rien n'est activé.
        await cloud.RunOnceAsync(CancellationToken.None);
        Assert.False(cloud.Status.Enabled);

        // JP-Services coche l'école dans sa console : au contrôle suivant, le serveur active seul,
        // génère la clé de l'école et envoie aussitôt une première copie.
        console.CloudRequested = true;
        await license.RefreshAsync();
        Assert.True(license.CloudRequested);
        await cloud.RunOnceAsync(CancellationToken.None);
        Assert.True(cloud.Status.Enabled);
        Assert.True(cloud.Status.ActivatedByOwner);
        Assert.False(cloud.Status.RecoveryConfirmed);
        Assert.Single(console.Backups);
        Assert.Equal(console.KeyFingerprint, cloud.Status.KeyFingerprint);
        // Pas de nouvelle copie tant que rien ne change dans l'heure.
        await cloud.RunOnceAsync(CancellationToken.None);
        Assert.Single(console.Backups);

        // Le responsable de l'école arrête : la console ne peut pas la relancer contre son avis.
        await admin.Post("/api/nuage/activation", new { enabled = false, confirm = true }).Ok();
        await cloud.RunOnceAsync(CancellationToken.None);
        Assert.False(cloud.Status.Enabled);

        // Il la réactive lui-même ; si JP-Services retire ensuite sa proposition, le choix de l'école demeure.
        await admin.Post("/api/nuage/activation", new { enabled = true, confirm = true }).Ok();
        console.CloudRequested = false;
        await license.RefreshAsync();
        await cloud.RunOnceAsync(CancellationToken.None);
        Assert.True(cloud.Status.Enabled);
        Assert.False(cloud.Status.ActivatedByOwner);
    }

    [Fact]
    public async Task Automatic_D1_sync_retries_the_same_encrypted_manifest_after_a_lost_ack()
    {
        var (admin, console) = await ConnectedAsync();
        await admin.Post("/api/nuage/activation", new { enabled = true, confirm = true }).Ok();
        await admin.Post("/api/nuage/code-secours/confirmation", new { }).Ok();

        var paired = await admin.Post("/api/nuage/jumelage-d1", new { confirm = true }).Ok();
        Assert.True(paired.GetProperty("paired").GetBoolean());
        Assert.False(paired.GetProperty("cloudAuthoritative").GetBoolean());

        var cloud = app.Services.GetRequiredService<CloudContinuityService>();
        console.DropNextMirrorAck = true;
        await cloud.RunOnceAsync(CancellationToken.None);
        Assert.Single(console.Backups);
        Assert.Single(console.Mirrors);
        var firstEnvelope = console.Mirrors[0].Payload;
        var pending = await admin.GetAsync("/api/nuage/jumelage-d1").Ok();
        Assert.True(pending.GetProperty("pendingUpload").GetBoolean());

        await cloud.RunOnceAsync(CancellationToken.None);
        Assert.Single(console.Backups);
        Assert.Single(console.Mirrors); // D1 received the same frame again, without duplicate.
        Assert.Equal(firstEnvelope, console.Mirrors[0].Payload);
        var status = await admin.GetAsync("/api/nuage/jumelage-d1").Ok();
        Assert.True(status.GetProperty("paired").GetBoolean());
        Assert.False(status.GetProperty("pendingUpload").GetBoolean());
        Assert.Equal(1, status.GetProperty("remoteCursor").GetInt64());

        // The mirror is a version index, not a new writable school database.
        var latestBackup = console.Backups.Single();
        var keyText = (await admin.GetAsync("/api/nuage/code-secours").Ok()).GetProperty("code").GetString()!;
        var key = CloudSeal.ParseRecoveryCode(keyText);
        var encrypted = Base64Url.DecodeFromChars(firstEnvelope);
        var clear = CloudSeal.Open(encrypted, key, CloudSeal.MirrorContext);
        try
        {
            using var json = JsonDocument.Parse(clear);
            Assert.Equal(latestBackup.Id.ToString("D"), json.RootElement.GetProperty("backupId").GetString());
            Assert.Equal(latestBackup.Sha, json.RootElement.GetProperty("snapshotSha256").GetString());
        }
        finally { CryptographicOperations.ZeroMemory(clear); }
        Assert.Throws<DomainException>(() => CloudSeal.Open(encrypted, key, CloudSeal.OperationContext));
    }

    [Fact]
    public void Recovery_code_round_trips_and_detects_typing_errors()
    {
        var key = CloudSeal.NewKey();
        var code = CloudSeal.RecoveryCode(key);
        Assert.Equal(14, code.Split('-').Length);
        Assert.Equal(key, CloudSeal.ParseRecoveryCode(code.ToLowerInvariant().Replace("-", " ", StringComparison.Ordinal)));
        var typo = (code[0] == 'A' ? 'B' : 'A') + code[1..];
        Assert.Throws<DomainException>(() => CloudSeal.ParseRecoveryCode(typo));
        var sealedBytes = CloudSeal.Seal("bonjour"u8, key, CloudSeal.OperationContext);
        Assert.Throws<DomainException>(() => CloudSeal.Open(sealedBytes, key, CloudSeal.BackupContext));
        sealedBytes[^1] ^= 1;
        Assert.Throws<DomainException>(() => CloudSeal.Open(sealedBytes, key, CloudSeal.OperationContext));
        Assert.True(CloudOperationRules.Queueable("POST", "api/paiements"));
        Assert.False(CloudOperationRules.Queueable("POST", "api/paiements/annulation"));
        Assert.False(CloudOperationRules.Queueable("POST", "api/utilisateurs"));
        Assert.False(CloudOperationRules.Queueable("POST", "api/personnel/../utilisateurs"));
        Assert.False(CloudOperationRules.Queueable("DELETE", "api/apprenants/1"));
    }
}
