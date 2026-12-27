using Scolia.Domain.Common;
using Scolia.Domain.School;

namespace Scolia.Domain.Security;

/// <summary>Rôles persistés : ne jamais réutiliser ni renuméroter les valeurs historiques.</summary>
public enum Role { Administrateur = 0, Direction = 1, Secretariat = 2, Comptabilite = 3, Enseignant = 4, Promoteur = 5,
    /// <summary>Étudiant d'une université : consulte ses seuls résultats publiés.</summary>
    Etudiant = 6, Parent = 7,
    // Les identifiants persistés antérieurs restent inchangés.
    Proviseur = 8, Prefet = 9 }

public sealed class AppUser : Entity
{
    public string UserName { get; set; } = string.Empty;
    public string NormalizedUserName { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public string PasswordHash { get; set; } = string.Empty;
    public Role Role { get; set; }
    public bool IsActive { get; set; } = true;
    public bool MustChangePassword { get; set; }
    public int FailedLoginCount { get; set; }
    public DateTime? LockoutEndUtc { get; set; }
    public DateTime? LastLoginUtc { get; set; }
    /// <summary>Fiche de personnel pour le pointage personnel ; seuls les enseignants encodent leurs cours attribués.</summary>
    public Guid? StaffMemberId { get; set; }
    /// <summary>
    /// Privilège jury d'un compte enseignant : il encode aussi les épreuves du jury (le jury est un comité).
    /// Ce n'est pas un compte à part ; le retirer ne touche à aucune cote déjà encodée.
    /// </summary>
    public bool JuryAccess { get; set; }
    /// <summary>Compte étudiant ou parental : lien à un seul apprenant, droits déterminés par le rôle. Plusieurs responsables peuvent avoir chacun leur compte.</summary>
    public Guid? StudentId { get; set; }
    /// <summary>Change à chaque modification de sécurité : invalide les sessions ouvertes.</summary>
    public string SecurityStamp { get; set; } = Guid.NewGuid().ToString("N");
}

/// <summary>Permissions fines. Les rôles sont des ensembles de permissions.</summary>
public static class Permissions
{
    public const string StudentsRead = "apprenants.lire";
    public const string StudentsWrite = "apprenants.ecrire";
    public const string StudentFinanceRead = "apprenants.situation-financiere";
    public const string PaymentsRead = "paiements.lire";
    public const string PaymentsCreate = "paiements.encaisser";
    public const string PaymentsCancel = "paiements.annuler";
    public const string ExpensesWrite = "depenses.ecrire";
    public const string CashClose = "caisse.arreter";
    public const string ReportsRead = "rapports.lire";
    /// <summary>Lecture de statistiques agrégées uniquement ; ne donne aucun accès aux reçus ou dossiers nominatifs.</summary>
    public const string PilotageRead = "pilotage.lire";
    public const string SettingsWrite = "parametres.ecrire";
    public const string UsersManage = "utilisateurs.gerer";
    public const string AuditRead = "audit.lire";
    public const string BackupManage = "sauvegardes.gerer";
    public const string AcademicsWrite = "scolarite.ecrire";
    public const string AcademicsRead = "scolarite.lire";
    public const string StaffManage = "personnel.gerer";
    public const string StaffRead = "personnel.lire";
    public const string PayrollManage = "paie.gerer";
    public const string SponsorshipManage = "prises-en-charge.gerer";
    public const string DisciplineCancel = "discipline.annuler";
    /// <summary>Jury : décisions motivées, clôture et réouverture des délibérations, codes anonymes.</summary>
    public const string DeliberationManage = "deliberation.gerer";
    /// <summary>Enseignant : encode et remet les cotes de ses seuls cours attribués, par code anonyme, sans voir les noms.</summary>
    public const string MarksEncode = "cotes.encoder";
    /// <summary>Membre du jury : encode les épreuves du jury de toutes les promotions, sans en devenir titulaire.</summary>
    public const string JuryEncode = "jury.encoder";
    /// <summary>Étudiant : ses propres résultats publiés, rien d'autre. Jamais accordé à un autre rôle.</summary>
    public const string OwnResultsRead = "resultats.consulter";
    public const string ParentRead = "parent.consulter";
    // Droits ciblés : ne jamais les remplacer par les droits de gestion de l'établissement ou de la paie.
    public const string TimetableGridManage = "horaires.grille.gerer";
    public const string LeadershipScheduleRead = "horaires.direction.lire";
    public const string LeadershipScheduleManage = "horaires.direction.gerer";
    public const string CourseProgressRead = "enseignements.avancement.lire";
    public const string StudentAttendanceRead = "presences.apprenants.lire";
    public const string StaffAttendanceRead = "presences.personnel.lire";
    public const string TeacherDelegationApprove = "enseignements.delegation.approuver";
    public const string TeacherAttendanceValidate = "presences.enseignants.valider";
    public const string PrefectFinanceRead = "finances.prefet.lire";

    public static readonly IReadOnlyList<string> All =
    [
        StudentsRead, StudentsWrite, PaymentsRead, PaymentsCreate, PaymentsCancel, ExpensesWrite, CashClose,
        ReportsRead, PilotageRead, SettingsWrite, UsersManage, AuditRead, BackupManage, AcademicsWrite, AcademicsRead, StaffManage, DisciplineCancel, DeliberationManage,
        MarksEncode, JuryEncode, OwnResultsRead, ParentRead, StudentFinanceRead, StaffRead, PayrollManage, SponsorshipManage,
        TimetableGridManage, LeadershipScheduleRead, LeadershipScheduleManage, CourseProgressRead, StudentAttendanceRead, StaffAttendanceRead,
        TeacherDelegationApprove, TeacherAttendanceValidate, PrefectFinanceRead,
    ];

    /// <summary>Les seuls rôles qu'on attribue.</summary>
    public static readonly IReadOnlyList<Role> Assignable = [Role.Secretariat, Role.Comptabilite, Role.Promoteur, Role.Enseignant];
    public static bool IsLeadershipRole(Role role) => role is Role.Proviseur or Role.Prefet;
    public static bool IsTeachingRole(Role role) => role == Role.Enseignant || IsLeadershipRole(role);
    /// <summary>Autorisation explicite : ni profil absent, ni EPST en attente, ni complexe, ni université.</summary>
    public static bool SupportsLeadership(string? institutionType) => institutionType is InstitutionProfiles.ItmIm or InstitutionProfiles.ItmIem;
    public static bool IsAssignable(Role role, string? institutionType) =>
        Assignable.Contains(role) || IsLeadershipRole(role) && SupportsLeadership(institutionType);
    public static IReadOnlyList<Role> AssignableFor(string? institutionType) =>
        SupportsLeadership(institutionType) ? [.. Assignable, Role.Proviseur, Role.Prefet] : Assignable;

    /// <summary>Le secrétariat est l'administrateur : ses fonctions, le paramétrage, les utilisateurs, les sauvegardes et le journal.
    /// La comptabilité garde les finances.</summary>
    public static IReadOnlyCollection<string> For(Role role, SchoolManagementMode managementMode = SchoolManagementMode.Mixte, string? institutionType = null) => role switch
    {
        // Le secrétariat a tout, sauf l'espace enseignant (« mes cours ») qui n'a de sens que relié à une fiche du personnel.
        // Le secrétariat n'encode pas et ne consulte pas « ses » résultats : ces droits sont personnels.
        Role.Secretariat or Role.Administrateur or Role.Direction => All.Where(p => p != MarksEncode && p != OwnResultsRead && p != ParentRead
            && (managementMode == SchoolManagementMode.Mixte || !AccountingOperations.Contains(p))
            && (SupportsLeadership(institutionType) || !LeadershipOperations.Contains(p))).ToList(),
        Role.Comptabilite when managementMode == SchoolManagementMode.Separee =>
            [StudentsRead, StudentFinanceRead, PaymentsRead, PaymentsCreate, PaymentsCancel, ExpensesWrite, CashClose, ReportsRead, AuditRead,
                StaffRead, PayrollManage, SponsorshipManage],
        Role.Comptabilite => [StudentsRead, StudentFinanceRead, PaymentsRead, PaymentsCreate, PaymentsCancel, ExpensesWrite, CashClose, ReportsRead, AuditRead],
        // Seul le tableau de bord agrégé est autorisé côté API ; personnalisation d'affichage stockée sur l'appareil.
        Role.Promoteur => [PilotageRead],
        Role.Proviseur when SupportsLeadership(institutionType) =>
            [MarksEncode, LeadershipScheduleRead, LeadershipScheduleManage, CourseProgressRead, StudentAttendanceRead,
                StaffAttendanceRead, TeacherDelegationApprove],
        Role.Prefet when SupportsLeadership(institutionType) =>
            [MarksEncode, LeadershipScheduleRead, CourseProgressRead, StudentAttendanceRead, StaffAttendanceRead,
                TeacherAttendanceValidate, PilotageRead, PrefectFinanceRead],
        // Portail enseignant d'ITMCD : uniquement l'encodage de ses cours ; le service vérifie l'attribution à chaque appel.
        Role.Enseignant => [MarksEncode],
        Role.Etudiant => [OwnResultsRead],
        Role.Parent => [ParentRead],
        _ => [],
    };

    /// <summary>Droits effectifs d'un compte : ceux de son rôle, plus le privilège jury accordé à un enseignant.</summary>
    public static IReadOnlyCollection<string> For(AppUser user, SchoolManagementMode managementMode = SchoolManagementMode.Mixte, string? institutionType = null) =>
        IsLeadershipRole(user.Role) && (user.StaffMemberId is null || !SupportsLeadership(institutionType)) ? [] :
        user.Role == Role.Enseignant && user.JuryAccess ? [.. For(user.Role, managementMode, institutionType), JuryEncode] : For(user.Role, managementMode, institutionType);

    private static readonly HashSet<string> LeadershipOperations =
        [LeadershipScheduleRead, LeadershipScheduleManage, CourseProgressRead, TeacherDelegationApprove, TeacherAttendanceValidate, PrefectFinanceRead];

    private static readonly HashSet<string> AccountingOperations =
        [PaymentsRead, PaymentsCreate, PaymentsCancel, ExpensesWrite, CashClose, ReportsRead, PilotageRead, PayrollManage, SponsorshipManage, PrefectFinanceRead];

    public static string Label(AppUser user) => user.Role == Role.Enseignant && user.JuryAccess ? "Enseignant · membre du jury" : Label(user.Role);

    public static string Label(Role role) => role switch
    {
        Role.Secretariat or Role.Administrateur or Role.Direction => "Secrétariat",
        Role.Comptabilite => "Comptabilité",
        Role.Promoteur => "Promoteur / Responsable",
        Role.Enseignant => "Enseignant",
        Role.Proviseur => "Proviseur · enseignant",
        Role.Prefet => "Préfet · enseignant",
        Role.Etudiant => "Étudiant",
        Role.Parent => "Parent / responsable",
        _ => role.ToString(),
    };
}

/// <summary>
/// Code d'accès choisi par la personne, comme sur Android : un code PIN (chiffres seulement, 6 à 16) ou un mot de passe
/// (8 caractères ou plus, lettres, chiffres ou symboles). Les codes trop faciles à deviner sont refusés ; après cinq
/// essais faux, le compte est de toute façon verrouillé quelques minutes.
/// </summary>
public static class PasswordPolicy
{
    public const int PinMinLength = 6;
    public const int PinMaxLength = 16;
    public const int PasswordMinLength = 8;
    public const int MaxLength = 128;

    private static readonly HashSet<string> Common = new(StringComparer.OrdinalIgnoreCase)
    {
        "password", "motdepasse", "azertyuiop", "qwertyuiop", "azerty123", "password1", "motdepasse1",
        "scolia2026", "administrateur", "secretariat", "comptabilite", "abcdefgh", "abc12345", "00000000",
    };

    public static bool IsPin(string? code) => !string.IsNullOrEmpty(code) && code.All(char.IsAsciiDigit);

    public static void Validate(string? password)
    {
        var v = new ValidationBuilder();
        if (IsPin(password))
        {
            var pin = password!;
            v.Require(pin.Length >= PinMinLength, "motDePasse", $"Le code PIN doit compter au moins {PinMinLength} chiffres.");
            v.Require(pin.Length <= PinMaxLength, "motDePasse", $"Le code PIN compte au plus {PinMaxLength} chiffres.");
            v.Require(!IsTrivialPin(pin), "motDePasse", "Ce code est trop facile à deviner (chiffres identiques ou qui se suivent).");
        }
        else
        {
            v.Require(!string.IsNullOrEmpty(password) && password.Length >= PasswordMinLength, "motDePasse",
                $"Le mot de passe doit contenir au moins {PasswordMinLength} caractères.");
            if (!string.IsNullOrEmpty(password))
            {
                v.Require(password.Length <= MaxLength, "motDePasse", "Le mot de passe est trop long.");
                v.Require(!string.IsNullOrWhiteSpace(password), "motDePasse", "Le mot de passe ne peut pas être fait que d'espaces.");
                v.Require(!Common.Contains(password), "motDePasse", "Ce mot de passe est trop courant : choisissez-en un autre.");
            }
        }
        v.ThrowIfInvalid("Code d'accès trop faible.");
    }

    /// <summary>111111, 123456, 987654… : refusés, comme sur un téléphone.</summary>
    public static bool IsTrivialPin(string pin)
    {
        if (pin.Length < 2) return true;
        if (pin.All(c => c == pin[0])) return true;
        bool Step(int delta)
        {
            for (var i = 1; i < pin.Length; i++)
                if ((pin[i] - pin[i - 1] + 10) % 10 != (delta + 10) % 10) return false;
            return true;
        }
        return Step(1) || Step(-1);
    }
}

/// <summary>Journal d'audit chaîné : chaque entrée contient l'empreinte de la précédente.
/// Toute modification ou suppression ultérieure d'une entrée est détectable.</summary>
public sealed class AuditEntry
{
    public long Id { get; set; }
    public DateTime AtUtc { get; set; }
    public string UserName { get; set; } = string.Empty;
    public string Action { get; set; } = string.Empty;
    public string EntityType { get; set; } = string.Empty;
    public string? EntityId { get; set; }
    public string Summary { get; set; } = string.Empty;
    public string? Data { get; set; }
    public string? IpAddress { get; set; }
    public string PreviousHash { get; set; } = string.Empty;
    public string Hash { get; set; } = string.Empty;

    public string ComputeHash()
    {
        var payload = string.Join('\u001F', Id.ToString(System.Globalization.CultureInfo.InvariantCulture),
            DateTime.SpecifyKind(AtUtc, DateTimeKind.Utc).ToString("yyyy-MM-ddTHH:mm:ss.fffffffZ", System.Globalization.CultureInfo.InvariantCulture), UserName, Action, EntityType, EntityId ?? string.Empty,
            Summary, Data ?? string.Empty, IpAddress ?? string.Empty, PreviousHash);
        return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(payload)));
    }
}
