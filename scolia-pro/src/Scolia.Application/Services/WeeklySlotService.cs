using Microsoft.EntityFrameworkCore;
using Scolia.Application.Abstractions;
using Scolia.Application.Common;
using Scolia.Application.Dtos;
using Scolia.Domain.Academics;
using Scolia.Domain.Common;
using Scolia.Domain.School;
using Scolia.Domain.Security;
using Scolia.Domain.Staff;
using Scolia.Domain.Deliberation;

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
        var todayWeek = TimetableRules.Monday(clock.Today);
        var query = LiveSlots(year.Id).Where(x => x.Slot.WeekStart == null || x.Slot.WeekStart == todayWeek);
        if (!await CanReadAllAsync(ct))
        {
            if (!await EffectivePermissions.AllowsAsync(db, user, Permissions.MarksEncode, ct)) throw new ForbiddenException("Accès à l'emploi du temps refusé.");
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

    public Task<bool> CancelAsync(Guid id, WeeklySlotCancel input, CancellationToken ct = default) =>
        CancelCoreAsync(id, input, datedOnly:false, ct);

    public Task<bool> CancelWeekAsync(Guid id, WeeklySlotCancel input, CancellationToken ct = default) =>
        CancelCoreAsync(id, input, datedOnly:true, ct);

    private Task<bool> CancelCoreAsync(Guid id, WeeklySlotCancel input, bool datedOnly, CancellationToken ct) => gate.RunAsync(async () =>
    {
        var year = await WritableYearAsync(ct);
        var live = await LiveSlots(year.Id).FirstOrDefaultAsync(x => x.Slot.Id == id, ct)
            ?? throw new NotFoundException("Créneau actif introuvable dans l'année courante.");
        var reason = input.Reason?.Trim() ?? string.Empty;
        if (reason.Length is < 3 or > 300) throw new DomainException("horaire", "Motif de 3 à 300 caractères obligatoire.");
        var slot = await db.WeeklySlots.FirstAsync(x => x.Id == id, ct);
        if (datedOnly && slot.WeekStart is null) throw new DomainException("horaire","Ce créneau est un modèle récurrent historique.");
        if (slot.WeekStart is { } week && week.AddDays(slot.Day-1)<clock.Today)
            throw new ConflictException("Une séance passée ne peut pas être annulée depuis la planification.");
        var groupId = slot.JointSessionId;
        if(groupId is { } sessionId &&
            (await db.TeachingDeliveries.AnyAsync(d=>d.SessionId==sessionId&&!db.TeachingDeliveryDecisions.Any(v=>v.DeliveryId==d.Id&&v.Outcome==TeachingDecision.Rejected),ct)
             || await db.TeacherDelegations.AnyAsync(d=>d.SessionId==sessionId&&!db.TeacherDelegationDecisions.Any(v=>v.DelegationId==d.Id&&v.Outcome==TeachingDecision.Rejected),ct)))
            throw new ConflictException("Une prestation ou délégation est en attente ou approuvée. La séance ne peut être effacée du rapport.");
        var rows = groupId is { } joint
            ? await db.WeeklySlots.Where(x => x.JointSessionId == joint && x.CancelReason == null).ToListAsync(ct)
            : [slot];
        foreach (var row in rows) row.CancelReason = reason;
        audit.Record("horaire.annulation", "Cours", live.CourseId.ToString(), reason);
        await db.SaveChangesAsync(ct);
        return true;
    }, ct);

    private async Task<AcademicYear> WritableYearAsync(CancellationToken ct)
    {
        if (!await EffectivePermissions.AllowsAsync(db, user, Permissions.AcademicsWrite, ct) &&
            !await EffectivePermissions.AllowsAsync(db, user, Permissions.LeadershipScheduleManage, ct))
            throw new ForbiddenException("Modification de l'emploi du temps refusée.");
        var year = await YearContext.CurrentAsync(db, ct);
        if (year.Status == AcademicYearStatus.Closed) throw new ConflictException("Année clôturée.");
        return year;
    }

    private static WeeklySlotDto ToDto(Live x) => new(x.Slot.Id, x.CourseId, x.Course, x.Promotion, x.Slot.Day,
        x.Slot.StartMinute, x.Slot.EndMinute, x.Slot.WeekStart, x.Slot.Room, x.Slot.JointSessionId, x.Slot.PlanningSemester);

    private async Task<bool> CanReadAllAsync(CancellationToken ct) =>
        await EffectivePermissions.AllowsAsync(db, user, Permissions.AcademicsRead, ct) ||
        await EffectivePermissions.AllowsAsync(db, user, Permissions.LeadershipScheduleRead, ct);

    private async Task<IReadOnlyList<TimetableBlock>> GridAsync(SchoolProfile school, CancellationToken ct)
    {
        var rows = await db.TimetableGridPeriods.AsNoTracking().Where(x => x.SchoolId == school.Id)
            .OrderBy(x => x.Day).ThenBy(x => x.StartMinute).ToListAsync(ct);
        return rows.Count > 0 ? rows.Select(x => x.Block()).ToList()
            : InstitutionProfiles.Canonicalize(school.InstitutionType) == InstitutionProfiles.ItmIm
                ? TimetableRules.ItmDefault() : [];
    }

    private static void RequireWeek(AcademicYear year, DateOnly week)
    {
        if (week.DayOfWeek != DayOfWeek.Monday || week > year.EndDate || week.AddDays(6) < year.StartDate)
            throw new DomainException("semaine", "Sélectionnez le lundi d'une semaine de l'année scolaire en cours.");
    }

    private sealed class DatedSlot
    {
        public required WeeklySlot Slot { get; init; }
        public required Course Course { get; init; }
        public required Promotion Promotion { get; init; }
        public required CourseAssignment Assignment { get; init; }
        public required StaffMember Teacher { get; init; }
    }
    private IQueryable<DatedSlot> DatedSlots(Guid yearId, DateOnly week)
        => from slot in db.WeeklySlots.AsNoTracking()
           join a in db.CourseAssignments.AsNoTracking() on slot.AssignmentId equals a.Id
           join c in db.Courses.AsNoTracking() on a.CourseId equals c.Id
           join p in db.Promotions.AsNoTracking() on c.PromotionId equals p.Id
           join t in db.Staff.AsNoTracking() on a.TeacherId equals t.Id
           where slot.CancelReason == null && c.AcademicYearId == yearId && p.AcademicYearId == yearId
                && (slot.WeekStart == week || slot.WeekStart == null)
           select new DatedSlot { Slot=slot, Course=c, Promotion=p, Assignment=a, Teacher=t };

    private static bool AssignmentCovers(DatedSlot row, DateOnly date) =>
        row.Assignment.StartedOn <= date && (row.Assignment.EndedOn == null || row.Assignment.EndedOn >= date);

    public async Task<WeeklyPlanDto> ReadWeekAsync(DateOnly weekStart, CancellationToken ct = default)
    {
        var year = await YearContext.CurrentAsync(db, ct);
        RequireWeek(year, weekStart);
        var school = await YearContext.SchoolAsync(db, ct);
        var query = DatedSlots(year.Id, weekStart);
        if (!await CanReadAllAsync(ct))
        {
            if (!await EffectivePermissions.AllowsAsync(db, user, Permissions.MarksEncode, ct))
                throw new ForbiddenException("Accès à l'horaire refusé.");
            var actor = await db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == user.Id && u.IsActive && !u.MustChangePassword, ct);
            if (actor?.StaffMemberId is not { } staff || !await db.Staff.AsNoTracking().AnyAsync(t => t.Id == staff && t.IsActive, ct))
                throw new ForbiddenException("Compte enseignant non autorisé.");
            query = query.Where(x => x.Assignment.TeacherId == staff ||
                (x.Slot.JointSessionId != null && db.TeacherDelegations.Any(d =>
                    d.SessionId == x.Slot.JointSessionId && d.DelegateTeacherId == staff &&
                    db.TeacherDelegationDecisions.Any(v=>v.DelegationId==d.Id&&v.Outcome==TeachingDecision.Approved))));
        }
        var items = await query.ToListAsync(ct);
        var rows = items.Where(r => r.Slot.Day is >= 1 and <= 7 && AssignmentCovers(r, weekStart.AddDays(r.Slot.Day-1)))
            .OrderBy(r => r.Slot.Day).ThenBy(r => r.Slot.StartMinute).ThenBy(r => r.Promotion.Code)
            .Select(r => new WeeklyPlanRow(r.Slot.Id, r.Slot.JointSessionId ?? r.Slot.Id, r.Course.Id, r.Promotion.Id,
                r.Promotion.Code, r.Course.Name, r.Teacher.Id, r.Teacher.FullName, r.Promotion.ItmSectionCode, r.Promotion.ItmApproach,
                r.Course.Semester, r.Slot.PlanningSemester, r.Slot.WeekStart, r.Slot.Day, r.Slot.StartMinute, r.Slot.EndMinute, r.Slot.Room)).ToList();
        return new WeeklyPlanDto(weekStart, weekStart.AddDays(6), await GridAsync(school, ct), rows);
    }

    public Task<WeeklyPlanDto> PlanWeekAsync(WeeklyPlanInput input, CancellationToken ct = default) => gate.RunAsync(async () =>
    {
        var year = await WritableYearAsync(ct);
        var school = await YearContext.SchoolAsync(db, ct);
        RequireWeek(year,input.WeekStart);
        if (input.Day is < 1 or > 7) throw new DomainException("horaire", "Jour invalide.");
        var date = input.WeekStart.AddDays(input.Day-1);
        if (date < year.StartDate || date > year.EndDate || date < clock.Today)
            throw new DomainException("horaire", "Planifiez une date présente ou future de l'année scolaire.");
        var grid = await GridAsync(school,ct);
        if (!TimetableRules.IsTeachingBlock(grid,input.Day,input.StartMinute,input.EndMinute))
            throw new DomainException("horaire", "Sélectionnez un créneau de cours configuré, hors récréation ou sortie.");
        var room = TextKey.Normalize(input.Room);
        if (room.Length is < 1 or > 80) throw new DomainException("salle", "Indiquez la salle (1 à 80 caractères).");
        if (input.CourseIds is null || input.CourseIds.Count is < 1 or > 12 || input.CourseIds.Any(x=>x==Guid.Empty)
            || input.CourseIds.Distinct().Count()!=input.CourseIds.Count)
            throw new DomainException("cours", "Sélectionnez de 1 à 12 cours distincts du programme officiel.");
        var ids=input.CourseIds;
        var courses=await (from c in db.Courses.AsNoTracking()
            join p in db.Promotions.AsNoTracking() on c.PromotionId equals p.Id
            join a in db.CourseAssignments.AsNoTracking() on c.Id equals a.CourseId
            join t in db.Staff.AsNoTracking() on a.TeacherId equals t.Id
            where ids.Contains(c.Id) && c.IsActive && p.IsActive && c.AcademicYearId==year.Id && p.AcademicYearId==year.Id
                && a.EndedOn==null && a.StartedOn<=date && t.IsActive
            select new { Course=c, Promotion=p, Assignment=a, Teacher=t }).ToListAsync(ct);
        if (courses.Count!=ids.Count || courses.Any(x=>!StaffAttendanceRules.InActivity(x.Teacher,date)))
            throw new DomainException("cours","Chaque cours doit être actif et attribué à un enseignant en activité.");
        if (courses.Select(x=>x.Promotion.Id).Distinct().Count()!=courses.Count)
            throw new DomainException("promotion","Une promotion ne peut figurer qu'une fois dans une séance fusionnée.");
        foreach(var x in courses) TimetableRules.RequireTerm(school.InstitutionType,input.Semester,x.Course.Semester);
        var first=courses[0];
        if (courses.Any(x=>x.Teacher.Id!=first.Teacher.Id || TextKey.Normalize(x.Course.Name)!=TextKey.Normalize(first.Course.Name)
            || x.Course.Semester!=first.Course.Semester || TextKey.Normalize(x.Course.ProgramType)!=TextKey.Normalize(first.Course.ProgramType)
            || TextKey.Normalize(x.Promotion.ItmApproach)!=TextKey.Normalize(first.Promotion.ItmApproach)))
            throw new DomainException("fusion","Fusion autorisée seulement pour un même cours, enseignant, semestre et système de formation.");
        var promos=courses.Select(x=>x.Promotion.Id).ToHashSet();
        var candidates=await DatedSlots(year.Id,input.WeekStart)
            .Where(x=>x.Slot.Day==input.Day && x.Slot.StartMinute<input.EndMinute && input.StartMinute<x.Slot.EndMinute).ToListAsync(ct);
        if(candidates.Any(x=>AssignmentCovers(x,date)&&(x.Teacher.Id==first.Teacher.Id || promos.Contains(x.Promotion.Id)
                || x.Slot.Room is not null && TextKey.Normalize(x.Slot.Room)==room)))
            throw new ConflictException("Créneau en conflit avec un enseignant, une salle ou une promotion.");
        var approvedDelegationIds=await (from d in db.TeacherDelegations.AsNoTracking()
            join v in db.TeacherDelegationDecisions.AsNoTracking() on d.Id equals v.DelegationId
            where d.Date==date&&d.DelegateTeacherId==first.Teacher.Id&&v.Outcome==TeachingDecision.Approved select d.SessionId).ToListAsync(ct);
        if(candidates.Any(x=>x.Slot.JointSessionId is { } k&&approvedDelegationIds.Contains(k)))
            throw new ConflictException("Cet enseignant assure déjà une délégation approuvée à ce créneau.");
        var session=Guid.NewGuid();
        foreach(var x in courses) db.WeeklySlots.Add(new WeeklySlot {
            AssignmentId=x.Assignment.Id,WeekStart=input.WeekStart,Day=input.Day,StartMinute=input.StartMinute,EndMinute=input.EndMinute,
            Room=room,JointSessionId=session,PlanningSemester=input.Semester });
        audit.Record("horaire.semaine.planifie", "Seance", session.ToString(), $"{date:dd/MM/yyyy} : {courses.Count} promotion(s), {input.EndMinute-input.StartMinute} minutes, salle {room}.");
        await db.SaveChangesAsync(ct);
        return await ReadWeekAsync(input.WeekStart,ct);
    },ct);

    public async Task<IReadOnlyList<WeeklyCatalogueRow>> CatalogueAsync(CancellationToken ct=default)
    {
        if(!await CanReadAllAsync(ct))throw new ForbiddenException("Catalogue d'organisation pédagogique non autorisé.");
        var year=await YearContext.CurrentAsync(db,ct);
        var rows=await(from c in db.Courses.AsNoTracking() join p in db.Promotions.AsNoTracking() on c.PromotionId equals p.Id
            join a in db.CourseAssignments.AsNoTracking() on c.Id equals a.CourseId
            join t in db.Staff.AsNoTracking() on a.TeacherId equals t.Id
            where c.AcademicYearId==year.Id&&p.AcademicYearId==year.Id&&c.IsActive&&p.IsActive&&a.EndedOn==null&&t.IsActive
            &&c.Semester!=CourseSemester.JuryEpreuve&&c.Semester!=CourseSemester.JuryBloc
            select new{c,p,a,t}).ToListAsync(ct);
        return rows.Where(x=>StaffAttendanceRules.InActivity(x.t,clock.Today))
            .OrderBy(x=>x.p.Code).ThenBy(x=>x.c.Name)
            .Select(x=>new WeeklyCatalogueRow(x.c.Id,x.p.Id,x.p.Code,x.c.Name,x.t.Id,x.t.FullName,x.p.ItmSectionCode,x.p.ItmApproach,x.c.Semester)).ToList();
    }

    public async Task<TableDocument> PrintWeekAsync(DateOnly weekStart,IReadOnlyList<Guid> promotionIds,CancellationToken ct=default)
    {
        if(!await CanReadAllAsync(ct))throw new ForbiddenException("Impression de l'horaire de direction non autorisée.");
        if(promotionIds is null||promotionIds.Count is <1 or >12||promotionIds.Distinct().Count()!=promotionIds.Count)
            throw new DomainException("promotion","Choisissez une ou plusieurs promotions compatibles.");
        var school=await YearContext.SchoolAsync(db,ct);
        var year=await YearContext.CurrentAsync(db,ct);
        var selected=await db.Promotions.AsNoTracking().Include(p=>p.Section).Where(p=>p.AcademicYearId==year.Id&&p.IsActive&&promotionIds.Contains(p.Id)).ToListAsync(ct);
        if(selected.Count!=promotionIds.Count)throw new NotFoundException("Promotion introuvable.");
        var plan=await ReadWeekAsync(weekStart,ct);
        var days=plan.Grid.Select(b=>b.Day).Distinct().Order().ToList();
        if(days.Count==0)throw new DomainException("grille","Configurez d'abord les plages horaires de l'établissement.");
        string[] dayNames=["","LUNDI","MARDI","MERCREDI","JEUDI","VENDREDI","SAMEDI","DIMANCHE"];
        string Hour(int m)=>$"{m/60:00}h{m%60:00}";
        var times=plan.Grid.Where(b=>b.Kind!=TimetableGridKind.Closed).Select(b=>(b.StartMinute,b.EndMinute)).Distinct().OrderBy(b=>b.StartMinute).ToList();
        var rows=new List<IReadOnlyList<string>>();
        foreach(var time in times)
        {
            var cells=new List<string> {$"{Hour(time.StartMinute)} – {Hour(time.EndMinute)}"};
            foreach(var day in days)
            {
                var block=plan.Grid.FirstOrDefault(b=>b.Day==day&&b.StartMinute==time.StartMinute&&b.EndMinute==time.EndMinute);
                if(block.Kind==TimetableGridKind.Break){cells.Add("RÉCRÉATION");continue;}
                if(plan.Grid.Any(b=>b.Day==day&&b.Kind==TimetableGridKind.Closed&&b.StartMinute<=time.StartMinute&&b.EndMinute>=time.EndMinute)){cells.Add("SORTIE");continue;}
                var lessons=plan.Rows.Where(r=>promotionIds.Contains(r.PromotionId)&&r.Day==day&&r.StartMinute==time.StartMinute&&r.EndMinute==time.EndMinute)
                    .GroupBy(r=>r.SessionId).Select(g=>g.First().Course+"\n"+g.First().Teacher+(string.IsNullOrWhiteSpace(g.First().Room)?"":" · "+g.First().Room));
                cells.Add(string.Join("\n",lessons));
            }
            rows.Add(cells);
        }
        var signature=Enumerable.Repeat("",days.Count+1).ToArray();
        signature[0]="Préfet des études : __________________";signature[^1]="Proviseur : __________________";
        string SectionName(Promotion p)=>ItmConfiguration.FindSection(p.ItmSectionCode)?.Label??p.Section?.Name??"Section non renseignée";
        string ClassName(Promotion p)=>ItmConfiguration.IsApproach(p.ItmApproach)?ItmConfiguration.WithApproach(p.Name,p.ItmApproach!):p.Name;
        var lastDay=plan.WeekStart.AddDays(days.Max()-1);
        var subtitle=$"Semaine du {plan.WeekStart:dd/MM/yyyy} au {lastDay:dd/MM/yyyy} · Section : {string.Join(" + ",selected.Select(SectionName).Distinct())} · Classe : {string.Join(" + ",selected.Select(ClassName))} · Fait à {school.City??"____________"}, le {clock.Today:dd/MM/yyyy}";
        return new TableDocument(PaymentService.Header(school),"HORAIRE DE COURS",subtitle,["HEURE",..days.Select(d=>dayNames[d])],rows,signature,Landscape:true,Layout:TableLayout.WeeklyTimetable);
    }

    public async Task<IReadOnlyList<TimetableBlock>> ReadGridAsync(CancellationToken ct=default)
    {
        await EffectivePermissions.RequireAsync(db,user,Permissions.TimetableGridManage,ct);
        return await GridAsync(await YearContext.SchoolAsync(db,ct),ct);
    }

    public Task<IReadOnlyList<TimetableBlock>> ReplaceGridAsync(TimetableGridInput input, CancellationToken ct=default)=>gate.RunAsync<IReadOnlyList<TimetableBlock>>(async()=>
    {
        await EffectivePermissions.RequireAsync(db,user,Permissions.TimetableGridManage,ct);
        var school=await YearContext.SchoolAsync(db,ct);
        if(input.Blocks is null) throw new DomainException("grilleHoraire","Grille requise.");
        TimetableRules.ValidateGrid(input.Blocks);
        var upcoming=await db.WeeklySlots.AsNoTracking().Where(x=>x.WeekStart!=null && x.WeekStart>=TimetableRules.Monday(clock.Today)
            && x.CancelReason==null).ToListAsync(ct);
        if(upcoming.Any(x=>!TimetableRules.IsTeachingBlock(input.Blocks,x.Day,x.StartMinute,x.EndMinute)))
            throw new ConflictException("Un horaire planifié utilise un créneau supprimé. Annulez-le avec motif avant de modifier la grille.");
        var old=await db.TimetableGridPeriods.Where(x=>x.SchoolId==school.Id).ToListAsync(ct);
        db.TimetableGridPeriods.RemoveRange(old); await db.SaveChangesAsync(ct);
        foreach(var b in input.Blocks) db.TimetableGridPeriods.Add(new TimetableGridPeriod{SchoolId=school.Id,Day=b.Day,StartMinute=b.StartMinute,EndMinute=b.EndMinute,Kind=b.Kind});
        audit.Record("horaire.grille.modifiee","Etablissement",school.Id.ToString(),$"Grille validée : {input.Blocks.Count} plages.");
        await db.SaveChangesAsync(ct);return input.Blocks.OrderBy(b=>b.Day).ThenBy(b=>b.StartMinute).ToList();
    },ct);
}
