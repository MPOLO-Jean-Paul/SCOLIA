using System.Net;
using System.Text;
using System.Text.Json;
using Scolia.Bureau.Api;

namespace Scolia.Bureau.Tests;

public sealed class SharedSchoolClientTests
{
    [Fact]
    public async Task Native_login_search_and_logout_use_the_existing_school_api()
    {
        var cookies = new CookieContainer();
        var actions = new List<string>();
        using var client = new SharedSchoolClient(cookies, new Stub(async request =>
        {
            var uri = Assert.IsType<Uri>(request.RequestUri);
            Assert.Equal("https://scolia-pro-web-mpolo-jean-pauls-projects.vercel.app", Assert.Single(request.Headers.GetValues("Origin")));
            Assert.Equal("scolia-pro-web-mpolo-jean-pauls-projects.vercel.app", uri.Host);
            Assert.Equal(HttpMethod.Post, request.Method);
            actions.Add(uri.AbsolutePath);
            var raw = await request.Content!.ReadAsStringAsync();
            using var body = JsonDocument.Parse(raw);
            if (uri.AbsolutePath == "/api/login")
            {
                Assert.Equal("institut-test", body.RootElement.GetProperty("slug").GetString());
                Assert.Equal("secretariat@example.invalid", body.RootElement.GetProperty("email").GetString());
                Assert.Equal("Fictif-2026!", body.RootElement.GetProperty("password").GetString());
                cookies.SetCookies(uri, "__Host-scolia_session=session-de-test; Secure; HttpOnly; Path=/");
                return JsonResponse(HttpStatusCode.OK, "{}");
            }
            Assert.NotNull(cookies.GetCookies(uri)["__Host-scolia_session"]);
            Assert.DoesNotContain("password", raw, StringComparison.Ordinal);
            if (uri.AbsolutePath == "/api/logout") return JsonResponse(HttpStatusCode.OK, "{}");
            Assert.Equal("Mbuyi", body.RootElement.GetProperty("q").GetString());
            Assert.Single(body.RootElement.EnumerateObject());
            return JsonResponse(HttpStatusCode.OK,
                """{"items":[{"nom":"MBUYI","postnom":"KABONGO","prenom":"Aline","anonymous_code":"ÉP42","promotion":"INF1"}],"more":false}""");
        }));

        await client.SignInAsync("institut-test", "secretariat@example.invalid", "Fictif-2026!", CancellationToken.None);
        var matches = await client.SearchAsync("Mbuyi", CancellationToken.None);
        await client.SignOutAsync(CancellationToken.None);

        var learner = Assert.Single(matches.Items);
        Assert.Equal("MBUYI KABONGO Aline", learner.Name);
        Assert.Equal("INF1 · ÉP42", learner.Detail);
        Assert.Equal(new[] { "/api/login", "/api/learner-search", "/api/logout" }, actions);
    }

    [Fact]
    public async Task An_html_protection_page_is_never_treated_as_a_school_session()
    {
        using var client = new SharedSchoolClient(new CookieContainer(), new Stub(_ =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized)
            {
                Content = new StringContent("<html>Authentication required</html>", Encoding.UTF8, "text/html"),
            })));
        var refused = await Assert.ThrowsAsync<ApiException>(() =>
            client.SignInAsync("institut-test", "secretariat@example.invalid", "Fictif-2026!", CancellationToken.None));
        Assert.Equal(503, refused.Status);
    }

    [Fact]
    public async Task The_vercel_redirect_requires_an_available_scolia_endpoint()
    {
        using var client = new SharedSchoolClient(new CookieContainer(), new Stub(_ =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.Found);
            response.Headers.Location = new Uri("https://vercel.com/login");
            return Task.FromResult(response);
        }));
        var refused = await Assert.ThrowsAsync<ApiException>(() =>
            client.SignInAsync("institut-test", "secretariat@example.invalid", "Fictif-2026!", CancellationToken.None));
        Assert.Contains("Vercel", refused.Message, StringComparison.Ordinal);
        Assert.Equal(503, refused.Status);
    }

    [Fact]
    public async Task A_json_success_without_a_school_cookie_does_not_log_in()
    {
        using var client = new SharedSchoolClient(new CookieContainer(), new Stub(_ =>
            Task.FromResult(JsonResponse(HttpStatusCode.OK, "{}"))));
        var refused = await Assert.ThrowsAsync<ApiException>(() =>
            client.SignInAsync("institut-test", "secretariat@example.invalid", "Fictif-2026!", CancellationToken.None));
        Assert.Equal(502, refused.Status);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, 401)]
    [InlineData(HttpStatusCode.Forbidden, 403)]
    public async Task The_servers_session_and_permission_errors_are_preserved(HttpStatusCode status, int expected)
    {
        using var client = new SharedSchoolClient(new CookieContainer(), new Stub(_ =>
            Task.FromResult(JsonResponse(status, """{"error":"Accès refusé."}"""))));
        var refused = await Assert.ThrowsAsync<ApiException>(() =>
            client.SearchAsync("Mbuyi", CancellationToken.None));
        Assert.Equal(expected, refused.Status);
    }

    private static HttpResponseMessage JsonResponse(HttpStatusCode status, string body) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private sealed class Stub(Func<HttpRequestMessage, Task<HttpResponseMessage>> handle) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            handle(request);
    }
}
