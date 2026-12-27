using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Scolia.Application.Dtos;
using Scolia.Domain.Security;

namespace Scolia.MultiSchoolGateway;

public sealed record SchoolRoute(string Code, Guid SchoolId, Uri LoopbackOrigin);
public sealed record GatewayLogin(string SchoolCode, string UserName, string Password);
public sealed record GatewayIdentity(Guid SchoolId, Guid AccountId, string Role, IReadOnlyList<string> Permissions, bool MustChangePassword);
public sealed record GatewaySessionResult(string Token, DateTimeOffset ExpiresUtc, GatewayIdentity Identity);
public enum GatewayStatus { Ok, Unauthorized, Throttled, Unavailable }
public sealed record LoginOutcome(GatewayStatus Status, GatewaySessionResult? Session = null);
public sealed record VerifyOutcome(GatewayStatus Status, GatewayIdentity? Identity = null, DateTimeOffset? ExpiresUtc = null);
public enum BusinessAction { Promotions, FirstLearners, OwnCourses, RegisterLearner }
public sealed record BusinessOutcome(int Status, byte[]? Json = null, bool Replayed = false);
public sealed record GatewayLimits(int GlobalPerMinute = 60, int SourcePerMinute = 20, int IdentityPerMinute = 5,
    int SessionGlobalPerMinute = 300, int SessionSourcePerMinute = 120, int MaxSessions = 128);

/// <summary>Local recipe authentication only: no account provisioning, native business routes or public exposure.</summary>
public sealed class GatewayAuth : IDisposable
{
    private readonly Dictionary<string, SchoolRoute> routes = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, StoredSession> sessions = new(StringComparer.Ordinal);
    private readonly object admission = new();
    private readonly object sessionGate = new();
    private readonly Dictionary<string, int> counters = new(StringComparer.Ordinal);
    private long window = long.MinValue;
    private readonly TimeProvider clock;
    private readonly GatewayLimits limits;
    private readonly byte[] dummySalt = RandomNumberGenerator.GetBytes(16);
    private static readonly TimeSpan SessionLife = TimeSpan.FromMinutes(15);
    private static readonly TimeSpan MinimumLoginTime = TimeSpan.FromMilliseconds(350);

    private sealed class StoredSession(HttpClient client, GatewayIdentity identity, DateTimeOffset expires) : IDisposable
    {
        public HttpClient Client { get; } = client;
        public GatewayIdentity Identity { get; } = identity;
        public DateTimeOffset Expires { get; } = expires;
        public void Dispose() => Client.Dispose();
    }

    // Routes are supplied by an isolated recipe harness only. Production must use a vetted
    // authority+license resolver. There is no route to enumerate or modify this map.
    public GatewayAuth(IEnumerable<SchoolRoute> syntheticRoutes, TimeProvider? clock = null, GatewayLimits? limits = null)
    {
        this.clock = clock ?? TimeProvider.System;
        this.limits = limits ?? new();
        if (this.limits.GlobalPerMinute < 1 || this.limits.SourcePerMinute < 1 || this.limits.IdentityPerMinute < 1 ||
            this.limits.SessionGlobalPerMinute < 1 || this.limits.SessionSourcePerMinute < 1 || this.limits.MaxSessions < 1)
            throw new ArgumentException("Limites invalides.");
        var ports = new HashSet<int>();
        var schools = new HashSet<Guid>();
        foreach (var route in syntheticRoutes)
        {
            var code = NormalizeCode(route.Code);
            if (code is null || route.SchoolId == Guid.Empty || route.LoopbackOrigin is not { IsAbsoluteUri: true } uri ||
                uri.Scheme != "http" || uri.Host != "127.0.0.1" || uri.Port is < 1024 or > 65535 ||
                uri.AbsolutePath != "/" || !string.IsNullOrEmpty(uri.UserInfo) || !string.IsNullOrEmpty(uri.Query) ||
                !string.IsNullOrEmpty(uri.Fragment) || !ports.Add(uri.Port) || !schools.Add(route.SchoolId) ||
                !routes.TryAdd(code, route))
                throw new ArgumentException("Cartographie synthétique invalide ou ambiguë.");
        }
    }

    public async Task<LoginOutcome> LoginAsync(GatewayLogin input, IPAddress source, CancellationToken ct = default)
    {
        var started = System.Diagnostics.Stopwatch.StartNew();
        string? code = NormalizeCode(input.SchoolCode);
        string? account = NormalizeAccount(input.UserName);
        var identityLimit = Hash(code is null || account is null ? "invalid-input" : code + ":" + account);
        if (!Admit(source, "login", identityLimit, limits.GlobalPerMinute, limits.SourcePerMinute, limits.IdentityPerMinute))
            return new(GatewayStatus.Throttled);
        HttpClient? backend = null;
        try
        {
            if (code is null || account is null || input.Password is not { Length: >= 1 and <= 512 } ||
                !routes.TryGetValue(code, out var route))
            {
                // Equalize the normal expensive path for a missing route. Best effort only;
                // opaque 80-bit codes and quotas are the primary anti-enumeration defenses.
                var dummy = Rfc2898DeriveBytes.Pbkdf2(input.Password is { Length: <= 512 } pwd ? pwd : "invalid",
                    dummySalt, 100_000, HashAlgorithmName.SHA512, 32);
                CryptographicOperations.ZeroMemory(dummy);
                return new(GatewayStatus.Unauthorized);
            }
            backend = Backend(route.LoopbackOrigin);
            using var request = new HttpRequestMessage(HttpMethod.Post, "/api/session")
            { Content = JsonContent.Create(new { userName = account, password = input.Password }) };
            using var response = await backend.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            var identity = response.IsSuccessStatusCode ? await ReadIdentityAsync(response, route.SchoolId, ct) : null;
            if (identity is null) return new(GatewayStatus.Unauthorized);
            var token = NewToken();
            var expires = clock.GetUtcNow() + SessionLife;
            lock (sessionGate)
            {
                RemoveExpired();
                if (sessions.Count >= limits.MaxSessions) return new(GatewayStatus.Throttled);
                if (!sessions.TryAdd(Hash(token), new StoredSession(backend, identity, expires)))
                    return new(GatewayStatus.Unavailable);
                // Ownership of cookie jar transfers to the tenant-bound opaque session.
                backend = null;
            }
            return new(GatewayStatus.Ok, new(token, expires, identity));
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or JsonException or TaskCanceledException)
        {
            // Unknown school, wrong password, unserved tenant and backend refusal give the same reply.
            return new(GatewayStatus.Unauthorized);
        }
        finally
        {
            backend?.Dispose();
            var remaining = MinimumLoginTime - started.Elapsed;
            if (remaining > TimeSpan.Zero && !ct.IsCancellationRequested)
                await Task.Delay(remaining, CancellationToken.None);
        }
    }

    public async Task<VerifyOutcome> VerifyAsync(string? token, IPAddress source, CancellationToken ct = default)
    {
        if (!Admit(source, "session", null, limits.SessionGlobalPerMinute, limits.SessionSourcePerMinute, int.MaxValue))
            return new(GatewayStatus.Throttled);
        if (token is not { Length: 43 } || !sessions.TryGetValue(Hash(token), out var session))
            return new(GatewayStatus.Unauthorized);
        var key = Hash(token);
        if (session.Expires <= clock.GetUtcNow()) { Drop(key); return new(GatewayStatus.Unauthorized); }
        try
        {
            using var response = await session.Client.GetAsync("/api/session", HttpCompletionOption.ResponseHeadersRead, ct);
            if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            {
                Drop(key); return new(GatewayStatus.Unauthorized);
            }
            if (!response.IsSuccessStatusCode) return new(GatewayStatus.Unavailable);
            var identity = await ReadIdentityAsync(response, session.Identity.SchoolId, ct);
            if (identity is null || identity.AccountId != session.Identity.AccountId ||
                !sessions.TryGetValue(key, out var current) || !ReferenceEquals(current, session))
            {
                Drop(key); return new(GatewayStatus.Unauthorized);
            }
            return new(GatewayStatus.Ok, identity, session.Expires);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or JsonException or TaskCanceledException or ObjectDisposedException)
        {
            return sessions.ContainsKey(key) ? new(GatewayStatus.Unavailable) : new(GatewayStatus.Unauthorized);
        }
    }

    public async Task LogoutAsync(string? token, CancellationToken ct = default)
    {
        if (token is not { Length: 43 } || !sessions.TryRemove(Hash(token), out var session)) return;
        try { using var response = await session.Client.DeleteAsync("/api/session", ct); }
        catch (Exception ex) when (ex is HttpRequestException or IOException or TaskCanceledException or ObjectDisposedException) { }
        finally { session.Dispose(); }
    }

    /// <summary>
    /// Fixed business allowlist. Never receives an upstream method, path, tenant, host, query or cookie.
    /// Native authorization is authoritative and is also revalidated before every business operation.
    /// </summary>
    public async Task<BusinessOutcome> BusinessAsync(string? token, IPAddress source, BusinessAction action,
        StudentCreate? registration = null, Guid? operationId = null, CancellationToken ct = default)
    {
        if (token is not { Length: 43 }) return new(401);
        var key = Hash(token);
        if (!Admit(source, "business", key, 120, 60, 30)) return new(429);
        var verified = await VerifyAsync(token, source, ct);
        if (verified.Status != GatewayStatus.Ok || verified.Identity is not { } identity)
            return new(verified.Status switch { GatewayStatus.Throttled => 429, GatewayStatus.Unavailable => 503, _ => 401 });
        if (identity.MustChangePassword) return new(403);
        if (!sessions.TryGetValue(key, out var session) || session.Identity.SchoolId != identity.SchoolId ||
            session.Identity.AccountId != identity.AccountId) return new(401);
        var allowed = action switch
        {
            BusinessAction.Promotions => identity.Permissions.Contains(Permissions.StudentsRead) || identity.Permissions.Contains(Permissions.AcademicsRead),
            BusinessAction.FirstLearners => identity.Permissions.Contains(Permissions.StudentsRead),
            BusinessAction.OwnCourses => identity.Permissions.Contains(Permissions.MarksEncode),
            BusinessAction.RegisterLearner => identity.Permissions.Contains(Permissions.StudentsRead) && identity.Permissions.Contains(Permissions.StudentsWrite),
            _ => false
        };
        if (!allowed) return new(403);
        if (action == BusinessAction.RegisterLearner &&
            (registration is null || registration.Identity is null || registration.PromotionId == Guid.Empty ||
             operationId is null || operationId == Guid.Empty)) return new(400);
        if (action != BusinessAction.RegisterLearner && (registration is not null || operationId is not null)) return new(400);
        var path = action switch
        {
            BusinessAction.Promotions => "/api/etablissement/promotions",
            BusinessAction.FirstLearners => "/api/apprenants?page=1&taille=50",
            BusinessAction.OwnCourses => "/api/deliberation/mes-cours",
            BusinessAction.RegisterLearner => "/api/apprenants",
            _ => throw new InvalidOperationException("Action hors liste.")
        };
        using var request = new HttpRequestMessage(action == BusinessAction.RegisterLearner ? HttpMethod.Post : HttpMethod.Get, path);
        if (action == BusinessAction.RegisterLearner)
        {
            request.Content = JsonContent.Create(registration);
            // Stable key. Native middleware binds it to authenticated account, operation and actual payload.
            request.Headers.Add("Idempotency-Key", operationId!.Value.ToString("N"));
        }
        try
        {
            using var response = await session.Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            if (!sessions.TryGetValue(key, out var current) || !ReferenceEquals(current, session)) return new(401);
            var status = (int)response.StatusCode;
            if (status == 401) { Drop(key); return new(401); }
            if (status is 400 or 403 or 404 or 409 or 422 or 429) return new(status);
            if (!response.IsSuccessStatusCode) return new(503);
            const int maximum = 1024 * 1024;
            if (response.Content.Headers.ContentLength > maximum) return new(502);
            if (response.Content.Headers.ContentType?.MediaType != "application/json") return new(502);
            await using var stream = await response.Content.ReadAsStreamAsync(ct);
            using var memory = new MemoryStream();
            var buffer = new byte[8192];
            for (int read; (read = await stream.ReadAsync(buffer, ct)) != 0;)
            {
                if (memory.Length + read > maximum) return new(502);
                memory.Write(buffer, 0, read);
            }
            var bytes = memory.ToArray();
            using var document = JsonDocument.Parse(bytes);
            if (document.RootElement.ValueKind is not (JsonValueKind.Array or JsonValueKind.Object)) return new(502);
            var replayed = response.Headers.TryGetValues("Idempotent-Replayed", out var values) &&
                values.Any(v => string.Equals(v, "true", StringComparison.OrdinalIgnoreCase));
            return new(status, bytes, replayed);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or JsonException or TaskCanceledException or ObjectDisposedException)
        {
            // A missing response is not proof that a write failed. Retrying the same key is mandatory.
            return new(sessions.ContainsKey(key) ? 503 : 401);
        }
    }

    private bool Admit(IPAddress source, string category, string? identity, int global, int perSource, int perIdentity)
    {
        // Only actual transport IP (never a client-controlled forwarding header). In this recipe it must be loopback.
        if (!IPAddress.IsLoopback(source)) return false;
        lock (admission)
        {
            var minute = clock.GetUtcNow().ToUnixTimeSeconds() / 60;
            if (minute != window) { counters.Clear(); window = minute; }
            var all = category + ":global";
            var address = category + ":source:" + source.MapToIPv6();
            var account = identity is null ? null : category + ":account:" + identity;
            if (counters.GetValueOrDefault(all) >= global || counters.GetValueOrDefault(address) >= perSource ||
                account is not null && counters.GetValueOrDefault(account) >= perIdentity) return false;
            counters[all] = counters.GetValueOrDefault(all) + 1;
            counters[address] = counters.GetValueOrDefault(address) + 1;
            if (account is not null) counters[account] = counters.GetValueOrDefault(account) + 1;
            return true;
        }
    }

    private void RemoveExpired()
    {
        foreach (var item in sessions)
            if (item.Value.Expires <= clock.GetUtcNow()) Drop(item.Key);
    }
    private void Drop(string key)
    {
        if (sessions.TryRemove(key, out var session)) session.Dispose();
    }

    private static HttpClient Backend(Uri origin)
    {
        var handler = new HttpClientHandler
        {
            UseCookies = true, CookieContainer = new CookieContainer(),
            UseProxy = false, AllowAutoRedirect = false
        };
        var client = new HttpClient(handler) { BaseAddress = origin, Timeout = TimeSpan.FromSeconds(5) };
        client.DefaultRequestHeaders.Add("X-Scolia", "1");
        return client;
    }

    private static async Task<GatewayIdentity?> ReadIdentityAsync(HttpResponseMessage response, Guid expectedSchool, CancellationToken ct)
    {
        const int limit = 32 * 1024;
        if (response.Content.Headers.ContentLength > limit) return null;
        await using var source = await response.Content.ReadAsStreamAsync(ct);
        using var memory = new MemoryStream();
        var buffer = new byte[4096];
        for (int read; (read = await source.ReadAsync(buffer, ct)) != 0;)
        {
            if (memory.Length + read > limit) return null;
            memory.Write(buffer, 0, read);
        }
        using var document = JsonDocument.Parse(memory.ToArray());
        var body = document.RootElement;
        if (body.ValueKind != JsonValueKind.Object ||
            !body.TryGetProperty("schoolId", out var school) || school.ValueKind != JsonValueKind.String || !school.TryGetGuid(out var schoolId) || schoolId != expectedSchool ||
            !body.TryGetProperty("id", out var account) || account.ValueKind != JsonValueKind.String || !account.TryGetGuid(out var accountId) || accountId == Guid.Empty ||
            !body.TryGetProperty("role", out var roleValue) || roleValue.ValueKind != JsonValueKind.String ||
            roleValue.GetString() is not { Length: >= 1 and <= 40 } role ||
            !body.TryGetProperty("permissions", out var list) || list.ValueKind != JsonValueKind.Array ||
            list.GetArrayLength() > 256 || !body.TryGetProperty("mustChangePassword", out var mustChange) ||
            mustChange.ValueKind is not (JsonValueKind.True or JsonValueKind.False) ||
            body.TryGetProperty("recoveryPending", out var recovery) && recovery.ValueKind == JsonValueKind.True)
            return null;
        var permissions = new List<string>();
        foreach (var item in list.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.String || item.GetString() is not { Length: >= 1 and <= 100 } permission)
                return null;
            permissions.Add(permission);
        }
        return new(schoolId, accountId, role, permissions, mustChange.GetBoolean());
    }

    private static string? NormalizeCode(string? code) => code is { Length: 20 } && code.All(char.IsAsciiHexDigit)
        ? code.ToUpperInvariant() : null;
    private static string? NormalizeAccount(string? name) => name is { Length: >= 3 and <= 40 } &&
        name.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_') ? name.ToLowerInvariant() : null;
    private static string Hash(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
    private static string NewToken() => Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    public void Dispose()
    {
        foreach (var key in sessions.Keys) Drop(key);
        CryptographicOperations.ZeroMemory(dummySalt);
    }
}
