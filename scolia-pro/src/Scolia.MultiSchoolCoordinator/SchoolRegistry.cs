using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Scolia.MultiSchoolCoordinator;

/// <summary>Control plane only. The actual native school server remains the sole business writer.</summary>
public enum SchoolOrigin { NewSchool, ExistingPhone }
public enum EnrollmentStatus { Prepared, InvitationIssued, Enrolled }
public enum AuthorityStatus { Unassigned, ExternalPhone }

public sealed record SchoolEntry(Guid SchoolId, SchoolOrigin Origin, AuthorityStatus Authority,
    EnrollmentStatus Enrollment, int Port, string TimeZone, DateTimeOffset CreatedAtUtc,
    string? InvitationDigest = null, DateTimeOffset? InvitationExpiresUtc = null);
public sealed record SchoolPlan(Guid SchoolId, SchoolOrigin Origin, AuthorityStatus Authority, EnrollmentStatus Enrollment,
    int LoopbackPort, string UnixAccount, string DataDirectory, string PrivateLinkPath, string UnitName, string TimeZone,
    bool MayStart, string Gate);
public sealed record CoordinatorHealth(string Status, int Schools, int Enrolled, int ExternalAuthorities, int PendingCentralAuthorities,
    int ActiveCentralAuthorities);
internal sealed record RegistryFile(int Version, List<SchoolEntry> Schools);

/// <summary>
/// Registry for independently provisioned school processes. No learner, receipt, grade, password,
// license credential, device secret or school database is accepted by this control plane.
/// Existing phones always remain the declared authority. This phase deliberately cannot promote a writer.
/// </summary>
public sealed class SchoolRegistry
{
    private const int FormatVersion = 1;
    private const int FirstPort = 5100;
    private const int LastPort = 5999;
    private const UnixFileMode PrivateDirectory = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
    private const UnixFileMode PrivateFile = UnixFileMode.UserRead | UnixFileMode.UserWrite;
    private const UnixFileMode OtherAccess = UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.GroupExecute |
        UnixFileMode.OtherRead | UnixFileMode.OtherWrite | UnixFileMode.OtherExecute;
    private readonly string registryRoot;
    private readonly string tenantsRoot;
    private readonly TimeProvider clock;
    private readonly JsonSerializerOptions json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true, Converters = { new JsonStringEnumConverter() },
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };
    private string RegistryPath => Path.Combine(registryRoot, "registry.json");
    private string LockPath => Path.Combine(registryRoot, "registry.lock");

    public SchoolRegistry(string registryRoot, string tenantsRoot, TimeProvider? clock = null)
    {
        if (!OperatingSystem.IsLinux()) throw new PlatformNotSupportedException("Le coordinateur local cible Linux.");
        this.registryRoot = Absolute(registryRoot);
        this.tenantsRoot = Absolute(tenantsRoot);
        if (ContainsPath(this.registryRoot, this.tenantsRoot) || ContainsPath(this.tenantsRoot, this.registryRoot))
            throw new ArgumentException("Les racines du registre et des établissements doivent être distinctes.");
        this.clock = clock ?? TimeProvider.System;
    }

    public void Initialize()
    {
        EnsurePrivateDirectory(registryRoot, create: true);
        EnsurePrivateDirectory(tenantsRoot, create: true);
        using var lease = Acquire();
        if (File.Exists(RegistryPath)) { _ = Read(); return; }
        if (Directory.EnumerateFileSystemEntries(tenantsRoot).Any())
            throw new InvalidOperationException("Des dossiers d'établissements existent sans registre. Refus de les adopter.");
        Write(new RegistryFile(FormatVersion, []));
    }

    public SchoolPlan Prepare(Guid schoolId, SchoolOrigin origin, string timeZone)
    {
        NeedSchoolId(schoolId);
        if (!Enum.IsDefined(origin)) throw new ArgumentException("Origine inconnue.");
        ValidateTimeZone(timeZone);
        using var lease = Acquire();
        var state = Read();
        if (state.Schools.Any(s => s.SchoolId == schoolId))
            throw new InvalidOperationException("Établissement déjà connu. Aucun remplacement automatique.");
        var used = state.Schools.Select(s => s.Port).ToHashSet();
        var port = Enumerable.Range(FirstPort, LastPort - FirstPort + 1).FirstOrDefault(p => !used.Contains(p));
        if (port == 0) throw new InvalidOperationException("Capacité du coordinateur atteinte.");
        var account = UnixAccount(schoolId);
        if (state.Schools.Any(s => UnixAccount(s.SchoolId) == account))
            throw new InvalidOperationException("Collision de compte Unix. Refus d'associer deux écoles.");
        var path = TenantDirectory(schoolId);
        if (PathExists(path)) throw new InvalidOperationException("Dossier déjà présent sans entrée de registre. Aucune adoption.");
        EnsurePrivateDirectory(path, create: true);
        try
        {
            // Réserver un espace privé par établissement. Aucun SQLite, clé de liaison ou compte métier créé.
            EnsurePrivateDirectory(Path.Combine(path, "data"), create: true);
            var entry = new SchoolEntry(schoolId, origin,
                origin == SchoolOrigin.ExistingPhone ? AuthorityStatus.ExternalPhone : AuthorityStatus.Unassigned,
                EnrollmentStatus.Prepared, port, timeZone, clock.GetUtcNow());
            state.Schools.Add(entry);
            Write(state);
            return PlanOf(entry);
        }
        catch
        {
            // Ne jamais effacer un dossier qui pourrait déjà avoir reçu des données.
            // Un dossier orphelin est volontairement refusé lors d'une tentative suivante.
            throw;
        }
    }

    /// <summary>Local administrator issues a one-time proof; only its digest is persisted.</summary>
    public string IssueInvitation(Guid schoolId)
    {
        using var lease = Acquire();
        var state = Read();
        var entry = Find(state, schoolId);
        if (entry.Enrollment == EnrollmentStatus.Enrolled) throw new InvalidOperationException("Établissement déjà enrôlé.");
        var token = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        Replace(state, entry with
        {
            Enrollment = EnrollmentStatus.InvitationIssued,
            InvitationDigest = Digest(token),
            InvitationExpiresUtc = clock.GetUtcNow().AddMinutes(10)
        });
        Write(state);
        return token;
    }

    /// <summary>
    /// Local acknowledgement only. Remote device identity/cryptographic challenge is a later separately reviewed phase.
    /// No school account or business session is created by this acknowledgement.
    /// </summary>
    public SchoolPlan Accept(Guid schoolId, string invitation)
    {
        using var lease = Acquire();
        var state = Read();
        var entry = Find(state, schoolId);
        if (entry.Enrollment != EnrollmentStatus.InvitationIssued ||
            entry.InvitationExpiresUtc is not { } expires || expires <= clock.GetUtcNow() ||
            entry.InvitationDigest is not { Length: 64 } expected ||
            invitation is not { Length: 43 } || !invitation.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_') ||
            !CryptographicOperations.FixedTimeEquals(Convert.FromHexString(expected), Convert.FromHexString(Digest(invitation))))
            throw new InvalidOperationException("Invitation invalide, expirée ou déjà consommée.");
        var enrolled = entry with { Enrollment = EnrollmentStatus.Enrolled, InvitationDigest = null, InvitationExpiresUtc = null };
        Replace(state, enrolled);
        Write(state);
        return PlanOf(enrolled);
    }

    public SchoolPlan Plan(Guid schoolId)
    {
        using var lease = Acquire();
        return PlanOf(Find(Read(), schoolId));
    }

    public CoordinatorHealth Health()
    {
        using var lease = Acquire();
        var schools = Read().Schools;
        return new("ok", schools.Count, schools.Count(s => s.Enrollment == EnrollmentStatus.Enrolled),
            schools.Count(s => s.Authority == AuthorityStatus.ExternalPhone),
            schools.Count(s => s.Authority == AuthorityStatus.Unassigned), 0);
    }

    /// <summary>Fail closed: phase one cannot activate any central school writer, including an enrolled one.</summary>
    public void RequireWriterAuthorization(Guid schoolId)
    {
        var plan = Plan(schoolId);
        throw new InvalidOperationException(plan.Gate);
    }

    private SchoolPlan PlanOf(SchoolEntry entry)
    {
        var data = Path.Combine(TenantDirectory(entry.SchoolId), "data");
        EnsurePrivateDirectory(TenantDirectory(entry.SchoolId), create: false);
        EnsurePrivateDirectory(data, create: false);
        return new(entry.SchoolId, entry.Origin, entry.Authority, entry.Enrollment, entry.Port,
            UnixAccount(entry.SchoolId), data, Path.Combine(data, "liaison-privee.json"),
            "scolia-school-" + entry.SchoolId.ToString("N") + ".service", entry.TimeZone, false,
            entry.Authority == AuthorityStatus.ExternalPhone
                ? "Le téléphone reste seul serveur écrivain. Transfert d'autorité approuvé requis ; aucune activation."
                : "Initialisation centrale, licence, sauvegarde et test du processus par école requis ; aucune activation.");
    }

    private FileStream Acquire()
    {
        EnsurePrivateDirectory(registryRoot, create: false);
        EnsurePrivateDirectory(tenantsRoot, create: false);
        RejectLink(LockPath);
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                var options = new FileStreamOptions { Mode = FileMode.OpenOrCreate, Access = FileAccess.ReadWrite, Share = FileShare.None };
                if (OperatingSystem.IsLinux()) options.UnixCreateMode = PrivateFile;
                var file = new FileStream(LockPath, options);
                try { EnsurePrivateFile(LockPath); return file; }
                catch { file.Dispose(); throw; }
            }
            catch (IOException) when (attempt < 40) { Thread.Sleep(50); }
        }
    }

    private RegistryFile Read()
    {
        EnsurePrivateFile(RegistryPath);
        var value = JsonSerializer.Deserialize<RegistryFile>(File.ReadAllText(RegistryPath), json)
            ?? throw new InvalidDataException("Registre illisible.");
        if (value.Version != FormatVersion || value.Schools is null ||
            value.Schools.Select(s => s.SchoolId).Distinct().Count() != value.Schools.Count ||
            value.Schools.Select(s => s.Port).Distinct().Count() != value.Schools.Count ||
            value.Schools.Select(s => UnixAccount(s.SchoolId)).Distinct().Count() != value.Schools.Count)
            throw new InvalidDataException("Registre incohérent.");
        foreach (var s in value.Schools)
        {
            NeedSchoolId(s.SchoolId);
            ValidateTimeZone(s.TimeZone);
            if (s.Port is < FirstPort or > LastPort || !Enum.IsDefined(s.Origin) || !Enum.IsDefined(s.Enrollment) ||
                s.Authority != (s.Origin == SchoolOrigin.ExistingPhone ? AuthorityStatus.ExternalPhone : AuthorityStatus.Unassigned) ||
                (s.Enrollment == EnrollmentStatus.InvitationIssued) != (s.InvitationDigest is { Length: 64 } digest && digest.All(char.IsAsciiHexDigit) && s.InvitationExpiresUtc.HasValue) ||
                (s.Enrollment != EnrollmentStatus.InvitationIssued && (s.InvitationDigest is not null || s.InvitationExpiresUtc is not null)))
                throw new InvalidDataException("État d'école incohérent.");
            EnsurePrivateDirectory(TenantDirectory(s.SchoolId), create: false);
            EnsurePrivateDirectory(Path.Combine(TenantDirectory(s.SchoolId), "data"), create: false);
        }
        return value;
    }

    private void Write(RegistryFile value)
    {
        RejectLink(RegistryPath);
        var temporary = Path.Combine(registryRoot, ".registry-" + Guid.NewGuid().ToString("N"));
        try
        {
            var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None };
            if (OperatingSystem.IsLinux()) options.UnixCreateMode = PrivateFile;
            using (var file = new FileStream(temporary, options))
            {
                JsonSerializer.Serialize(file, value, json);
                file.Flush(flushToDisk: true);
            }
            File.Move(temporary, RegistryPath, overwrite: true);
            EnsurePrivateFile(RegistryPath);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    private static SchoolEntry Find(RegistryFile state, Guid id)
    {
        NeedSchoolId(id);
        return state.Schools.SingleOrDefault(s => s.SchoolId == id) ?? throw new KeyNotFoundException("Établissement inconnu.");
    }

    private static void Replace(RegistryFile state, SchoolEntry value) =>
        state.Schools[state.Schools.FindIndex(s => s.SchoolId == value.SchoolId)] = value;

    private string TenantDirectory(Guid id) => Path.Combine(tenantsRoot, id.ToString("N"));
    private static string UnixAccount(Guid id) => "scolia-" + id.ToString("N")[..20];
    private static string Digest(string token) => Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes(token)));
    private static void NeedSchoolId(Guid id)
    {
        if (id == Guid.Empty) throw new ArgumentException("GUID scolaire obligatoire.");
    }

    private static void ValidateTimeZone(string zone)
    {
        if (string.IsNullOrWhiteSpace(zone) || zone.Length > 80 || zone.Contains("..", StringComparison.Ordinal) ||
            !zone.All(c => char.IsAsciiLetterOrDigit(c) || c is '/' or '_' or '-' or '+'))
            throw new ArgumentException("Fuseau IANA invalide.");
        _ = TimeZoneInfo.FindSystemTimeZoneById(zone);
    }

    private static string Absolute(string path)
    {
        if (!Path.IsPathFullyQualified(path)) throw new ArgumentException("Chemin absolu obligatoire.");
        var absolute = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        if (absolute == Path.GetPathRoot(absolute)) throw new ArgumentException("Racine système interdite.");
        return absolute;
    }

    private static bool ContainsPath(string a, string b) => a == b || b.StartsWith(a + Path.DirectorySeparatorChar, StringComparison.Ordinal);
    private static bool PathExists(string path)
    {
        try { _ = File.GetAttributes(path); return true; }
        catch (FileNotFoundException) { return false; }
        catch (DirectoryNotFoundException) { return false; }
    }

    private static void RejectLink(string path)
    {
        if (PathExists(path) && (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new InvalidOperationException("Lien symbolique interdit dans le stockage du coordinateur.");
    }

    private static void EnsurePrivateDirectory(string path, bool create)
    {
        if (!OperatingSystem.IsLinux()) throw new PlatformNotSupportedException();
        for (DirectoryInfo? current = new DirectoryInfo(path); current is not null; current = current.Parent)
            RejectLink(current.FullName);
        if (!Directory.Exists(path))
        {
            if (!create || PathExists(path)) throw new InvalidOperationException("Dossier privé absent ou invalide.");
            Directory.CreateDirectory(path, PrivateDirectory);
        }
        if ((File.GetUnixFileMode(path) & OtherAccess) != 0)
            throw new InvalidOperationException("Dossier accessible à un autre compte : mode 0700 requis.");
    }

    private static void EnsurePrivateFile(string path)
    {
        if (!OperatingSystem.IsLinux()) throw new PlatformNotSupportedException();
        RejectLink(path);
        if (!File.Exists(path) || (File.GetUnixFileMode(path) & OtherAccess) != 0)
            throw new InvalidDataException("Fichier de registre absent ou accessible à un autre compte.");
    }
}
