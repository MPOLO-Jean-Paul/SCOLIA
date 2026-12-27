using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;

namespace Scolia.Bureau.Api;

/// <summary>Contract shared by Windows and Android. Private recipe authentication only, not a business connection.</summary>
public sealed record CentralSchoolIdentity(Guid SchoolId, Guid AccountId, string Role, IReadOnlyList<string> Permissions, bool MustChangePassword);
public sealed record CentralSchoolSession(string Token, DateTimeOffset ExpiresUtc, CentralSchoolIdentity Identity);
public enum CentralSchoolConnectionState { Connected, LoginRequired, Unavailable, Throttled }
internal sealed record CentralSchoolVerified(CentralSchoolIdentity Identity, DateTimeOffset ExpiresUtc);
public sealed record CentralSchoolStudentIdentity(string LastName, string MiddleName, string FirstName, string Gender,
    DateOnly? BirthDate, string? BirthPlace, string? GuardianName = null, string? GuardianPhone = null,
    string? PermanentNumber = null);
public sealed record CentralSchoolStudentRegistration(CentralSchoolStudentIdentity Identity, Guid PromotionId,
    DateOnly? EnrolledOn = null, bool ConfirmDuplicate = false);
public sealed record CentralSchoolBusinessResult(int Status, string? Json = null, bool Replayed = false)
{
    public bool Confirmed => Status is >= 200 and < 300;
}

/// <summary>
/// Authentication transport for the multi-school local recipe. In-memory opaque session, no stored
/// password, no change to existing encrypted school caches or outboxes. Never enables business pages.
/// A production origin, TLS/relais and tenant-authority contract must be implemented and reviewed first.
/// </summary>
public sealed class NativeMultiSchoolSignInClient : IAsyncDisposable
{
    private readonly HttpClient http;
    private readonly SemaphoreSlim serial = new(1, 1);
    private CentralSchoolSession? session;
    private NativeMultiSchoolSignInClient(HttpClient http) => this.http = http;
    public CentralSchoolIdentity? Identity => session?.Identity;
    public bool HasSession => session is not null;
    public static NativeMultiSchoolSignInClient CreateRecipe(Uri loopbackOrigin)
    {
        if (!loopbackOrigin.IsAbsoluteUri || loopbackOrigin.Scheme != "http" || loopbackOrigin.Host != "127.0.0.1" ||
            loopbackOrigin.AbsolutePath != "/" || loopbackOrigin.Port is < 1024 or > 65535 ||
            loopbackOrigin.UserInfo.Length != 0 || loopbackOrigin.Query.Length != 0 || loopbackOrigin.Fragment.Length != 0)
            throw new ArgumentException("Origine de recette locale exacte requise.");
        return new(new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseProxy = false, UseCookies = false })
        { BaseAddress = loopbackOrigin, Timeout = TimeSpan.FromSeconds(10) });
    }

    public async Task<CentralSchoolConnectionState> SignInAsync(string code, string account, string password, CancellationToken ct = default)
    {
        await serial.WaitAsync(ct);
        try
        {
            await LogoutCoreAsync(ct);
            // No device invitation and no password/token in URL or persisted settings.
            using var response = await http.PostAsJsonAsync("/v1/session/login", new { schoolCode = code, userName = account, password }, ct);
            if (response.StatusCode == HttpStatusCode.TooManyRequests) return CentralSchoolConnectionState.Throttled;
            if (response.StatusCode == HttpStatusCode.Unauthorized) return CentralSchoolConnectionState.LoginRequired;
            if (!response.IsSuccessStatusCode) return CentralSchoolConnectionState.Unavailable;
            var value = await response.Content.ReadFromJsonAsync<CentralSchoolSession>(cancellationToken: ct);
            if (value is null || value.Token is not { Length: 43 } || value.Identity is not { } identity || identity.SchoolId == Guid.Empty ||
                identity.AccountId == Guid.Empty || value.ExpiresUtc <= DateTimeOffset.UtcNow ||
                value.ExpiresUtc > DateTimeOffset.UtcNow.AddMinutes(16))
                return CentralSchoolConnectionState.LoginRequired;
            session = value;
            return CentralSchoolConnectionState.Connected;
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or System.Text.Json.JsonException or TaskCanceledException)
        {
            return CentralSchoolConnectionState.Unavailable;
        }
        finally { serial.Release(); }
    }

    /// <summary>Call when connectivity returns. Never opens a new authenticated session from an expired token.</summary>
    public async Task<CentralSchoolConnectionState> VerifyAsync(CancellationToken ct = default)
    {
        await serial.WaitAsync(ct);
        try
        {
            if (session is not { } current || current.ExpiresUtc <= DateTimeOffset.UtcNow)
            {
                session = null; return CentralSchoolConnectionState.LoginRequired;
            }
            using var request = new HttpRequestMessage(HttpMethod.Get, "/v1/session");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", current.Token);
            using var response = await http.SendAsync(request, ct);
            if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            {
                session = null; return CentralSchoolConnectionState.LoginRequired;
            }
            if (response.StatusCode == HttpStatusCode.TooManyRequests) return CentralSchoolConnectionState.Throttled;
            if (!response.IsSuccessStatusCode) return CentralSchoolConnectionState.Unavailable;
            var fresh = await response.Content.ReadFromJsonAsync<CentralSchoolVerified>(cancellationToken: ct);
            if (fresh is null || fresh.Identity.SchoolId != current.Identity.SchoolId ||
                fresh.Identity.AccountId != current.Identity.AccountId || fresh.ExpiresUtc != current.ExpiresUtc)
            {
                session = null; return CentralSchoolConnectionState.LoginRequired;
            }
            session = current with { Identity = fresh.Identity };
            return CentralSchoolConnectionState.Connected;
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or System.Text.Json.JsonException or TaskCanceledException)
        {
            // No false positive authentication, no overwrite of the native school's offline cache.
            return CentralSchoolConnectionState.Unavailable;
        }
        finally { serial.Release(); }
    }

    public Task<CentralSchoolBusinessResult> ReadPromotionsAsync(CancellationToken ct = default) =>
        BusinessAsync(HttpMethod.Get, "/v1/metier/promotions", null, null, ct);
    public Task<CentralSchoolBusinessResult> ReadFirstLearnersAsync(CancellationToken ct = default) =>
        BusinessAsync(HttpMethod.Get, "/v1/metier/apprenants", null, null, ct);
    public Task<CentralSchoolBusinessResult> ReadOwnCoursesAsync(CancellationToken ct = default) =>
        BusinessAsync(HttpMethod.Get, "/v1/metier/mes-cours", null, null, ct);
    /// <summary>No automatic retry. If confirmation is lost, retry the same operation ID/body after reconnect.</summary>
    public Task<CentralSchoolBusinessResult> RegisterLearnerAsync(CentralSchoolStudentRegistration registration, Guid operationId, CancellationToken ct = default)
    {
        if (operationId == Guid.Empty) throw new ArgumentException("Identifiant stable d'opération requis.", nameof(operationId));
        return BusinessAsync(HttpMethod.Post, "/v1/metier/apprenants", registration, operationId, ct);
    }

    private async Task<CentralSchoolBusinessResult> BusinessAsync(HttpMethod method, string fixedPath,
        CentralSchoolStudentRegistration? body, Guid? operationId, CancellationToken ct)
    {
        await serial.WaitAsync(ct);
        try
        {
            if (session is not { } current || current.ExpiresUtc <= DateTimeOffset.UtcNow)
            { session = null; return new(401); }
            if (current.Identity.MustChangePassword) return new(403);
            using var request = new HttpRequestMessage(method, fixedPath);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", current.Token);
            if (body is not null)
            {
                request.Content = JsonContent.Create(body);
                request.Headers.Add("Idempotency-Key", operationId!.Value.ToString("N"));
            }
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            var status = (int)response.StatusCode;
            if (status == 401) session = null;
            if (!response.IsSuccessStatusCode) return new(status);
            const int maximum = 1024 * 1024;
            if (response.Content.Headers.ContentLength > maximum || response.Content.Headers.ContentType?.MediaType != "application/json")
                return new(502);
            await using var source = await response.Content.ReadAsStreamAsync(ct);
            using var memory = new MemoryStream();
            var buffer = new byte[8192];
            for (int read; (read = await source.ReadAsync(buffer, ct)) != 0;)
            {
                if (memory.Length + read > maximum) return new(502);
                memory.Write(buffer, 0, read);
            }
            var json = Encoding.UTF8.GetString(memory.ToArray());
            using var validated = System.Text.Json.JsonDocument.Parse(json);
            if (validated.RootElement.ValueKind is not (System.Text.Json.JsonValueKind.Array or System.Text.Json.JsonValueKind.Object))
                return new(502);
            var replayed = response.Headers.TryGetValues("Idempotent-Replayed", out var values) &&
                values.Any(v => string.Equals(v, "true", StringComparison.OrdinalIgnoreCase));
            return new(status, json, replayed);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or System.Text.Json.JsonException or TaskCanceledException)
        {
            return new(503);
        }
        finally { serial.Release(); }
    }

    public async Task SignOutAsync(CancellationToken ct = default)
    {
        await serial.WaitAsync(ct);
        try { await LogoutCoreAsync(ct); }
        finally { serial.Release(); }
    }

    private async Task LogoutCoreAsync(CancellationToken ct)
    {
        var previous = session;
        session = null; // never retain or reuse a previous school's token after switching schools
        if (previous is null) return;
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, "/v1/session/logout");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", previous.Token);
            using var response = await http.SendAsync(request, ct);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or TaskCanceledException) { }
    }

    public async ValueTask DisposeAsync()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        try { await SignOutAsync(timeout.Token); }
        catch (OperationCanceledException) { session = null; }
        http.Dispose();
        serial.Dispose();
    }
}
