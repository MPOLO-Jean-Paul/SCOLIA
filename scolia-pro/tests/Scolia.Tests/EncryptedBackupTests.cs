using System.Security.Cryptography;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Scolia.Domain.Common;
using Scolia.Infrastructure.Backup;

namespace Scolia.Tests;

public sealed class EncryptedBackupTests
{
    private const string Passphrase = "Une phrase confidentielle de douze caracteres et plus";

    [Fact]
    public void Encrypted_backup_roundtrip_does_not_expose_sqlite_bytes()
    {
        var original = RandomNumberGenerator.GetBytes(4096);
        var secured = BackupProtection.Encrypt(original, Passphrase);
        Assert.False(secured.AsSpan().IndexOf(original) >= 0);
        Assert.Equal(original, BackupProtection.Decrypt(secured, Passphrase));
        Assert.NotEqual(Convert.ToBase64String(BackupProtection.Encrypt(original, Passphrase)),
            Convert.ToBase64String(secured)); // Nouveau sel et nonce à chaque export.
    }

    [Fact]
    public void Wrong_password_tampering_and_weak_passphrases_are_rejected()
    {
        var protectedBytes = BackupProtection.Encrypt([1, 2, 3, 4, 5], Passphrase);
        Assert.Throws<DomainException>(() => BackupProtection.Decrypt(protectedBytes, "Une autre phrase de secours"));
        var changed = (byte[])protectedBytes.Clone();
        changed[^1] ^= 0x01;
        Assert.Throws<DomainException>(() => BackupProtection.Decrypt(changed, Passphrase));
        Assert.Throws<DomainException>(() => BackupProtection.Encrypt([1, 2, 3], "faible"));
    }

    [Fact]
    public async Task Encrypted_archive_with_foreign_sqlite_schema_cannot_replace_scolia()
    {
        var folder = Path.Combine(Path.GetTempPath(), "scolia-backup-foreign-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            var foreignPath = Path.Combine(folder, "foreign.db");
            await using (var connection = new SqliteConnection(
                new SqliteConnectionStringBuilder { DataSource = foreignPath, Pooling = false }.ToString()))
            {
                await connection.OpenAsync();
                await using var command = connection.CreateCommand();
                command.CommandText = "CREATE TABLE ForeignRecords (Id INTEGER PRIMARY KEY);";
                await command.ExecuteNonQueryAsync();
            }
            var encrypted = BackupProtection.Encrypt(await File.ReadAllBytesAsync(foreignPath), Passphrase);
            var options = Options.Create(new ScoliaStorageOptions { DataDirectory = folder });
            var backups = new BackupService(options, NullLogger<BackupService>.Instance);
            await Assert.ThrowsAsync<DomainException>(() => backups.ImportEncryptedAsync(encrypted, Passphrase));
            Assert.Empty(backups.List()); // L'archive rejetée ne doit pas survivre sous forme de sauvegarde.
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public async Task Imported_encrypted_copy_is_verified_without_restoring_live_database()
    {
        var folder = Path.Combine(Path.GetTempPath(), "scolia-backup-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            var options = Options.Create(new ScoliaStorageOptions { DataDirectory = folder });
            await using (var live = new SqliteConnection(options.Value.ConnectionString))
            {
                await live.OpenAsync();
                await using var cmd = live.CreateCommand();
                cmd.CommandText = """
                    CREATE TABLE Etablissement (Id INTEGER PRIMARY KEY);
                    CREATE TABLE Apprenants (Id INTEGER PRIMARY KEY);
                    CREATE TABLE Inscriptions (Id INTEGER PRIMARY KEY);
                    CREATE TABLE Recus (Id INTEGER PRIMARY KEY);
                    CREATE TABLE Dossiers (Id INTEGER PRIMARY KEY, Valeur TEXT NOT NULL);
                    INSERT INTO Dossiers (Valeur) VALUES ('demo');
                    """;
                await cmd.ExecuteNonQueryAsync();
            }

            var backups = new BackupService(options, NullLogger<BackupService>.Instance);
            var saved = await backups.CreateAsync("verification");
            var archive = await backups.ExportEncryptedAsync(saved.Name, Passphrase);
            var imported = await backups.ImportEncryptedAsync(archive, Passphrase);
            Assert.NotEqual(saved.Name, imported.Name);
            var checkedCopy = await backups.VerifyAsync(imported.Name);
            Assert.True(checkedCopy.Intact);
            Assert.True(checkedCopy.FingerprintMatches);
            Assert.True(await backups.CheckLiveDatabaseAsync()); // Importer ne restaure pas.
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public async Task Automatic_backup_is_encrypted_verified_recoverable_and_rejects_tampering()
    {
        var folder = Path.Combine(Path.GetTempPath(), "scolia-auto-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            var options = Options.Create(new ScoliaStorageOptions { DataDirectory = folder });
            async Task<string?> Query(string sql)
            {
                await using var live = new SqliteConnection(options.Value.ConnectionString);
                await live.OpenAsync();
                await using var cmd = live.CreateCommand();
                cmd.CommandText = sql;
                return (await cmd.ExecuteScalarAsync())?.ToString();
            }
            await Query("""
                CREATE TABLE Etablissement (Id INTEGER PRIMARY KEY);
                CREATE TABLE Apprenants (Id INTEGER PRIMARY KEY);
                CREATE TABLE Inscriptions (Id INTEGER PRIMARY KEY);
                CREATE TABLE Recus (Id INTEGER PRIMARY KEY);
                CREATE TABLE Dossiers (Id INTEGER PRIMARY KEY, Valeur TEXT NOT NULL);
                INSERT INTO Dossiers (Valeur) VALUES ('donnee-demo');
                """);
            var backups = new BackupService(options, NullLogger<BackupService>.Instance);
            var legacy = await backups.CreateAsync("manuelle");
            var automatic = await backups.CreateAsync("automatique");
            Assert.EndsWith(".scolia-local", automatic.Name);
            var original = await File.ReadAllBytesAsync(backups.PathOf(automatic.Name));
            Assert.False(original.AsSpan().StartsWith("SQLite format 3"u8));
            Assert.True((await backups.VerifyAsync(automatic.Name)).FingerprintMatches);
            Assert.True((await backups.VerifyAsync(automatic.Name)).Intact);
            var portable = await backups.ExportEncryptedAsync(automatic.Name, Passphrase);
            Assert.NotEmpty(portable);
            await Assert.ThrowsAsync<DomainException>(() => backups.ImportEncryptedAsync(original, Passphrase));
            // Cloud imports only plaintext SQLite; a local archive is never accepted as a database.
            await Assert.ThrowsAsync<DomainException>(() => backups.ImportPlainAsync(original, "enligne"));
            Assert.Equal(2, backups.List().Count);
            await Query("UPDATE Dossiers SET Valeur = 'nouveau';");
            var keyPath = Path.Combine(folder, "cles", "sauvegarde-locale-v1.key");
            var key = await File.ReadAllBytesAsync(keyPath);
            File.Delete(keyPath);
            Assert.False(backups.List().Single(b => b.Name == automatic.Name).LocalKeyAvailable);
            var missing = await backups.VerifyAsync(automatic.Name);
            Assert.False(missing.Intact);
            Assert.Contains("Clé locale", missing.Problem);
            await Assert.ThrowsAsync<DomainException>(() => backups.CreateAsync("automatique"));
            Assert.False(File.Exists(keyPath));
            Assert.Throws<DomainException>(() => backups.Cleanup(1, 1));
            Assert.Equal("nouveau", await Query("SELECT Valeur FROM Dossiers;"));
            await File.WriteAllBytesAsync(keyPath, RandomNumberGenerator.GetBytes(32));
            Assert.False((await backups.VerifyAsync(automatic.Name)).Intact);
            await Assert.ThrowsAsync<DomainException>(() => backups.RestoreAsync(automatic.Name));
            Assert.Equal("nouveau", await Query("SELECT Valeur FROM Dossiers;"));
            await File.WriteAllBytesAsync(keyPath, key);
            var changed = (byte[])original.Clone();
            changed[^1] ^= 1;
            await File.WriteAllBytesAsync(backups.PathOf(automatic.Name), changed);
            Assert.False((await backups.VerifyAsync(automatic.Name)).Intact);
            await Assert.ThrowsAsync<DomainException>(() => backups.RestoreAsync(automatic.Name));
            Assert.Equal("nouveau", await Query("SELECT Valeur FROM Dossiers;"));
            await File.WriteAllBytesAsync(backups.PathOf(automatic.Name), original[..^1]);
            Assert.False((await backups.VerifyAsync(automatic.Name)).Intact);
            await File.WriteAllBytesAsync(backups.PathOf(automatic.Name), original);
            var restarted = new BackupService(options, NullLogger<BackupService>.Instance);
            await restarted.RestoreAsync(automatic.Name);
            Assert.Equal("donnee-demo", await Query("SELECT Valeur FROM Dossiers;"));
            Assert.True((await restarted.VerifyAsync(legacy.Name)).Intact);
            Assert.Contains(restarted.List(), b => b.Name.Contains("avantrestauration"));
            Assert.Empty(Directory.EnumerateFiles(Path.Combine(options.Value.BackupDirectory, ".travail")));
            Assert.Throws<DomainException>(() => restarted.Cleanup(0, 1));
            Assert.Throws<DomainException>(() => restarted.Cleanup(1, -1));
            Assert.Throws<DomainException>(() => restarted.Cleanup(1, 3651));
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
        }
    }
}
