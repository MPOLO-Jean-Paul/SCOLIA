using Scolia.Bureau.Infrastructure;
using Scolia.Bureau.Api;
using Scolia.Bureau.ViewModels;

namespace Scolia.Bureau.Tests;

public sealed class QueueVerificationTests : IDisposable
{
    private readonly string folder = Path.Combine(Path.GetTempPath(), "scolia-queue-verify", Guid.NewGuid().ToString("N"));
    private OfflineStore Store(string user = "enseignant-a", string host = "ecole-a") =>
        new(new Uri($"http://{host}:5080/"), folder) { User = user };
    private static readonly DateTime First = new(2026, 12, 23, 9, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void Last_queue_verification_is_durable_and_isolated_by_account_and_server()
    {
        var store = Store();
        Assert.Null(store.ReadQueueVerificationFor(store.User));
        store.MarkQueueVerifiedFor(store.User, First);
        Assert.Equal(First, Store().ReadQueueVerificationFor(store.User));
        Assert.Null(Store("enseignant-b").ReadQueueVerificationFor("enseignant-b"));
        Assert.Null(Store(host: "ecole-b").ReadQueueVerificationFor(store.User));
        Store().MarkQueueVerifiedFor(store.User, First.AddMinutes(-1));
        Assert.Equal(First, Store().ReadQueueVerificationFor(store.User));
    }

    [Fact]
    public void Pending_operation_prevents_advancing_verification_and_conflict_stays_visible()
    {
        var store = Store();
        store.MarkQueueVerifiedFor(store.User, First);
        var item = new OutboxItem { Key = "cote-1", Path = "api/deliberation/cotes-par-code" };
        Store().Enqueue(item);
        store.MarkQueueVerifiedFor(store.User, First.AddMinutes(10));
        Assert.Equal(First, Store().ReadQueueVerificationFor(store.User));
        Store().Refused(item.Id, "Cote modifiée");
        store.MarkQueueVerifiedFor(store.User, First.AddMinutes(11));
        Assert.Equal(First.AddMinutes(11), Store().ReadQueueVerificationFor(store.User));
        Assert.Single(Store().Conflicts());
        Assert.Empty(Store("enseignant-b").Conflicts());
    }

    [Fact]
    public void A_health_probe_empty_queue_or_password_reset_does_not_prove_session()
    {
        var session = new SessionDto(Guid.NewGuid(), "enseignant-a", "Test A", "enseignant", "Enseignant",
            [], false, "Ecole de test", null, null, "FC", "+243");
        Assert.False(SyncCenter.QueueSessionMatches(null, "enseignant-a"));
        Assert.False(SyncCenter.QueueSessionMatches(session, "enseignant-b"));
        Assert.False(SyncCenter.QueueSessionMatches(session, null));
        Assert.False(SyncCenter.QueueSessionMatches(session with { MustChangePassword = true }, "enseignant-a"));
        Assert.True(SyncCenter.QueueSessionMatches(session, "enseignant-a"));
    }

    [Fact]
    public void Stale_conflict_actions_cannot_cross_account_and_scope_generation_changes()
    {
        var store = Store();
        var conflict = new OutboxItem { Key = "operation-ancienne", Path = "api/deliberation/cotes-par-code" };
        store.Enqueue(conflict);
        store.Refused(conflict.Id, "Cote modifiée");
        var generation = store.ReadGeneration;
        store.User = "enseignant-b";
        store.Discard(conflict.Id);
        store.Retry(conflict.Id);
        Assert.Empty(store.Outbox());
        Assert.Empty(store.Conflicts());
        store.User = "enseignant-a";
        Assert.NotEqual(generation, store.ReadGeneration);
        Assert.Equal(conflict.Id, Assert.Single(store.Conflicts()).Id);
    }

    public void Dispose()
    {
        if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
    }
}
