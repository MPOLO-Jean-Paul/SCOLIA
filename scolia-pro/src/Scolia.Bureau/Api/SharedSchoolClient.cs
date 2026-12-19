using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Serialization;
using Scolia.Domain.Common;

namespace Scolia.Bureau.Api;

public sealed record SharedLearner(string Nom, string Postnom, string Prenom, string? Promotion,
    [property: JsonPropertyName("anonymous_code")] string? AnonymousCode)
{
    public string Name => string.Join(" ", Nom, Postnom, Prenom);
    public string Detail => $"{Promotion ?? "Sans promotion"} · {AnonymousCode ?? "Code à attribuer"}";
}

internal sealed record SharedLearners(IReadOnlyList<SharedLearner> Items, bool More);

/// <summary>Session scolaire émise par le portail, limitée au client natif et gardée en mémoire.</summary>
internal sealed class SharedSchoolClient : IDisposable
{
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

    public async Task<SharedLearners> SearchAsync(string query, CancellationToken cancellationToken)
    {
        using var response = await SendAsync("learner-search", new { q = query }, cancellationToken);
        var results = await response.Content.ReadFromJsonAsync<SharedLearners>(Json.Options, cancellationToken);
        return results is { Items: { Count: <= 50 } }
            ? results : throw new ApiException("La réponse du registre est invalide.", 502);
    }

    public async Task SignOutAsync(CancellationToken cancellationToken)
    {
        using var response = await SendAsync("logout", new { }, cancellationToken);
    }

    private async Task<HttpResponseMessage> SendAsync(string action, object payload, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"api/{action}")
        {
            Content = JsonContent.Create(payload),
        };
        // Le portail vérifie l’origine sur toutes ses actions JSON.
        request.Headers.Add("Origin", Origin.GetLeftPart(UriPartial.Authority));
        var response = await http.SendAsync(request, cancellationToken);
        if (response.Headers.Location is { IsAbsoluteUri: true, IdnHost: "vercel.com" } &&
            (int)response.StatusCode is >= 300 and < 400)
        {
            response.Dispose();
            throw new ApiException("Le déploiement Vercel redirige vers sa connexion. L’API centrale doit être accessible à SCOLIA.", 503);
        }
        if (response.Content.Headers.ContentType?.MediaType != "application/json")
        {
            response.Dispose();
            throw new ApiException("L’API du portail central est indisponible pour cette application.", 503);
        }
        if (response.IsSuccessStatusCode) return response;

        var status = (int)response.StatusCode;
        response.Dispose();
        var message = status switch
        {
            401 when action == "login" => "Vérifiez l’identifiant de l’établissement, l’e-mail et le mot de passe.",
            401 => "Votre session centrale a expiré. Reconnectez-vous.",
            403 => "Votre compte ne peut pas consulter le registre des apprenants.",
            423 => "L’établissement est indisponible sur le service central.",
            429 => "Trop de tentatives. Réessayez dans quinze minutes.",
            _ => "Le service central ne peut pas traiter la demande pour le moment.",
        };
        throw new ApiException(message, status);
    }

    public void Dispose() => http.Dispose();
}
