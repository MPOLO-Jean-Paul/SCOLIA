using Microsoft.EntityFrameworkCore;
using Scolia.Application.Abstractions;
using Scolia.Application.Common;
using Scolia.Application.Dtos;
using Scolia.Domain.Academics;
using Scolia.Domain.Common;
using Scolia.Domain.School;
using Scolia.Domain.Security;
using Scolia.Domain.Staff;

namespace Scolia.Application.Services;

public sealed class WeeklySlotService(IAppDbContext db, IWriteGate gate, IAuditLog audit, IClock clock, ICurrentUser user)
{
    private sealed class Live
    {
        public WeeklySlot Slot { get; init; } = null!;
        public Guid CourseId { get; init; }
        public string Course { get; init; } = string.Empty;
        public Guid PromotionId { get; init; }
        public string Promotion { get; init; } = string.Empty;
        public Guid TeacherId { get; init; }
    }

    private IQueryable<Live> LiveSlots(Guid yearId) =>
        from slot in db.WeeklySlots.AsNoTracking()
        join a in db.CourseAssignments.AsNoTracking() on slot.AssignmentId equals a.Id
        join c in db.Courses.AsNoTracking() on a.CourseId equals c.Id
        join p in db.Promotions.AsNoTracking() on c.PromotionId equals p.Id
        where slot.CancelReason == null && a.EndedOn == null && a.StartedOn <= clock.Today &&
            c.IsActive && p.IsActive && c.AcademicYearId == yearId && p.AcademicYearId == yearId
        select new Live { Slot = slot, CourseId = c.Id, Course = c.Name, PromotionId = p.Id, Promotion = p.Code, TeacherId = a.TeacherId };

    public async Task<IReadOnlyList<WeeklySlotDto>> ReadAsync(Guid? courseId, CancellationToken ct = default)
    {
        var year = await YearContext.CurrentAsync(db, ct);
        var query = LiveSlots(year.Id);
        if (!user.HasPermission(Permissions.AcademicsRead))
        {
            if (!user.HasPermission(Permissions.MarksEncode)) throw new ForbiddenException("Accès à l'emploi du temps refusé.");
            var accountId = user.Id ?? throw new ForbiddenException("Session expirée.");
            var staff = await db.Users.AsNoTracking().Where(x => x.Id == accountId && x.IsActive && !x.MustChangePassword)
                .Select(x => x.StaffMemberId).FirstOrDefaultAsync(ct) ?? throw new ForbiddenException("Compte enseignant non autorisé.");
            var member = await db.Staff.AsNoTracking().FirstOrDefaultAsync(x => x.Id == staff, ct);
            if (member is null || !member.IsActive || !StaffAttendanceRules.InActivity(member, clock.Today))
                throw new ForbiddenException("Enseignant inactif.");
            query = query.Where(x => x.TeacherId == staff);
        }
        if (courseId is { } id) query = query.Where(x => x.CourseId == id);
        return (await query.OrderBy(x => x.Slot.Day).ThenBy(x => x.Slot.StartMinute).ToListAsync(ct)).Select(ToDto).ToList();
    }

    public Task<WeeklySlotDto> AddAsync(WeeklySlotInput input, CancellationToken ct = default) => gate.RunAsync(async () =>
    {
        var year = await WritableYearAsync(ct);
        if (input.Day is < 1 or > 7 || input.StartMinute is < 0 or >= 1440 || input.EndMinute <= input.StartMinute || input.EndMinute > 1440)
            throw new DomainException("horaire", "Choisissez un jour et une heure de fin postérieure au début.");
        var course = await db.Courses.AsNoTracking().FirstOrDefaultAsync(c => c.Id == input.CourseId && c.AcademicYearId == year.Id && c.IsActive, ct)
            ?? throw new NotFoundException("Cours actif introuvable dans l'année courante.");
        var promotion = await db.Promotions.AsNoTracking().FirstOrDefaultAsync(p => p.Id == course.PromotionId && p.AcademicYearId == year.Id && p.IsActive, ct)
            ?? throw new NotFoundException("Promotion active introuvable.");
        var assignment = await db.CourseAssignments.AsNoTracking().FirstOrDefaultAsync(a => a.CourseId == course.Id && a.EndedOn == null && a.StartedOn <= clock.Today, ct)
            ?? throw new DomainException("horaire", "Attribuez d'abord ce cours à un enseignant.");
        var member = await db.Staff.AsNoTracking().FirstOrDefaultAsync(x => x.Id == assignment.TeacherId, ct);
        if (member is null || !member.IsActive || !StaffAttendanceRules.InActivity(member, clock.Today))
            throw new DomainException("horaire", "L'enseignant attribué n'est pas en activité.");
        var clash = await LiveSlots(year.Id).AnyAsync(x =>
            x.Slot.Day == input.Day && x.Slot.StartMinute < input.EndMinute && input.StartMinute < x.Slot.EndMinute
            && (x.PromotionId == course.PromotionId || x.TeacherId == assignment.TeacherId), ct);
        if (clash) throw new ConflictException("Ce créneau chevauche un cours de la promotion ou de l'enseignant.");
        var slot = new WeeklySlot { AssignmentId = assignment.Id, Day = input.Day, StartMinute = input.StartMinute, EndMinute = input.EndMinute };
        db.WeeklySlots.Add(slot);
        audit.Record("horaire.ajout", "Cours", course.Id.ToString(), $"Créneau du jour {slot.Day}, {slot.StartMinute}–{slot.EndMinute} min.");
        await db.SaveChangesAsync(ct);
        return new WeeklySlotDto(slot.Id, course.Id, course.Name, promotion.Code, slot.Day, slot.StartMinute, slot.EndMinute);
    }, ct);

    public Task<bool> CancelAsync(Guid id, WeeklySlotCancel input, CancellationToken ct = default) => gate.RunAsync(async () =>
    {
        var year = await WritableYearAsync(ct);
        var live = await LiveSlots(year.Id).FirstOrDefaultAsync(x => x.Slot.Id == id, ct)
            ?? throw new NotFoundException("Créneau actif introuvable dans l'année courante.");
        var reason = input.Reason?.Trim() ?? string.Empty;
        if (reason.Length is < 3 or > 300) throw new DomainException("horaire", "Motif de 3 à 300 caractères obligatoire.");
        var slot = await db.WeeklySlots.FirstAsync(x => x.Id == id, ct);
        slot.CancelReason = reason;
        audit.Record("horaire.annulation", "Cours", live.CourseId.ToString(), reason);
        await db.SaveChangesAsync(ct);
        return true;
    }, ct);

    private async Task<AcademicYear> WritableYearAsync(CancellationToken ct)
    {
        if (!user.HasPermission(Permissions.AcademicsWrite)) throw new ForbiddenException("Modification de l'emploi du temps refusée.");
        var year = await YearContext.CurrentAsync(db, ct);
        if (year.Status == AcademicYearStatus.Closed) throw new ConflictException("Année clôturée.");
        return year;
    }

    private static WeeklySlotDto ToDto(Live x) => new(x.Slot.Id, x.CourseId, x.Course, x.Promotion, x.Slot.Day, x.Slot.StartMinute, x.Slot.EndMinute);
}
