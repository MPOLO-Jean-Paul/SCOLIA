using Scolia.Bureau.Api;
using Scolia.Bureau.Infrastructure;

namespace Scolia.Bureau.Tests;

public sealed class RecoveryQueueTests
{
    [Fact]
    public void Old_pending_receipt_cannot_be_replayed_after_recovery_but_is_not_deleted()
    {
        var folder = Path.Combine(Path.GetTempPath(), "scolia-recovery-queue-" + Guid.NewGuid().ToString("N"));
        try
        {
            var cache = new OfflineStore(new Uri("https://scolia.example.test/"), folder) { User = "admin" };
            var session = new SessionDto(Guid.NewGuid(), "admin", "Test", "Secretariat", "Secrétariat", [],
                false, "Institut de test", null, null, "FC", "243", SchoolId: Guid.NewGuid());
            cache.SaveCredential("admin", "TestCode2026!", session);
            cache.RememberAccount("admin");
            var payment = new OutboxItem { User = "admin", Path = "api/paiements", Key = Guid.NewGuid().ToString("N"), Body = "{\"amount\":50000}" };
            cache.Enqueue(payment);
            var recovered = session with { RecoveryGeneration = Guid.NewGuid().ToString("N") };
            Assert.False(cache.MatchesReplaySession(recovered));
            cache.SaveCredential("admin", "TestCode2026!", recovered);
            Assert.Empty(cache.Outbox());
            var conflict = Assert.Single(cache.Conflicts());
            Assert.Equal(payment.Key, conflict.Key);
            Assert.Equal(payment.Body, conflict.Body);
            Assert.True(conflict.RecoveryReviewRequired);
            cache.Retry(payment.Id);
            Assert.Empty(cache.Outbox());
            Assert.Single(cache.Conflicts());
        }
        finally { if (Directory.Exists(folder)) Directory.Delete(folder, true); }
    }

    [Fact]
    public async Task Native_login_negotiates_restoration_generation_for_new_business_requests()
    {
        var endpoint = new Uri("https://scolia.example.test/");
        using var api = new ScoliaClient(endpoint);
        var session = new SessionDto(Guid.NewGuid(), "admin", "Test", "Secretariat", "Secrétariat", [],
            false, "Institut", null, null, "FC", "243", SchoolId: Guid.NewGuid(), RecoveryGeneration: Guid.NewGuid().ToString("N"));
        var handler = new RecoveryHandler(session);
        var field = typeof(ScoliaClient).GetField("http", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
        ((HttpClient)field.GetValue(api)!).Dispose();
        field.SetValue(api, new HttpClient(handler) { BaseAddress = endpoint });
        await api.LoginAsync("admin", "Test2026!");
        await api.SendAsync(HttpMethod.Post, "api/paiements", new { amount = 50000 });
        Assert.Equal(session.RecoveryGeneration, handler.Generation);
    }

    private sealed class RecoveryHandler(SessionDto session) : HttpMessageHandler
    {
        public string? Generation { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.RequestUri!.AbsolutePath == "/api/session")
                return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK)
                { Content = System.Net.Http.Json.JsonContent.Create(session) });
            Generation = request.Headers.TryGetValues("X-Scolia-Recovery-Generation", out var values) ? values.Single() : null;
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.NoContent));
        }
    }

    [Fact]
    public void Only_an_empty_provisional_recovery_cache_can_rebind_to_restored_school()
    {
        var folder = Path.Combine(Path.GetTempPath(), "scolia-recovery-cache-" + Guid.NewGuid().ToString("N"));
        try
        {
            var cache = new OfflineStore(new Uri("https://scolia.example.test/"), folder) { User = "admin" };
            var session = new SessionDto(Guid.NewGuid(), "admin", "Test", "Secretariat", "Secrétariat", [],
                false, "Institut provisoire", null, null, "FC", "243", SchoolId: Guid.NewGuid(), RecoveryPending: true);
            cache.SaveCredential("admin", "TempCode2026!", session);
            cache.RememberAccount("admin");
            var recovered = session with { Id = Guid.NewGuid(), SchoolId = Guid.NewGuid(), RecoveryPending = false, RecoveryGeneration = Guid.NewGuid().ToString("N") };
            Assert.True(cache.MatchesSchoolSession(recovered));
            cache.SaveCredential("admin", "RestoredCode2026!", recovered);
            Assert.True(cache.MatchesSchoolSession(recovered));
            Assert.False(cache.MatchesSchoolSession(session));
        }
        finally { if (Directory.Exists(folder)) Directory.Delete(folder, true); }
    }
}
