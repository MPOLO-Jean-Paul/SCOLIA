using System.Net;
using System.Text;
using Scolia.Bureau.Api;

namespace Scolia.Bureau.Tests;

public sealed class CentralAcademicCatalogClientTests
{
    private const string Jwt = "sessionheader.sessionpayload.sessionsignaturetest";
    private static readonly Uri Origin = new("https://central-staging.example/");
    private const string Year = "10000000-0000-4000-8000-000000000001";
    private const string Valid = """
        {"school_id":"school-a","years":[{"id":"10000000-0000-4000-8000-000000000001","label":"2026-2027",
        "start_date":"2026-09-01","end_date":"2027-06-30","status":"Open","is_current":true,
        "periods":[{"id":"20000000-0000-4000-8000-000000000001","order":1,"name":"Septembre",
        "month":9,"calendar_year":2026,"due_date":"2026-10-06"}]}],
        "next":"10000000-0000-4000-8000-000000000001","has_more":false}
        """;

    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> reply) : HttpMessageHandler
    {
        public int Calls { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Calls++;
            return Task.FromResult(reply(request));
        }
    }

    private static HttpResponseMessage Reply(string body, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    [Fact]
    public async Task Read_only_calendar_validates_the_page_and_sends_only_to_https()
    {
        var handler = new Handler(request =>
        {
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Equal("/v1/catalog/academic-years", request.RequestUri?.AbsolutePath);
            Assert.Equal("?after=&limit=20", request.RequestUri?.Query);
            Assert.Equal("Bearer " + Jwt, request.Headers.Authorization?.ToString());
            return Reply(Valid);
        });
        using var client = new CentralAcademicCatalogClient(handler);
        var result = await client.ReadAsync(Origin, Jwt);
        Assert.Equal("school-a", result.SchoolId);
        var year = Assert.Single(result.Years);
        Assert.Equal(Guid.Parse(Year), result.Next);
        Assert.Equal(new DateOnly(2026, 10, 6), Assert.Single(year.Periods).DueDate);
        Assert.True(year.IsCurrent);
        Assert.False(result.HasMore);
    }

    [Fact]
    public async Task Invalid_dates_periods_and_cursors_are_rejected()
    {
        foreach (var body in new[]
        {
            Valid.Replace("2026-10-06", "2026-02-30"),
            Valid.Replace("\"month\":9", "\"month\":13"),
            Valid.Replace("\"next\":\"" + Year + "\"", "\"next\":\"\""),
            Valid.Replace("\"has_more\":false", "\"has_more\":true"),
        })
        {
            using var client = new CentralAcademicCatalogClient(new Handler(_ => Reply(body)));
            await Assert.ThrowsAsync<InvalidDataException>(() => client.ReadAsync(Origin, Jwt));
        }
    }

    [Fact]
    public async Task Revoked_access_is_not_an_empty_success_and_http_is_refused()
    {
        var handler = new Handler(_ => Reply("{}", HttpStatusCode.Forbidden));
        using var client = new CentralAcademicCatalogClient(handler);
        await Assert.ThrowsAsync<ArgumentException>(() =>
            client.ReadAsync(new Uri("http://central-staging.example/"), Jwt));
        Assert.Equal(0, handler.Calls);
        var denied = await Assert.ThrowsAsync<CentralPairingException>(() => client.ReadAsync(Origin, Jwt));
        Assert.Equal(403, denied.Status);
        Assert.Equal(1, handler.Calls);
    }
}
