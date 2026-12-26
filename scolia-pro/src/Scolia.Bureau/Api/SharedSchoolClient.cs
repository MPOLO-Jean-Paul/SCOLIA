using System.Net;
using System.Net.Http.Json;
using System.Net.Http.Headers;
using System.Text.Json.Serialization;
using Scolia.Domain.Common;
using Scolia.Bureau.Infrastructure;

namespace Scolia.Bureau.Api;

public sealed record SharedLearner(string Nom, string Postnom, string Prenom, string? Promotion,
    [property: JsonPropertyName("anonymous_code")] string? AnonymousCode,
    [property: JsonPropertyName("enrolled_on")] DateOnly? EnrolledOn = null)
{
    public string Name => string.Join(" ", Nom, Postnom, Prenom);
    public string Detail => $"{Promotion ?? "Sans promotion"} · {AnonymousCode ?? "Code à attribuer"}";
}

internal sealed record SharedLearners(IReadOnlyList<SharedLearner> Items, bool More);
internal sealed record SharedYear(string Label, DateOnly Start, DateOnly End);
internal sealed record SharedPromotion(string Id, string Code, string Name);
internal sealed record SharedRegistry(SharedYear Year, IReadOnlyList<SharedPromotion> Promotions,
    IReadOnlyList<PromotionCount> Counts, int Total, int Page, IReadOnlyList<SharedLearner> Items, bool More, bool CanExport, bool CanImport = false);
internal sealed record SharedRegistryImport(bool Applied, int Promotions, int Students, int Enrollments, int Fees, int Receipts, int Allocations,
    int AlreadyPresent);
internal sealed record PointageDay(string Status, string? Entry);
internal sealed record PointageContext([property: JsonPropertyName("staff_id")] Guid? StaffId, string Name,
    DateOnly Today, bool? Available, bool Recorded, int? Radius, [property: JsonRequired] bool Writable, [property: JsonRequired] bool CanConfigure, [property: JsonRequired] bool CanReadRegistry,
    PointageDay? Day);

/// <summary>Session scolaire émise par le portail, limitée au client natif et gardée en mémoire.</summary>
internal sealed class SharedSchoolClient : IDisposable
{
    private const string WorkbookContentType = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";
    private const int WorkbookLimit = 4 * 1024 * 1024;
    private static readonly Uri Origin = new(SchoolPortal.NativeApiOrigin);
    private readonly CookieContainer cookies;
    private readonly HttpClient http;

    public SharedSchoolClient() : this(new CookieContainer()) { }

    private SharedSchoolClient(CookieContainer cookies) : this(cookies, new HttpClientHandler
    {
        AllowAutoRedirect = false,
        UseCookies = true,
        CookieContainer = cookies,
    }) { }

    internal SharedSchoolClient(CookieContainer cookies, HttpMessageHandler handler)
    {
        this.cookies = cookies;
        http = new HttpClient(handler)
        {
            BaseAddress = Origin,
            Timeout = TimeSpan.FromSeconds(20),
            MaxResponseContentBufferSize = 256 * 1024,
        };
    }

    public async Task SignInAsync(string school, string email, string password, CancellationToken cancellationToken)
    {
        using var response = await SendAsync("login", new { slug = school, email, password }, cancellationToken);
        if (string.IsNullOrWhiteSpace(cookies.GetCookies(Origin)["__Host-scolia_session"]?.Value))
            throw new ApiException("Le portail n’a pas ouvert de session scolaire.", 502);
    }

    public async Task<PointageContext> OpenSessionAsync(string school, string email, string password, CancellationToken ct)
    {
        await SignInAsync(school, email, password, ct);
        try
        {
            var access = await PointageAsync(ct);
            ct.ThrowIfCancellationRequested();
            return access;
        }
        catch
        {
            // A cookie was issued but the session was never handed to the view.
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            try { await SignOutAsync(timeout.Token); }
            catch (Exception e) when (e is ApiException or System.IO.IOException or HttpRequestException or OperationCanceledException or InvalidOperationException) { }
            throw;
        }
    }

    public async Task<SharedLearners> SearchAsync(string query, CancellationToken cancellationToken)
    {
        using var response = await SendAsync("learner-search", new { q = query }, cancellationToken);
        var results = await response.Content.ReadFromJsonAsync<SharedLearners>(Json.Options, cancellationToken);
        return results is { Items: { Count: <= 50 } }
            ? results : throw new ApiException("La réponse du registre est invalide.", 502);
    }

    public Task<SharedRegistry> RegistryAsync(string term, string? promotion, string? month, int page, CancellationToken ct) =>
        ReadAsync<SharedRegistry>("learner-registry", new { q = term, promotion, month, page }, ct);

    public async Task<PointageContext> PointageAsync(CancellationToken ct)
    {
        PointageContext access;
        try { access = await ReadAsync<PointageContext>("pointage-context", new { }, ct); }
        catch (System.Text.Json.JsonException)
        {
            throw new ApiException("Réponse de session incomplète. Réessayez de vous connecter.", 502);
        }
        if (access.Today == default || access.Available is null || access.Name is null)
            throw new ApiException("Le serveur n’a pas confirmé les droits de ce compte. Réessayez.", 502);
        return access;
    }

    public Task<byte[]> YearWorkbookAsync(CancellationToken ct) =>
        RegistryWorkbookAsync("", null, null, ct);

    public async Task<byte[]> RegistryWorkbookAsync(string term, string? promotion, string? month, CancellationToken ct)
    {
        using var response = await SendAsync("registry-export", new { q = term, promotion, month, version = 2 }, ct, workbook: true);
        if (response.Content.Headers.ContentLength > WorkbookLimit)
            throw new ApiException("Classeur volumineux. Choisissez une promotion ou un mois.", 413);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(45));
        await using var source = await response.Content.ReadAsStreamAsync(timeout.Token);
        using var buffer = new MemoryStream();
        var chunk = new byte[8192];
        int read;
        while ((read = await source.ReadAsync(chunk, timeout.Token)) != 0)
        {
            if (buffer.Length + read > WorkbookLimit) throw new ApiException("Classeur trop volumineux.", 413);
            buffer.Write(chunk, 0, read);
        }
        if (buffer.Length == 0) throw new ApiException("Le classeur reçu est vide.", 502);
        var data = buffer.ToArray();
        RegistryWorkbook.RequirePaymentSheets(data);
        return data;
    }

    public async Task<SharedRegistryImport> ImportRegistryAsync(byte[] data, bool apply, CancellationToken ct)
    {
        if (data.Length is 0 or > WorkbookLimit)
            throw new ApiException("Choisissez un classeur SCOLIA de 4 Mo maximum.", 413);
        using var content = new ByteArrayContent(data);
        content.Headers.ContentType = new MediaTypeHeaderValue(WorkbookContentType);
        var mode = apply ? "apply" : "preview";
        using var response = await SendContentAsync($"registry-import?mode={mode}", content, ct);
        var report = await response.Content.ReadFromJsonAsync<SharedRegistryImport>(Json.Options, ct);
        return report is not null && report.Applied == apply
            ? report : throw new ApiException("Le serveur n’a pas confirmé l’état de l’import.", 502);
    }

    public async Task AttendanceActionAsync(string action, Guid? staff, StaffLocationFix fix, string? kind,
        int? radius, string? password, CancellationToken ct)
    {
        using var response = await SendAsync(action, new
        {
            staff_id = staff,
            latitude = fix.Latitude,
            longitude = fix.Longitude,
            accuracy = fix.Accuracy,
            measuredAt = fix.MeasuredAt,
            kind, radius, password, confirm = radius.HasValue ? "yes" : null,
        }, ct);
    }

    private async Task<T> ReadAsync<T>(string action, object body, CancellationToken ct)
    {
        using var response = await SendAsync(action, body, ct);
        return await response.Content.ReadFromJsonAsync<T>(Json.Options, ct)
            ?? throw new ApiException("Réponse incomplète du service central.", 502);
    }

    public async Task SignOutAsync(CancellationToken cancellationToken)
    {
        using var response = await SendAsync("logout", new { }, cancellationToken);
    }

    private async Task<HttpResponseMessage> SendAsync(string action, object payload, CancellationToken cancellationToken, bool workbook = false)
    {
        using var content = JsonContent.Create(payload);
        return await SendContentAsync(action, content, cancellationToken, workbook);
    }

    private async Task<HttpResponseMessage> SendContentAsync(string action, HttpContent content, CancellationToken cancellationToken, bool workbook = false)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"api/{action}")
        {
            Content = content,
        };
        // Le portail vérifie l’origine sur toutes ses actions JSON.
        request.Headers.Add("Origin", Origin.GetLeftPart(UriPartial.Authority));
        var response = await http.SendAsync(request, workbook ? HttpCompletionOption.ResponseHeadersRead
            : HttpCompletionOption.ResponseContentRead, cancellationToken);
        if (response.Headers.Location is { IsAbsoluteUri: true, IdnHost: "vercel.com" } &&
            (int)response.StatusCode is >= 300 and < 400)
        {
            response.Dispose();
            throw new ApiException("Le déploiement Vercel redirige vers sa connexion. L’API centrale doit être accessible à SCOLIA.", 503);
        }
        var mediaType = response.Content.Headers.ContentType?.MediaType;
        if (workbook && response.IsSuccessStatusCode &&
            mediaType == WorkbookContentType) return response;
        if (mediaType != "application/json" || workbook && response.IsSuccessStatusCode)
        {
            response.Dispose();
            throw new ApiException("L’API du portail central est indisponible pour cette application.", 503);
        }
        if (response.IsSuccessStatusCode) return response;

        using (response)
        {
        var status = (int)response.StatusCode;
        var message = status switch
        {
            401 when action == "login" => "Vérifiez l’identifiant de l’établissement, l’e-mail et le mot de passe.",
            401 => "Votre session centrale a expiré. Reconnectez-vous.",
            403 when action == "login" => "Le serveur a refusé la connexion. Vérifiez l’adresse du service central.",
            403 => "Votre compte ne peut pas consulter le registre des apprenants.",
            423 when action == "login" => "Le service central doit être initialisé par JP Services.",
            423 => "L’établissement est indisponible sur le service central.",
            429 => "Trop de tentatives. Réessayez dans quinze minutes.",
            413 when action.StartsWith("registry-import", StringComparison.Ordinal) => "Classeur volumineux. Importez une promotion ou un mois à la fois.",
            413 => "Classeur volumineux. Exportez une promotion ou un mois à la fois.",
            _ => "Le service central ne peut pas traiter la demande pour le moment.",
        };
        if ((action.StartsWith("staff-", StringComparison.Ordinal) || action is "learner-registry" or "registry-export" ||
             action.StartsWith("registry-import", StringComparison.Ordinal)) &&
            status is 400 or 403 or 404 or 409 or 413 && response.Content.Headers.ContentLength is null or (> 0 and <= 2048))
        {
            try
            {
                var error = await response.Content.ReadFromJsonAsync<ApiError>(Json.Options, cancellationToken);
                if (error?.Error is { Length: > 0 and <= 300 } detail) message = detail;
            }
            catch (System.Text.Json.JsonException) { }
        }
        throw new ApiException(message, status);
        }
    }

    private sealed record ApiError(string Error);

    public void Dispose() => http.Dispose();
}
