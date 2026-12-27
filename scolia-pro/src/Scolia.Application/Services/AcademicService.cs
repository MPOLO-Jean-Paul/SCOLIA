using Microsoft.EntityFrameworkCore;
using Scolia.Application.Abstractions;
using Scolia.Application.Common;
using Scolia.Application.Dtos;
using Scolia.Domain.Academics;
using Scolia.Domain.Discipline;
using Scolia.Domain.Common;
using Scolia.Domain.Students;
using Scolia.Domain.School;

namespace Scolia.Application.Services;

/// <summary>Cours, évaluations, notes, résultats, présences et discipline.</summary>
public sealed class AcademicService(IAppDbContext db, IWriteGate gate, IAuditLog audit, IClock clock, ICurrentUser user, IDocumentService documents)
{
    private static readonly (AssessmentKind, string)[] KindLabels = [(AssessmentKind.TravauxPratiques, "TP"), (AssessmentKind.TravauxPratiques, "Travaux pratiques")];
    private static readonly (AttendanceStatus, string)[] AttendanceLabels =
        [(AttendanceStatus.Present, "Présent"), (AttendanceStatus.AbsenceJustifiee, "Justifié"), (AttendanceStatus.AbsenceJustifiee, "Absence justifiée")];
    private static readonly (IncidentSeverity, string)[] SeverityLabels = [(IncidentSeverity.Mineur, "Mineure"), (IncidentSeverity.Moyen, "Moyenne")];

    // ---------- Évaluations et notes ----------
    public async Task<IReadOnlyList<AssessmentDto>> AssessmentsAsync(Guid courseId, CancellationToken ct = default)
    {
        var list = await db.Assessments.AsNoTracking().Where(a => a.CourseId == courseId).OrderBy(a => a.Term).ThenBy(a => a.Date).ToListAsync(ct);
        var ids = list.Select(a => a.Id).ToList();
        var counts = await db.Grades.AsNoTracking().Where(g => ids.Contains(g.AssessmentId) && g.Score != null).GroupBy(g => g.AssessmentId)
            .Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.Count, ct);
        return list.Select(a => ToDto(a, counts.GetValueOrDefault(a.Id))).ToList();
    }

    private static AssessmentDto ToDto(Assessment a, int graded) => new(a.Id, a.CourseId, a.Title, a.Kind.ToString(), a.Term, a.Date, a.MaxScore, a.Weight, graded);

    public Task<AssessmentDto> UpsertAssessmentAsync(Guid? id, AssessmentUpsert input, CancellationToken ct = default) => gate.RunAsync(async () =>
    {
        new ValidationBuilder()
            .Require(!string.IsNullOrWhiteSpace(input.Title) && input.Title.Length <= 120, "title", "Intitulé obligatoire.")
            .Require(input.MaxScore is > 0 and <= 1000, "maxScore", "Note maximale invalide.")
            .Require(input.Weight is > 0 and <= 100, "weight", "Poids invalide.")
            .Require(input.Term is >= 1 and <= 4, "term", "Période (semestre ou trimestre) de 1 à 4.")
            .ThrowIfInvalid();
        if (!await db.Courses.AnyAsync(c => c.Id == input.CourseId, ct)) throw new NotFoundException("Cours introuvable.");
        var assessment = id is null ? new Assessment() : await db.Assessments.FirstOrDefaultAsync(a => a.Id == id, ct) ?? throw new NotFoundException("Évaluation introuvable.");
        if (id is not null && input.MaxScore < assessment.MaxScore && await db.Grades.AnyAsync(g => g.AssessmentId == assessment.Id && g.Score > input.MaxScore, ct))
            throw new DomainException("maxScore", "Des notes dépassent la nouvelle note maximale.");
        assessment.CourseId = input.CourseId; assessment.Title = input.Title.Trim(); assessment.Kind = EnumText.Parse(input.Kind, "kind", KindLabels);
        assessment.Term = input.Term; assessment.Date = input.Date; assessment.MaxScore = input.MaxScore; assessment.Weight = input.Weight;
        if (id is null) db.Assessments.Add(assessment);
        audit.Record(id is null ? "evaluation.creee" : "evaluation.modifiee", "Evaluation", assessment.Id.ToString(), $"Évaluation « {assessment.Title} ».");
        await db.SaveChangesAsync(ct);
        return ToDto(assessment, 0);
    }, ct);

    public async Task<GradeSheetDto> GradeSheetAsync(Guid assessmentId, CancellationToken ct = default)
    {
        var a = await db.Assessments.AsNoTracking().FirstOrDefaultAsync(x => x.Id == assessmentId, ct) ?? throw new NotFoundException("Évaluation introuvable.");
        var course = await db.Courses.AsNoTracking().FirstAsync(c => c.Id == a.CourseId, ct);
        var students = await StudentsWithCodesAsync(course.PromotionId, ct);
        var grades = await db.Grades.AsNoTracking().Where(g => g.AssessmentId == assessmentId).ToDictionaryAsync(g => g.EnrollmentId, ct);
        var rows = students.Select(s => new GradeRow(s.EnrollmentId, s.Matricule, s.FullName, grades.GetValueOrDefault(s.EnrollmentId)?.Score, grades.GetValueOrDefault(s.EnrollmentId)?.Comment)).ToList();
        return new GradeSheetDto(ToDto(a, rows.Count(r => r.Score != null)), rows);
    }

    public Task<int> SaveGradesAsync(Guid assessmentId, IReadOnlyList<GradeInput> input, CancellationToken ct = default) => gate.RunAsync(async () =>
    {
        var a = await db.Assessments.AsNoTracking().FirstOrDefaultAsync(x => x.Id == assessmentId, ct) ?? throw new NotFoundException("Évaluation introuvable.");
        var course = await db.Courses.AsNoTracking().FirstAsync(c => c.Id == a.CourseId, ct);
        var allowed = (await StudentsOfAsync(course.PromotionId, ct)).Select(s => s.EnrollmentId).ToHashSet();
        var existing = await db.Grades.Where(g => g.AssessmentId == assessmentId).ToDictionaryAsync(g => g.EnrollmentId, ct);
        var v = new ValidationBuilder();
        foreach (var g in input)
        {
            v.Require(allowed.Contains(g.EnrollmentId), "grades", "Un apprenant n'appartient pas à cette promotion.");
            v.Require(g.Score is null || (g.Score >= 0 && g.Score <= a.MaxScore), "grades", $"Les notes doivent être comprises entre 0 et {a.MaxScore}.");
        }
        v.ThrowIfInvalid();
        var changed = 0;
        foreach (var g in input)
        {
            if (existing.TryGetValue(g.EnrollmentId, out var grade))
            {
                if (grade.Score == g.Score && grade.Comment == g.Comment) continue;
                grade.Score = g.Score; grade.Comment = g.Comment;
            }
            else
            {
                if (g.Score is null && string.IsNullOrWhiteSpace(g.Comment)) continue;
                db.Grades.Add(new Grade { AssessmentId = assessmentId, EnrollmentId = g.EnrollmentId, Score = g.Score, Comment = g.Comment });
            }
            changed++;
        }
        audit.Record("notes.saisies", "Evaluation", assessmentId.ToString(), $"{changed} note(s) enregistrée(s) pour « {a.Title} » ({course.Number}).");
        await db.SaveChangesAsync(ct);
        return changed;
    }, ct);

    private sealed record EnrolledStudent(Guid EnrollmentId, string Matricule, string FullName, DateOnly EnrolledOn);

    /// <summary>Apprenants de la promotion présentés par leur code anonyme (notes, résultats, bulletins, présences).</summary>
    private async Task<List<EnrolledStudent>> StudentsWithCodesAsync(Guid promotionId, CancellationToken ct)
    {
        var students = await StudentsOfAsync(promotionId, ct);
        var codes = await AnonymousDisplay.CodesAsync(db, students.Select(s => s.EnrollmentId), ct);
        return students.Select(s => s with { Matricule = AnonymousDisplay.Of(codes, s.EnrollmentId) }).ToList();
    }

    private async Task<List<EnrolledStudent>> StudentsOfAsync(Guid promotionId, CancellationToken ct) =>
        (await (from e in db.Enrollments.AsNoTracking()
                join s in db.Students.AsNoTracking() on e.StudentId equals s.Id
                where e.PromotionId == promotionId && (e.Status == EnrollmentStatus.Actif || e.Status == EnrollmentStatus.Suspendu)
                orderby s.LastName, s.MiddleName, s.FirstName
                select new { e.Id, s.Matricule, s.LastName, s.MiddleName, s.FirstName, e.EnrolledOn }).ToListAsync(ct))
        .Select(x => new EnrolledStudent(x.Id, x.Matricule, $"{x.LastName} {x.MiddleName} {x.FirstName}", x.EnrolledOn)).ToList();

    /// <summary>Grille de résultats : moyenne par cours, moyenne générale, rang et décision.</summary>
    public async Task<ResultsDto> ResultsAsync(Guid promotionId, int? term, CancellationToken ct = default)
    {
        var promotion = await db.Promotions.AsNoTracking().FirstOrDefaultAsync(p => p.Id == promotionId, ct) ?? throw new NotFoundException("Promotion introuvable.");
        var courses = await db.Courses.AsNoTracking().Where(c => c.PromotionId == promotionId && c.IsActive).OrderBy(c => c.Number).ToListAsync(ct);
        var courseIds = courses.Select(c => c.Id).ToList();
        var assessments = await db.Assessments.AsNoTracking().Where(a => courseIds.Contains(a.CourseId) && (term == null || a.Term == term)).ToListAsync(ct);
        var assessmentIds = assessments.Select(a => a.Id).ToList();
        var grades = await db.Grades.AsNoTracking().Where(g => assessmentIds.Contains(g.AssessmentId)).ToListAsync(ct);
        var students = await StudentsWithCodesAsync(promotionId, ct);
        var gradeMap = grades.ToDictionary(g => (g.AssessmentId, g.EnrollmentId));
        var rows = students.Select(s =>
        {
            var averages = courses.Select(c => GradeCalculator.CourseAverage(assessments.Where(a => a.CourseId == c.Id)
                .Select(a => new GradeCalculator.ScoredAssessment(gradeMap.GetValueOrDefault((a.Id, s.EnrollmentId))?.Score, a.MaxScore, a.Weight)))).ToList();
            var general = GradeCalculator.GeneralAverage(averages.Select((avg, i) => (avg, courses[i].Coefficient)));
            return new ResultRow(s.EnrollmentId, s.Matricule, s.FullName, averages, general, null, GradeCalculator.Decision(general));
        }).ToList();
        var ranked = rows.Where(r => r.Average != null).OrderByDescending(r => r.Average).ToList();
        var ranks = new Dictionary<Guid, int>();
        for (var i = 0; i < ranked.Count; i++)
            ranks[ranked[i].EnrollmentId] = i > 0 && ranked[i].Average == ranked[i - 1].Average ? ranks[ranked[i - 1].EnrollmentId] : i + 1;
        rows = rows.Select(r => r with { Rank = ranks.TryGetValue(r.EnrollmentId, out var rank) ? rank : null })
            .OrderBy(r => r.Rank ?? int.MaxValue).ThenBy(r => r.FullName).ToList();
        var withAverage = rows.Where(r => r.Average != null).ToList();
        return new ResultsDto($"{promotion.Code} — {promotion.Name}", term, courses.Select(c => c.Name).ToList(), courses.Select(c => c.Coefficient).ToList(), rows,
            withAverage.Count == 0 ? null : decimal.Round(withAverage.Average(r => r.Average!.Value), 2), withAverage.Count(r => r.Average >= 10));
    }

    public async Task<byte[]> ReportCardPdfAsync(Guid promotionId, Guid enrollmentId, int? term, CancellationToken ct = default)
    {
        var sourceSchool = await YearContext.SchoolAsync(db, ct);
        if (InstitutionProfiles.Canonicalize(sourceSchool.InstitutionType) != InstitutionProfiles.ItmIm)
            throw new DomainException("bulletin",
                "Le bulletin ITM ne s'applique pas à cet établissement. Utilisez les aperçus pédagogiques propres aux cycles ; les documents officiels exigent une validation réglementaire.");
        var results = await ResultsAsync(promotionId, term, ct);
        var row = results.Rows.FirstOrDefault(r => r.EnrollmentId == enrollmentId) ?? throw new NotFoundException("Apprenant absent de cette promotion.");
        var school = await YearContext.SchoolAsync(db, ct);
        var promotion = await db.Promotions.AsNoTracking().Include(p => p.Section).FirstAsync(p => p.Id == promotionId, ct);
        var year = await db.AcademicYears.AsNoTracking().FirstAsync(y => y.Id == promotion.AcademicYearId, ct);
        var lines = results.Courses.Select((c, i) => (c, results.Coefficients[i], row.CourseAverages[i], 20m)).ToList();
        var student = user.HasPermission(Scolia.Domain.Security.Permissions.StudentsRead)
            ? (await db.Enrollments.AsNoTracking().Include(e => e.Student).FirstAsync(e => e.Id == enrollmentId, ct)).Student
            : null;
        return documents.ReportCard(new ReportCardDocument(PaymentService.Header(school), row.FullName, AnonymousDisplay.Printed(row.Matricule), results.Promotion + (term is null ? "" : $" · Période {term}"),
            year.Label, lines, row.Average, row.Rank, results.Rows.Count, row.Decision,
            BulletinIdentification.From(school, student, row.FullName, AnonymousDisplay.Printed(row.Matricule),
                results.Promotion, year.Label, term is null ? null : $"Période {term}", provisional: true, section: promotion.Section?.Name)));
    }

    // ---------- Présences ----------
    public async Task<AttendanceSheetDto> AttendanceSheetAsync(Guid promotionId, DateOnly date, CancellationToken ct = default)
    {
        var students = (await StudentsWithCodesAsync(promotionId, ct)).Where(s => s.EnrolledOn <= date).ToList();
        var ids = students.Select(s => s.EnrollmentId).ToList();
        var records = await db.Attendance.AsNoTracking().Where(a => a.Date == date && ids.Contains(a.EnrollmentId)).ToDictionaryAsync(a => a.EnrollmentId, ct);
        var day = await db.CourseDays.AsNoTracking().SingleOrDefaultAsync(c => c.PromotionId == promotionId && c.Date == date, ct);
        var confirmed = day != null && (!day.TeacherRegister || day.FinalizedAtUtc != null);
        var decisions = await DecisionsByEnrollmentAsync(ids, ct);
        var today = DateOnly.FromDateTime(clock.UtcNow.AddHours(2));
        var rows = students.Select(s =>
        {
            var record = records.GetValueOrDefault(s.EnrollmentId);
            var excluded = AttendanceRules.IsExcluded(DecisionsOf(decisions, s.EnrollmentId), date);
            var unsigned = day?.TeacherRegister != true && AttendanceRules.IsUnsignedAbsence(date, today, confirmed, s.EnrolledOn, excluded, record is not null);
            var status = record is not null ? Labels.Of(record.Status) : excluded ? "Exclu (discipline)" : unsigned ? "Absence non signée" : null;
            return new AttendanceRow(s.EnrollmentId, s.Matricule, s.FullName, status, record?.Note);
        }).ToList();
        return new AttendanceSheetDto(promotionId, date, rows, confirmed, day?.TeacherRegister ?? false, day?.FinalizedAtUtc != null, day?.Id, day?.AttendanceRevision ?? 0);
    }

    /// <summary>Enregistre l'appel d'un jour. Le jour devient un jour de cours confirmé ; une exclusion disciplinaire bloque la présence.</summary>
    public Task<int> SaveAttendanceAsync(Guid promotionId, DateOnly date, IReadOnlyList<AttendanceInput> input, Guid? dayId = null, long? revision = null, CancellationToken ct = default) => gate.RunAsync(async () =>
    {
        if (date > DateOnly.FromDateTime(clock.UtcNow.AddHours(2))) throw new DomainException("date", "Impossible de saisir l'appel d'une date future.");
        var year = await AttendanceYearAsync(promotionId, ct);
        if (date < year.StartDate || date > year.EndDate)
            throw new DomainException("date", "La date doit appartenir à l’année scolaire de cette promotion.");
        if (input.Count == 0 || input.Select(i => i.EnrollmentId).Distinct().Count() != input.Count)
            throw new DomainException("attendance", "L’appel doit contenir au moins un apprenant et aucune ligne en double.");
        var students = (await StudentsOfAsync(promotionId, ct)).ToDictionary(s => s.EnrollmentId);
        // Valider les identités et la date avant toute écriture, y compris la confirmation du jour.
        foreach (var i in input)
        {
            if (!students.TryGetValue(i.EnrollmentId, out var student))
                throw new DomainException("attendance", "Un apprenant n'appartient pas à cette promotion.");
            if (date < student.EnrolledOn)
                throw new DomainException("attendance", "Un apprenant ne peut pas être pointé avant son inscription.");
        }
        var ids = input.Select(i => i.EnrollmentId).ToList();
        var existing = await db.Attendance.Where(a => a.Date == date && ids.Contains(a.EnrollmentId)).ToDictionaryAsync(a => a.EnrollmentId, ct);
        var decisions = await DecisionsByEnrollmentAsync(ids, ct);
        var day = await db.CourseDays.SingleOrDefaultAsync(c => c.PromotionId == promotionId && c.Date == date, ct);
        if (day?.TeacherRegister == true && (day.Id != dayId || day.AttendanceRevision != revision))
            throw new ConflictException("Appel enseignant modifié sur un autre poste. Actualisez avant de corriger.");
        if (day is null)
        {
            day = new CourseDay { PromotionId = promotionId, AcademicYearId = year.Id, Date = date };
            db.CourseDays.Add(day);
        }
        day.AttendanceRevision++;
        foreach (var i in input)
        {
            var status = EnumText.Parse(i.Status, "attendance", AttendanceLabels);
            var excluded = AttendanceRules.IsExcluded(DecisionsOf(decisions, i.EnrollmentId), date);
            if (status is AttendanceStatus.Present or AttendanceStatus.Retard) AttendanceRules.EnsureCanBePresent(excluded, date);
            var note = status == AttendanceStatus.AbsenceJustifiee ? AttendanceRules.Justification(i.Note) : i.Note;
            var prior = existing.GetValueOrDefault(i.EnrollmentId);
            if (day.TeacherRegister)
                audit.Record("presences.apprenants.correction", "Presence", day.Id.ToString(), "Correction administrative de l'appel.",
                    new { EnrollmentId = i.EnrollmentId, Ancien = prior?.Status.ToString() ?? "NonPointe", Nouveau = status.ToString(), day.AttendanceRevision });
            if (prior != null) { prior.Status = status; prior.Note = note; }
            else db.Attendance.Add(new AttendanceRecord { EnrollmentId = i.EnrollmentId, Date = date, Status = status, Note = note });
        }
        audit.Record("presences.saisies", "Presence", promotionId.ToString(), $"Appel du {date:dd/MM/yyyy} : {input.Count} apprenant(s).");
        await db.SaveChangesAsync(ct);
        return input.Count;
    }, ct);

    private async Task<AcademicYear> AttendanceYearAsync(Guid promotionId, CancellationToken ct)
    {
        var year = await YearContext.CurrentAsync(db, ct);
        if (!await db.Promotions.AnyAsync(p => p.Id == promotionId && p.AcademicYearId == year.Id, ct))
            throw new NotFoundException("Promotion introuvable dans l’année scolaire courante.");
        return year;
    }

    /// <summary>Jours de cours confirmés d'une promotion sur une période.</summary>
    public async Task<IReadOnlyList<DateOnly>> CourseDaysAsync(Guid promotionId, DateOnly from, DateOnly to, CancellationToken ct = default) =>
        await db.CourseDays.AsNoTracking().Where(c => c.PromotionId == promotionId && c.Date >= from && c.Date <= to && (!c.TeacherRegister || c.FinalizedAtUtc != null)).OrderBy(c => c.Date).Select(c => c.Date).ToListAsync(ct);

    /// <summary>Confirme des jours de cours. Seul un jour confirmé et passé, sans appel, produit une absence non signée.</summary>
    public Task<int> ConfirmCourseDaysAsync(Guid promotionId, IReadOnlyList<DateOnly> dates, CancellationToken ct = default) => gate.RunAsync(async () =>
    {
        var year = await AttendanceYearAsync(promotionId, ct);
        var wanted = dates.Distinct().ToList();
        if (wanted.Any(date => date < year.StartDate || date > year.EndDate))
            throw new DomainException("date", "Les jours de cours doivent appartenir à l’année scolaire de cette promotion.");
        var existingDays = await db.CourseDays.Where(c => c.PromotionId == promotionId && wanted.Contains(c.Date)).ToListAsync(ct);
        var already = existingDays.Select(c => c.Date).ToList();
        var added = 0;
        foreach (var day in existingDays.Where(c => c.TeacherRegister && c.FinalizedAtUtc == null))
        {
            var ids = await db.Enrollments.AsNoTracking().Where(e => e.PromotionId == promotionId && e.AcademicYearId == year.Id &&
                e.EnrolledOn <= day.Date && (e.Status == EnrollmentStatus.Actif || e.Status == EnrollmentStatus.Suspendu ||
                    (e.ExitDate != null && e.ExitDate > day.Date))).Select(e => e.Id).ToListAsync(ct);
            var decisions = await DecisionsByEnrollmentAsync(ids, ct);
            var marked = (await db.Attendance.AsNoTracking().Where(r => r.Date == day.Date && ids.Contains(r.EnrollmentId)).Select(r => r.EnrollmentId).ToListAsync(ct)).ToHashSet();
            if (ids.Count == 0 || ids.Any(id => !marked.Contains(id) && !AttendanceRules.IsExcluded(DecisionsOf(decisions, id), day.Date)))
                throw new DomainException("presence", "Il reste des apprenants non pointés dans le registre enseignant. Complétez l'appel.");
            day.FinalizedAtUtc = clock.UtcNow; day.FinalizedByUserId = user.Id; day.AttendanceRevision++;
            audit.Record("presences.apprenants.valide", "Presence", day.Id.ToString(), "Appel quotidien validé par le secrétariat.");
            added++;
        }
        foreach (var date in wanted.Where(d => !already.Contains(d)))
        {
            db.CourseDays.Add(new CourseDay { PromotionId = promotionId, AcademicYearId = year.Id, Date = date });
            added++;
        }
        audit.Record("presences.jours", "Presence", promotionId.ToString(), $"{added} jour(s) de cours confirmé(s).");
        await db.SaveChangesAsync(ct);
        return added;
    }, ct);

    /// <summary>Retire la confirmation d'un jour de cours. Un jour qui contient déjà un appel reste confirmé.</summary>
    public Task<int> ReleaseCourseDaysAsync(Guid promotionId, IReadOnlyList<DateOnly> dates, CancellationToken ct = default) => gate.RunAsync(async () =>
    {
        await AttendanceYearAsync(promotionId, ct);
        var wanted = dates.Distinct().ToList();
        var days = await db.CourseDays.Where(c => c.PromotionId == promotionId && wanted.Contains(c.Date)).ToListAsync(ct);
        if (days.Any(d => d.TeacherRegister)) throw new ConflictException("Un registre enseignant existe : la journée ne peut pas être retirée.");
        var dayDates = days.Select(d => d.Date).ToList();
        var enrollmentIds = db.Enrollments.AsNoTracking().Where(e => e.PromotionId == promotionId).Select(e => e.Id);
        if (await db.Attendance.AnyAsync(a => dayDates.Contains(a.Date) && enrollmentIds.Contains(a.EnrollmentId), ct))
            throw new ConflictException("Un des jours contient déjà un appel : il reste confirmé.");
        db.CourseDays.RemoveRange(days);
        audit.Record("presences.jours.retrait", "Presence", promotionId.ToString(), $"{days.Count} jour(s) de cours retiré(s).");
        await db.SaveChangesAsync(ct);
        return days.Count;
    }, ct);

    public async Task<IReadOnlyList<AttendanceSummary>> AttendanceSummaryAsync(Guid promotionId, DateOnly from, DateOnly to, CancellationToken ct = default)
    {
        var students = await StudentsWithCodesAsync(promotionId, ct);
        var timeline = await TimelineAsync(promotionId, students, from, to, ct);
        return students.Select(s =>
        {
            var days = timeline[s.EnrollmentId];
            var present = days.Count(d => d.Kind == "Present");
            var late = days.Count(d => d.Kind == "Retard");
            var absent = days.Count(d => d.Kind is "Absent" or "NonSigne");
            var justified = days.Count(d => d.Kind == "Justifiee");
            var counted = present + late + absent + justified;
            var rate = counted == 0 ? 100m : decimal.Round((present + late) * 100m / counted, 1);
            return new AttendanceSummary(s.EnrollmentId, s.Matricule, s.FullName, present, absent, late, justified, rate);
        }).OrderBy(s => s.Rate).ThenBy(s => s.FullName).ToList();
    }

    /// <summary>Apprenants à traiter : absences non justifiées atteignant le seuil, ou jours consécutifs absents.</summary>
    public async Task<IReadOnlyList<AttendanceAlertDto>> AttendanceAlertsAsync(Guid promotionId, DateOnly from, DateOnly to, CancellationToken ct = default)
    {
        var students = await StudentsWithCodesAsync(promotionId, ct);
        var timeline = await TimelineAsync(promotionId, students, from, to, ct);
        var today = DateOnly.FromDateTime(clock.UtcNow.AddHours(2));
        var alerts = new List<AttendanceAlertDto>();
        foreach (var s in students)
        {
            var closed = timeline[s.EnrollmentId].Where(d => d.Day < today).Select(d => (d.Day, d.Kind is "Absent" or "NonSigne")).ToList();
            var unjustified = closed.Count(d => d.Item2);
            var longest = AttendanceRules.LongestUnjustifiedRun(closed);
            if (AttendanceRules.NeedsAlert(unjustified, longest))
                alerts.Add(new AttendanceAlertDto(s.EnrollmentId, s.Matricule, s.FullName, unjustified, longest));
        }
        return alerts;
    }

    private sealed record DayKind(DateOnly Day, string Kind);

    /// <summary>
    /// Statut de chaque jour d'un apprenant : appel saisi, absence non signée sur un jour de cours confirmé,
    /// ou exclusion disciplinaire. Un jour sans appel ni jour de cours confirmé ne produit rien.
    /// </summary>
    private async Task<Dictionary<Guid, List<DayKind>>> TimelineAsync(Guid promotionId, List<EnrolledStudent> students, DateOnly from, DateOnly to, CancellationToken ct)
    {
        var ids = students.Select(s => s.EnrollmentId).ToList();
        var records = await db.Attendance.AsNoTracking().Where(a => ids.Contains(a.EnrollmentId) && a.Date >= from && a.Date <= to).ToListAsync(ct);
        var dayRows = await db.CourseDays.AsNoTracking().Where(c => c.PromotionId == promotionId && c.Date >= from && c.Date <= to).ToListAsync(ct);
        var courseDays = dayRows.Select(d => d.Date).ToList();
        var explicitOnly = dayRows.Where(d => d.TeacherRegister).Select(d => d.Date).ToHashSet();
        var unfinalized = dayRows.Where(d => d.TeacherRegister && d.FinalizedAtUtc == null).Select(d => d.Date).ToHashSet();
        var decisions = await DecisionsByEnrollmentAsync(ids, ct);
        var today = DateOnly.FromDateTime(clock.UtcNow.AddHours(2));
        var result = new Dictionary<Guid, List<DayKind>>();
        foreach (var s in students)
        {
            var mine = records.Where(r => r.EnrollmentId == s.EnrollmentId).ToDictionary(r => r.Date);
            var rules = DecisionsOf(decisions, s.EnrollmentId);
            var list = new List<DayKind>();
            foreach (var day in courseDays.Concat(mine.Keys).Distinct())
            {
                // Les brouillons restent visibles à l'appel, mais ne sont pas des statistiques officielles.
                if (unfinalized.Contains(day)) continue;
                if (mine.TryGetValue(day, out var record))
                {
                    list.Add(new DayKind(day, record.Status switch
                    {
                        AttendanceStatus.Present => "Present",
                        AttendanceStatus.Retard => "Retard",
                        AttendanceStatus.Absent => "Absent",
                        _ => "Justifiee",
                    }));
                }
                else if (AttendanceRules.IsExcluded(rules, day)) list.Add(new DayKind(day, "Exclu"));
                else if (!explicitOnly.Contains(day) && AttendanceRules.IsUnsignedAbsence(day, today, true, s.EnrolledOn, false, false)) list.Add(new DayKind(day, "NonSigne"));
            }
            result[s.EnrollmentId] = list;
        }
        return result;
    }

    private async Task<Dictionary<Guid, List<DisciplineDecision>>> DecisionsByEnrollmentAsync(IReadOnlyCollection<Guid> ids, CancellationToken ct) =>
        (await db.DisciplineDecisions.AsNoTracking().Where(d => ids.Contains(d.EnrollmentId) && d.State == DecisionState.Validee).ToListAsync(ct))
        .GroupBy(d => d.EnrollmentId).ToDictionary(g => g.Key, g => g.ToList());

    private static List<DisciplineDecision> DecisionsOf(Dictionary<Guid, List<DisciplineDecision>> decisions, Guid enrollmentId) =>
        decisions.TryGetValue(enrollmentId, out var list) ? list : new List<DisciplineDecision>();

    // ---------- Discipline ----------
    public async Task<IReadOnlyList<IncidentDto>> IncidentsAsync(Guid? promotionId, CancellationToken ct = default)
    {
        var year = await YearContext.CurrentAsync(db, ct);
        var q = from i in db.Incidents.AsNoTracking()
                join e in db.Enrollments.AsNoTracking() on i.EnrollmentId equals e.Id
                join s in db.Students.AsNoTracking() on e.StudentId equals s.Id
                join p in db.Promotions.AsNoTracking() on e.PromotionId equals p.Id
                where e.AcademicYearId == year.Id && (promotionId == null || e.PromotionId == promotionId)
                orderby i.Date descending
                select new IncidentDto(i.Id, e.Id, s.Matricule, s.LastName + " " + s.MiddleName + " " + s.FirstName, p.Code, i.Date, i.Category, i.Description, i.Sanction,
                    i.Severity.ToString(), i.RecordedByName);
        var incidents = await q.Take(500).ToListAsync(ct);
        var codes = await AnonymousDisplay.CodesAsync(db, incidents.Select(x => x.EnrollmentId), ct);
        return incidents.Select(x => x with { Matricule = AnonymousDisplay.Of(codes, x.EnrollmentId) }).ToList();
    }

    public Task<IncidentDto> CreateIncidentAsync(IncidentCreate input, CancellationToken ct = default) => gate.RunAsync(async () =>
    {
        new ValidationBuilder()
            .Require(!string.IsNullOrWhiteSpace(input.Category) && input.Category.Length <= 80, "category", "Catégorie obligatoire.")
            .Require(!string.IsNullOrWhiteSpace(input.Description) && input.Description.Length <= 2000, "description", "Description obligatoire.")
            .ThrowIfInvalid();
        var enrollment = await db.Enrollments.Include(e => e.Student).FirstOrDefaultAsync(e => e.Id == input.EnrollmentId, ct) ?? throw new NotFoundException("Inscription introuvable.");
        var incident = new DisciplineIncident
        {
            EnrollmentId = enrollment.Id, Date = input.Date ?? clock.Today, Category = input.Category.Trim(), Description = input.Description.Trim(),
            Sanction = string.IsNullOrWhiteSpace(input.Sanction) ? null : input.Sanction.Trim(), Severity = EnumText.Parse(input.Severity, "severity", SeverityLabels),
            RecordedByName = user.Name,
        };
        db.Incidents.Add(incident);
        audit.Record("discipline.incident", "Incident", incident.Id.ToString(), $"Incident « {incident.Category} » pour {enrollment.Student!.Matricule}.");
        await db.SaveChangesAsync(ct);
        return (await IncidentsAsync(null, ct)).First(i => i.Id == incident.Id);
    }, ct);
}
