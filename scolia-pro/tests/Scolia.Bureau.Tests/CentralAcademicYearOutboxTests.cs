using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Scolia.Bureau.Api;
using Scolia.Bureau.Infrastructure;

namespace Scolia.Bureau.Tests;

public sealed class CentralAcademicYearOutboxTests
{
    private static readonly Uri Origin = new("https://central.example/");
    private static readonly Uri Server = new("https://school.example/");
    private const string Account = "SECRETARIAT";
    private const string School = "school-a";
    private const string Session = "header.payload.signature";

    private sealed class Handler(Func<HttpRequestMessage, Task<HttpResponseMessage>> reply) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            reply(request);
    }

    [Fact]
    public async Task Reprend_la_meme_creation_apres_coupure_et_redemarrage()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var store = new OfflineStore(Server, directory.FullName) { User = Account };
            var outbox = new CentralAcademicYearOutbox(store, Account, School, Origin);
            outbox.Enqueue("2053–2054", 12, 2, 28);
            var queued = Assert.Single(outbox.Read());
            Assert.Equal("2053-2054", queued.Label);
            Assert.Throws<ApiException>(() => outbox.Enqueue("2053-2054", 12, 2, 28));

            using var interrupted = new CentralAcademicCatalogClient(new Handler(async request =>
            {
                await VerifyCommandAsync(request, queued.OperationId);
                throw new HttpRequestException("Accusé perdu");
            }));
            await Assert.ThrowsAsync<HttpRequestException>(() =>
                outbox.SendPendingAsync(interrupted, Session, () => { }, CancellationToken.None));

            var reopened = new OfflineStore(Server, directory.FullName) { User = Account };
            reopened.InvalidateReadSnapshotsFor(Account);
            var retry = new CentralAcademicYearOutbox(reopened, Account, School, Origin);
            Assert.Equal(queued, Assert.Single(retry.Read()));
            Assert.Empty(new CentralAcademicYearOutbox(reopened, Account, "another-school", Origin).Read());
            Assert.Empty(new CentralAcademicYearOutbox(reopened, Account, School, new Uri("https://staging.example/")).Read());

            using var invalid = new CentralAcademicCatalogClient(new Handler(request =>
                Task.FromResult(Receipt("another-school", queued.OperationId))));
            await Assert.ThrowsAsync<InvalidDataException>(() =>
                retry.SendPendingAsync(invalid, Session, () => { }, CancellationToken.None));
            Assert.Equal(queued, Assert.Single(retry.Read()));

            using var confirmed = new CentralAcademicCatalogClient(new Handler(async request =>
            {
                await VerifyCommandAsync(request, queued.OperationId);
                return Receipt(School, queued.OperationId);
            }));
            await retry.SendPendingAsync(confirmed, Session, () => { }, CancellationToken.None);
            Assert.Empty(retry.Read());
        }
        finally { directory.Delete(recursive: true); }
    }

    [Fact]
    public async Task Conflit_reste_visible_jusqua_retrait_explicite()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var store = new OfflineStore(Server, directory.FullName) { User = Account };
            var outbox = new CentralAcademicYearOutbox(store, Account, School, Origin);
            outbox.Enqueue("2053-2054", 12, 2, 28);
            var operation = Assert.Single(outbox.Read());
            Assert.Throws<ApiException>(() => outbox.DiscardConflict(operation.OperationId));
            using var client = new CentralAcademicCatalogClient(new Handler(_ =>
                Task.FromResult(new HttpResponseMessage(HttpStatusCode.Conflict))));
            await outbox.SendPendingAsync(client, Session, () => { }, CancellationToken.None);
            Assert.NotNull(Assert.Single(outbox.Read()).Error);
            outbox.DiscardConflict(operation.OperationId);
            Assert.Empty(outbox.Read());
        }
        finally { directory.Delete(recursive: true); }
    }

    [Fact]
    public async Task Reprend_au_prochain_lot_et_suspend_les_envois_sans_droit_d_ecriture()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var store = new OfflineStore(Server, directory.FullName) { User = Account };
            var outbox = new CentralAcademicYearOutbox(store, Account, School, Origin);
            for (var year = 2050; year < 2060; year++)
                outbox.Enqueue(FormattableString.Invariant($"{year}-{year + 1}"), 9, 6, 15);

            var writesAllowed = true;
            var sent = new List<Guid>();
            using var client = new CentralAcademicCatalogClient(new Handler(async request =>
            {
                using var json = JsonDocument.Parse(await request.Content!.ReadAsStringAsync());
                var id = json.RootElement.GetProperty("operation_id").GetGuid();
                sent.Add(id);
                return Receipt(School, id);
            }));

            Assert.True(await outbox.SendPendingAsync(client, Session, () => { }, () => writesAllowed, CancellationToken.None));
            Assert.Equal(8, sent.Count);
            var waiting = outbox.Read().Select(item => item.OperationId).ToArray();
            Assert.Equal(2, waiting.Length);
            writesAllowed = false;
            Assert.False(await outbox.SendPendingAsync(client, Session, () => { }, () => writesAllowed, CancellationToken.None));
            Assert.Equal(waiting, outbox.Read().Select(item => item.OperationId));
            Assert.Equal(8, sent.Count);

            writesAllowed = true;
            Assert.False(await outbox.SendPendingAsync(client, Session, () => { }, () => writesAllowed, CancellationToken.None));
            Assert.Equal(waiting, sent.Skip(8));
            Assert.Empty(outbox.Read());
        }
        finally { directory.Delete(recursive: true); }
    }

    private static async Task VerifyCommandAsync(HttpRequestMessage request, Guid expected)
    {
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal("/v1/catalog/academic-years", request.RequestUri!.AbsolutePath);
        Assert.Equal("Bearer " + Session, request.Headers.Authorization?.ToString());
        using var json = JsonDocument.Parse(await request.Content!.ReadAsStringAsync());
        Assert.Equal(expected, json.RootElement.GetProperty("operation_id").GetGuid());
        Assert.Equal(28, json.RootElement.GetProperty("last_on_time_day").GetInt32());
    }

    private static HttpResponseMessage Receipt(string school, Guid id) => new(HttpStatusCode.OK)
    {
        Content = JsonContent.Create(new { school_id = school, operation_id = id, year_id = id, status = "applied" }),
    };
}
