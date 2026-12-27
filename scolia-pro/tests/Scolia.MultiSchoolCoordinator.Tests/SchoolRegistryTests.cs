using System.Text.Json;
using Scolia.MultiSchoolCoordinator;

namespace Scolia.MultiSchoolCoordinator.Tests;

/// <summary>Only synthetic GUIDs and local files. No native school data or connected accounts.</summary>
public sealed class SchoolRegistryTests : IDisposable
{
    private readonly string work = Path.Combine(Path.GetTempPath(), "scolia-coordinator-" + Guid.NewGuid().ToString("N"));
    private string Control => Path.Combine(work, "control");
    private string Tenants => Path.Combine(work, "tenants");
    private readonly TestClock time = new();
    private static readonly Guid A = Guid.Parse("00000001-aaaa-4aaa-aaaa-000000000001");
    private static readonly Guid B = Guid.Parse("00000002-bbbb-4bbb-bbbb-000000000002");
    private static readonly Guid C = Guid.Parse("00000003-cccc-4ccc-cccc-000000000003");
    private const string Zone = "Africa/Lubumbashi";

    public SchoolRegistryTests()
    {
        Directory.CreateDirectory(work);
        if (OperatingSystem.IsLinux()) File.SetUnixFileMode(work, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }

    private SchoolRegistry Open()
    {
        var store = new SchoolRegistry(Control, Tenants, time);
        store.Initialize();
        return store;
    }

    [Fact]
    public void Two_schools_are_independent_persistent_and_no_writer_exists()
    {
        if (!OperatingSystem.IsLinux()) return;
        var store = Open();
        var a = store.Prepare(A, SchoolOrigin.NewSchool, Zone);
        var b = store.Prepare(B, SchoolOrigin.ExistingPhone, Zone);
        Assert.NotEqual(a.DataDirectory, b.DataDirectory);
        Assert.NotEqual(a.PrivateLinkPath, b.PrivateLinkPath);
        Assert.NotEqual(a.UnixAccount, b.UnixAccount);
        Assert.NotEqual(a.UnitName, b.UnitName);
        Assert.NotEqual(a.LoopbackPort, b.LoopbackPort);
        Assert.Equal(AuthorityStatus.Unassigned, a.Authority);
        Assert.Equal(AuthorityStatus.ExternalPhone, b.Authority);
        Assert.False(a.MayStart);
        Assert.False(b.MayStart);
        Assert.Empty(Directory.EnumerateFileSystemEntries(a.DataDirectory));
        Assert.Empty(Directory.EnumerateFileSystemEntries(b.DataDirectory));
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, File.GetUnixFileMode(a.DataDirectory));
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, File.GetUnixFileMode(b.DataDirectory));
        var restarted = Open();
        Assert.Equal(a, restarted.Plan(A));
        Assert.Equal(b, restarted.Plan(B));
        Assert.Throws<InvalidOperationException>(() => restarted.Prepare(A, SchoolOrigin.ExistingPhone, Zone));
        Assert.Throws<InvalidOperationException>(() => restarted.RequireWriterAuthorization(A));
        Assert.Throws<InvalidOperationException>(() => restarted.RequireWriterAuthorization(B));
        var health = restarted.Health();
        Assert.Equal(2, health.Schools);
        Assert.Equal(1, health.ExternalAuthorities);
        Assert.Equal(1, health.PendingCentralAuthorities);
        Assert.Equal(0, health.ActiveCentralAuthorities);
        var serialized = JsonSerializer.Serialize(health);
        Assert.DoesNotContain(A.ToString(), serialized);
        Assert.DoesNotContain(B.ToString(), serialized);
        Assert.DoesNotContain(work, serialized);
        Assert.DoesNotContain("liaison", serialized);
    }

    [Fact]
    public void Enrollment_is_bound_to_school_single_use_and_expiry_survives_restart()
    {
        if (!OperatingSystem.IsLinux()) return;
        var store = Open();
        store.Prepare(A, SchoolOrigin.NewSchool, Zone);
        store.Prepare(B, SchoolOrigin.ExistingPhone, Zone);
        var token = store.IssueInvitation(A);
        Assert.Equal(43, token.Length);
        Assert.DoesNotContain(token, File.ReadAllText(Path.Combine(Control, "registry.json")));
        Assert.Throws<InvalidOperationException>(() => store.Accept(B, token));
        var other = store.IssueInvitation(B);
        Assert.Throws<InvalidOperationException>(() => store.Accept(A, other));
        var replacement = store.IssueInvitation(A);
        Assert.Throws<InvalidOperationException>(() => store.Accept(A, token));
        var accepted = Open().Accept(A, replacement);
        Assert.Equal(EnrollmentStatus.Enrolled, accepted.Enrollment);
        Assert.False(accepted.MayStart);
        Assert.Throws<InvalidOperationException>(() => store.Accept(A, replacement));
        Assert.Throws<InvalidOperationException>(() => store.IssueInvitation(A));
        time.Utc = time.Utc.AddMinutes(10);
        Assert.Throws<InvalidOperationException>(() => Open().Accept(B, other));
        var b = Open().Accept(B, Open().IssueInvitation(B));
        Assert.Equal(AuthorityStatus.ExternalPhone, b.Authority);
        Assert.Throws<InvalidOperationException>(() => store.RequireWriterAuthorization(B));
        Assert.Equal(2, Open().Health().Enrolled);
    }

    [Fact]
    public async Task Concurrent_accept_has_one_winner_and_no_double_authority()
    {
        if (!OperatingSystem.IsLinux()) return;
        var store = Open();
        store.Prepare(A, SchoolOrigin.ExistingPhone, Zone);
        var token = store.IssueInvitation(A);
        async Task<bool> Accept()
        {
            return await Task.Run(() =>
            {
                try { Open().Accept(A, token); return true; }
                catch (InvalidOperationException) { return false; }
            });
        }
        var results = await Task.WhenAll(Accept(), Accept());
        Assert.Single(results, x => x);
        Assert.Equal(AuthorityStatus.ExternalPhone, Open().Plan(A).Authority);
        Assert.Equal(0, Open().Health().ActiveCentralAuthorities);
    }

    [Fact]
    public void Unknown_paths_or_unsafe_permissions_cannot_be_adopted()
    {
        if (!OperatingSystem.IsLinux()) return;
        var store = Open();
        var a = store.Prepare(A, SchoolOrigin.NewSchool, Zone);
        Assert.Throws<KeyNotFoundException>(() => store.Plan(C));
        Assert.Throws<ArgumentException>(() => store.Prepare(Guid.Empty, SchoolOrigin.NewSchool, Zone));
        var collidingAccount = Guid.Parse("00000001-aaaa-4aaa-aaaa-000000000099");
        Assert.Throws<InvalidOperationException>(() => store.Prepare(collidingAccount, SchoolOrigin.NewSchool, Zone));
        Assert.Throws<ArgumentException>(() => store.Prepare(B, SchoolOrigin.NewSchool, "../../secret"));
        var orphan = Path.Combine(Tenants, B.ToString("N"));
        Directory.CreateSymbolicLink(orphan, Path.GetDirectoryName(a.DataDirectory)!);
        Assert.Throws<InvalidOperationException>(() => store.Prepare(B, SchoolOrigin.NewSchool, Zone));
        File.SetUnixFileMode(a.DataDirectory, UnixFileMode.UserRead | UnixFileMode.UserWrite |
            UnixFileMode.UserExecute | UnixFileMode.OtherRead);
        Assert.Throws<InvalidOperationException>(() => store.Plan(A));
        Assert.Throws<ArgumentException>(() => new SchoolRegistry(Control, Path.Combine(Control, "sub")));
    }

    public void Dispose()
    {
        if (Directory.Exists(work)) Directory.Delete(work, recursive: true);
    }

    private sealed class TestClock : TimeProvider
    {
        public DateTimeOffset Utc { get; set; } = new(2026, 12, 27, 12, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Utc;
    }
}
