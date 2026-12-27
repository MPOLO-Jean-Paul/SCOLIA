using Microsoft.EntityFrameworkCore;
using Scolia.Application.Abstractions;
using Scolia.Application.Common;
using Scolia.Application.Dtos;
using Scolia.Domain.Common;
using Scolia.Domain.Security;
using Scolia.Domain.Staff;

namespace Scolia.Application.Services;

/// <summary>
/// Pointage des enseignants et du personnel (version 79) : signatures d'entrée et de sortie, retards à partir de 08:00:00,
/// justifications, conversion des retards en absences par semaine et bilan pour la paie.
/// </summary>
public sealed class StaffAttendanceService(IAppDbContext db, IWriteGate gate, IAuditLog audit, IClock clock, ICurrentUser user, NativeAttendanceZoneService nativeAttendance)
{
    private const int MaxRangeDays = 366;

    /// <summary>Signe l'entrée ou la sortie du jour. L'heure est celle du poste, au moment de la signature.</summary>
    public Task<StaffMarkDto> MarkAsync(Guid staffId, string kind, CancellationToken ct = default)
        => gate.RunAsync(() => MarkCoreAsync(staffId, kind, locationMeasuredAt: null, ct), ct);

    public async Task<NativeAttendanceStatusDto> OwnStatusAsync(CancellationToken ct = default)
    {
        var (school, staff) = await nativeAttendance.OwnAsync(ct);
        var today = staff is null ? null : (await DaysAsync(staff.Id, clock.Today, clock.Today, ct))[0];
        return new NativeAttendanceStatusDto(school.Id, school.StaffAttendanceZoneVersion,
            school.StaffAttendanceRadiusMeters, staff?.FullName,
            staff is not null && StaffAttendanceRules.InActivity(staff, clock.Today), today);
    }

    public Task<StaffMarkDto> MarkOwnAsync(string kind, NativeAttendancePositionInput input, CancellationToken ct = default)
        => gate.RunAsync(async () =>
    {
        var (staff, _) = await nativeAttendance.VerifyOwnAsync(input, ct);
        return await MarkCoreAsync(staff.Id, kind, locationMeasuredAt: input.Fix!.MeasuredAt, ct);
    }, ct);

    private async Task<StaffMarkDto> MarkCoreAsync(Guid staffId, string kind, long? locationMeasuredAt, CancellationToken ct)
    {
        var member = await db.Staff.FirstOrDefaultAsync(s => s.Id == staffId, ct) ?? throw new NotFoundException("Membre du personnel introuvable.");
        var today = clock.Today;
        if (!StaffAttendanceRules.InActivity(member, today))
            throw new DomainException("pointage", "Ce membre n'est pas en activité aujourd'hui : la signature n'est pas possible.");
        var mark = EnumText.Parse<StaffMark>(kind, "kind");
        var todays = await db.StaffMarks.Where(m => m.StaffMemberId == staffId && m.Date == today).ToListAsync(ct);
        if (mark == StaffMark.Entree)
        {
            if (todays.Any(m => m.Kind == StaffMark.Entree)) throw new ConflictException("L'entrée est déjà signée aujourd'hui.");
        }
        else
        {
            if (todays.All(m => m.Kind != StaffMark.Entree)) throw new DomainException("pointage", "La sortie ne peut être signée qu'après une entrée le même jour.");
            if (todays.Any(m => m.Kind == StaffMark.Sortie)) throw new ConflictException("La sortie est déjà signée aujourd'hui.");
        }

        if (locationMeasuredAt is { } measuredAt && todays.Any(m => m.LocationMeasuredAt is { } previous && previous >= measuredAt))
            throw new DomainException("localisation", "Une nouvelle mesure GPS est nécessaire pour signer.");
        var now = clock.UtcNow;
        var local = TimeOnly.FromDateTime(now.ToLocalTime());
        // Un retour en arrière de l'horloge ne peut pas faire valider une sortie antérieure à l'entrée.
        if (mark == StaffMark.Sortie && todays.Any(m => m.Kind == StaffMark.Entree && m.Time >= local))
            throw new DomainException("pointage", "L'heure de sortie doit être postérieure à l'heure d'entrée. Vérifiez l'horloge.");
        var signature = new StaffAttendanceMark
        {
            StaffMemberId = member.Id, Date = today, Kind = mark, Time = local,
            UtcOffsetMinutes = (int)TimeZoneInfo.Local.GetUtcOffset(now).TotalMinutes, AccountName = user.Name,
            IsLate = mark == StaffMark.Entree && StaffAttendanceRules.IsLate(local),
            LocationMeasuredAt = locationMeasuredAt,
        };
        db.StaffMarks.Add(signature);
        audit.Record(locationMeasuredAt.HasValue ? "pointage.signature-gps" : "pointage.signature", "Personnel", member.Id.ToString(),
            $"{(mark == StaffMark.Entree ? "Entrée" : "Sortie")} signée à {local:HH\\:mm\\:ss}{(signature.IsLate ? " (en retard)" : string.Empty)}.");
        await db.SaveChangesAsync(ct);
        return new StaffMarkDto(signature.Id, mark.ToString(), local.ToString("HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture), signature.IsLate);
    }

    /// <summary>Justifie une journée d'absence. Le motif est obligatoire et la date ne peut pas être future.</summary>
    public Task<StaffJustificationDto> JustifyAsync(Guid staffId, DateOnly date, string reason, CancellationToken ct = default) => gate.RunAsync(async () =>
    {
        var member = await db.Staff.AsNoTracking().FirstOrDefaultAsync(s => s.Id == staffId, ct) ?? throw new NotFoundException("Membre du personnel introuvable.");
        if (date >= clock.Today) throw new DomainException("pointage", "Attendez la clôture de la journée pour justifier une absence.");
        var motif = StaffAttendanceRules.Reason(reason);
        if (await db.StaffJustifications.AnyAsync(j => j.StaffMemberId == staffId && j.Date == date && j.CancelReason == null, ct))
            throw new ConflictException("Cette journée est déjà justifiée.");
        var day = (await DaysAsync(member.Id, date, date, ct))[0];
        if (day.Status != "Absent" && !day.Conversion)
            throw new DomainException("pointage", "Seule une absence constatée ou une conversion de retards peut être justifiée.");
        var justification = new StaffDayJustification { StaffMemberId = staffId, Date = date, Reason = motif, AccountName = user.Name };
        db.StaffJustifications.Add(justification);
        audit.Record("pointage.justification", "Personnel", staffId.ToString(), $"Journée du {date:dd/MM/yyyy} justifiée : {motif}");
        await db.SaveChangesAsync(ct);
        return new StaffJustificationDto(justification.Id, date, motif, justification.AccountName, null);
    }, ct);

    /// <summary>Historique des justificatifs, y compris ceux annulés, pour la gestion du personnel.</summary>
    public async Task<IReadOnlyList<StaffJustificationDto>> JustificationsAsync(Guid staffId, DateOnly from, DateOnly to, CancellationToken ct = default)
    {
        CheckRange(from, to);
        if (!await db.Staff.AnyAsync(s => s.Id == staffId, ct))
            throw new NotFoundException("Membre du personnel introuvable.");
        return await db.StaffJustifications.AsNoTracking()
            .Where(j => j.StaffMemberId == staffId && j.Date >= from && j.Date <= to)
            .OrderByDescending(j => j.Date).ThenBy(j => j.Id)
            .Select(j => new StaffJustificationDto(j.Id, j.Date, j.Reason, j.AccountName, j.CancelReason))
            .ToListAsync(ct);
    }

    /// <summary>Annule une justification. Le motif initial reste dans le registre, avec le motif d'annulation.</summary>
    public Task<StaffJustificationDto> CancelJustificationAsync(Guid id, string reason, CancellationToken ct = default) => gate.RunAsync(async () =>
    {
        var justification = await db.StaffJustifications.FirstOrDefaultAsync(j => j.Id == id, ct) ?? throw new NotFoundException("Justification introuvable.");
        if (!justification.IsActive) throw new ConflictException("Cette justification est déjà annulée.");
        justification.CancelReason = StaffAttendanceRules.Reason(reason);
        audit.Record("pointage.annulation", "Personnel", justification.StaffMemberId.ToString(), $"Justification du {justification.Date:dd/MM/yyyy} annulée : {justification.CancelReason}");
        await db.SaveChangesAsync(ct);
        return new StaffJustificationDto(justification.Id, justification.Date, justification.Reason, justification.AccountName, justification.CancelReason);
    }, ct);

    /// <summary>Journées d'un membre sur une période, avec leur statut et les conversions de retards.</summary>
    public async Task<IReadOnlyList<StaffDayDto>> DaysAsync(Guid staffId, DateOnly from, DateOnly to, CancellationToken ct = default)
    {
        CheckRange(from, to);
        var member = await db.Staff.AsNoTracking().FirstOrDefaultAsync(s => s.Id == staffId, ct) ?? throw new NotFoundException("Membre du personnel introuvable.");
        var (weekFrom, weekTo) = FullWeeks(from, to);
        var marks = await db.StaffMarks.AsNoTracking()
            .Where(m => m.StaffMemberId == staffId && m.Date >= weekFrom && m.Date <= weekTo).ToListAsync(ct);
        var justified = await JustifiedDatesAsync(staffId, weekFrom, weekTo, ct);
        return Build(member, marks, justified, from, to, clock.Today).Days;
    }

    /// <summary>Journée de tous les membres actifs à la date demandée.</summary>
    public async Task<IReadOnlyList<StaffTodayDto>> DayOfAllAsync(DateOnly date, CancellationToken ct = default)
    {
        var today = clock.Today;
        var facts = await ReadRegisterAsync(date, date, ct);
        return facts.Select(member => new StaffTodayDto(member.Member.Id,
            Build(member.Member, member.Marks, member.Justified, date, date, today).Days[0])).ToList();
    }

    /// <summary>Bilan de tous les membres actifs dans la période demandée.</summary>
    public async Task<IReadOnlyList<StaffBilanDto>> BilanAsync(DateOnly from, DateOnly to, CancellationToken ct = default)
    {
        CheckRange(from, to);
        var today = clock.Today;
        var facts = await ReadRegisterAsync(from, to, ct);
        return facts.Select(member => BuildBilan(member, from, to, today)).ToList();
    }

    /// <summary>Copie de consultation datée, sans coordonnées ni informations salariales.</summary>
    public async Task<StaffRegisterDto> SnapshotAsync(CancellationToken ct = default)
    {
        var stamp = clock.UtcNow;
        var today = clock.Today;
        var current = new DateOnly(today.Year, today.Month, 1);
        var previous = current.AddMonths(-1);
        var facts = await ReadRegisterAsync(previous, today, ct);
        return new StaffRegisterDto(today, stamp,
            facts.Select(fact => new StaffRegisterMemberDto(fact.Member.Id, fact.Member.FullName,
                fact.Member.Function, Build(fact.Member, fact.Marks, fact.Justified, today, today, today).Days[0])).ToList(),
            facts.Select(fact => BuildBilan(fact, current, today, today)).ToList(),
            facts.Select(fact => BuildBilan(fact, previous, current.AddDays(-1), today)).ToList());
    }

    /// <summary>Registre historique confirmé par le serveur, incluant les anciens travailleurs ayant une trace à cette date.</summary>
    public async Task<StaffHistoryDto> HistoryAsync(DateOnly date, CancellationToken ct = default)
    {
        if (!user.HasPermission(Permissions.StaffManage))
            throw new ForbiddenException("La consultation de l'historique est réservée au secrétariat autorisé.");
        if (date.Year < 1900 || date > clock.Today)
            throw new DomainException("pointage", "Choisissez une date passée ou la journée actuelle.");
        var school = await YearContext.SchoolAsync(db, ct);
        var facts = await ReadRegisterAsync(date, date, ct, includeHistorical: true);
        return new StaffHistoryDto(school.Id, date, clock.UtcNow, facts.Select(fact =>
            new StaffRegisterMemberDto(fact.Member.Id, fact.Member.FullName, fact.Member.Function,
                Build(fact.Member, fact.Marks, fact.Justified, date, date, clock.Today).Days[0])).ToList());
    }

    private sealed record RegisterFacts(StaffMember Member, IReadOnlyCollection<StaffAttendanceMark> Marks,
        ISet<DateOnly> Justified);

    private async Task<List<RegisterFacts>> ReadRegisterAsync(DateOnly from, DateOnly to, CancellationToken ct, bool includeHistorical = false)
    {
        var (weekFrom, weekTo) = FullWeeks(from, to);
        var members = await db.Staff.AsNoTracking().Where(s => s.IsActive || (includeHistorical &&
                (db.StaffMarks.Any(m => m.StaffMemberId == s.Id && m.Date >= from && m.Date <= to)
                    || db.StaffJustifications.Any(j => j.StaffMemberId == s.Id && j.Date >= from && j.Date <= to))))
            .OrderBy(s => s.LastName).ThenBy(s => s.MiddleName).ThenBy(s => s.FirstName).ThenBy(s => s.Id).ToListAsync(ct);
        if (members.Count == 0) return [];
        var ids = members.Select(m => m.Id).ToList();
        var marks = await db.StaffMarks.AsNoTracking()
            .Where(m => ids.Contains(m.StaffMemberId) && m.Date >= weekFrom && m.Date <= weekTo).ToListAsync(ct);
        var justifications = await db.StaffJustifications.AsNoTracking()
            .Where(j => ids.Contains(j.StaffMemberId) && j.Date >= weekFrom && j.Date <= weekTo && j.CancelReason == null)
            .Select(j => new { j.StaffMemberId, j.Date }).ToListAsync(ct);
        var byMember = marks.ToLookup(m => m.StaffMemberId);
        var justifiedByMember = justifications.ToLookup(j => j.StaffMemberId, j => j.Date);
        return members.Select(m => new RegisterFacts(m, byMember[m.Id].ToList(),
            justifiedByMember[m.Id].ToHashSet())).ToList();
    }

    private static StaffBilanDto BuildBilan(RegisterFacts facts, DateOnly from, DateOnly to, DateOnly today)
    {
        var result = Build(facts.Member, facts.Marks, facts.Justified, from, to, today);
        return new StaffBilanDto(facts.Member.Id, facts.Member.FullName, result.Present, result.Late,
            result.Absent, result.Justified, result.Conversions, result.Deductible);
    }

    private static (DateOnly Start, DateOnly End) FullWeeks(DateOnly from, DateOnly to) =>
        (StaffAttendanceRules.WeekStart(from), DateOnly.FromDayNumber(
            Math.Min(StaffAttendanceRules.WeekStart(to).DayNumber + 6, DateOnly.MaxValue.DayNumber)));

    private async Task<HashSet<DateOnly>> JustifiedDatesAsync(Guid staffId, DateOnly from, DateOnly to, CancellationToken ct) =>
        (await db.StaffJustifications.AsNoTracking()
            .Where(j => j.StaffMemberId == staffId && j.Date >= from && j.Date <= to && j.CancelReason == null).Select(j => j.Date).ToListAsync(ct)).ToHashSet();

    private static void CheckRange(DateOnly from, DateOnly to)
    {
        if (to < from) throw new DomainException("pointage", "La fin de la période doit suivre son début.");
        if (to.DayNumber - from.DayNumber >= MaxRangeDays) throw new DomainException("pointage", "Une période ne peut pas dépasser un an.");
    }

    /// <summary>Calcule les journées puis les conversions, et en déduit le bilan. Une date n'est déduite qu'une fois.</summary>
    private static Built Build(StaffMember member, IReadOnlyCollection<StaffAttendanceMark> marks, ISet<DateOnly> justified, DateOnly from, DateOnly to, DateOnly today)
    {
        var byDate = marks.GroupBy(m => m.Date).ToDictionary(g => g.Key, g => g.ToList());
        var statuses = new List<(DateOnly Date, StaffDayStatus Status, StaffAttendanceMark? Entry, StaffAttendanceMark? Exit, bool Justified)>();
        var (weekFrom, weekTo) = FullWeeks(from, to);
        for (var number = weekFrom.DayNumber; number <= weekTo.DayNumber; number++)
        {
            var day = DateOnly.FromDayNumber(number);
            byDate.TryGetValue(day, out var signed);
            var entry = signed?.FirstOrDefault(m => m.Kind == StaffMark.Entree);
            var exit = signed?.FirstOrDefault(m => m.Kind == StaffMark.Sortie);
            var applicable = StaffAttendanceRules.IsWorkingDay(day) && StaffAttendanceRules.InActivity(member, day);
            var isJustified = justified.Contains(day);
            var status = StaffAttendanceRules.DayStatus(day, today, applicable, entry is not null, exit is not null, entry?.IsLate == true, isJustified);
            statuses.Add((day, status, entry, exit, isJustified));
        }

        // Seuls les retards de journées closes entrent dans la conversion.
        var closedLates = statuses.Where(s => s.Status == StaffDayStatus.PresentEnRetard && s.Date < today).Select(s => s.Date);
        var conversions = StaffAttendanceRules.Conversions(closedLates)
            .Where(c => c.Date >= from && c.Date <= to).ToList();
        statuses.RemoveAll(s => s.Date < from || s.Date > to);
        var conversionDates = conversions.Select(c => c.Date).ToHashSet();
        var unjustifiedConversions = conversions.Where(c => !justified.Contains(c.Date)).Select(c => c.Date);
        var deductible = statuses.Where(s => s.Status == StaffDayStatus.Absent).Select(s => s.Date).Concat(unjustifiedConversions).Distinct().Count();

        var days = statuses.Select(s => new StaffDayDto(
            s.Date, Label(s.Status), s.Entry?.Time.ToString("HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture),
            s.Exit?.Time.ToString("HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture), s.Entry?.IsLate == true, s.Justified,
            conversionDates.Contains(s.Date), conversionDates.Contains(s.Date) && s.Justified,
            MarkSource(s.Entry), MarkSource(s.Exit))).ToList();
        return new Built(
            days,
            statuses.Count(s => s.Status is StaffDayStatus.Present),
            statuses.Count(s => s.Status is StaffDayStatus.PresentEnRetard),
            statuses.Count(s => s.Status is StaffDayStatus.Absent),
            statuses.Count(s => s.Status is StaffDayStatus.Justifiee),
            conversions.Count,
            deductible);
    }

    private static string? MarkSource(StaffAttendanceMark? mark) => mark is null ? null
        : mark.LocationMeasuredAt.HasValue ? "GPS" : "Manuel";

    private static string Label(StaffDayStatus status) => status switch
    {
        StaffDayStatus.EnAttente => "En attente",
        StaffDayStatus.Present => "Présent",
        StaffDayStatus.PresentEnRetard => "Présent en retard",
        StaffDayStatus.Absent => "Absent",
        StaffDayStatus.Justifiee => "Absence justifiée",
        _ => "—",
    };

    private sealed record Built(IReadOnlyList<StaffDayDto> Days, int Present, int Late, int Absent, int Justified, int Conversions, int Deductible);
}
