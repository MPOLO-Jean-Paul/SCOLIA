using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Scolia.MultiSchoolCoordinator;
using Scolia.Application.Dtos;
using System.Globalization;

// Control plane is deliberately local only. The caller is authenticated by the OS (sudo/root).
// Do not make this CLI available through a public HTTP endpoint.
try
{
    if (!OperatingSystem.IsLinux() || LocalOperator.EffectiveUid() != 0)
        throw new UnauthorizedAccessException("Le coordinateur exige un administrateur local Linux (sudo).");
    LocalOperator.RestrictFileCreation();
    var registry = new SchoolRegistry("/var/lib/scolia-coordinator", "/var/lib/scolia-tenants");
    var options = new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true, Converters = { new JsonStringEnumConverter() } };
    switch (args)
    {
        case ["init"]:
            registry.Initialize();
            Console.WriteLine("Registre local préparé. Aucun établissement créé ni serveur démarré.");
            break;
        case ["bootstrap-new"]:
            RequireTerminal();
            Console.WriteLine("Préparation locale d'une NOUVELLE école ; aucune inscription de licence ni serveur actif.");
            Console.WriteLine("Pour une école déjà créée sur un téléphone, ne PAS utiliser cette commande.");
            if (Prompt("Confirmez en saisissant CREER") != "CREER")
                throw new InvalidOperationException("Création annulée.");
            var timeZone = Prompt("Fuseau IANA de l'école, ex. Africa/Lubumbashi");
            SchoolRegistry.ValidateTimeZone(timeZone);
            // CLI is a one-shot isolated process. Native dates use the explicitly supplied school zone.
            Environment.SetEnvironmentVariable("TZ", timeZone);
            TimeZoneInfo.ClearCachedData();
            var schoolName = Prompt("Nom officiel");
            var shortName = Prompt("Sigle");
            var city = Prompt("Ville");
            var currency = Prompt("Monnaie (code ISO, ex. CDF)");
            var symbol = Prompt("Symbole monnaie, ex. FC");
            var institution = Prompt("Type (ItmIm, Maternelle, Primaire, Secondaire, ComplexeScolaire ou SuperieurLmd)");
            var governance = Prompt("Régime (Prive/Public)");
            var year = Prompt("Année scolaire (ex. 2026-2027)");
            var month = Number("Mois de début (1-12)");
            var count = Number("Nombre de mois");
            var deadline = Number("Dernier jour de paiement sans retard (1-28)");
            var admin = Prompt("Identifiant du secrétariat");
            var displayName = Prompt("Nom du compte secrétariat");
            Console.Write("Code d'accès du secrétariat (masqué) : ");
            var password = ReadSecret();
            Console.Write("Répétez le code d'accès (masqué) : ");
            var confirmation = ReadSecret();
            if (!string.Equals(password, confirmation, StringComparison.Ordinal))
                throw new InvalidOperationException("Les codes d'accès ne correspondent pas.");
            var result = await new NewSchoolBootstrap(registry).PrepareAsync(new SetupRequest(
                schoolName, shortName, null, city, null, currency, symbol, year, month, count,
                admin, displayName, password, false, LastOnTimeDay: deadline,
                InstitutionType: institution, Governance: governance, RecoveryMode: false), timeZone);
            Console.WriteLine(JsonSerializer.Serialize(result, options));
            Console.WriteLine("École préparée, base native protégée. Licence et activation centrales à valider séparément.");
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
            Console.WriteLine(JsonSerializer.Serialize(registry.Accept(id, ReadSecret()), options));
            break;
        case ["plan", var idText] when Guid.TryParse(idText, out var id):
            Console.WriteLine(JsonSerializer.Serialize(registry.Plan(id), options));
            break;
        case ["start", var idText] when Guid.TryParse(idText, out var id):
            registry.RequireWriterAuthorization(id);
            break;
        default:
            Console.Error.WriteLine("SCOLIA-Coordinateur : init | bootstrap-new | health | prepare <GUID> <new|existing-phone> <fuseau IANA> | invite <GUID> | accept <GUID> | plan <GUID> | start <GUID> (refus phase 1)");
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

static string Prompt(string label)
{
    Console.Write(label + " : ");
    return Console.ReadLine()?.Trim() is { Length: > 0 } value ? value : throw new ArgumentException("Champ obligatoire.");
}

static int Number(string label) => int.TryParse(Prompt(label), NumberStyles.None, CultureInfo.InvariantCulture, out var number)
    ? number : throw new ArgumentException("Valeur numérique attendue.");

static string ReadSecret()
{
    var input = new StringBuilder();
    while (true)
    {
        var k = Console.ReadKey(intercept: true);
        if (k.Key == ConsoleKey.Enter) break;
        if (k.Key == ConsoleKey.Backspace) { if (input.Length > 0) input.Length--; continue; }
        if (!char.IsControl(k.KeyChar) && input.Length < 512) input.Append(k.KeyChar);
    }
    Console.WriteLine();
    var secret = input.ToString();
    input.Clear();
    return secret;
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

    [LibraryImport("libc", EntryPoint = "umask")]
    private static partial uint Umask(uint mask);

    internal static void RestrictFileCreation() => _ = Umask(0x3f); // octal 077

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
