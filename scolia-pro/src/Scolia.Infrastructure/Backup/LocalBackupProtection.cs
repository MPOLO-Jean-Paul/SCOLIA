using System.Security.Cryptography;
using Scolia.Domain.Cloud;
using Scolia.Domain.Common;

namespace Scolia.Infrastructure.Backup;

/// <summary>Archives locales en blocs GCM authentifiés, liés à un identifiant et un ordre.
/// </summary>
internal static class LocalBackupProtection
{
    internal const string Extension = ".scolia-local";
    private const int ChunkSize = 1024 * 1024;
    private const int overhead = 42; // SCOLIA-NUAGE-1 (14), nonce 12, tag 16
    internal static bool IsEncrypted(string path) => path.EndsWith(Extension, StringComparison.Ordinal);
    private static string Context(Guid file, long index) => $"scolia-local-v1:{file:N}:{index}";

    private static string KeyPath(string directory) => Path.Combine(directory, "cles", "sauvegarde-locale-v1.key");

    // Presence/length only: neither a key nor its fingerprint is exposed via the list API.
    internal static bool KeyAvailable(string directory)
    {
        try
        {
            var file = new FileInfo(KeyPath(directory));
            return file.Exists && file.Length == CloudSeal.KeySize && !file.Attributes.HasFlag(FileAttributes.ReparsePoint);
        }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }

    internal static byte[] ReadKey(string directory, bool allowCreate)
    {
        var folder = Path.Combine(directory, "cles");
        var path = KeyPath(directory);
        if (!File.Exists(path))
        {
            if (!allowCreate)
                throw new DomainException("sauvegardes", "Clé locale des sauvegardes indisponible. Aucune copie ne sera remplacée.");
            Directory.CreateDirectory(folder);
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            var key = CloudSeal.NewKey();
            var tmp = path + "." + Guid.NewGuid().ToString("N");
            try
            {
                using (var stream = CreatePrivate(tmp)) { stream.Write(key); stream.Flush(true); }
                File.Move(tmp, path);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(key);
                if (File.Exists(tmp)) File.Delete(tmp);
            }
        }
        if (!KeyAvailable(directory)) throw new DomainException("sauvegardes", "Clé locale des sauvegardes indisponible ou invalide. Aucune copie ne sera remplacée.");
        var result = File.ReadAllBytes(path);
        if (result.Length != CloudSeal.KeySize)
        {
            CryptographicOperations.ZeroMemory(result);
            throw new DomainException("sauvegardes", "Clé locale des sauvegardes invalide.");
        }
        return result;
    }

    internal static FileStream CreatePrivate(string path)
    {
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None };
        if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        return new FileStream(path, options);
    }

    internal static void Encrypt(string input, string output, byte[] key, CancellationToken ct)
    {
        using var source = File.OpenRead(input);
        using var destination = CreatePrivate(output);
        using var writer = new BinaryWriter(destination);
        var fileId = Guid.NewGuid();
        writer.Write(fileId.ToByteArray());
        var buffer = new byte[ChunkSize];
        try
        {
            long index = 0;
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                var count = source.ReadAtLeast(buffer, ChunkSize, throwOnEndOfStream: false);
                var sealedBytes = CloudSeal.Seal(buffer.AsSpan(0, count), key, Context(fileId, index++));
                writer.Write(sealedBytes.Length);
                writer.Write(sealedBytes);
                if (count == 0) break; // marqueur final authentifié : une troncature est toujours refusée.
            }
            writer.Flush();
            destination.Flush(true);
        }
        finally { CryptographicOperations.ZeroMemory(buffer); }
    }

    internal static void Decrypt(string input, string output, byte[] key, CancellationToken ct)
    {
        using var source = File.OpenRead(input);
        using var reader = new BinaryReader(source);
        using var destination = CreatePrivate(output);
        var id = reader.ReadBytes(16);
        if (id.Length != 16) throw InvalidArchive();
        var fileId = new Guid(id);
        long index = 0;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            if (source.Length - source.Position < sizeof(int)) throw InvalidArchive();
            var length = reader.ReadInt32();
            if (length < overhead || length > ChunkSize + overhead) throw InvalidArchive();
            var block = reader.ReadBytes(length);
            if (block.Length != length) throw InvalidArchive();
            var clear = CloudSeal.Open(block, key, Context(fileId, index++));
            try
            {
                if (clear.Length == 0)
                {
                    if (source.Position != source.Length) throw InvalidArchive();
                    destination.Flush(true);
                    return;
                }
                destination.Write(clear);
            }
            finally { CryptographicOperations.ZeroMemory(clear); }
        }
    }

    private static DomainException InvalidArchive() => new("sauvegardes", "Archive locale tronquée ou modifiée : lecture refusée.");
}
