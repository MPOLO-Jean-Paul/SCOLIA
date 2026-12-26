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
            Assert.True(reopened.RequiresVerifiedReplay("promoteur"));
            Assert.True(reopened.MatchesReplaySession(first));
            Assert.False(reopened.MatchesReplaySession(Session(Guid.NewGuid(), account)));
            Assert.True(reopened.RequiresVerifiedReplay("inconnu")); // magasin lié même sans fiche compte
            Assert.False(reopened.MatchesReplaySession(Session(school, Guid.NewGuid(), "inconnu")));
            var other = new OfflineStore(new Uri("http://192.0.2.2:5000/"), root.FullName) { User = "promoteur" };
            var second = Session(Guid.NewGuid(), Guid.NewGuid());
            other.SaveCredential("promoteur", "other-password", second);
            Assert.Empty(other.Outbox());
            var legacy = new OfflineStore(new Uri("http://192.0.2.3:5000/"), root.FullName) { User = "prof" };
            legacy.RememberAccount("prof");
            legacy.Enqueue(new OutboxItem { Key = "old", Path = "api/apprenants", User = "prof" });
            Assert.True(legacy.RequiresVerifiedReplay("prof"));
            Assert.False(legacy.MatchesReplaySession(Session(school, account, "prof")));
            Assert.False(legacy.MatchesSchoolSession(Session(school, account, "prof")));
            Assert.Single(legacy.Outbox());
            Assert.False(other.MatchesSchoolSession(first));
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            root.Delete(recursive: true);
        }
    }
    [Fact]
    public void Verified_profiles_preserve_original_cache_and_refuse_endpoint_collision()
    {
        var root = Directory.CreateTempSubdirectory("scolia-profiles-");
        try
        {
            using var isolated = ConnectionStore.UseIsolatedFile(Path.Combine(root.FullName, "connexion.json"));
            var first = new ConnectionSettings(ConnectionSettings.Remote, "http://192.168.5.1:5080/",
                Guid.NewGuid().ToString("D"), "École A", CacheUrl: "http://192.168.5.9:5080/");
            var second = new ConnectionSettings(ConnectionSettings.Remote, "http://192.168.5.2:5080/",
                Guid.NewGuid().ToString("D"), "École B");
            Assert.True(ConnectionStore.RememberAuthenticatedLan(first));
            Assert.True(ConnectionStore.RememberAuthenticatedLan(second));
            Assert.False(ConnectionStore.RememberAuthenticatedLan(second with { Url = first.Url }));
            Assert.False(ConnectionStore.RememberAuthenticatedLan(second with { CacheUrl = first.CacheUrl }));
            Assert.False(ConnectionStore.RememberAuthenticatedLan(second with { SchoolId = null }));
            Assert.False(ConnectionStore.RememberAuthenticatedLan(second with { Mode = ConnectionSettings.Local }));
            Assert.Equal(2, ConnectionStore.RememberedSchools().Count);
            Assert.Contains(first, ConnectionStore.RememberedSchools());
            Assert.Contains(second, ConnectionStore.RememberedSchools());
            Assert.Null(ConnectionStore.Load()); // aucun changement automatique du serveur actif
        }
        finally { root.Delete(recursive: true); }
    }
}
