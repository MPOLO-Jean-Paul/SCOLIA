using System.Text.Json;
using Scolia.Bureau.Api;
using Scolia.Bureau.Infrastructure;

namespace Scolia.Bureau.Tests;

public sealed class OfflinePreparationTests
{
    [Fact]
    public void Preparation_uses_exact_student_pages_expected_by_offline_search()
    {
        Assert.Equal("api/apprenants?page=1&taille=50", OfflinePreparation.PagePath(1));
        Assert.Equal("api/apprenants?page=200&taille=50", OfflinePreparation.PagePath(200));
        Assert.Equal(10000, OfflinePreparation.MaximumStudents);
        Assert.Throws<ArgumentOutOfRangeException>(() => OfflinePreparation.PagePath(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => OfflinePreparation.PagePath(201));
    }

    [Fact]
    public void Background_cache_refresh_rotates_oldest_pages_and_respects_user_isolation()
    {
        var folder = Path.Combine(Path.GetTempPath(), "scolia-offline-refresh-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new OfflineStore(new Uri("https://school.example:5080/"), folder)
            {
                User = "secretariat"
            };
            var oldPaths = Enumerable.Range(1, 12).Select(n => $"api/apprenants/ancien-{n}").ToArray();
            var laterPaths = Enumerable.Range(13, 48).Select(n => $"api/apprenants/recent-{n}").ToArray();
            foreach (var path in oldPaths) store.SavePage(path, "{}");
            Thread.Sleep(100); // Horodatages nettement séparés pour un test déterministe.
            foreach (var path in laterPaths) store.SavePage(path, "{}");

            var initial = store.CachedPaths(limit: 12);
            Assert.Equal(12, initial.Count);
            Assert.All(initial, p => Assert.Contains(p, oldPaths));

            Thread.Sleep(100);
            foreach (var path in initial) store.SavePage(path, "{\"updated\":true}");
            var next = store.CachedPaths(limit: 12);
            Assert.Equal(12, next.Count);
            Assert.DoesNotContain(next, p => initial.Contains(p));
            Assert.All(next, p => Assert.Contains(p, laterPaths));

            store.User = "comptabilite";
            Assert.Empty(store.CachedPaths());
            store.User = "secretariat";
            Assert.Equal(12, store.CachedPaths(limit: 12).Count);
            Assert.Empty(store.CachedPaths(limit: 0));
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void Revoked_cached_resource_is_removed_only_for_the_original_user()
    {
        var folder = Path.Combine(Path.GetTempPath(), "scolia-offline-revoke-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new OfflineStore(new Uri("https://school.example:5080/"), folder);
            const string resource = "api/apprenants/74599756-ecfa-48ee-b37c-cef33bcc773a";
            store.User = "secretariat";
            store.SavePage(resource, "{\"account\":\"secretariat\"}");
            store.User = "comptabilite";
            store.SavePage(resource, "{\"account\":\"comptabilite\"}");

            // Un refus du serveur pour le secrétariat ne doit pas effacer la copie comptabilité.
            store.RemovePageFor("secretariat", resource);
            Assert.NotNull(store.ReadPage(resource));
            Assert.Contains("comptabilite", store.ReadPage(resource)!.Value.Json);

            store.User = "secretariat";
            Assert.Null(store.ReadPage(resource));
            Assert.DoesNotContain(resource, store.CachedPaths());
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void Registre_local_filtre_par_mois_et_promotion_apres_reouverture()
    {
        var folder = Path.Combine(Path.GetTempPath(), "scolia-registre-local-" + Guid.NewGuid().ToString("N"));
        var server = new Uri("https://school.example:5080/");
        try
        {
            var store = new OfflineStore(server, folder) { User = "secretariat" };
            var month = new DateOnly(2026, 9, 1);
            var newer = new StudentListItem(Guid.NewGuid(), Guid.NewGuid(), "INF102", "BETA", "", "PAUL", "M",
                "INF1", "Actif", null, 0m, 0m, EnrolledOn: month.AddDays(1));
            var earlier = newer with { Id = Guid.NewGuid(), Matricule = "INF101", LastName = "ZULU", EnrolledOn = month };
            var other = newer with { Id = Guid.NewGuid(), Matricule = "INF201", PromotionCode = "INF2" };
            var oldCache = newer with { Id = Guid.NewGuid(), Matricule = "INF202", PromotionCode = "INF2", EnrolledOn = null };
            var wrongMonth = newer with { Id = Guid.NewGuid(), Matricule = "INF103", EnrolledOn = month.AddDays(-1) };
            store.SavePage(OfflinePreparation.PagePath(1), JsonSerializer.Serialize(
                new PagedResult<StudentListItem>([newer, earlier, other, oldCache, wrongMonth], 5, 1, 50, null), Json.Options));

            var reopened = new OfflineStore(server, folder) { User = "secretariat" };
            var all = OfflineStudentSearch.Search(reopened, null, null, null, 1, enrolledMonth: month)!;
            Assert.Equal(["INF101", "INF102", "INF201"], all.Page.Items.Select(row => row.Matricule));
            Assert.False(all.Complete);
            var group = OfflineStudentSearch.Search(reopened, null, "INF2", null, 1, enrolledMonth: month)!;
            Assert.Equal("INF201", Assert.Single(group.Page.Items).Matricule);
            Assert.Equal(5, OfflineStudentSearch.Search(reopened, null, null, null, 1)!.Page.Total);
            Assert.True(OfflineStudentSearch.Search(reopened, null, "INF1", null, 1, enrolledMonth: month)!.Complete);

            var detailsPath = $"api/apprenants/{oldCache.Id}";
            var detail = new
            {
                oldCache.Id,
                enrollments = new[] { new { id = oldCache.EnrollmentId, enrolledOn = month.AddDays(2) } },
            };
            reopened.SavePage(detailsPath, JsonSerializer.Serialize(detail, Json.Options));
            var recovered = OfflineStudentSearch.Search(reopened, null, "INF2", null, 1, enrolledMonth: month)!;
            Assert.Equal(["INF201", "INF202"], recovered.Page.Items.Select(row => row.Matricule));
            Assert.True(recovered.Complete);
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void Index_en_memoire_se_met_a_jour_apres_saisie_locale_et_copie_serveur()
    {
        var folder = Path.Combine(Path.GetTempPath(), "scolia-index-fast-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new OfflineStore(new Uri("https://school.example:5080/"), folder)
            {
                User = "secretariat"
            };
            var id = Guid.NewGuid();
            var pupil = new StudentListItem(id, Guid.NewGuid(), "INF293",
                "ANCIEN", "KABEYA", "PAUL", "M", "INF1", "Actif", null, 0m, 0m);
            var path = OfflinePreparation.PagePath(1);
            store.SavePage(path, JsonSerializer.Serialize(
                new PagedResult<StudentListItem>([pupil], 1, 1, 50, null), Json.Options));

            Assert.NotNull(OfflineStudentSearch.Search(store, "ANCIEN", null, null, 1));
            Assert.Single(OfflineStudentSearch.Search(store, "ANCIEN", null, null, 1)!.Page.Items);

            var queued = new OutboxItem
            {
                User = store.User, Method = "PUT", Path = $"api/apprenants/{id}",
                Key = Guid.NewGuid().ToString("N"),
                Body = "{\"lastName\":\"NOUVEAU\"}"
            };
            store.Enqueue(queued);
            Assert.Single(OfflineStudentSearch.Search(store, "NOUVEAU", null, null, 1)!.Page.Items);
            Assert.Empty(OfflineStudentSearch.Search(store, "ANCIEN", null, null, 1)!.Page.Items);

            store.Sent(queued.Id);
            Assert.Single(OfflineStudentSearch.Search(store, "ANCIEN", null, null, 1)!.Page.Items);

            var changed = pupil with { LastName = "RETABLI" };
            store.SavePage(path, JsonSerializer.Serialize(
                new PagedResult<StudentListItem>([changed], 1, 1, 50, null), Json.Options));
            Assert.Single(OfflineStudentSearch.Search(store, "RETABLI", null, null, 1)!.Page.Items);
            Assert.Empty(OfflineStudentSearch.Search(store, "ANCIEN", null, null, 1)!.Page.Items);

            store.User = "comptabilite";
            Assert.Null(OfflineStudentSearch.Search(store, "RETABLI", null, null, 1));
            store.User = "secretariat";
            Assert.Single(OfflineStudentSearch.Search(store, "RETABLI", null, null, 1)!.Page.Items);
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void Pages_chiffrees_sont_lues_en_lot_sans_fuite_entre_utilisateurs()
    {
        var folder = Path.Combine(Path.GetTempPath(), "scolia-pages-bulk-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new OfflineStore(new Uri("https://school.example:5080/"), folder) { User = "secretariat" };
            var first = OfflinePreparation.PagePath(1);
            var second = OfflinePreparation.PagePath(2);
            store.SavePage(first, "{\"total\":2}");
            store.SavePage(second, "{\"total\":3}");
            var pages = store.ReadPages([first, second]);
            Assert.Equal(2, pages.Count);
            Assert.Contains("\"total\":2", pages[first], StringComparison.Ordinal);
            store.User = "comptabilite";
            Assert.Empty(store.ReadPages([first, second]));
            store.User = "secretariat";
            Assert.Equal(2, store.ReadPages([first, second]).Count);
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void Cached_index_remains_private_to_the_authenticated_account()
    {
        var folder = Path.Combine(Path.GetTempPath(), "scolia-offline-prepare-" + Guid.NewGuid().ToString("N"));
        try
        {
            var server = new Uri("https://school.example:5080/");
            var store = new OfflineStore(server, folder) { User = "secretariat" };
            var pupil = new StudentListItem(Guid.NewGuid(), Guid.NewGuid(), "INF293",
                "EXEMPLE", "ELEVE", "TEST", "F", "INF1", "Actif", null, 2500m, 500m);
            var page = new PagedResult<StudentListItem>([pupil], 1, 1,
                OfflinePreparation.PageSize, null);
            store.SavePage(OfflinePreparation.PagePath(1), JsonSerializer.Serialize(page, Json.Options));

            var found = OfflineStudentSearch.Search(store, "EXEMPLE", null, null, 1);
            Assert.NotNull(found);
            Assert.True(found.Complete);
            Assert.Single(found.Page.Items);

            store.User = "comptabilite";
            Assert.Null(OfflineStudentSearch.Search(store, "EXEMPLE", null, null, 1));
            Assert.Null(store.ReadPage(OfflinePreparation.PagePath(1)));

            store.User = "secretariat";
            Assert.NotNull(store.ReadPage(OfflinePreparation.PagePath(1)));
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void Modification_des_droits_reinitialise_la_preparation_sans_perdre_les_operations()
    {
        var folder = Path.Combine(Path.GetTempPath(), "scolia-offline-permissions", Guid.NewGuid().ToString("N"));
        try
        {
            var store = new OfflineStore(new Uri("https://school.example:5080/"), folder) { User = "secretariat" };
            var path = OfflinePreparation.PagePath(1);
            const string revision = "epoch:21";
            store.SavePage(path, "{}");
            store.SaveSyncCheckpointFor(store.User, revision);
            store.BeginPreparationFor(store.User, revision + "|dossiers");
            store.MarkPreparedFor(store.User, revision + "|dossiers", path);
            store.Enqueue(new OutboxItem { Key = "LOCAL-TEST", Path = "api/apprenants", Body = "{}" });
            store.User = "comptabilite";
            store.SavePage(path, "{}");
            store.SaveSyncCheckpointFor(store.User, revision);

            store.InvalidateReadSnapshotsFor("secretariat");

            Assert.Equal(revision, store.ReadSyncCheckpointFor("comptabilite"));
            Assert.NotNull(store.ReadPage(path));
            store.User = "secretariat";
            Assert.Null(store.ReadSyncCheckpointFor(store.User));
            Assert.Null(store.ReadPage(path));
            Assert.False(store.WasPreparedFor(store.User, revision + "|dossiers", path));
            Assert.Equal("LOCAL-TEST", Assert.Single(store.Outbox()).Key);
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void La_revision_et_les_pages_locales_restent_separees_par_compte()
    {
        var folder = Path.Combine(Path.GetTempPath(), "scolia-incremental-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new OfflineStore(new Uri("https://school.example:5080/"), folder)
            {
                User = "secretariat"
            };
            var path = OfflinePreparation.PagePath(1);
            store.SavePage(path, "{\"total\":1}");
            var before = store.SearchRevision;
            store.TouchPageFor("secretariat", path, "{\"total\":1}");
            Assert.Equal(before, store.SearchRevision);
            store.SaveSyncCheckpointFor("secretariat", "epochA:123");
            Assert.Equal("epochA:123", store.ReadSyncCheckpointFor("secretariat"));

            store.User = "comptabilite";
            Assert.Null(store.ReadSyncCheckpointFor("comptabilite"));
            Assert.Null(store.ReadPage(path));
            store.SaveSyncCheckpointFor("comptabilite", "epochB:999");

            store.User = "secretariat";
            Assert.Equal("epochA:123", store.ReadSyncCheckpointFor("secretariat"));
            Assert.Contains("\"total\":1", store.ReadPage(path)!.Value.Json);
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
        }
    }
}
