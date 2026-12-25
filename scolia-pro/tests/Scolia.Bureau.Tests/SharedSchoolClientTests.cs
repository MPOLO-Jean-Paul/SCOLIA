using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Scolia.Bureau.Api;
using Scolia.Bureau.ViewModels;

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

    [Theory]
    [InlineData(200, true, true)]
    [InlineData(200, true, false)]
    [InlineData(200, false, false)]
    [InlineData(401, false, false)]
    [InlineData(503, false, false)]
    public async Task Central_session_requires_confirmed_access_before_opening(int status, bool complete, bool registryAccess)
    {
        var cookies = new CookieContainer();
        var requests = new List<string>();
        using var client = new SharedSchoolClient(cookies, new Stub(async request =>
        {
            var uri = request.RequestUri!;
            requests.Add(uri.AbsolutePath);
            if (uri.AbsolutePath == "/api/login")
            {
                cookies.SetCookies(uri, "__Host-scolia_session=test; Secure; HttpOnly; Path=/");
                return JsonResponse(HttpStatusCode.OK, "{}");
            }
            Assert.Equal("{}", await request.Content!.ReadAsStringAsync());
            if (uri.AbsolutePath == "/api/logout") return JsonResponse(HttpStatusCode.OK, "{}");
            Assert.Equal("/api/pointage-context", uri.AbsolutePath);
            return JsonResponse((HttpStatusCode)status, complete ? JsonSerializer.Serialize(new
            {
                today = "2026-12-21", name = "", available = false, writable = true,
                canReadRegistry = registryAccess, canConfigure = false, recorded = false,
            }) : "{}");
        }));
        var opening = client.OpenSessionAsync("ecole", "test@example.invalid", "Fictif-2026!", CancellationToken.None);
        if (complete)
        {
            Assert.Equal(registryAccess, (await opening).CanReadRegistry);
            Assert.Equal(new[] { "/api/login", "/api/pointage-context" }, requests);
        }
        else
        {
            var error = await Assert.ThrowsAsync<ApiException>(() => opening);
            Assert.Equal(status == 200 ? 502 : status, error.Status);
            Assert.Equal(new[] { "/api/login", "/api/pointage-context", "/api/logout" }, requests);
        }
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

    [Fact]
    public async Task The_workbook_is_sent_as_binary_and_the_preview_requires_a_separate_confirmation()
    {
        byte[] workbook = [0x50, 0x4b, 0x03, 0x04];
        var actions = new List<string>();
        using var client = new SharedSchoolClient(new CookieContainer(), new Stub(async request =>
        {
            Assert.Equal("/api/registry-import", request.RequestUri!.AbsolutePath);
            Assert.Equal("application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", request.Content!.Headers.ContentType?.MediaType);
            Assert.Equal(workbook, await request.Content.ReadAsByteArrayAsync());
            actions.Add(request.RequestUri.Query);
            return JsonResponse(HttpStatusCode.OK, request.RequestUri.Query == "?mode=preview"
                ? """{"applied":false,"students":1,"receipts":2,"allocations":3}"""
                : """{"applied":true,"students":1,"receipts":2,"allocations":3}""");
        }));

        var preview = await client.ImportRegistryAsync(workbook, apply: false, CancellationToken.None);
        Assert.False(preview.Applied);
        Assert.Equal(2, preview.Receipts);
        Assert.Equal(["?mode=preview"], actions);
        Assert.True((await client.ImportRegistryAsync(workbook, apply: true, CancellationToken.None)).Applied);
        Assert.Equal(["?mode=preview", "?mode=apply"], actions);
    }

    [Fact]
    public async Task The_client_rejects_an_applied_response_to_a_workbook_preview()
    {
        using var client = new SharedSchoolClient(new CookieContainer(), new Stub(_ =>
            Task.FromResult(JsonResponse(HttpStatusCode.OK, """{"applied":true}"""))));
        var refused = await Assert.ThrowsAsync<ApiException>(() =>
            client.ImportRegistryAsync([0x50, 0x4b], apply: false, CancellationToken.None));
        Assert.Equal(502, refused.Status);
    }

    [Theory]
    [InlineData("", false)]
    [InlineData("""<x:sheet name="PAIEMENTS"/>""", false)]
    [InlineData("""<x:sheet name="PAIEMENTS"/><x:sheet name="AFFECTATIONS"/>""", true)]
    public async Task The_central_export_requires_both_financial_sheets(string financialSheets, bool accepted)
    {
        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        using (var xml = new StreamWriter(zip.CreateEntry("xl/workbook.xml").Open()))
            await xml.WriteAsync($"""
                <x:workbook xmlns:x="http://schemas.openxmlformats.org/spreadsheetml/2006/main">
                  <x:sheets><x:sheet name="APPRENANTS"/>{financialSheets}</x:sheets>
                </x:workbook>
                """);

        var bytes = stream.ToArray();
        var scopes = new List<(string? Query, string? Promotion, string? Month)>();
        using var client = new SharedSchoolClient(new CookieContainer(), new Stub(async request =>
        {
            Assert.Equal("/api/registry-export", request.RequestUri!.AbsolutePath);
            using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync());
            Assert.Equal(2, body.RootElement.GetProperty("version").GetInt32());
            var root = body.RootElement;
            scopes.Add((root.GetProperty("q").GetString(), root.GetProperty("promotion").GetString(),
                root.GetProperty("month").GetString()));
            var content = new ByteArrayContent(bytes);
            content.Headers.ContentType = new MediaTypeHeaderValue("application/vnd.openxmlformats-officedocument.spreadsheetml.sheet");
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
        }));

        if (accepted)
        {
            Assert.Equal(bytes, await client.RegistryWorkbookAsync("KAB", "INF1", "2026-10", CancellationToken.None));
            Assert.Equal(bytes, await client.YearWorkbookAsync(CancellationToken.None));
            Assert.Equal(("KAB", "INF1", "2026-10"), scopes[0]);
            Assert.Equal("", scopes[1].Query);
            Assert.Null(scopes[1].Promotion);
            Assert.Null(scopes[1].Month);
            return;
        }
        var error = await Assert.ThrowsAsync<ApiException>(() => client.RegistryWorkbookAsync("", null, null, CancellationToken.None));
        Assert.Equal(409, error.Status);
        Assert.Contains("sans les paiements", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Registry_keeps_pagination_and_export_on_the_filters_that_were_applied()
    {
        var cookies = new CookieContainer();
        var pages = new List<(int Page, string? Month)>();
        var exports = new List<string?>();
        using var client = new SharedSchoolClient(cookies, new Stub(async request =>
        {
            switch (request.RequestUri!.AbsolutePath)
            {
                case "/api/login":
                    cookies.SetCookies(request.RequestUri, "__Host-scolia_session=test; Secure; HttpOnly; Path=/");
                    return JsonResponse(HttpStatusCode.OK, "{}");
                case "/api/pointage-context":
                    return JsonResponse(HttpStatusCode.OK, """
                        {"today":"2026-10-12","name":"","available":false,"writable":true,"canReadRegistry":true,"canConfigure":false}
                        """);
                case "/api/logout": return JsonResponse(HttpStatusCode.OK, "{}");
            }
            using var json = JsonDocument.Parse(await request.Content!.ReadAsStringAsync());
            var month = json.RootElement.GetProperty("month").GetString();
            if (request.RequestUri.AbsolutePath == "/api/registry-export")
            {
                exports.Add(month);
                return JsonResponse(HttpStatusCode.ServiceUnavailable, "{}");
            }
            Assert.Equal("/api/learner-registry", request.RequestUri.AbsolutePath);
            var page = json.RootElement.GetProperty("page").GetInt32();
            pages.Add((page, month));
            return JsonResponse(HttpStatusCode.OK, $$"""
                {"year":{"label":"2026-2027","start":"2026-09-01","end":"2027-06-30"},"promotions":[],"counts":[],"items":[],"total":80,"page":{{page}},"more":true,"canExport":true}
                """);
        }));
        await using var registry = new SharedSchoolViewModel(() => { }, (_, _, _) => Task.FromResult<string?>("test.xlsx"),
            createClient: () => client) { School = "ecole", Email = "test@example.invalid", Password = "Fictif" };
        await registry.SignIn.ExecuteAsync();
        Assert.True(registry.CanNext);

        registry.Month = Assert.Single(registry.Months, m => m.Value == "2026-10");
        Assert.True(registry.FiltersPending);
        Assert.False(registry.CanNext);
        Assert.False(registry.CanExportResults);
        await registry.Next.ExecuteAsync();
        await registry.Export.ExecuteAsync();
        Assert.Single(pages);
        Assert.Empty(exports);
        await registry.ExportYear.ExecuteAsync();
        Assert.Null(Assert.Single(exports));

        await registry.Search.ExecuteAsync();
        Assert.False(registry.FiltersPending);
        await registry.Next.ExecuteAsync();
        await registry.Export.ExecuteAsync();
        Assert.Equal([(1, null), (1, "2026-10"), (2, "2026-10")], pages);
        Assert.Equal([null, "2026-10"], exports);

        await registry.ResetFilters.ExecuteAsync();
        Assert.False(registry.HasFilters);
        Assert.Equal((1, (string?)null), pages[^1]);
    }

    [Fact]
    public async Task Personal_attendance_opens_native_context_and_does_not_open_the_registry()
    {
        var cookies = new CookieContainer();
        var paths = new List<string>();
        using var client = new SharedSchoolClient(cookies, new Stub(request =>
        {
            var path = request.RequestUri!.AbsolutePath;
            paths.Add(path);
            if (path == "/api/login")
            {
                cookies.SetCookies(request.RequestUri, "__Host-scolia_session=test; Secure; HttpOnly; Path=/");
                return Task.FromResult(JsonResponse(HttpStatusCode.OK, "{}"));
            }
            if (path == "/api/logout") return Task.FromResult(JsonResponse(HttpStatusCode.OK, "{}"));
            Assert.Equal("/api/pointage-context", path);
            return Task.FromResult(JsonResponse(HttpStatusCode.OK, """
                {"staff_id":"b3a25216-a879-4b04-86cf-cdfa13bc1493","today":"2026-12-23","name":"DEMO","available":true,"writable":true,"canReadRegistry":true,"canConfigure":false,"recorded":false,"radius":50}
                """));
        }));
        await using var vm = new SharedSchoolViewModel(() => { }, openPointage: true, createClient: () => client)
        { School = "ecole", Email = "demo@example.invalid", Password = "Fictif" };
        Assert.Equal("Mon pointage", vm.Heading);
        await vm.SignIn.ExecuteAsync();
        Assert.True(vm.PointageShown);
        Assert.False(vm.RegistryShown);
        Assert.False(vm.HasRegistryAccess);
        Assert.True(vm.CanCheck);
        Assert.False(vm.CanSign);
        Assert.Empty(vm.Password);
        await vm.ShowRegistry.ExecuteAsync();
        Assert.True(vm.PointageShown);
        Assert.Equal(new[] { "/api/login", "/api/pointage-context" }, paths);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Attendance_settings_require_central_authorization_and_send_radius_with_fresh_gps(bool allowed)
    {
        var cookies = new CookieContainer();
        var savedRadius = (int?)null;
        var fixes = 0;
        using var client = new SharedSchoolClient(cookies, new Stub(async request =>
        {
            switch (request.RequestUri!.AbsolutePath)
            {
                case "/api/login":
                    cookies.SetCookies(request.RequestUri, "__Host-scolia_session=test; Secure; HttpOnly; Path=/");
                    return JsonResponse(HttpStatusCode.OK, "{}");
                case "/api/logout": return JsonResponse(HttpStatusCode.OK, "{}");
                case "/api/pointage-context":
                    return JsonResponse(HttpStatusCode.OK, JsonSerializer.Serialize(new
                    {
                        today = "2026-12-23", name = "DEMO", available = false, writable = true,
                        canReadRegistry = true, canConfigure = allowed, recorded = false, radius = savedRadius
                    }));
                case "/api/staff-geofence-configure":
                    Assert.True(allowed);
                    using (var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync()))
                    {
                        var root = body.RootElement;
                        savedRadius = root.GetProperty("radius").GetInt32();
                        Assert.Equal(-11.6, root.GetProperty("latitude").GetDouble());
                        Assert.Equal(27.4, root.GetProperty("longitude").GetDouble());
                        Assert.Equal(4, root.GetProperty("accuracy").GetDouble());
                        Assert.Equal("Fictif", root.GetProperty("password").GetString());
                    }
                    return JsonResponse(HttpStatusCode.OK, "{}");
                default: throw new InvalidOperationException("Requête non autorisée : " + request.RequestUri.AbsolutePath);
            }
        }));
        await using var vm = new SharedSchoolViewModel(() => { }, createClient: () => client,
            administerAttendance: true, locate: (maximumError, _) =>
            {
                fixes++;
                Assert.Equal(10, maximumError);
                return Task.FromResult(new Scolia.Bureau.Infrastructure.StaffLocationFix(-11.6, 27.4, 4, 1766486400000));
            }) { School = "ecole", Email = "admin@example.invalid", Password = "Fictif" };
        await vm.SignIn.ExecuteAsync();
        Assert.Equal("Administrer les présences", vm.Heading);
        Assert.True(vm.AttendanceAdministration);
        Assert.False(vm.HasRegistryAccess);
        Assert.False(vm.CanCheck);
        Assert.Equal(allowed, vm.CanConfigure);
        vm.Radius = "51"; vm.ConfirmZone = true; vm.ZonePassword = "Fictif";
        await vm.ConfigureZone.ExecuteAsync();
        Assert.Null(savedRadius);
        Assert.Equal(0, fixes);
        vm.Radius = "30"; vm.ConfirmZone = true; vm.ZonePassword = "Fictif";
        await vm.ConfigureZone.ExecuteAsync();
        Assert.Equal(allowed ? 30 : (int?)null, savedRadius);
        Assert.Equal(allowed ? 1 : 0, fixes);
        if (allowed)
        {
            Assert.Contains("30 m", vm.PointageStatus);
            Assert.Empty(vm.ZonePassword);
        }
    }

    [Theory]
    [InlineData(5, true, true)]
    [InlineData(7, true, false)]
    [InlineData(4, false, false)]
    public async Task Pointage_respects_zone_precision_and_refuses_unvalidated_location(double accuracy, bool serverAllows, bool canSign)
    {
        var cookies = new CookieContainer();
        var checks = 0;
        using var client = new SharedSchoolClient(cookies, new Stub(request =>
        {
            switch (request.RequestUri!.AbsolutePath)
            {
                case "/api/login":
                    cookies.SetCookies(request.RequestUri, "__Host-scolia_session=test; Secure; HttpOnly; Path=/");
                    return Task.FromResult(JsonResponse(HttpStatusCode.OK, "{}"));
                case "/api/logout": return Task.FromResult(JsonResponse(HttpStatusCode.OK, "{}"));
                case "/api/pointage-context":
                    return Task.FromResult(JsonResponse(HttpStatusCode.OK, """
                        {"staff_id":"b3a25216-a879-4b04-86cf-cdfa13bc1493","today":"2026-12-23","name":"DEMO","available":true,"writable":true,"canReadRegistry":false,"canConfigure":false,"recorded":false,"radius":15}
                        """));
                case "/api/staff-location-check":
                    checks++;
                    return Task.FromResult(JsonResponse(serverAllows ? HttpStatusCode.OK : HttpStatusCode.Forbidden,
                        serverAllows ? "{}" : """{"error":"Hors de la zone autorisée."}"""));
                default: throw new InvalidOperationException("Requête inattendue.");
            }
        }));
        await using var vm = new SharedSchoolViewModel(() => { }, openPointage: true, createClient: () => client,
            locate: (maximumError, _) =>
            {
                Assert.Equal(5.0, maximumError);
                return Task.FromResult(new Scolia.Bureau.Infrastructure.StaffLocationFix(-11.6, 27.4, accuracy, 1766486400000));
            }) { School = "ecole", Email = "test@example.invalid", Password = "Fictif" };
        await vm.SignIn.ExecuteAsync();
        await vm.CheckPosition.ExecuteAsync();
        Assert.Equal(accuracy <= 5 ? 1 : 0, checks);
        Assert.Equal(canSign, vm.CanSign);
    }

    private static HttpResponseMessage JsonResponse(HttpStatusCode status, string body) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private sealed class Stub(Func<HttpRequestMessage, Task<HttpResponseMessage>> handle) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            handle(request);
    }
}
