using System.Net;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.Sqlite;
using Scolia.Domain.School;

namespace Scolia.MultiSchoolGateway;

/// <summary>
/// Recipe grant supplied only by a validated local operator. An installation key proves possession;
/// the operator-bound school/installation/generation is the separate authority to STAGE metadata.
/// This grant never authorizes a school writer, creates accounts or supplies a license.
/// </summary>
public sealed record BootstrapRecipeAuthority(Guid SchoolId, Guid InstallationId, long Generation,
    byte[] ApprovedPublicKey, byte[] SchoolStagingKey, DateTimeOffset ExpiresUtc);

/// <summary>Transactional per-school staging inbox. Payload is always encrypted on disk.</summary>
public sealed class StagedBootstrapReceiver : IDisposable
{
    private readonly Dictionary<Guid, BootstrapRecipeAuthority> authorities = [];
    private readonly string connectionString;
    private readonly object rateGate = new();
    private readonly Dictionary<Guid, int> rates = [];
    private long minute = -1;
    private int global;
    private readonly TimeProvider clock;

    public StagedBootstrapReceiver(string privateDirectory, IEnumerable<BootstrapRecipeAuthority> approved, TimeProvider? clock = null)
    {
        if (!OperatingSystem.IsLinux() || !Path.IsPathFullyQualified(privateDirectory))
            throw new ArgumentException("Stockage de recette Linux privé requis.");
        if (!Directory.Exists(privateDirectory))
            Directory.CreateDirectory(privateDirectory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        if (new DirectoryInfo(privateDirectory).LinkTarget is not null ||
            File.GetUnixFileMode(privateDirectory) != (UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute))
            throw new ArgumentException("Dossier de staging 0700 sans lien requis.");
        this.clock = clock ?? TimeProvider.System;
        var keys = new HashSet<string>(StringComparer.Ordinal);
        var publicKeys = new HashSet<string>(StringComparer.Ordinal);
        var installations = new HashSet<Guid>();
        foreach (var grant in approved)
        {
            if (grant.SchoolId == Guid.Empty || grant.InstallationId == Guid.Empty || grant.Generation <= 0 ||
                grant.ApprovedPublicKey.Length is < 80 or > 256 || grant.SchoolStagingKey.Length != 32 ||
                grant.ExpiresUtc <= this.clock.GetUtcNow() || !installations.Add(grant.InstallationId) ||
                !publicKeys.Add(Convert.ToHexString(SHA256.HashData(grant.ApprovedPublicKey))) ||
                !keys.Add(Convert.ToHexString(SHA256.HashData(grant.SchoolStagingKey))) ||
                !authorities.TryAdd(grant.SchoolId, grant with
                {
                    ApprovedPublicKey = grant.ApprovedPublicKey.ToArray(), SchoolStagingKey = grant.SchoolStagingKey.ToArray()
                }))
                throw new ArgumentException("Autorisation synthétique invalide ou plusieurs autorités pour une école.");
        }
        var path = Path.Combine(privateDirectory, "staging.db");
        if (new FileInfo(path).LinkTarget is not null) throw new ArgumentException("Lien interdit pour la base.");
        if (!File.Exists(path))
        {
            using var created = new FileStream(path, new FileStreamOptions
            {
                Mode = FileMode.CreateNew, Access = FileAccess.Write, UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite
            });
        }
        if (File.GetUnixFileMode(path) != (UnixFileMode.UserRead | UnixFileMode.UserWrite))
            throw new ArgumentException("Base de staging privée requise.");
        connectionString = new SqliteConnectionStringBuilder { DataSource = path, Pooling = false, DefaultTimeout = 10 }.ToString();
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = """
            CREATE TABLE IF NOT EXISTS bootstrap_stage(
                school TEXT NOT NULL, installation TEXT NOT NULL, generation INTEGER NOT NULL,
                sequence INTEGER NOT NULL, operation TEXT NOT NULL, digest TEXT NOT NULL,
                ciphertext BLOB NOT NULL, accepted_utc TEXT NOT NULL,
                PRIMARY KEY(school, operation),
                UNIQUE(school, installation, generation, sequence)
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

    /// <summary>Only packet, bounded, pre-enrolled metadata can be staged. No school/account creation occurs.</summary>
    public BootstrapAcknowledgment Stage(SignedBootstrapOperation packet, IPAddress actualSource)
    {
        var op = packet.Operation;
        BootstrapAcknowledgment Ack(BootstrapResultKind result, string digest = "") =>
            new(op.SchoolId, op.InstallationId, op.AuthorityGeneration, op.OperationId, op.Sequence, digest, result);
        if (!IPAddress.IsLoopback(actualSource) || !Admit(op.SchoolId)) return Ack(BootstrapResultKind.Unavailable);
        byte[] canonical;
        try { canonical = CentralBootstrapProtocol.CanonicalBytes(op); }
        catch (ArgumentException) { return Ack(BootstrapResultKind.Rejected); }
        try
        {
            if (canonical.Length > CentralBootstrapProtocol.MaximumPayload) return Ack(BootstrapResultKind.Rejected);
            var digest = Convert.ToHexString(SHA256.HashData(canonical));
            if (!authorities.TryGetValue(op.SchoolId, out var grant) ||
                grant.InstallationId != op.InstallationId || grant.Generation != op.AuthorityGeneration || grant.ExpiresUtc <= clock.GetUtcNow() ||
                !CentralBootstrapProtocol.Verify(packet, grant.ApprovedPublicKey)) return Ack(BootstrapResultKind.Rejected, digest);
            var school = op.SchoolId.ToString("N");
            var install = op.InstallationId.ToString("N");
            var operation = op.OperationId.ToString("N");
            using var db = Open();
            using var tx = db.BeginTransaction(deferred: false);
            using var cmd = db.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "SELECT digest FROM bootstrap_stage WHERE school=$school AND operation=$operation";
            cmd.Parameters.AddWithValue("$school", school);
            cmd.Parameters.AddWithValue("$operation", operation);
            if (cmd.ExecuteScalar() is string existing)
            {
                tx.Commit();
                return Ack(existing == digest ? BootstrapResultKind.Duplicate : BootstrapResultKind.Conflict, digest);
            }
            cmd.Parameters.Clear();
            cmd.CommandText = "SELECT COALESCE(MAX(sequence),0) FROM bootstrap_stage WHERE school=$school";
            cmd.Parameters.AddWithValue("$school", school);
            var last = (long)(cmd.ExecuteScalar() ?? 0L);
            if (last >= 1000 || op.Sequence != last + 1 || (op.Sequence == 1) != (op.Kind == BootstrapOperationKind.SchoolCreated))
                return Ack(BootstrapResultKind.Conflict, digest);
            var nonce = RandomNumberGenerator.GetBytes(12);
            var ciphertext = new byte[28 + canonical.Length];
            nonce.CopyTo(ciphertext, 0);
            using (var aes = new AesGcm(grant.SchoolStagingKey, 16))
                aes.Encrypt(nonce, canonical, ciphertext.AsSpan(28), ciphertext.AsSpan(12, 16),
                    Encoding.ASCII.GetBytes($"SCOLIA-STAGED-V1:{school}:{install}:{op.AuthorityGeneration}:{op.Sequence}:{operation}:{digest}"));
            cmd.Parameters.Clear();
            cmd.CommandText = """
                INSERT INTO bootstrap_stage(school,installation,generation,sequence,operation,digest,ciphertext,accepted_utc)
                VALUES($school,$install,$generation,$sequence,$operation,$digest,$ciphertext,$at)
                """;
            cmd.Parameters.AddWithValue("$school", school);
            cmd.Parameters.AddWithValue("$install", install);
            cmd.Parameters.AddWithValue("$generation", op.AuthorityGeneration);
            cmd.Parameters.AddWithValue("$sequence", op.Sequence);
            cmd.Parameters.AddWithValue("$operation", operation);
            cmd.Parameters.AddWithValue("$digest", digest);
            cmd.Parameters.AddWithValue("$ciphertext", ciphertext);
            cmd.Parameters.AddWithValue("$at", clock.GetUtcNow().ToString("O"));
            cmd.ExecuteNonQuery();
            tx.Commit();
            return Ack(BootstrapResultKind.Staged, digest);
        }
        finally { CryptographicOperations.ZeroMemory(canonical); }
    }

    private bool Admit(Guid school)
    {
        lock (rateGate)
        {
            var current = clock.GetUtcNow().ToUnixTimeSeconds() / 60;
            if (minute != current) { minute = current; global = 0; rates.Clear(); }
            if (global >= 60) return false;
            global++;
            if (!authorities.ContainsKey(school)) return true; // unknown keys share the global quota; do not grow the map
            if (rates.GetValueOrDefault(school) >= 20) return false;
            rates[school] = rates.GetValueOrDefault(school) + 1;
            return true;
        }
    }

    public void Dispose()
    {
        foreach (var grant in authorities.Values) CryptographicOperations.ZeroMemory(grant.SchoolStagingKey);
    }
}
