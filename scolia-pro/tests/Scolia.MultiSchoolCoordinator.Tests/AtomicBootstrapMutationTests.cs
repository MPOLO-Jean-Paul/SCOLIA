using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Scolia.Api;
using Scolia.Application.Dtos;
using Scolia.Application.Services;
using Scolia.Infrastructure.Persistence;

namespace Scolia.MultiSchoolCoordinator.Tests;

public sealed class AtomicBootstrapMutationTests
{
    [Fact]
    public async Task Actual_setup_rolls_back_if_the_durable_event_cannot_commit_then_restarts_without_loss()
    {
        if (!OperatingSystem.IsLinux()) return;
        var directory = Path.Combine(Path.GetTempPath(), "scolia-atomic-bootstrap-" + Guid.NewGuid().ToString("N"));
        try
        {
            await using (var host = await ScoliaHost.CreateAsync([
                "--Scolia:Stockage:DataDirectory", directory,
                "--Scolia:Reseau:ServeurDedie", "true", "--Scolia:Reseau:Port", "5080",
                "--Scolia:Reseau:AccesReseauLocal", "false", "--Scolia:Reseau:Https:Actif", "false",
                "--Scolia:Licence:AutomaticRegistration", "false", "--Scolia:Licence:ServiceUrl", "",
                "--Scolia:Central:Origin", "", "--Scolia:Central:CaptureBootstrapOutbox", "true",
                "--Scolia:OuvrirNavigateur", "false", "--Scolia:Icone", "false", "--urls", "http://127.0.0.1:5080"
            ]) ?? throw new InvalidOperationException("Hôte de recette absent."))
            {
                using (var scope = host.Services.CreateScope())
                {
                    var db = scope.ServiceProvider.GetRequiredService<ScoliaDbContext>();
                    await db.Database.ExecuteSqlRawAsync("""
                        CREATE TRIGGER recipe_fail_bootstrap BEFORE INSERT ON CentralBootstrapOutbox
                        BEGIN SELECT RAISE(ABORT,'interruption synthétique'); END;
                        """);
                }
                using (var scope = host.Services.CreateScope())
                {
                    var setup = scope.ServiceProvider.GetRequiredService<SetupService>();
                    await Assert.ThrowsAsync<DbUpdateException>(() => setup.InitializeAsync(Request()));
                }
                using (var scope = host.Services.CreateScope())
                {
                    var db = scope.ServiceProvider.GetRequiredService<ScoliaDbContext>();
                    Assert.Empty(await db.Schools.AsNoTracking().ToListAsync());
                    Assert.Empty(await db.Users.AsNoTracking().ToListAsync());
                    Assert.Empty(await db.CentralBootstrapMutations.AsNoTracking().ToListAsync());
                    await db.Database.ExecuteSqlRawAsync("DROP TRIGGER recipe_fail_bootstrap");
                }
                using (var scope = host.Services.CreateScope())
                {
                    var setup = scope.ServiceProvider.GetRequiredService<SetupService>();
                    await setup.InitializeAsync(Request());
                }
            }
            // Simulate restart before any network or acknowledgement. The school, account and exact events persisted.
            await using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
            { DataSource = Path.Combine(directory, "scolia.db"), Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString());
            await connection.OpenAsync();
            await using var cmd = connection.CreateCommand();
            cmd.CommandText = "SELECT COUNT(*) FROM CentralBootstrapOutbox";
            Assert.Equal(3L, (long)(await cmd.ExecuteScalarAsync())!);
            cmd.CommandText = "SELECT COUNT(*) FROM Etablissement";
            Assert.Equal(1L, (long)(await cmd.ExecuteScalarAsync())!);
            // The journal records references, not passwords or verifiers or names.
            cmd.CommandText = "PRAGMA table_info('CentralBootstrapOutbox')";
            await using var reader = await cmd.ExecuteReaderAsync();
            var columns = new List<string>();
            while (await reader.ReadAsync()) columns.Add(reader.GetString(1));
            Assert.Equal(new[] { "Sequence", "OperationId", "SchoolId", "SubjectId", "Revision", "Kind", "CreatedUtc" }.Order(),
                columns.Order());
        }
        finally { if (Directory.Exists(directory)) Directory.Delete(directory, true); }
    }

    private static SetupRequest Request() => new("École synthétique atomique", "RECETTE-ATOMIQUE", null,
        "Lubumbashi", null, "CDF", "FC", "2026-2027", 9, 10, "secretariat", "Responsable fictif",
        "Recette_Atomique2026!", false, LastOnTimeDay: 5);
}
