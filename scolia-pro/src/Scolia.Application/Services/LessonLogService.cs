using Microsoft.EntityFrameworkCore;
using Scolia.Application.Abstractions;
using Scolia.Application.Dtos;
using Scolia.Domain.Academics;
using Scolia.Domain.Common;
using Scolia.Domain.School;
using Scolia.Domain.Security;
using Scolia.Domain.Staff;

namespace Scolia.Application.Services;

public sealed class LessonLogService(IAppDbContext db, IWriteGate gate, IAuditLog audit, IClock clock, ICurrentUser user)
{
    public async Task<LessonLogDto> ReadAsync(Guid courseId, CancellationToken ct = default)
    {
        var (_, course, _) = await AccessAsync(courseId, false, ct);
        var rows = await db.LessonLogs.AsNoTracking().Where(x => x.CourseId == courseId)
            .OrderByDescending(x => x.Date).ThenByDescending(x => x.CreatedAtUtc)
            .Select(x => new LessonLogRow(x.Id, x.Date, x.Minutes, x.Topic)).ToListAsync(ct);
        return new LessonLogDto(course.Hours, rows.Sum(x => x.Minutes), rows);
    }

    public Task<LessonLogRow> AddAsync(Guid courseId, LessonLogInput input, CancellationToken ct = default) => gate.RunAsync(async () =>
    {
        var (year, course, assignment) = await AccessAsync(courseId, true, ct);
        var teacher = assignment ?? throw new ForbiddenException("Ce cours ne vous est pas attribué.");
        var topic = input.Topic?.Trim() ?? string.Empty;
        if (input.RequestId == Guid.Empty || topic.Length is < 1 or > 500 || input.Minutes is < 1 or > 720 ||
            input.Date < year.StartDate || input.Date > year.EndDate || input.Date > clock.Today || input.Date < teacher.StartedOn)
            throw new DomainException("cahier", "Renseignez une date passée ou actuelle dans votre attribution, une durée de 1 à 720 minutes et une matière de 1 à 500 caractères.");
        var existing = await db.LessonLogs.AsNoTracking().FirstOrDefaultAsync(x => x.Id == input.RequestId, ct);
        if (existing is not null)
        {
            if (existing.CourseId != course.Id || existing.TeacherId != teacher.TeacherId ||
                existing.Date != input.Date || existing.Minutes != input.Minutes || existing.Topic != topic)
                throw new ConflictException("Cette opération a déjà été utilisée.");
            return new LessonLogRow(existing.Id, existing.Date, existing.Minutes, existing.Topic);
        }
        var daily = await db.LessonLogs.AsNoTracking().Where(x => x.TeacherId == teacher.TeacherId && x.Date == input.Date).SumAsync(x => x.Minutes, ct);
        if (daily + input.Minutes > 1440) throw new DomainException("cahier", "La durée quotidienne totale ne peut pas dépasser 24 heures.");
        var row = new LessonLog { Id = input.RequestId, CourseId = course.Id, TeacherId = teacher.TeacherId, Date = input.Date, Minutes = input.Minutes, Topic = topic };
        db.LessonLogs.Add(row);
        audit.Record("cahier.seance", "Cours", course.Id.ToString(), $"Séance du {input.Date:dd/MM/yyyy}, {input.Minutes} min.");
        await db.SaveChangesAsync(ct);
        return new LessonLogRow(row.Id, row.Date, row.Minutes, row.Topic);
    }, ct);

    private async Task<(AcademicYear Year, Course Course, CourseAssignment? Assignment)> AccessAsync(Guid id, bool write, CancellationToken ct)
    {
        var adminRead = !write && (await EffectivePermissions.AllowsAsync(db,user,Permissions.AcademicsRead,ct) || await EffectivePermissions.AllowsAsync(db,user,Permissions.CourseProgressRead,ct));
        if (!adminRead && !await EffectivePermissions.AllowsAsync(db,user,Permissions.MarksEncode,ct)) throw new ForbiddenException("Accès au cahier refusé.");
        var year = await YearContext.CurrentAsync(db, ct);
        var course = await db.Courses.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id && x.AcademicYearId == year.Id, ct)
            ?? throw new NotFoundException("Cours introuvable dans l'année courante.");
        if (adminRead) return (year, course, null);
        if (!course.IsActive || !await db.Promotions.AnyAsync(x => x.Id == course.PromotionId && x.IsActive && x.AcademicYearId == year.Id, ct))
            throw new ForbiddenException("Cours ou promotion inactifs.");
        if (write && year.Status == AcademicYearStatus.Closed) throw new ConflictException("Année clôturée.");
        var accountId = user.Id ?? throw new ForbiddenException("Session expirée.");
        var staffId = await db.Users.AsNoTracking().Where(x => x.Id == accountId && x.IsActive && !x.MustChangePassword)
            .Select(x => x.StaffMemberId).FirstOrDefaultAsync(ct) ?? throw new ForbiddenException("Compte enseignant non autorisé.");
        var member = await db.Staff.AsNoTracking().FirstOrDefaultAsync(x => x.Id == staffId, ct);
        if (member is null || !member.IsActive || !StaffAttendanceRules.InActivity(member, clock.Today))
            throw new ForbiddenException("Enseignant inactif.");
        var assignment = await db.CourseAssignments.AsNoTracking().FirstOrDefaultAsync(x => x.CourseId == id && x.TeacherId == staffId && x.EndedOn == null && x.StartedOn <= clock.Today, ct)
            ?? throw new ForbiddenException("Ce cours ne vous est pas attribué.");
        return (year, course, assignment);
    }
}
