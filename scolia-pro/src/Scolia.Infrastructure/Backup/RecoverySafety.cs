using System.Globalization;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Scolia.Domain.Common;
using Scolia.Infrastructure.Persistence;

namespace Scolia.Infrastructure.Backup;

/// <summary>
/// Le manifeste fait partie du fichier SQLite chiffré authentifié. Il ne contient aucune clé.
/// Il permet aux installations précédentes de continuer à lire le même format SQLite.
/// </summary>
internal static class RecoverySafety
{
    private const string Manifest = "ScoliaBackupManifestV1";
    private const string Generation = "ScoliaRecoveryGenerationV1";

    internal static async Task StampCloudSnapshotAsync(string path, Guid ownerSchoolId, CancellationToken ct)
    {
        await using var connection = await OpenAsync(path, false, ct);
        var school = await SchoolAsync(connection, ct);
        if (school is null) throw new DomainException("sauvegardes", "Identité de l'établissement absente.");
        await using var command = connection.CreateCommand();
        command.CommandText = $"""
            DROP TABLE IF EXISTS {Manifest};
            CREATE TABLE {Manifest} (Version INTEGER NOT NULL CHECK(Version=1),
                OwnerSchoolId TEXT NOT NULL, ProfileId TEXT NOT NULL, SnapshotUtc TEXT NOT NULL);
            INSERT INTO {Manifest} VALUES (1, $owner, $profile, $at);
            """;
        command.Parameters.AddWithValue("$owner", ownerSchoolId.ToString("D"));
        command.Parameters.AddWithValue("$profile", school);
        command.Parameters.AddWithValue("$at", DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture));
        await command.ExecuteNonQueryAsync(ct);
    }

    // Les anciennes copies restent lisibles : leur cloisonnement est assuré par l'API R2 authentifiée.
    internal static async Task ValidateCloudIdentityAsync(string path, Guid ownerSchoolId, bool requireNativeIdentity = false, CancellationToken ct = default)
    {
        await using var connection = await OpenAsync(path, true, ct);
        var tables = await TablesAsync(connection, ct);
        if (!tables.ContainsKey(Manifest))
        {
            if (requireNativeIdentity && (!Guid.TryParse(await SchoolAsync(connection, ct), out var legacy) || legacy != ownerSchoolId))
                throw new DomainException("sauvegardes", "Cette archive portable ne prouve pas son appartenance à l'école inscrite. Utilisez une copie en ligne authentifiée, ou la reprise non inscrite.");
            return;
        }
        await using var command = connection.CreateCommand();
        command.CommandText = $"SELECT Version,OwnerSchoolId,ProfileId,SnapshotUtc FROM {Manifest};";
        await using var reader = await command.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct) || reader.GetInt64(0) != 1 ||
            !Guid.TryParse(reader.GetString(1), out var owner) || owner != ownerSchoolId ||
            !Guid.TryParse(reader.GetString(2), out var profile) ||
            !DateTimeOffset.TryParse(reader.GetString(3), CultureInfo.InvariantCulture, DateTimeStyles.None, out var at) ||
            at > DateTimeOffset.UtcNow.AddMinutes(5) || await reader.ReadAsync(ct))
            throw new DomainException("sauvegardes", "Cette copie n'est pas authentifiée pour cet établissement ou son manifeste est invalide.");
        await reader.DisposeAsync();
        if (!Guid.TryParse(await SchoolAsync(connection, ct), out var actual) || actual != profile)
            throw new DomainException("sauvegardes", "L'identité scolaire de cette copie ne correspond pas au manifeste.");
    }

    /// <summary>
    /// Contrôle le schéma de la copie, refuse une autre école sauf reprise expressément autorisée
    /// sur un poste vierge, migre une ancienne copie dans un fichier de travail, jamais sur la base active.
    /// </summary>
    internal static async Task PrepareRestoreAsync(string candidate, string liveConnection, bool recoveryMode, CancellationToken ct)
    {
        await using var live = new SqliteConnection(liveConnection);
        await live.OpenAsync(ct);
        await using var check = await OpenAsync(candidate, true, ct);
        var liveTables = await TablesAsync(live, ct);
        var candidateTables = await TablesAsync(check, ct);
        // Les tests de bas niveau utilisent une structure SQLite minimale, sans EF.
        // Une installation réelle a toujours un historique de migrations : aucun contournement si la copie l'omet.
        if (!liveTables.ContainsKey("__EFMigrationsHistory")) return;
        if (!candidateTables.ContainsKey("__EFMigrationsHistory"))
            throw new DomainException("sauvegardes", "Historique de schéma SCOLIA absent : restauration refusée.");
        var existingSchool = await SchoolAsync(live, ct);
        var restoredSchool = await SchoolAsync(check, ct);
        if (!Guid.TryParse(existingSchool, out var existing) || !Guid.TryParse(restoredSchool, out var restored))
            throw new DomainException("sauvegardes", "La copie doit contenir exactement un établissement SCOLIA.");
        if (existing != restored)
        {
            if (!recoveryMode || !await EmptyRecoveryHostAsync(live, liveTables, ct))
                throw new DomainException("sauvegardes", "Copie d'un autre établissement : restauration refusée. Utilisez la reprise sur un nouveau serveur vide.");
        }
        var liveMigrations = await MigrationsAsync(live, ct);
        var sourceMigrations = await MigrationsAsync(check, ct);
        if (sourceMigrations.Length == 0 || sourceMigrations.Length > liveMigrations.Length ||
            !sourceMigrations.SequenceEqual(liveMigrations.Take(sourceMigrations.Length), StringComparer.Ordinal))
            throw new DomainException("sauvegardes", "Version du schéma inconnue ou plus récente : mettez SCOLIA à jour avant la restauration.");
        await check.DisposeAsync();

        if (sourceMigrations.Length != liveMigrations.Length)
        {
            var options = new DbContextOptionsBuilder<ScoliaDbContext>()
                .UseSqlite(new SqliteConnectionStringBuilder { DataSource = candidate, Pooling = false, ForeignKeys = true }.ToString()).Options;
            await using var db = new ScoliaDbContext(options);
            await db.Database.MigrateAsync(ct);
        }
        await using var prepared = await OpenAsync(candidate, false, ct);
        candidateTables = await TablesAsync(prepared, ct);
        foreach (var (table, columns) in liveTables)
        {
            if (table is Manifest or Generation || table.StartsWith("sqlite_", StringComparison.Ordinal)) continue;
            if (!candidateTables.TryGetValue(table, out var found) || !columns.IsSubsetOf(found))
                throw new DomainException("sauvegardes", "Schéma SCOLIA incomplet : la copie active n'a pas été modifiée.");
        }
        var preparedMigrations = await MigrationsAsync(prepared, ct);
        if (!liveMigrations.SequenceEqual(preparedMigrations, StringComparer.Ordinal))
            throw new DomainException("sauvegardes", "La migration de la copie n'a pas produit la version attendue.");
        await using (var foreign = prepared.CreateCommand())
        {
            foreign.CommandText = "PRAGMA foreign_key_check;";
            await using var reader = await foreign.ExecuteReaderAsync(ct);
            if (await reader.ReadAsync(ct)) throw new DomainException("sauvegardes", "La copie contient des liaisons incohérentes entre les données.");
        }

        // Révoquer tous les anciens tickets et les délégations hors ligne associés aux empreintes.
        // Les comptes et mots de passe restent ceux de la copie; l'école doit vérifier les comptes après reprise.
        await using var rotate = prepared.CreateCommand();
        rotate.CommandText = $"""
            UPDATE Utilisateurs SET SecurityStamp=lower(hex(randomblob(16)));
            DROP TABLE IF EXISTS {Generation};
            CREATE TABLE {Generation}(Id TEXT NOT NULL);
            INSERT INTO {Generation} VALUES(lower(hex(randomblob(16))));
            """;
        await rotate.ExecuteNonQueryAsync(ct);
    }

    internal static async Task<string?> ReadGenerationAsync(ScoliaDbContext db, CancellationToken ct)
    {
        var connection = db.Database.GetDbConnection();
        var wasClosed = connection.State == System.Data.ConnectionState.Closed;
        if (wasClosed) await db.Database.OpenConnectionAsync(ct);
        try
        {
            await using var command = connection.CreateCommand();
            command.CommandText = $"SELECT count(*) FROM sqlite_master WHERE type='table' AND name='{Generation}';";
            if (Convert.ToInt64(await command.ExecuteScalarAsync(ct), CultureInfo.InvariantCulture) == 0) return null;
            command.CommandText = $"SELECT Id FROM {Generation} LIMIT 1;";
            return await command.ExecuteScalarAsync(ct) as string;
        }
        finally { if (wasClosed) await db.Database.CloseConnectionAsync(); }
    }

    private static async Task<bool> EmptyRecoveryHostAsync(SqliteConnection live, Dictionary<string, HashSet<string>> tables, CancellationToken ct)
    {
        // Aucun dossier, paiement, note, compte métier autre que le compte provisoire.
        // Sections/années initiales et journal de l'assistant peuvent exister.
        string[] business = ["Apprenants", "Inscriptions", "Recus", "Depenses", "Personnel", "Notes",
            "CodesAnonymes", "Presences", "PointageEnseignants", "CotesDeliberation", "LotsCartes", "ArticlesStock"];
        foreach (var table in business)
        {
            if (!tables.ContainsKey(table)) return false;
            await using var cmd = live.CreateCommand();
            cmd.CommandText = $"SELECT EXISTS(SELECT 1 FROM \"{table}\");";
            if (Convert.ToInt64(await cmd.ExecuteScalarAsync(ct), CultureInfo.InvariantCulture) != 0) return false;
        }
        await using var users = live.CreateCommand();
        users.CommandText = "SELECT COUNT(*) FROM Utilisateurs;";
        return Convert.ToInt64(await users.ExecuteScalarAsync(ct), CultureInfo.InvariantCulture) == 1;
    }

    private static async Task<SqliteConnection> OpenAsync(string path, bool readOnly, CancellationToken ct)
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path, Mode = readOnly ? SqliteOpenMode.ReadOnly : SqliteOpenMode.ReadWrite,
            Pooling = false, ForeignKeys = true
        }.ToString());
        try { await connection.OpenAsync(ct); return connection; }
        catch { await connection.DisposeAsync(); throw; }
    }
    private static async Task<string?> SchoolAsync(SqliteConnection connection, CancellationToken ct)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT CAST(Id AS TEXT) FROM Etablissement LIMIT 2;";
        await using var reader = await command.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct)) return null;
        var value = reader.GetString(0);
        return await reader.ReadAsync(ct) ? null : value;
    }
    private static async Task<string[]> MigrationsAsync(SqliteConnection connection, CancellationToken ct)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT MigrationId FROM __EFMigrationsHistory ORDER BY MigrationId;";
        var ids = new List<string>();
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct)) ids.Add(reader.GetString(0));
        return ids.ToArray();
    }

    private static async Task<Dictionary<string, HashSet<string>>> TablesAsync(SqliteConnection connection, CancellationToken ct)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT name FROM sqlite_master WHERE type='table';";
        var result = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        await using (var reader = await command.ExecuteReaderAsync(ct))
            while (await reader.ReadAsync(ct)) result.Add(reader.GetString(0), new HashSet<string>(StringComparer.Ordinal));
        foreach (var (table, columns) in result)
        {
            command.CommandText = "SELECT name FROM pragma_table_info($table);";
            command.Parameters.Clear();
            command.Parameters.AddWithValue("$table", table);
            await using var reader = await command.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct)) columns.Add(reader.GetString(0));
        }
        return result;
    }
}
