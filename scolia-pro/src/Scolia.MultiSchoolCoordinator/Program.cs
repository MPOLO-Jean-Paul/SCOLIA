using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Scolia.MultiSchoolCoordinator;

// Control plane is deliberately local only. The caller is authenticated by the OS (sudo/root).
// Do not make this CLI available through a public HTTP endpoint.
try
{
    if (!OperatingSystem.IsLinux() || LocalOperator.EffectiveUid() != 0)
        throw new UnauthorizedAccessException("Le coordinateur exige un administrateur local Linux (sudo).");
    var registry = new SchoolRegistry("/var/lib/scolia-coordinator", "/var/lib/scolia-tenants");
    var options = new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true, Converters = { new JsonStringEnumConverter() } };
    switch (args)
    {
        case ["init"]:
            registry.Initialize();
            Console.WriteLine("Registre local préparé. Aucun établissement créé ni serveur démarré.");
            break;
        case ["health"]:
            Console.WriteLine(JsonSerializer.Serialize(registry.Health(), options));
            break;
        case ["prepare", var idText, var origin, var zone] when Guid.TryParse(idText, out var id):
            Console.WriteLine(JsonSerializer.Serialize(registry.Prepare(id, origin switch
            {
                "new" => SchoolOrigin.NewSchool,
                "existing-phone" => SchoolOrigin.ExistingPhone,
                _ => throw new ArgumentException("Origine new ou existing-phone requise.")
            }, zone), options));
            break;
        case ["invite", var idText] when Guid.TryParse(idText, out var id):
            RequireTerminal();
            Console.WriteLine("Invitation locale (10 minutes, usage unique). Ne jamais partager en messagerie :");
            Console.WriteLine(registry.IssueInvitation(id));
            break;
        case ["accept", var idText] when Guid.TryParse(idText, out var id):
            RequireTerminal();
            Console.Write("Invitation locale : ");
            var input = new StringBuilder();
            while (true)
            {
                var k = Console.ReadKey(intercept: true);
                if (k.Key == ConsoleKey.Enter) break;
                if (k.Key == ConsoleKey.Backspace) { if (input.Length > 0) input.Length--; continue; }
                if (!char.IsControl(k.KeyChar) && input.Length < 512) input.Append(k.KeyChar);
            }
            Console.WriteLine();
            Console.WriteLine(JsonSerializer.Serialize(registry.Accept(id, input.ToString()), options));
            input.Clear();
            break;
        case ["plan", var idText] when Guid.TryParse(idText, out var id):
            Console.WriteLine(JsonSerializer.Serialize(registry.Plan(id), options));
            break;
        case ["start", var idText] when Guid.TryParse(idText, out var id):
            registry.RequireWriterAuthorization(id);
            break;
        default:
            Console.Error.WriteLine("SCOLIA-Coordinateur : init | health | prepare <GUID> <new|existing-phone> <fuseau IANA> | invite <GUID> | accept <GUID> | plan <GUID> | start <GUID> (refus phase 1)");
            return 2;
    }
    return 0;
}
catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or UnauthorizedAccessException or
    IOException or JsonException or KeyNotFoundException or TimeZoneNotFoundException)
{
    Console.Error.WriteLine("Coordinateur : " + ex.Message);
    return 1;
}

static void RequireTerminal()
{
    if (Console.IsInputRedirected || Console.IsOutputRedirected)
        throw new InvalidOperationException("Terminal local interactif requis pour les invitations.");
}

internal static partial class LocalOperator
{
    [LibraryImport("libc", EntryPoint = "geteuid")]
    internal static partial uint EffectiveUid();

    // Linux statx has a stable 256-byte kernel ABI; read only the owner fields, without following symlinks.
    [StructLayout(LayoutKind.Explicit, Size = 256)]
    private struct LinuxStatx
    {
        [FieldOffset(0)] public uint Mask;
        [FieldOffset(20)] public uint OwnerUid;
    }

    [LibraryImport("libc", EntryPoint = "statx", StringMarshalling = StringMarshalling.Utf8, SetLastError = true)]
    private static partial int Statx(int directory, string path, int flags, uint mask, out LinuxStatx information);

    internal static bool OwnedByEffectiveUser(string path)
    {
        if (!OperatingSystem.IsLinux()) return false;
        const int atFdcwd = -100;
        const int atSymlinkNoFollow = 0x100;
        const uint statxUid = 0x0008;
        return Statx(atFdcwd, path, atSymlinkNoFollow, statxUid, out var information) == 0 &&
            (information.Mask & statxUid) != 0 && information.OwnerUid == EffectiveUid();
    }
}
