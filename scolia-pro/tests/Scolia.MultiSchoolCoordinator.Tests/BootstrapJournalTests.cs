extern alias bureau;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Scolia.Domain.School;
using Scolia.MultiSchoolGateway;
using bureau::Scolia.Bureau.Api;
using bureau::Scolia.Bureau.Infrastructure;

namespace Scolia.MultiSchoolCoordinator.Tests;

public sealed class BootstrapJournalTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "scolia-bootstrap-journal-" + Guid.NewGuid().ToString("N"));
    private string ClientRoot => Path.Combine(root, "client");
    private string ServerRoot => Path.Combine(root, "server");
    private static readonly Guid A = Guid.Parse("a0000000-0000-4000-8000-000000000001");
    private static readonly Guid B = Guid.Parse("b0000000-0000-4000-8000-000000000002");
    private static readonly Guid IA = Guid.Parse("a0000000-aaaa-4000-8000-000000000001");
    private static readonly Guid IB = Guid.Parse("b0000000-bbbb-4000-8000-000000000002");
    public BootstrapJournalTests() => Directory.CreateDirectory(root);

    private static BootstrapSchoolProfile Profile(string label) =>
        new("ÉCOLE-SYNTHÉTIQUE-" + label, label, "ItmIm", "Prive", "CDF", "FC", "2026-2027", 9, 10, 5);

    [Fact]
    public async Task Offline_journal_restarts_resends_lost_ack_and_drains_when_link_returns()
    {
        if (!OperatingSystem.IsLinux()) return;
        var journalA = new CentralBootstrapJournal(ClientRoot, A, IA, 1);
        var journalB = new CentralBootstrapJournal(ClientRoot, B, IB, 1);
        var stableId = Guid.NewGuid();
        var first = journalA.RecordSchoolCreated(stableId, Profile("RECETTE-A"));
        Assert.Equal(first, journalA.RecordSchoolCreated(stableId, Profile("RECETTE-A")));
        Assert.Throws<InvalidOperationException>(() => journalA.RecordSchoolCreated(stableId, Profile("DIFFERENT")));
        journalA.RecordConfiguration(Guid.NewGuid(), Profile("RECETTE-A-ACTUALISEE"));
        journalA.RecordAccountCreated(Guid.NewGuid(), new BootstrapAccount(Guid.NewGuid(), "test.professeur", "COMPTE-SYNTHETIQUE-A",
            "Enseignant", true, false, 1));
        var other = journalB.RecordSchoolCreated(stableId, Profile("RECETTE-B"));
        Assert.Equal(A, journalA.Next()!.Operation.SchoolId);
        Assert.Equal(B, journalB.Next()!.Operation.SchoolId);
        Assert.Equal(first, new CentralBootstrapJournal(ClientRoot, A, IA, 1).Next());
        Assert.Throws<InvalidDataException>(() => new CentralBootstrapJournal(ClientRoot, A, IA, 2));
        var grants = new[]
        {
            new BootstrapRecipeAuthority(A, IA, 1, journalA.PublicKey(), RandomNumberGenerator.GetBytes(32), DateTimeOffset.UtcNow.AddHours(1)),
            new BootstrapRecipeAuthority(B, IB, 1, journalB.PublicKey(), RandomNumberGenerator.GetBytes(32), DateTimeOffset.UtcNow.AddHours(1))
        };
        using (var receiver = new StagedBootstrapReceiver(ServerRoot, grants))
        using (var gatewayAuth = new GatewayAuth([]))
        {
            await using var gateway = RecipeGateway.Build(gatewayAuth, receiver);
            await gateway.StartAsync();
            var origin = Origin(gateway.Services);
            using var transport = new BootstrapRecipeTransport(origin);
            var lose = new LoseFirstAck(transport);
            int online = 0;
            using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            using var sync = new CentralBootstrapSync(journalA, lose, () => Volatile.Read(ref online) == 1, TimeSpan.FromSeconds(5));
            var worker = sync.RunAsync(cancellation.Token);
            await Task.Delay(150);
            Assert.Equal(0, Count(A));
            Volatile.Write(ref online, 1);
            sync.NotifyConnectivityChanged();
            await lose.Lost.Task.WaitAsync(TimeSpan.FromSeconds(10));
            cancellation.Cancel();
            await worker;
            Assert.Equal(1, Count(A));
            Assert.Equal(BootstrapJournalStatus.Pending, journalA.Rows()[0].Status);
        }
        // Both programs restart with persisted journals. Exactly the same packet operation is replayed.
        var restored = new CentralBootstrapJournal(ClientRoot, A, IA, 1);
        Assert.Equal(first, restored.Next());
        using (var receiver = new StagedBootstrapReceiver(ServerRoot, grants))
        using (var gatewayAuth = new GatewayAuth([]))
        {
            await using var gateway = RecipeGateway.Build(gatewayAuth, receiver);
            await gateway.StartAsync();
            using var transport = new BootstrapRecipeTransport(Origin(gateway.Services));
            using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            using var sync = new CentralBootstrapSync(restored, transport, () => true, TimeSpan.FromMilliseconds(100));
            var worker = sync.RunAsync(cancellation.Token);
            for (var i = 0; i < 100 && restored.Next() is not null; i++) await Task.Delay(100);
            cancellation.Cancel();
            await worker;
            Assert.All(restored.Rows(), row => Assert.Equal(BootstrapJournalStatus.Staged, row.Status));
            Assert.Equal(3, Count(A));
            Assert.Equal(0, Count(B));
            // Same operation ID in another tenant is independent.
            var ackB = await transport.StageAsync(other, CancellationToken.None);
            Assert.Equal(BootstrapResultKind.Staged, ackB.Result);
            journalB.ApplyAck(ackB);
            Assert.Equal(1, Count(B));
            Assert.Equal(BootstrapResultKind.Duplicate, (await transport.StageAsync(first, CancellationToken.None)).Result);
            var forged = first with { Operation = first.Operation with { SchoolId = B } };
            Assert.Equal(BootstrapResultKind.Rejected, (await transport.StageAsync(forged, CancellationToken.None)).Result);
            Assert.Equal(3, Count(A));
            Assert.Equal(1, Count(B));
        }
        AssertEncryptedFiles(ClientRoot, "RECETTE-A-ACTUALISEE", "COMPTE-SYNTHETIQUE-A", "test.professeur");
        AssertEncryptedFiles(ServerRoot, "RECETTE-A-ACTUALISEE", "COMPTE-SYNTHETIQUE-A", "test.professeur");
    }

    [Fact]
    public void Conflicts_expired_authority_and_wrong_ack_are_not_silent_success()
    {
        if (!OperatingSystem.IsLinux()) return;
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var clock = new MutableClock(DateTimeOffset.UtcNow);
        using var receiver = new StagedBootstrapReceiver(ServerRoot, [
            new(A, IA, 1, key.ExportSubjectPublicKeyInfo(), RandomNumberGenerator.GetBytes(32), clock.GetUtcNow().AddHours(1))
        ], clock);
        var source = IPAddress.Loopback;
        var op = new BootstrapOperation(A, IA, 1, Guid.NewGuid(), 1, DateTimeOffset.UtcNow, BootstrapOperationKind.SchoolCreated, Profile("A"));
        var packet = CentralBootstrapProtocol.Sign(op, key);
        Assert.Equal(BootstrapResultKind.Staged, receiver.Stage(packet, source).Result);
        var conflicting = CentralBootstrapProtocol.Sign(op with { Profile = Profile("AUTRE") }, key);
        Assert.Equal(BootstrapResultKind.Conflict, receiver.Stage(conflicting, source).Result);
        var stale = CentralBootstrapProtocol.Sign(op with { AuthorityGeneration = 2 }, key);
        Assert.Equal(BootstrapResultKind.Rejected, receiver.Stage(stale, source).Result);
        Assert.Equal(BootstrapResultKind.Unavailable, receiver.Stage(packet, IPAddress.Parse("192.0.2.1")).Result);
        var journal = new CentralBootstrapJournal(ClientRoot, B, IB, 1);
        var local = journal.RecordSchoolCreated(Guid.NewGuid(), Profile("B"));
        Assert.Throws<InvalidOperationException>(() => journal.ApplyAck(receiver.Stage(packet, source)));
        Assert.Equal(BootstrapJournalStatus.Pending, journal.Rows()[0].Status);
        journal.ApplyAck(new BootstrapAcknowledgment(B, IB, 1, local.Operation.OperationId, 1,
            CentralBootstrapProtocol.Digest(local.Operation), BootstrapResultKind.Conflict));
        Assert.Equal(BootstrapJournalStatus.Blocked, journal.Rows()[0].Status);
        Assert.Null(journal.Next());
        clock.Current = clock.Current.AddHours(2);
        Assert.Equal(BootstrapResultKind.Rejected, receiver.Stage(packet, source).Result);
        Assert.Equal(1, Count(A));
    }

    private sealed class MutableClock(DateTimeOffset current) : TimeProvider
    {
        public DateTimeOffset Current { get; set; } = current;
        public override DateTimeOffset GetUtcNow() => Current;
    }

    private sealed class LoseFirstAck(BootstrapRecipeTransport transport) : IBootstrapTransport
    {
        public TaskCompletionSource Lost { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public async Task<BootstrapAcknowledgment> StageAsync(SignedBootstrapOperation operation, CancellationToken ct)
        {
            _ = await transport.StageAsync(operation, ct);
            Lost.TrySetResult();
            throw new IOException("Accusé perdu en recette.");
        }
    }

    private long Count(Guid school)
    {
        using var db = new SqliteConnection(new SqliteConnectionStringBuilder
        { DataSource = Path.Combine(ServerRoot, "staging.db"), Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString());
        db.Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT count(*) FROM bootstrap_stage WHERE school=$school";
        cmd.Parameters.AddWithValue("$school", school.ToString("N"));
        return (long)cmd.ExecuteScalar()!;
    }

    private static Uri Origin(IServiceProvider services) =>
        new(services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single() + "/");

    private static void AssertEncryptedFiles(string dir, params string[] clear)
    {
        foreach (var path in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
        {
            var content = Encoding.UTF8.GetString(File.ReadAllBytes(path));
            foreach (var phrase in clear) Assert.DoesNotContain(phrase, content, StringComparison.Ordinal);
        }
    }

    public void Dispose() { if (Directory.Exists(root)) Directory.Delete(root, recursive: true); }
}
