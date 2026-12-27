using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Scolia.Application.Abstractions;
using Scolia.Application.Dtos;
using Scolia.Domain.Academics;
using Scolia.Domain.Common;
using Scolia.Domain.Discipline;
using Scolia.Domain.School;
using Scolia.Domain.Security;
using Scolia.Domain.Staff;
using Scolia.Domain.Students;

namespace Scolia.Application.Services;

/// <summary>Un seul appel de sortie par promotion et jour local. Identités nominatives sans lien exposé avec les cotes anonymes.</summary>
public sealed class StudentAttendanceService(IAppDbContext db, IWriteGate gate, IAuditLog audit, IClock clock,
    ICurrentUser user)
{
    // Lubumbashi est UTC+2 toute l'année, indépendamment de l'heure du serveur distant.
    private DateOnly Today => DateOnly.FromDateTime(clock.UtcNow.AddHours(2));
    private sealed record Context(SchoolProfile School, AcademicYear Year, Guid Actor, Guid? Staff, bool Supervisor);
    private sealed record Member(Guid Enrollment, Guid RosterKey, string Name, bool Excluded);

    private async Task<Context> AccessAsync(bool supervisor, CancellationToken ct)
    {
        var actor = user.Id ?? throw new ForbiddenException("Session expirée.");
        var account = await db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == actor && u.IsActive && !u.MustChangePassword, ct)
            ?? throw new ForbiddenException("Compte non autorisé.");
        var school = await YearContext.SchoolAsync(db, ct);
        var year = await YearContext.CurrentAsync(db, ct);
        if (supervisor)
        {
            if (!await EffectivePermissions.AllowsAsync(db,user,Permissions.StudentAttendanceRead,ct)
                && !await EffectivePermissions.AllowsAsync(db,user,Permissions.AcademicsRead,ct))
                throw new ForbiddenException("Consultation des présences refusée.");
            return new(school, year, actor, null, true);
        }
        if (!Permissions.IsTeachingRole(account.Role) || !await EffectivePermissions.AllowsAsync(db,user,Permissions.MarksEncode,ct) || account.StaffMemberId is not { } staff)
            throw new ForbiddenException("L'appel est réservé aux enseignants attribués.");
        var member = await db.Staff.AsNoTracking().FirstOrDefaultAsync(s => s.Id == staff && s.IsActive, ct);
        if (member is null || !StaffAttendanceRules.InActivity(member, Today))
            throw new ForbiddenException("Enseignant inactif.");
        return new(school, year, actor, staff, false);
    }

    private IQueryable<Promotion> Promotions(Context context, DateOnly date)
    {
        var eligible = db.Promotions.AsNoTracking().Where(p => p.AcademicYearId == context.Year.Id && p.IsActive);
        if (context.Supervisor) return eligible;
        var staff = context.Staff!.Value;
        var isItm = InstitutionProfiles.Canonicalize(context.School.InstitutionType) == InstitutionProfiles.ItmIm;
        var ids = isItm
            ? from a in db.CourseAssignments.AsNoTracking()
              join c in db.Courses.AsNoTracking() on a.CourseId equals c.Id
              where a.TeacherId == staff && a.EndedOn == null && a.StartedOn <= date && c.IsActive && c.AcademicYearId == context.Year.Id
              select c.PromotionId
            : from a in db.CurriculumAssignments.AsNoTracking()
              join c in db.CurriculumItems.AsNoTracking() on a.CurriculumItemId equals c.Id
              where a.TeacherId == staff && a.EndedOn == null && a.StartedOn <= date && c.IsActive && c.AcademicYearId == context.Year.Id
                  && (c.Kind == CurriculumItemKind.AnnualSubject || c.Kind == CurriculumItemKind.TeachingElement)
              select c.PromotionId;
        return eligible.Where(p => ids.Contains(p.Id));
    }

    public async Task<DailyAttendancePromotions> PromotionsAsync(bool supervisor, CancellationToken ct)
    {
        var context = await AccessAsync(supervisor, ct);
        var promotions = await Promotions(context, Today).OrderBy(p => p.Code).ThenBy(p => p.Name)
            .Select(p => new DailyAttendancePromotion(p.Id, p.Code, p.Name)).ToListAsync(ct);
        return new(context.School.Id, context.Year.Id, Today, promotions);
    }

    private void CheckDate(Context context, DateOnly date, bool writing)
    {
        if (date < context.Year.StartDate || date > context.Year.EndDate || date > Today)
            throw new DomainException("date", "Choisissez une journée scolaire passée ou actuelle.");
        if (writing && context.Year.Status != AcademicYearStatus.Open)
            throw new ConflictException("L'année scolaire n'est pas ouverte.");
    }

    private async Task CheckPromotion(Context context, Guid promotionId, DateOnly date, CancellationToken ct)
    {
        if (!await Promotions(context, date).AnyAsync(p => p.Id == promotionId, ct))
            throw new ForbiddenException("Cette promotion ne vous est pas attribuée.");
    }

    private async Task<List<Member>> RosterAsync(Context context, Guid promotion, DateOnly date, CancellationToken ct)
    {
        var students = await (from e in db.Enrollments.AsNoTracking()
            join s in db.Students.AsNoTracking() on e.StudentId equals s.Id
            where e.PromotionId == promotion && e.AcademicYearId == context.Year.Id && e.EnrolledOn <= date
                && (e.Status == EnrollmentStatus.Actif || e.Status == EnrollmentStatus.Suspendu || (e.ExitDate != null && e.ExitDate > date))
            orderby s.LastName, s.MiddleName, s.FirstName, e.Id
            select new { e.Id, e.AttendanceRosterKey, s.LastName, s.MiddleName, s.FirstName }).ToListAsync(ct);
        var ids = students.Select(s => s.Id).ToList();
        var decisions = (await db.DisciplineDecisions.AsNoTracking()
            .Where(d => ids.Contains(d.EnrollmentId) && d.State == DecisionState.Validee).ToListAsync(ct))
            .GroupBy(d => d.EnrollmentId).ToDictionary(g => g.Key, g => g.ToList());
        return students.Select(s => new Member(s.Id, s.AttendanceRosterKey,
            string.Join(' ', new[] { s.LastName, s.MiddleName, s.FirstName }.Where(v => !string.IsNullOrWhiteSpace(v))),
            AttendanceRules.IsExcluded(decisions.GetValueOrDefault(s.Id) ?? [], date))).ToList();
    }

    // Le hachage et les jetons ne sont pas des identifiants d'inscription transmis au client.
    private static string Hash<T>(T value) => Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(value)));
    private static string Fingerprint(List<Member> roster) =>
        Hash(roster.OrderBy(x => x.RosterKey).Select(x => new { x.RosterKey, x.Name, x.Excluded }));

    public async Task<DailyAttendanceSheet> ReadAsync(Guid promotionId, DateOnly? requested, bool supervisor, CancellationToken ct)
    {
        var context = await AccessAsync(supervisor, ct);
        var date = requested ?? Today;
        CheckDate(context, date, false);
        await CheckPromotion(context, promotionId, date, ct);
        var roster = await RosterAsync(context, promotionId, date, ct);
        var ids = roster.Select(r => r.Enrollment).ToList();
        var day = await db.CourseDays.AsNoTracking().SingleOrDefaultAsync(d => d.PromotionId == promotionId && d.AcademicYearId == context.Year.Id && d.Date == date, ct);
        var existing = await db.Attendance.AsNoTracking().Where(r => r.Date == date && ids.Contains(r.EnrollmentId)).ToDictionaryAsync(r => r.EnrollmentId, ct);
        var finalized = day?.FinalizedAtUtc is not null;
        var rows = roster.Select(r => new DailyAttendanceRow(r.RosterKey.ToString("D"), r.Name,
            existing.TryGetValue(r.Enrollment, out var record) ? record.Status.ToString() : null, r.Excluded)).ToArray();
        return new(context.School.Id, context.Year.Id, promotionId, date, day?.Id, day?.AttendanceRevision ?? 0,
            Fingerprint(roster), finalized, !supervisor && !finalized && context.Year.Status == AcademicYearStatus.Open, context.Year.Status == AcademicYearStatus.Open, rows);
    }

    public Task<DailyAttendanceReceipt> SaveAsync(Guid promotionId, DailyAttendanceInput input, CancellationToken ct) => gate.RunAsync(async () =>
    {
        var context = await AccessAsync(false, ct);
        CheckDate(context, input.Date, true);
        await CheckPromotion(context, promotionId, input.Date, ct);
        if (input.OperationId == Guid.Empty || input.SchoolId != context.School.Id || input.AcademicYearId != context.Year.Id ||
            input.ExpectedRevision < 0 || input.Changes is null || input.Changes.Count > 3000 ||
            string.IsNullOrWhiteSpace(input.RosterFingerprint) || input.RosterFingerprint.Length != 64 ||
            (!input.Finalize && input.Changes.Count == 0))
            throw new DomainException("presence", "Appel incomplet ou référence invalide.");
        // L'identité de dépôt survit aux réémissions sans clé HTTP et aux sauvegardes.
        var digest = Hash(new { promotionId, input.SchoolId, input.AcademicYearId, input.Date, input.ExpectedDayId,
            input.ExpectedRevision, input.RosterFingerprint, input.Finalize, input.Changes });
        var previous = await db.StudentAttendanceOperations.AsNoTracking().SingleOrDefaultAsync(o => o.Id == input.OperationId, ct);
        if (previous is not null)
        {
            if (previous.ActorId != context.Actor || previous.SchoolId != context.School.Id || previous.Digest != digest)
                throw new ConflictException("Cette référence de dépôt appartient déjà à une autre opération.");
            return new DailyAttendanceReceipt(previous.Id, previous.DayId, previous.Date, previous.Revision, previous.Finalized);
        }

        var day = await db.CourseDays.SingleOrDefaultAsync(d => d.PromotionId == promotionId && d.AcademicYearId == context.Year.Id && d.Date == input.Date, ct);
        if (day?.FinalizedAtUtc is not null)
            throw new ConflictException("Appel déjà validé par un autre enseignant. Actualisez le registre.");
        if (day?.Id != input.ExpectedDayId || (day?.AttendanceRevision ?? 0) != input.ExpectedRevision)
            throw new ConflictException("L'appel a changé sur un autre appareil. Actualisez le registre avant de compléter.");
        var roster = await RosterAsync(context, promotionId, input.Date, ct);
        if (roster.Count == 0 || Fingerprint(roster) != input.RosterFingerprint)
            throw new ConflictException("La liste des apprenants a changé. Actualisez le registre avant de compléter.");
        var byKey = roster.ToDictionary(r => r.RosterKey);
        var ids = roster.Select(r => r.Enrollment).ToList();
        var records = await db.Attendance.Where(r => r.Date == input.Date && ids.Contains(r.EnrollmentId)).ToDictionaryAsync(r => r.EnrollmentId, ct);
        var changes = new Dictionary<Guid, AttendanceStatus>();
        foreach (var item in input.Changes)
        {
            if (item is null || !Guid.TryParseExact(item.RowToken, "D", out var key) || !byKey.TryGetValue(key, out var member) ||
                member.Excluded || records.GetValueOrDefault(member.Enrollment)?.Status == AttendanceStatus.AbsenceJustifiee)
                throw new ForbiddenException("Cette ligne n'est pas modifiable par l'enseignant.");
            var id = member.Enrollment;
            var status = item.Status switch
            {
                "Present" => AttendanceStatus.Present, "Absent" => AttendanceStatus.Absent, "Retard" => AttendanceStatus.Retard,
                _ => throw new DomainException("presence", "Choisissez un statut explicite : présent, absent ou retard."),
            };
            if (!changes.TryAdd(id, status)) throw new DomainException("presence", "Une ligne figure deux fois dans le dépôt.");
        }
        if (input.Finalize && roster.Where(r => !r.Excluded).Any(r => !records.ContainsKey(r.Enrollment) && !changes.ContainsKey(r.Enrollment)))
            throw new DomainException("presence", "Il reste des apprenants non pointés. Complétez-les avant de valider.");
        if (day is null)
        {
            day = new CourseDay { PromotionId = promotionId, AcademicYearId = context.Year.Id, Date = input.Date };
            db.CourseDays.Add(day);
        }
        day.TeacherRegister = true;
        day.AttendanceRevision++;
        foreach (var (id, status) in changes)
        {
            var old = records.GetValueOrDefault(id);
            var prior = old?.Status.ToString() ?? "NonPointe";
            if (old is null) db.Attendance.Add(new AttendanceRecord { EnrollmentId = id, Date = input.Date, Status = status });
            else { old.Status = status; old.Note = null; }
            audit.Record("presences.apprenants.modification", "Presence", day.Id.ToString(), $"Appel du {input.Date:dd/MM/yyyy} : statut modifié.",
                new { EnrollmentId = id, Ancien = prior, Nouveau = status.ToString(), day.AttendanceRevision });
        }
        if (input.Finalize)
        {
            day.FinalizedAtUtc = clock.UtcNow;
            day.FinalizedByUserId = context.Actor;
        }
        db.StudentAttendanceOperations.Add(new StudentAttendanceOperation
        {
            Id = input.OperationId, DayId = day.Id, SchoolId = context.School.Id, AcademicYearId = context.Year.Id, PromotionId = promotionId,
            Date = input.Date, ActorId = context.Actor, Digest = digest, Revision = day.AttendanceRevision, Finalized = input.Finalize
        });
        audit.Record(input.Finalize ? "presences.apprenants.valide" : "presences.apprenants.brouillon", "Presence", day.Id.ToString(),
            $"Appel du {input.Date:dd/MM/yyyy} : {changes.Count} statut(s), révision {day.AttendanceRevision}.");
        await db.SaveChangesAsync(ct);
        return new DailyAttendanceReceipt(input.OperationId, day.Id, input.Date, day.AttendanceRevision, input.Finalize);
    }, ct);
}
