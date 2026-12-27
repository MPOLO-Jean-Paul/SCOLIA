using System.Net.Http.Json;
using Scolia.Bureau.Infrastructure;
using Scolia.Domain.School;

namespace Scolia.Bureau.Api;

/// <summary>Local recipe transport only; production needs attested TLS/relay, explicit authority and lifecycle wiring.</summary>
public sealed class BootstrapRecipeTransport : IBootstrapTransport, IDisposable
{
    private readonly HttpClient http;

    public BootstrapRecipeTransport(Uri origin)
    {
        if (!origin.IsAbsoluteUri || origin.Scheme != "http" || origin.Host != "127.0.0.1" ||
            origin.AbsolutePath != "/" || origin.Port is < 1024 or > 65535 || origin.UserInfo.Length != 0 ||
            origin.Query.Length != 0 || origin.Fragment.Length != 0)
            throw new ArgumentException("Origine de recette locale uniquement.");
        http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseProxy = false, UseCookies = false })
        { BaseAddress = origin, Timeout = TimeSpan.FromSeconds(10) };
    }

    public async Task<BootstrapAcknowledgment> StageAsync(SignedBootstrapOperation operation, CancellationToken cancellationToken)
    {
        using var response = await http.PostAsJsonAsync("/v1/bootstrap/stage", operation, cancellationToken);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<BootstrapAcknowledgment>(cancellationToken: cancellationToken)
            ?? throw new IOException("Accusé de bootstrap absent.");
    }

    public void Dispose() => http.Dispose();
}
