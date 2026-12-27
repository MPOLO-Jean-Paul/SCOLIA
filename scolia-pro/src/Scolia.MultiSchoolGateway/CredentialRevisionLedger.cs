using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Scolia.Domain.Security;

namespace Scolia.MultiSchoolGateway;

public enum CredentialStageResult { Accepted, Duplicate, Rejected, Conflict }

/// <summary>Recipe-only durable anti-replay ledger. Never stores a verifier, password, private key or token.
/// Acceptance is ONLY validation of a sealed envelope; it does not activate a login or change an account.</summary>
public sealed class CredentialRevisionLedger
{
    private readonly string connectionString;
    public CredentialRevisionLedger(string privateDirectory)
    {
        if (!OperatingSystem.IsLinux() || !Path.IsPathFullyQualified(privateDirectory)) throw new ArgumentException("Recette Linux privée requise.");
        if (!Directory.Exists(privateDirectory))
            Directory.CreateDirectory(privateDirectory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        if (new DirectoryInfo(privateDirectory).LinkTarget is not null ||
            File.GetUnixFileMode(privateDirectory) != (UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute))
            throw new ArgumentException("Dossier privé 0700 obligatoire.");
        var path = Path.Combine(privateDirectory, "credential-revisions.db");
        if (new FileInfo(path).LinkTarget is not null) throw new ArgumentException("Lien interdit.");
        if (!File.Exists(path))
        {
            using var created = new FileStream(path, new FileStreamOptions
            {
                Mode = FileMode.CreateNew, Access = FileAccess.Write, UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite
            });
        }
        if (File.GetUnixFileMode(path) != (UnixFileMode.UserRead | UnixFileMode.UserWrite))
            throw new ArgumentException("Base privée 0600 requise.");
        connectionString = new SqliteConnectionStringBuilder { DataSource = path, Pooling = false, DefaultTimeout = 10 }.ToString();
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = """
            CREATE TABLE IF NOT EXISTS credential_revision(
                school TEXT NOT NULL, account TEXT NOT NULL, generation INTEGER NOT NULL,
                revision INTEGER NOT NULL, operation TEXT NOT NULL, digest TEXT NOT NULL,
                PRIMARY KEY(school,account,generation,revision), UNIQUE(school,operation)
            );
            """;
        cmd.ExecuteNonQuery();
    }

    private SqliteConnection Open()
    {
        var db = new SqliteConnection(connectionString);
        db.Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = "PRAGMA synchronous=FULL";
        cmd.ExecuteNonQuery();
        return db;
    }

    /// <summary>Authority, active account, exact revision and recipient are supplied by the trusted local recipe operator.
    /// No arbitrary remote caller can grant itself these arguments; production authority integration is intentionally absent.</summary>
    public CredentialStageResult ValidateAndRecord(CredentialTransferEnvelope envelope, CredentialTransferScope approvedScope,
        bool accountActive, byte[] approvedSigningKey, ECDiffieHellman approvedDestination, DateTimeOffset now)
    {
        if (!accountActive) return CredentialStageResult.Rejected;
        byte[] plaintext;
        try { plaintext = CentralCredentialEnvelope.Open(envelope, approvedScope, approvedSigningKey, approvedDestination, now); }
        catch (Exception ex) when (ex is CryptographicException or ArgumentException or FormatException)
        { return CredentialStageResult.Rejected; }
        CryptographicOperations.ZeroMemory(plaintext);
        var scope = envelope.Scope;
        var digest = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(envelope)));
        using var db = Open();
        using var tx = db.BeginTransaction(deferred: false);
        using var cmd = db.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "SELECT digest FROM credential_revision WHERE school=$school AND operation=$operation";
        cmd.Parameters.AddWithValue("$school", scope.SchoolId.ToString("N"));
        cmd.Parameters.AddWithValue("$operation", scope.OperationId.ToString("N"));
        if (cmd.ExecuteScalar() is string prior)
        {
            tx.Commit();
            return prior == digest ? CredentialStageResult.Duplicate : CredentialStageResult.Conflict;
        }
        cmd.Parameters.Clear();
        cmd.CommandText = """
            SELECT generation,revision FROM credential_revision WHERE school=$school AND account=$account
            ORDER BY generation DESC,revision DESC LIMIT 1
            """;
        cmd.Parameters.AddWithValue("$school", scope.SchoolId.ToString("N"));
        cmd.Parameters.AddWithValue("$account", scope.AccountId.ToString("N"));
        using (var reader = cmd.ExecuteReader())
        {
            if (reader.Read())
            {
                var generation = reader.GetInt64(0);
                var revision = reader.GetInt64(1);
                if (scope.AuthorityGeneration < generation || scope.Revision <= revision)
                    return CredentialStageResult.Conflict;
            }
        }
        cmd.CommandText = """
            INSERT INTO credential_revision(school,account,generation,revision,operation,digest)
            VALUES($school,$account,$generation,$revision,$operation,$digest)
            """;
        cmd.Parameters.AddWithValue("$generation", scope.AuthorityGeneration);
        cmd.Parameters.AddWithValue("$revision", scope.Revision);
        cmd.Parameters.AddWithValue("$operation", scope.OperationId.ToString("N"));
        cmd.Parameters.AddWithValue("$digest", digest);
        cmd.ExecuteNonQuery();
        tx.Commit();
        return CredentialStageResult.Accepted;
    }
}
