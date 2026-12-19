using System.Text;
using Microsoft.Data.Sqlite;

namespace Scolia.Bureau.Infrastructure;

/// <summary>Cache et journal SQLite v1. Les valeurs sensibles sont chiffrées avant de parvenir à SQLite/WAL.</summary>
internal sealed class OfflineDatabase
{
    private readonly string connectionString;
    public OfflineDatabase(string root)
    {
        connectionString = new SqliteConnectionStringBuilder
        { DataSource = Path.Combine(root, "hors-ligne.db"), Pooling = false, DefaultTimeout = 15 }.ToString();
        using var db = Open();
        using var command = db.CreateCommand();
        command.CommandText = "PRAGMA journal_mode=WAL; PRAGMA synchronous=FULL; CREATE TABLE IF NOT EXISTS state (key TEXT PRIMARY KEY, value BLOB NOT NULL); PRAGMA user_version=1;";
        command.ExecuteNonQuery();
    }

    private SqliteConnection Open()
    {
        var db = new SqliteConnection(connectionString);
        db.Open();
        using var command = db.CreateCommand();
        command.CommandText = "PRAGMA synchronous=FULL;";
        command.ExecuteNonQuery();
        return db;
    }

    public string? Read(string key)
    {
        using var db = Open();
        return Read(db, null, key);
    }

    public IReadOnlyList<string> ReadPrefix(string prefix, int limit)
    {
        using var db = Open();
        using var command = db.CreateCommand();
        command.CommandText = "SELECT value FROM state WHERE key LIKE $prefix || '%' ORDER BY key LIMIT $limit";
        command.Parameters.AddWithValue("$prefix", prefix);
        command.Parameters.AddWithValue("$limit", limit);
        using var reader = command.ExecuteReader();
        var result = new List<string>();
        while (reader.Read()) result.Add(Encoding.UTF8.GetString(SecretStore.Unprotect((byte[])reader[0])));
        return result;
    }

    /// <summary>
    /// Lit une série de clichés en UNE requête SQLite au lieu d'ouvrir une
    /// connexion et de reconfigurer le journal WAL à chaque page.
    /// Les blobs restent chiffrés sur disque ; le déchiffrement n'a lieu
    /// qu'après l'accès autorisé au fichier local.
    /// </summary>
    public IReadOnlyDictionary<string, string> ReadMany(IReadOnlyList<string> keys)
    {
        if (keys.Count == 0) return new Dictionary<string, string>(StringComparer.Ordinal);
        if (keys.Count > MaximumReadKeys) throw new ArgumentOutOfRangeException(nameof(keys));
        using var db = Open();
        using var command = db.CreateCommand();
        var parameters = new string[keys.Count];
        for (var i = 0; i < keys.Count; i++)
        {
            var name = "$key" + i.ToString(System.Globalization.CultureInfo.InvariantCulture);
            parameters[i] = name;
            command.Parameters.AddWithValue(name, keys[i]);
        }
        command.CommandText = "SELECT key,value FROM state WHERE key IN (" + string.Join(",", parameters) + ")";
        using var reader = command.ExecuteReader();
        var result = new Dictionary<string, string>(keys.Count, StringComparer.Ordinal);
        while (reader.Read())
            result.Add(reader.GetString(0), Encoding.UTF8.GetString(SecretStore.Unprotect((byte[])reader[1])));
        return result;
    }

    internal const int MaximumReadKeys = 500;

    private static string? Read(SqliteConnection db, SqliteTransaction? transaction, string key)
    {
        using var command = db.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT value FROM state WHERE key=$key";
        command.Parameters.AddWithValue("$key", key);
        return command.ExecuteScalar() is byte[] bytes ? Encoding.UTF8.GetString(SecretStore.Unprotect(bytes)) : null;
    }

    /// <summary>Supprime une seule entrée chiffrée du compte concerné, sans toucher aux journaux.</summary>
    public void Delete(string key)
    {
        using var db = Open();
        using var command = db.CreateCommand();
        command.CommandText = "DELETE FROM state WHERE key = $key";
        command.Parameters.AddWithValue("$key", key);
        command.ExecuteNonQuery();
    }

    /// <summary>Supprime seulement les marques de préparation d'une ancienne révision :
    /// aucune page, transaction hors ligne ou session n'est affectée.</summary>
    public void DeletePrefix(string prefix)
    {
        if (string.IsNullOrWhiteSpace(prefix)) throw new ArgumentException("Préfixe requis.", nameof(prefix));
        using var db = Open();
        using var command = db.CreateCommand();
        command.CommandText = "DELETE FROM state WHERE substr(key,1,length($prefix)) = $prefix";
        command.Parameters.AddWithValue("$prefix", prefix);
        command.ExecuteNonQuery();
    }

    // Les anciennes versions ont rangé les files de sections dans les pages.
    // Examiner leur enveloppe avant suppression, dans la même transaction.
    public void DeletePrefixExcept(string prefix, Func<string, bool> preserve)
    {
        using var db = Open();
        using var transaction = db.BeginTransaction(deferred: false);
        using var select = db.CreateCommand();
        select.Transaction = transaction;
        select.CommandText = "SELECT key,value FROM state WHERE substr(key,1,length($prefix))=$prefix";
        select.Parameters.AddWithValue("$prefix", prefix);
        var keys = new List<string>();
        using (var reader = select.ExecuteReader())
        {
            while (reader.Read())
            {
                var content = SecretStore.Unprotect((byte[])reader[1]);
                try
                {
                    if (!preserve(Encoding.UTF8.GetString(content))) keys.Add(reader.GetString(0));
                }
                finally { System.Security.Cryptography.CryptographicOperations.ZeroMemory(content); }
            }
        }
        using var delete = db.CreateCommand();
        delete.Transaction = transaction;
        delete.CommandText = "DELETE FROM state WHERE key=$key";
        var keyParameter = delete.Parameters.Add("$key", SqliteType.Text);
        foreach (var key in keys)
        {
            keyParameter.Value = key;
            delete.ExecuteNonQuery();
        }
        transaction.Commit();
    }

    public void Write(string key, string value) => Update([key], values => values[key] = value);

    /// <summary>Verrou d'écriture SQLite commun aux instances : lecture et changements font une seule transaction.</summary>
    public void Update(string[] keys, Action<Dictionary<string, string?>> change)
    {
        using var db = Open();
        using var transaction = db.BeginTransaction(deferred: false);
        var values = keys.ToDictionary(k => k, k => Read(db, transaction, k), StringComparer.Ordinal);
        change(values);
        foreach (var (key, value) in values)
        {
            using var command = db.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "INSERT INTO state(key,value) VALUES($key,$value) ON CONFLICT(key) DO UPDATE SET value=excluded.value";
            command.Parameters.AddWithValue("$key", key);
            command.Parameters.AddWithValue("$value", SecretStore.Protect(Encoding.UTF8.GetBytes(value ?? string.Empty)));
            command.ExecuteNonQuery();
        }
        transaction.Commit();
    }
}
