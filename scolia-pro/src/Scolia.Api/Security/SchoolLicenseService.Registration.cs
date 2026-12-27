using System.Collections.Concurrent;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Scolia.Domain.School;
using Scolia.Infrastructure.Persistence;

namespace Scolia.Api.Security;

public sealed partial class SchoolLicenseService
{
    public const string AutomaticNoticeVersion = "2026-11-29";
    public const string DefaultOwnerServiceUrl = "https://scolia-pro-owner.jp-services.org/";
    private readonly IServiceScopeFactory? registrationServices;
    private readonly bool automaticRegistration;
    private readonly TimeProvider registrationTime;
    private DateTimeOffset RegistrationNow => registrationTime.GetUtcNow();
    private readonly SemaphoreSlim registrationWake = new(0, 1);
    private readonly ConcurrentDictionary<string, (string? Version, string Platform, DateTimeOffset At)> reportedClients = new();

    public sealed record AutomaticSchoolIdentity(Guid Id, string Name, string? OfficialCode = null,
        string? ShortName = null, string? InstitutionType = null, string? Country = null,
        string? Province = null, string? City = null, string? Phone = null, string? Email = null)
    {
        public static AutomaticSchoolIdentity FromProfile(SchoolProfile school) => new(school.Id,
            school.Name, school.OfficialCode, school.ShortName, school.InstitutionType,
            school.Country, school.Province, school.City, school.Phone, school.Email);
    }

    private sealed record PendingAutomaticRegistration(AutomaticSchoolIdentity School, string Key,
        DateTimeOffset? RetryAfter = null, int Attempts = 0);

    private static string ServerVersion => typeof(SchoolLicenseService).Assembly.GetName().Version?.ToString(3) ?? "1.3.21";
    private static string ServerPlatform => OperatingSystem.IsAndroid() ? "Android"
        : OperatingSystem.IsWindows() ? "Windows" : OperatingSystem.IsMacOS() ? "macOS" : "Linux";
    private string RegistrationDeviceName => deviceName.Length >= 2 ? deviceName : "Serveur SCOLIA";

    private void WakeRegistration()
    {
        // Tous les producteurs passent par gate ; aucun branchement de pointeur ou de scroll.
        if (registrationWake.CurrentCount == 0) registrationWake.Release();
    }

    /// <summary>File locale après configuration ; aucun appel réseau dans la requête de configuration.</summary>
    public async Task QueueAutomaticRegistrationAsync(AutomaticSchoolIdentity school, CancellationToken ct = default)
    {
        if (!automaticRegistration || configuredOwnerUrl is null || corrupted || state.RecoveryMode || state.AwaitingRecoveryLicense || state.Registration is not null) return;
        if (!await gate.WaitAsync(TimeSpan.FromMilliseconds(250), ct)) return;
        try
        {
            if (state.Registration is not null || state.RecoveryMode || state.AwaitingRecoveryLicense) return;
            var key = state.PendingRegistration?.Key ?? NewRegistrationKey();
            state = state with { PendingRegistration = new PendingAutomaticRegistration(school, key) };
            Save();
            WakeRegistration();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException)
        {
            logger.LogWarning("Identification JP-Services différée : la configuration scolaire est conservée.");
        }
        finally { gate.Release(); }
    }

    private static string NewRegistrationKey() => Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))
        .TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private async Task<AutomaticSchoolIdentity?> ReadSchoolIdentityAsync(CancellationToken ct)
    {
        if (registrationServices is null) return state.PendingRegistration?.School;
        await using var scope = registrationServices.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ScoliaDbContext>();
        if (!await db.Users.AnyAsync(ct)) return null;
        return await db.Schools.AsNoTracking().OrderBy(school => school.CreatedAtUtc)
            .Select(school => new AutomaticSchoolIdentity(school.Id, school.Name, school.OfficialCode,
                school.ShortName, school.InstitutionType, school.Country, school.Province,
                school.City, school.Phone, school.Email)).FirstOrDefaultAsync(ct);
    }

    // Appelé sous gate : la clé est sauvegardée avant le premier envoi et réutilisée à chaque reprise.
    private async Task<bool> EnsureAutomaticRegistrationAsync(CancellationToken ct)
    {
        if (!automaticRegistration || configuredOwnerUrl is null || corrupted || state.RecoveryMode || state.AwaitingRecoveryLicense) return false;
        try
        {
            if (state.PendingRegistration is null)
            {
                var school = await ReadSchoolIdentityAsync(ct);
                if (school is null) return false;
                state = state with { PendingRegistration = new PendingAutomaticRegistration(school, NewRegistrationKey()) };
            }
            var pending = state.PendingRegistration;
            if (pending.RetryAfter > RegistrationNow) return false;
            Save();
            using var client = Http(configuredOwnerUrl);
            var schoolIdentity = pending.School;
            var payload = SchoolIdentityPayload(schoolIdentity);
            payload["mode"] = "automatic";
            payload["notice_version"] = AutomaticNoticeVersion;
            payload["installation_id"] = state.InstallationId;
            payload["server_device_name"] = ClipMetadata(RegistrationDeviceName, 70);
            payload["registration_key"] = pending.Key;
            payload["app_version"] = ServerVersion;
            payload["platform"] = ServerPlatform;
            using var response = await client.PostAsJsonAsync("api/v1/register", payload, ct);
            if (!response.IsSuccessStatusCode)
            {
                DelayAutomaticRegistration(response.Headers.RetryAfter?.Delta);
                return false;
            }
            var body = await response.Content.ReadFromJsonAsync<RegistrationResponse>(JsonOptions, ct);
            if (body is null || !Guid.TryParse(body.SchoolId, out _) || body.SchoolToken != pending.Key)
                throw new InvalidDataException("Réponse d'identification JP-Services invalide.");
            state = state with { Registration = new Registration(configuredOwnerUrl,
                body.SchoolId, pending.Key, schoolIdentity.Name, RegistrationDeviceName, RegistrationNow),
                PendingRegistration = null, Policy = null, LastSuccessAt = null };
            Save();
            return true;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException
            or UnauthorizedAccessException or CryptographicException or JsonException or System.Data.Common.DbException)
        {
            DelayAutomaticRegistration();
            logger.LogWarning("Enregistrement JP-Services en attente : nouvelle tentative automatique après rétablissement de la connexion.");
            return false;
        }
    }

    private void DelayAutomaticRegistration(TimeSpan? requestedDelay = null)
    {
        if (state.PendingRegistration is not { } pending) return;
        var attempts = Math.Min(pending.Attempts + 1, 10);
        var seconds = Math.Clamp(requestedDelay?.TotalSeconds ?? 15 * Math.Pow(2, attempts - 1), 15, 3600);
        if (requestedDelay is null) seconds = Math.Min(seconds, 300);
        state = state with { PendingRegistration = pending with
            { Attempts = attempts, RetryAfter = RegistrationNow.AddSeconds(seconds) } };
        try { Save(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException)
        { logger.LogWarning("L’identification de l’école sera reprise au prochain démarrage."); }
    }

    private static string? ClipMetadata(string? value, int maximum) => value is null ? null
        : new string(value.Where(character => !char.IsControl(character)).Take(maximum).ToArray()).Trim();

    private static Dictionary<string, object?> SchoolIdentityPayload(AutomaticSchoolIdentity school) => new()
    {
        ["school_id"] = school.Id.ToString("D"), ["school_name"] = ClipMetadata(school.Name, 140),
        ["official_code"] = ClipMetadata(school.OfficialCode, 80), ["short_name"] = ClipMetadata(school.ShortName, 50),
        ["institution_type"] = ClipMetadata(school.InstitutionType, 40), ["country"] = ClipMetadata(school.Country, 80),
        ["province"] = ClipMetadata(school.Province, 100), ["city"] = ClipMetadata(school.City, 100),
        ["contact_phone"] = ClipMetadata(school.Phone, 60), ["contact_email"] = ClipMetadata(school.Email, 160)
    };

    /// <summary>Versions des postes authentifiés ; aucune identité de compte dans le rapport central.</summary>
    public async Task RecordClientInstallationAsync(string id, string name, string? appVersion,
        string? platform, CancellationToken ct = default)
    {
        if (!automaticRegistration || corrupted || id.Length is < 16 or > 96
            || !id.All(character => char.IsAsciiLetterOrDigit(character) || character is '_' or '-')) return;
        var version = Version.TryParse(appVersion, out var parsed) && parsed.Build >= 0 ? parsed.ToString(3) : null;
        var system = platform is "Android" or "Windows" or "Linux" or "macOS" or "Web" ? platform : "Other";
        if (reportedClients.TryGetValue(id, out var previous) && previous.Version == version
            && previous.Platform == system && RegistrationNow - previous.At < TimeSpan.FromHours(12)) return;
        if (!await gate.WaitAsync(0, ct)) return; // La présence de l’école ne doit pas attendre le réseau central.
        try
        {
            if (reportedClients.Count > 4096) reportedClients.Clear();
            var device = new string(name.Where(character => !char.IsControl(character)).Take(70).ToArray()).Trim();
            if (device.Length < 2) device = "Appareil SCOLIA";
            var now = RegistrationNow;
            var queue = state.Outbox.Append(new ReportEvent(Guid.NewGuid().ToString(), "online", id,
                device, now, version, system, "client")).TakeLast(MaximumReportQueue).ToList();
            state = state with { Outbox = queue };
            Save();
            reportedClients[id] = (version, system, now);
            WakeRegistration();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException)
        { logger.LogWarning("Le signalement de version sera repris lors de la prochaine présence du poste."); }
        finally { gate.Release(); }
    }

    public override void Dispose()
    {
        registrationWake.Dispose();
        base.Dispose();
    }
}
