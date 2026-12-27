using System.Text.Json.Nodes;
using System.Net;
using System.Text;
using Scolia.Bureau.Api;
using Scolia.Bureau.Infrastructure;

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

    [Fact]
    public async Task Cache_survives_restart_and_network_failure_but_not_explicit_refusal()
    {
        var folder = Path.Combine(Path.GetTempPath(), "scolia-calendar-" + Guid.NewGuid().ToString("N"));
        var server = new Uri("https://school.example/");
        try
        {
            var store = new OfflineStore(server, folder) { User = "SECRETARIAT" };
            using (var first = new CentralAcademicCatalogReplica(store, store.User, "school-a", Origin,
                new Handler(_ => Reply(Valid))))
            {
                Assert.NotNull(await first.RefreshAsync(Jwt));
            }
            var reopened = new OfflineStore(server, folder) { User = "SECRETARIAT" };
            using (var offline = new CentralAcademicCatalogReplica(reopened, reopened.User, "school-a", Origin,
                new Handler(_ => throw new HttpRequestException("réseau coupé"))))
            {
                await Assert.ThrowsAsync<HttpRequestException>(() => offline.RefreshAsync(Jwt));
                Assert.Equal("2026-2027", Assert.Single(offline.Local()!.Years).Label);
            }
            using (var forbidden = new CentralAcademicCatalogReplica(reopened, reopened.User, "school-a", Origin,
                new Handler(_ => Reply("{}", HttpStatusCode.Forbidden))))
            {
                await Assert.ThrowsAsync<CentralPairingException>(() => forbidden.RefreshAsync(Jwt));
                Assert.Null(forbidden.Local());
            }
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            if (Directory.Exists(folder)) Directory.Delete(folder, true);
        }
    }

    [Fact]
    public async Task Wrong_school_and_incomplete_response_cannot_replace_local_calendar()
    {
        var folder = Path.Combine(Path.GetTempPath(), "scolia-calendar-scope-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new OfflineStore(new Uri("https://school.example/"), folder) { User = "SECRETARIAT" };
            var response = Valid;
            using var replica = new CentralAcademicCatalogReplica(store, store.User, "school-a", Origin,
                new Handler(_ => Reply(response)));
            var original = await replica.RefreshAsync(Jwt);
            response = Valid.Replace("school-a", "school-b");
            await Assert.ThrowsAsync<InvalidDataException>(() => replica.RefreshAsync(Jwt));
            Assert.Equal(original!.SavedAt, replica.Local()!.SavedAt);
            response = """{"school_id":"school-a","years":[],"next":"","has_more":false}""";
            Assert.Null(await replica.RefreshAsync(Jwt));
            Assert.Equal(original.SavedAt, replica.Local()!.SavedAt);
            response = """{"school_id":"school-a","revision":12,"years":[],"next":"","has_more":false}""";
            Assert.Empty((await replica.RefreshAsync(Jwt))!.Years);
            Assert.Empty(replica.Local()!.Years);
            using var otherSchool = new CentralAcademicCatalogReplica(store, store.User, "school-b", Origin);
            Assert.Null(otherSchool.Local());
            using var otherOrigin = new CentralAcademicCatalogReplica(store, store.User, "school-a",
                new Uri("https://other-central.example/"));
            Assert.Null(otherOrigin.Local());
            store.InvalidateReadSnapshotsFor(store.User);
            Assert.Null(replica.Local());
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            if (Directory.Exists(folder)) Directory.Delete(folder, true);
        }
    }


    [Fact]
    public async Task Pagination_requires_one_revision_and_preserves_last_complete_copy()
    {
        using var folder = new TemporaryCatalogFolder();
        var store = new OfflineStore(new Uri("https://school.example/"), folder.PathName) { User = "SECRETARIAT" };
        var changed = false;
        using var replica = new CentralAcademicCatalogReplica(store, store.User, "school-a", Origin,
            new Handler(request =>
            {
                var first = request.RequestUri!.Query.Contains("after=&");
                var body = JsonNode.Parse(Valid)!;
                var rows = new JsonArray();
                foreach (var i in first ? Enumerable.Range(1, 50) : Enumerable.Repeat(51, 1))
                {
                    var row = body["years"]![0]!.DeepClone();
                    row["id"] = $"30000000-0000-4000-8000-{i:000000000000}";
                    row["label"] = $"{2000 + i}-{2001 + i}";
                    row["is_current"] = false;
                    row["periods"] = new JsonArray();
                    rows.Add(row);
                }
                body["years"] = rows;
                body["next"] = rows[rows.Count - 1]!["id"]!.GetValue<string>();
                body["has_more"] = first;
                body["revision"] = changed && !first ? 2 : 1;
                return Reply(body.ToJsonString());
            }));
        var saved = await replica.RefreshAsync(Jwt);
        Assert.NotNull(saved);
        Assert.Equal(51, saved.Years.Count);
        var checks = 0;
        await Assert.ThrowsAsync<InvalidOperationException>(() => replica.RefreshAsync(Jwt, verifyAccess: () =>
        {
            if (++checks == 3) throw new InvalidOperationException("Jumelage remplacé avant sauvegarde.");
        }));
        Assert.Equal(3, checks);
        Assert.Equal(saved.SavedAt, replica.Local()!.SavedAt);
        changed = true;
        await Assert.ThrowsAsync<InvalidDataException>(() => replica.RefreshAsync(Jwt));
        Assert.Equal(saved.SavedAt, replica.Local()!.SavedAt);
    }

    private sealed class TemporaryCatalogFolder : IDisposable
    {
        public string PathName { get; } = Directory.CreateTempSubdirectory().FullName;
        public void Dispose() => Directory.Delete(PathName, true);
    }
}
