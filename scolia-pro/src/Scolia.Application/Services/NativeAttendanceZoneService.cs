using Microsoft.EntityFrameworkCore;
using Scolia.Application.Abstractions;
using Scolia.Application.Dtos;
using Scolia.Domain.Common;
using Scolia.Domain.School;
using Scolia.Domain.Security;
using Scolia.Domain.Staff;

namespace Scolia.Application.Services;

/// <summary>Le pointage natif est une opération du serveur scolaire courant, jamais une connexion SCOLIA central.</summary>
public sealed class NativeAttendanceZoneService(IAppDbContext db, IWriteGate gate, IAuditLog audit,
    IClock clock, ICurrentUser current, IPasswordService passwords)
{
    public async Task<NativeAttendanceZoneDto> ReadAsync(CancellationToken ct = default)
    {
        await SecretaryAsync(ct);
        return Zone(await YearContext.SchoolAsync(db, ct));
    }

    public Task<NativeAttendanceZoneDto> ConfigureAsync(NativeAttendanceZoneInput input, CancellationToken ct = default)
        => gate.RunAsync(async () =>
    {
        var actor = await SecretaryAsync(ct);
        VerifyPassword(actor, input.CurrentPassword);
        var school = await db.Schools.OrderBy(s => s.CreatedAtUtc).FirstOrDefaultAsync(ct)
            ?? throw new DomainException("localisation", "Configurez d'abord l'établissement.");
        CheckSchool(school, input.SchoolId);
        if (school.StaffAttendanceZoneVersion != input.ExpectedVersion)
            throw new ConflictException("La zone a été modifiée sur un autre poste. Actualisez avant de continuer.");
        var fix = ValidateFix(input.Fix, input.RadiusMeters, clock.UtcNow);
        school.StaffAttendanceZoneVersion = Guid.NewGuid();
        school.StaffAttendanceLatitude = fix.Latitude;
        school.StaffAttendanceLongitude = fix.Longitude;
        school.StaffAttendanceRadiusMeters = input.RadiusMeters;
        school.StaffAttendanceAccuracyMeters = fix.Accuracy;
        school.StaffAttendanceUpdatedUtc = clock.UtcNow;
        // Pas de position personnelle ni de mot de passe dans le journal d'audit.
        audit.Record("pointage.zone-configuree", "Etablissement", school.Id.ToString(),
            $"Zone GPS de présence configurée : rayon de {input.RadiusMeters} m.");
        await db.SaveChangesAsync(ct);
        return Zone(school);
    }, ct);

    // Une association explicite aux autres travailleurs ne change pas leur rôle ni leurs permissions.
    // Les comptes enseignants continuent d'être gérés dans Comptes enseignants.
    public Task<bool> LinkAsync(Guid accountId, NativeAttendanceLinkInput input, CancellationToken ct = default)
        => gate.RunAsync(async () =>
    {
        var actor = await SecretaryAsync(ct);
        if (!current.HasPermission(Permissions.UsersManage)) throw new ForbiddenException("Gestion des comptes non autorisée.");
        VerifyPassword(actor, input.CurrentPassword);
        var school = await YearContext.SchoolAsync(db, ct);
        CheckSchool(school, input.SchoolId);
        var account = await db.Users.FirstOrDefaultAsync(u => u.Id == accountId && u.IsActive, ct);
        if (account is null || Permissions.IsTeachingRole(account.Role) || account.Role is Role.Etudiant or Role.Parent)
            throw new ForbiddenException("Cette association est réservée aux comptes actifs des autres travailleurs.");
        if (input.StaffMemberId is { } staffId)
        {
            var staff = await db.Staff.AsNoTracking().FirstOrDefaultAsync(s => s.Id == staffId, ct);
            if (staff is null || !StaffAttendanceRules.InActivity(staff, clock.Today))
                throw new DomainException("personnel", "Choisissez une fiche du personnel en activité.");
            if (await db.Users.AnyAsync(u => u.StaffMemberId == staffId && u.Id != accountId, ct))
                throw new ConflictException("Cette fiche est déjà associée à un autre compte.");
        }
        if (account.StaffMemberId == input.StaffMemberId) return true;
        account.StaffMemberId = input.StaffMemberId;
        account.SecurityStamp = Guid.NewGuid().ToString("N");
        audit.Record("pointage.compte-association", "Utilisateur", account.Id.ToString(),
            input.StaffMemberId is null ? "Association personnelle retirée." : "Association personnelle enregistrée.");
        await db.SaveChangesAsync(ct);
        return true;
    }, ct);

    internal async Task<(SchoolProfile School, StaffMember? Staff)> OwnAsync(CancellationToken ct)
    {
        var actor = await CurrentAccountAsync(ct);
        if (actor.Role is Role.Etudiant or Role.Parent)
            throw new ForbiddenException("Le pointage est réservé au personnel de l'établissement.");
        var school = await YearContext.SchoolAsync(db, ct);
        var member = actor.StaffMemberId is { } id
            ? await db.Staff.AsNoTracking().FirstOrDefaultAsync(s => s.Id == id, ct) : null;
        // Refuser une fiche historiquement dupliquée, au lieu de faire signer deux utilisateurs pour une même personne.
        if (member is not null && await db.Users.AnyAsync(u => u.IsActive && u.Id != actor.Id && u.StaffMemberId == member.Id, ct))
            throw new ForbiddenException("Cette fiche est liée à plusieurs comptes. Demandez au secrétariat de corriger l'association.");
        return (school, member);
    }

    internal async Task<(StaffMember Staff, NativeAttendancePositionDto Position)> VerifyOwnAsync(
        NativeAttendancePositionInput input, CancellationToken ct)
    {
        var (school, staff) = await OwnAsync(ct);
        if (staff is null || !StaffAttendanceRules.InActivity(staff, clock.Today))
            throw new ForbiddenException("Votre compte n'est pas relié à une fiche du personnel en activité.");
        return (staff, VerifyPosition(school, input));
    }

    public async Task<NativeAttendancePositionDto> CheckOwnPositionAsync(NativeAttendancePositionInput input, CancellationToken ct = default)
        => (await VerifyOwnAsync(input, ct)).Position;

    public async Task<NativeAttendancePositionDto> CheckZoneAsync(NativeAttendancePositionInput input, CancellationToken ct = default)
    {
        await SecretaryAsync(ct);
        return VerifyPosition(await YearContext.SchoolAsync(db, ct), input);
    }

    private NativeAttendancePositionDto VerifyPosition(SchoolProfile school, NativeAttendancePositionInput input)
    {
        CheckSchool(school, input.SchoolId);
        if (school.StaffAttendanceZoneVersion is not { } version || school.StaffAttendanceRadiusMeters is not { } radius ||
            school.StaffAttendanceLatitude is not { } latitude || school.StaffAttendanceLongitude is not { } longitude ||
            school.StaffAttendanceAccuracyMeters is not { } referenceAccuracy)
            throw new DomainException("localisation", "La zone GPS n'est pas encore configurée par le secrétariat.");
        if (version != input.ZoneVersion) throw new ConflictException("La zone GPS a changé. Actualisez puis mesurez à nouveau.");
        var fix = ValidateFix(input.Fix, radius, clock.UtcNow);
        var distance = DistanceMeters(latitude, longitude, fix.Latitude, fix.Longitude);
        // Les incertitudes de la mesure et du point de référence doivent rester dans la zone. Les coordonnées GPS
        // ne constituent pas une preuve cryptographique de présence.
        if (!double.IsFinite(distance) || !double.IsFinite(referenceAccuracy) || distance + fix.Accuracy + referenceAccuracy > radius)
            throw new DomainException("localisation", "Position en dehors de la zone ou précision insuffisante. Rapprochez-vous du point de référence.");
        return new NativeAttendancePositionDto(distance, fix.Accuracy, radius);
    }

    internal static NativeLocationFix ValidateFix(NativeLocationFix? fix, int radius, DateTime now)
    {
        if (radius is < 15 or > 50) throw new DomainException("rayon", "Le rayon doit être compris entre 15 et 50 mètres.");
        if (fix is null || !double.IsFinite(fix.Latitude) || !double.IsFinite(fix.Longitude) ||
            Math.Abs(fix.Latitude) > 90 || Math.Abs(fix.Longitude) > 180 ||
            !double.IsFinite(fix.Accuracy) || fix.Accuracy <= 0 || fix.Accuracy > Math.Min(15, radius / 3.0))
            throw new DomainException("localisation", "Mesure GPS invalide ou imprécise. Réessayez avec la localisation précise.");
        var nowMs = new DateTimeOffset(DateTime.SpecifyKind(now, DateTimeKind.Utc)).ToUnixTimeMilliseconds();
        if (fix.MeasuredAt < nowMs - 90_000 || fix.MeasuredAt > nowMs + 10_000)
            throw new DomainException("localisation", "La mesure GPS a expiré ou l'horloge de l'appareil est incorrecte. Mesurez à nouveau.");
        return fix;
    }

    internal static double DistanceMeters(double lat1, double lon1, double lat2, double lon2)
    {
        const double radians = Math.PI / 180;
        var a = Math.Pow(Math.Sin((lat2 - lat1) * radians / 2), 2) +
            Math.Cos(lat1 * radians) * Math.Cos(lat2 * radians) * Math.Pow(Math.Sin((lon2 - lon1) * radians / 2), 2);
        return 6_371_000 * 2 * Math.Asin(Math.Sqrt(Math.Clamp(a, 0, 1)));
    }

    private async Task<AppUser> CurrentAccountAsync(CancellationToken ct)
    {
        if (current.Id is not { } id) throw new ForbiddenException("Compte scolaire non autorisé.");
        var actor = await db.Users.FirstOrDefaultAsync(u => u.Id == id && u.IsActive, ct);
        if (actor is null || actor.MustChangePassword ||
            (current.SecurityStamp is not { } stamp || actor.SecurityStamp != stamp))
            throw new ForbiddenException("Reconnectez-vous avec votre compte scolaire actuel.");
        return actor;
    }

    private async Task<AppUser> SecretaryAsync(CancellationToken ct)
    {
        if (!current.HasPermission(Permissions.SettingsWrite) || !current.HasPermission(Permissions.StaffManage))
            throw new ForbiddenException("La zone GPS est réservée au secrétariat.");
        var actor = await CurrentAccountAsync(ct);
        if (actor.Role is not (Role.Secretariat or Role.Administrateur or Role.Direction))
            throw new ForbiddenException("La zone GPS est réservée au secrétariat.");
        return actor;
    }

    private void VerifyPassword(AppUser actor, string? password)
    {
        if (password is null || password.Length is < 1 or > 128 || !passwords.Verify(actor.PasswordHash, password, out _))
            throw new DomainException("currentPassword", "Le code ou mot de passe actuel est incorrect.");
    }

    private static void CheckSchool(SchoolProfile school, Guid expected)
    {
        if (school.Id != expected) throw new ForbiddenException("Cette demande concerne un autre établissement.");
    }

    private static NativeAttendanceZoneDto Zone(SchoolProfile school) =>
        new(school.Id, school.StaffAttendanceZoneVersion, school.StaffAttendanceLatitude,
            school.StaffAttendanceLongitude, school.StaffAttendanceRadiusMeters,
            school.StaffAttendanceAccuracyMeters, school.StaffAttendanceUpdatedUtc);
}
