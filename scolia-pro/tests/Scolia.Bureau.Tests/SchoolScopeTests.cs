using Scolia.Bureau.Api;
using Scolia.Bureau.Infrastructure;
using Xunit;

namespace Scolia.Bureau.Tests;

public sealed class SchoolScopeTests
{
    private static SessionDto Session(Guid school, Guid account, string user = "promoteur") =>
        new(account, user, "Compte synthétique", "Promoteur", "Promoteur", [], false,
            "École", null, null, "FC", "243", SchoolId: school);

    [Fact]
    public void Same_endpoint_and_account_name_cannot_overwrite_another_school()
    {
        var root = Directory.CreateTempSubdirectory("scolia-scope-");
        try
        {
            var address = new Uri("http://192.0.2.1:5000/");
            var school = Guid.NewGuid();
            var account = Guid.NewGuid();
            var store = new OfflineStore(address, root.FullName) { User = "promoteur" };
            var first = Session(school, account);
            store.SaveCredential("promoteur", "synthetic-password", first);
            store.Enqueue(new OutboxItem { Key = "pending", Path = "api/apprenants", User = "promoteur" });
            var reopened = new OfflineStore(address, root.FullName) { User = "promoteur" };
            Assert.True(reopened.MatchesSchoolSession(first));
            Assert.False(reopened.MatchesSchoolSession(Session(Guid.NewGuid(), account)));
            Assert.False(reopened.MatchesSchoolSession(Session(school, Guid.NewGuid())));
            Assert.False(reopened.MatchesSchoolSession(Session(Guid.NewGuid(), Guid.NewGuid(), "autre")));
            Assert.Throws<ApiException>(() => reopened.SaveCredential("promoteur", "synthetic-password", Session(Guid.NewGuid(), account)));
            Assert.Equal(school, reopened.OfflineLogin("promoteur", "synthetic-password")!.SchoolId);
            Assert.Single(reopened.Outbox());
            var other = new OfflineStore(new Uri("http://192.0.2.2:5000/"), root.FullName) { User = "promoteur" };
            var second = Session(Guid.NewGuid(), Guid.NewGuid());
            other.SaveCredential("promoteur", "other-password", second);
            Assert.Empty(other.Outbox());
            Assert.False(other.MatchesSchoolSession(first));
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            root.Delete(recursive: true);
        }
    }
}
