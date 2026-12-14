using System.Text.Json.Nodes;
using System.Net;
using System.Text;
using Scolia.Bureau.Api;
using Scolia.Bureau.Infrastructure;

namespace Scolia.Bureau.Tests;

public sealed class CentralPromotionReplicaTests
{
    private const string Jwt = "header.payload.signature";
    private static readonly Uri Origin = new("https://central.example/");
    private static readonly Guid Year = Guid.Parse("10000000-0000-4000-8000-000000000001");
    private const string Valid = """
        {"school_id":"school-a","year_id":"10000000-0000-4000-8000-000000000001",
        "promotions":[{"id":"20000000-0000-4000-8000-000000000001","code":"INF1","name":"Première",
        "section_id":null,"section_name":null,"level":1,"capacity":30,"is_active":true,
        "school_cycle_id":null,"academic_unit_id":null,"next_promotion_code":"INF2"}],
        "next":"20000000-0000-4000-8000-000000000001","has_more":false}
        """;
    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> reply) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            Task.FromResult(reply(request));
    }
    private static HttpResponseMessage Reply(string body, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    [Fact]
    public async Task Read_validates_scope_codes_and_cursor()
    {
        using var client = new CentralAcademicCatalogClient(new Handler(request =>
        {
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Equal("/v1/catalog/promotions", request.RequestUri?.AbsolutePath);
            Assert.Contains("year_id=" + Year.ToString("D"), request.RequestUri!.Query);
            Assert.Equal("Bearer " + Jwt, request.Headers.Authorization?.ToString());
            return Reply(Valid);
        }));
        var page = await client.ReadPromotionsAsync(Origin, Jwt, Year);
        Assert.Equal("school-a", page.SchoolId);
        Assert.Equal("INF1", Assert.Single(page.Promotions).Code);
        Assert.False(page.HasMore);
        foreach (var body in new[] { Valid.Replace("INF1", "inf1"),
            Valid.Replace("\"capacity\":30", "\"capacity\":0"),
            Valid.Replace("\"has_more\":false", "\"has_more\":true") })
        {
            using var invalid = new CentralAcademicCatalogClient(new Handler(_ => Reply(body)));
            await Assert.ThrowsAsync<InvalidDataException>(() => invalid.ReadPromotionsAsync(Origin, Jwt, Year));
        }
    }

    [Fact]
    public async Task Copy_survives_failure_and_isolated_by_school_year_and_account()
    {
        var folder = Path.Combine(Path.GetTempPath(), "scolia-promotions-" + Guid.NewGuid().ToString("N"));
        try
        {
            var server = new Uri("https://school.example/");
            var store = new OfflineStore(server, folder) { User = "SECRETARIAT" };
            using (var first = new CentralPromotionReplica(store, store.User, "school-a", Year, Origin,
                new Handler(_ => Reply(Valid))))
                Assert.NotNull(await first.RefreshAsync(Jwt));
            var reopened = new OfflineStore(server, folder) { User = "SECRETARIAT" };
            var body = Valid.Replace("school-a", "school-b");
            using var replica = new CentralPromotionReplica(reopened, reopened.User, "school-a", Year, Origin,
                new Handler(_ => Reply(body)));
            var saved = replica.Local();
            Assert.NotNull(saved);
            await Assert.ThrowsAsync<InvalidDataException>(() => replica.RefreshAsync(Jwt));
            Assert.Equal(saved.SavedAt, replica.Local()!.SavedAt);
            using var anotherYear = new CentralPromotionReplica(reopened, reopened.User, "school-a", Guid.NewGuid(), Origin);
            Assert.Null(anotherYear.Local());
            reopened.User = "AUTRE";
            Assert.Throws<InvalidOperationException>(() => replica.Local());
            using var other = new CentralPromotionReplica(reopened, reopened.User, "school-a", Year, Origin);
            Assert.Null(other.Local());
            reopened.User = "SECRETARIAT";
            using var denied = new CentralPromotionReplica(reopened, reopened.User, "school-a", Year, Origin,
                new Handler(_ => Reply("{}", HttpStatusCode.Forbidden)));
            await Assert.ThrowsAsync<CentralPairingException>(() => denied.RefreshAsync(Jwt));
            Assert.Null(denied.Local());
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            if (Directory.Exists(folder)) Directory.Delete(folder, true);
        }
    }

    [Fact]
    public async Task Refusal_invalidates_both_catalogs_without_restoring_old_promotions()
    {
        const string calendar = """
            {"school_id":"school-a","years":[{"id":"10000000-0000-4000-8000-000000000001",
            "label":"2026-2027","start_date":"2026-09-01","end_date":"2027-06-30",
            "status":"Open","is_current":true,"periods":[]}],
            "next":"10000000-0000-4000-8000-000000000001","has_more":false}
            """;
        var folder = Path.Combine(Path.GetTempPath(), "scolia-catalog-access-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new OfflineStore(new Uri("https://school.example/"), folder) { User = "SECRETARIAT" };
            var status = HttpStatusCode.OK;
            using var years = new CentralAcademicCatalogReplica(store, store.User, "school-a", Origin,
                new Handler(_ => Reply(calendar, status)));
            using var promotions = new CentralPromotionReplica(store, store.User, "school-a", Year, Origin,
                new Handler(_ => Reply(Valid)));
            Assert.NotNull(await years.RefreshAsync(Jwt));
            Assert.NotNull(await promotions.RefreshAsync(Jwt));
            status = HttpStatusCode.Forbidden;
            await Assert.ThrowsAsync<CentralPairingException>(() => years.RefreshAsync(Jwt));
            Assert.Null(years.Local());
            Assert.Null(promotions.Local());
            status = HttpStatusCode.OK;
            Assert.NotNull(await years.RefreshAsync(Jwt));
            Assert.Null(promotions.Local());
            Assert.NotNull(await promotions.RefreshAsync(Jwt));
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
        using var replica = new CentralPromotionReplica(store, store.User, "school-a", Year, Origin,
            new Handler(request =>
            {
                var first = request.RequestUri!.Query.Contains("after=&");
                var body = JsonNode.Parse(Valid)!;
                var rows = new JsonArray();
                foreach (var i in first ? Enumerable.Range(1, 100) : Enumerable.Repeat(101, 1))
                {
                    var row = body["promotions"]![0]!.DeepClone();
                    row["id"] = $"30000000-0000-4000-8000-{i:000000000000}";
                    row["code"] = $"P{i:000}";
                    rows.Add(row);
                }
                body["promotions"] = rows;
                body["next"] = rows[rows.Count - 1]!["id"]!.GetValue<string>();
                body["has_more"] = first;
                body["revision"] = changed && !first ? 2 : 1;
                return Reply(body.ToJsonString());
            }));
        var saved = await replica.RefreshAsync(Jwt);
        Assert.NotNull(saved);
        Assert.Equal(101, saved.Promotions.Count);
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
