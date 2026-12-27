using Microsoft.EntityFrameworkCore;
using System.Text.Json;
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

/// <summary>Processus ITM de délégation, prestations confirmées, présence et contrats, avec décisions distinctes et immuables.</summary>
public sealed class LeadershipTeachingService(IAppDbContext db,IWriteGate gate,IAuditLog audit,IClock clock,ICurrentUser user)
{
    private async Task<AcademicYear> ItmYearAsync(bool write,CancellationToken ct)
    {
        var school=await YearContext.SchoolAsync(db,ct);
        if (!Permissions.SupportsLeadership(school.InstitutionType)) throw new ForbiddenException("Fonctions de direction pédagogique réservées aux ITM/IEM.");
        var year=await YearContext.CurrentAsync(db,ct);
        if(write&&year.Status==AcademicYearStatus.Closed)throw new ConflictException("Année clôturée.");
        return year;
    }
    private async Task<AppUser> ActorAsync(string permission,Role? exact,CancellationToken ct)
    {
        await EffectivePermissions.RequireAsync(db,user,permission,ct);
        var id=user.Id??throw new ForbiddenException("Session expirée.");
        var actor=await db.Users.AsNoTracking().FirstOrDefaultAsync(x=>x.Id==id&&x.IsActive&&!x.MustChangePassword,ct)
            ??throw new ForbiddenException("Compte non confirmé.");
        if(exact is { } role && actor.Role!=role)throw new ForbiddenException("Cette décision appartient au rôle désigné.");
        return actor;
    }
    private static void Independent(AppUser actor,Guid teacher,Guid? otherUser=null,Guid? secondTeacher=null)
    {
        if(actor.Id==otherUser || actor.StaffMemberId==teacher || secondTeacher is { } second && actor.StaffMemberId==second)
            throw new ForbiddenException("Il est interdit de valider sa propre prestation, présence, délégation ou proposition.");
    }
    private async Task<AppUser?> DecisionReaderAsync(Role role,string permission,CancellationToken ct)
    {
        if(!await EffectivePermissions.AllowsAsync(db,user,permission,ct))return null;
        return await db.Users.AsNoTracking().FirstOrDefaultAsync(a=>a.Id==user.Id&&a.IsActive&&!a.MustChangePassword&&a.Role==role,ct);
    }
    private static bool CanDecide(AppUser? actor,Guid teacher,Guid creator,Guid? second=null)
        => actor is not null&&actor.Id!=creator&&actor.StaffMemberId!=teacher&&(second is null||actor.StaffMemberId!=second);
    private static string Reason(string? value)=>StaffAttendanceRules.Reason(value);
    private static void Decision(TeachingDecision value)
    {
        if(!Enum.IsDefined(value))throw new DomainException("decision","Décision inconnue.");
    }

    private sealed record Session(Guid Id,Guid TeacherId,DateOnly Date,int Day,int Start,int End,IReadOnlyList<Guid> CourseIds);
    private async Task<Session> SessionAsync(Guid id,Guid year,CancellationToken ct)
    {
        if(id==Guid.Empty)throw new DomainException("session","Séance requise.");
        var rows=await (from s in db.WeeklySlots.AsNoTracking()
            join a in db.CourseAssignments.AsNoTracking() on s.AssignmentId equals a.Id
            join c in db.Courses.AsNoTracking() on a.CourseId equals c.Id
            where s.JointSessionId==id&&s.WeekStart!=null&&s.CancelReason==null&&c.AcademicYearId==year
            select new { Slot=s,Assignment=a,Course=c }).ToListAsync(ct);
        if(rows.Count==0)throw new NotFoundException("Séance datée active introuvable.");
        var first=rows[0];var date=first.Slot.WeekStart!.Value.AddDays(first.Slot.Day-1);
        if(rows.Any(x=>x.Slot.WeekStart!=first.Slot.WeekStart||x.Slot.Day!=first.Slot.Day||
            x.Slot.StartMinute!=first.Slot.StartMinute||x.Slot.EndMinute!=first.Slot.EndMinute||
            x.Assignment.TeacherId!=first.Assignment.TeacherId||x.Assignment.StartedOn>date||
            x.Assignment.EndedOn is { } end&&end<date))
            throw new ConflictException("Attributions incohérentes : réviser la séance avant de la valider.");
        return new(id,first.Assignment.TeacherId,date,first.Slot.Day,first.Slot.StartMinute,first.Slot.EndMinute,
            rows.Select(x=>x.Course.Id).Distinct().ToList());
    }
    private IQueryable<TeacherDelegation> ApprovedDelegations() =>
        from d in db.TeacherDelegations.AsNoTracking()
        join v in db.TeacherDelegationDecisions.AsNoTracking() on d.Id equals v.DelegationId
        where v.Outcome==TeachingDecision.Approved select d;
    private IQueryable<TeachingDelivery> ApprovedDeliveries() =>
        from d in db.TeachingDeliveries.AsNoTracking()
        join v in db.TeachingDeliveryDecisions.AsNoTracking() on d.Id equals v.DeliveryId
        where v.Outcome==TeachingDecision.Approved select d;
    private async Task<bool> ActiveStaffAsync(Guid id,DateOnly date,CancellationToken ct)
    {
        var staff=await db.Staff.AsNoTracking().FirstOrDefaultAsync(x=>x.Id==id,ct);
        return staff is not null&&StaffAttendanceRules.InActivity(staff,date);
    }
    private async Task CheckDelegateAvailabilityAsync(Session s,Guid delegateId,CancellationToken ct)
    {
        if(!await ActiveStaffAsync(delegateId,s.Date,ct))throw new DomainException("delegation","Remplaçant inactif.");
        var teacher=await db.Staff.AsNoTracking().SingleAsync(t=>t.Id==delegateId,ct);
        if(!TeacherAccountService.TeachingFunction(teacher.Function)&&!await db.CourseAssignments.AnyAsync(a=>a.TeacherId==delegateId&&a.StartedOn<=s.Date&&(a.EndedOn==null||a.EndedOn>=s.Date),ct))
            throw new DomainException("delegation","Seul un enseignant peut effectuer un remplacement.");
        var week=TimetableRules.Monday(s.Date);
        var candidates=await(from slot in db.WeeklySlots.AsNoTracking()
            join a in db.CourseAssignments.AsNoTracking() on slot.AssignmentId equals a.Id
            where slot.CancelReason==null&&slot.Day==s.Day&&(slot.WeekStart==week||slot.WeekStart==null)
                &&slot.StartMinute<s.End&&s.Start<slot.EndMinute&&a.TeacherId==delegateId
                &&a.StartedOn<=s.Date&&(a.EndedOn==null||a.EndedOn>=s.Date)
            select slot.Id).AnyAsync(ct);
        if(candidates)throw new ConflictException("Le remplaçant a déjà un cours à ce créneau.");
        var approved=await ApprovedDelegations().Where(d=>d.DelegateTeacherId==delegateId&&d.Date==s.Date&&d.SessionId!=s.Id).ToListAsync(ct);
        foreach(var other in approved)
        {
            var concurrent=await SessionAsync(other.SessionId,other.AcademicYearId,ct);
            if(concurrent.Start<s.End&&s.Start<concurrent.End)throw new ConflictException("Le remplaçant a déjà une délégation à ce créneau.");
        }
    }

    private async Task<Guid?> ReaderTeacherAsync(CancellationToken ct)
    {
        if(await EffectivePermissions.AllowsAsync(db,user,Permissions.CourseProgressRead,ct)||
           await EffectivePermissions.AllowsAsync(db,user,Permissions.AcademicsRead,ct))return null;
        var actor=await ActorAsync(Permissions.MarksEncode,null,ct);
        return actor.StaffMemberId??throw new ForbiddenException("Compte enseignant sans fiche.");
    }
    public async Task<IReadOnlyList<LeadershipDelegationRow>> DelegationsAsync(CancellationToken ct=default)
    {
        var year=await ItmYearAsync(false,ct);var staff=await ReaderTeacherAsync(ct);
        var rows=await db.TeacherDelegations.AsNoTracking().Where(d=>d.AcademicYearId==year.Id&&
            (staff==null||d.OriginalTeacherId==staff||d.DelegateTeacherId==staff)).OrderByDescending(d=>d.Date).ToListAsync(ct);
        var ids=rows.Select(x=>x.Id).ToList();
        var decisions=await db.TeacherDelegationDecisions.AsNoTracking().Where(x=>ids.Contains(x.DelegationId)).ToDictionaryAsync(x=>x.DelegationId,ct);
        var reviewer=await DecisionReaderAsync(Role.Proviseur,Permissions.TeacherDelegationApprove,ct);
        return rows.Select(d=>new LeadershipDelegationRow(d.Id,d.SessionId,d.Date,d.OriginalTeacherId,d.DelegateTeacherId,d.Reason,
            decisions.TryGetValue(d.Id,out var v)?v.Outcome:null,
            !decisions.ContainsKey(d.Id)&&CanDecide(reviewer,d.OriginalTeacherId,d.RequestedByUserId,d.DelegateTeacherId))).ToList();
    }
    public async Task<IReadOnlyList<LeadershipDeliveryRow>> DeliveriesAsync(CancellationToken ct=default)
    {
        var year=await ItmYearAsync(false,ct);var staff=await ReaderTeacherAsync(ct);
        var rows=await db.TeachingDeliveries.AsNoTracking().Where(d=>d.AcademicYearId==year.Id&&(staff==null||d.TeacherId==staff))
            .OrderByDescending(d=>d.Date).ToListAsync(ct);
        var ids=rows.Select(x=>x.Id).ToList();
        var decisions=await db.TeachingDeliveryDecisions.AsNoTracking().Where(x=>ids.Contains(x.DeliveryId)).ToDictionaryAsync(x=>x.DeliveryId,ct);
        var reviewer=await DecisionReaderAsync(Role.Prefet,Permissions.TeacherAttendanceValidate,ct);
        return rows.Select(d=>new LeadershipDeliveryRow(d.Id,d.SessionId,d.TeacherId,d.Date,d.Minutes,d.Topic,
            decisions.TryGetValue(d.Id,out var v)?v.Outcome:null,!decisions.ContainsKey(d.Id)&&CanDecide(reviewer,d.TeacherId,d.DeclaredByUserId))).ToList();
    }

    public Task<LeadershipActionResult> RequestDelegationAsync(DelegationInput input,CancellationToken ct=default)=>gate.RunAsync(async()=>
    {
        var year=await ItmYearAsync(true,ct);
        var actor=await ActorAsync(Permissions.MarksEncode,null,ct);
        var s=await SessionAsync(input.SessionId,year.Id,ct);
        if(actor.StaffMemberId!=s.TeacherId||s.Date<clock.Today||input.DelegateTeacherId==s.TeacherId)
            throw new ForbiddenException("Seul le titulaire peut demander le remplacement d'une séance non passée, par un autre enseignant.");
        if(await db.TeacherDelegations.AnyAsync(d=>d.SessionId==s.Id&&
            !db.TeacherDelegationDecisions.Any(v=>v.DelegationId==d.Id&&v.Outcome==TeachingDecision.Rejected),ct))
            throw new ConflictException("Une délégation est en attente ou déjà approuvée pour cette séance.");
        await CheckDelegateAvailabilityAsync(s,input.DelegateTeacherId,ct);
        var item=new TeacherDelegation{AcademicYearId=year.Id,SessionId=s.Id,Date=s.Date,OriginalTeacherId=s.TeacherId,
            DelegateTeacherId=input.DelegateTeacherId,RequestedByUserId=actor.Id,Reason=Reason(input.Reason)};
        db.TeacherDelegations.Add(item);audit.Record("delegation.demande","Seance",s.Id.ToString(),"Demande de remplacement.");
        await db.SaveChangesAsync(ct);return new LeadershipActionResult(item.Id);
    },ct);
    public Task<LeadershipActionResult> DecideDelegationAsync(Guid id,LeadershipDecisionInput input,CancellationToken ct=default)=>gate.RunAsync(async()=>
    {
        Decision(input.Outcome);var year=await ItmYearAsync(true,ct);var actor=await ActorAsync(Permissions.TeacherDelegationApprove,Role.Proviseur,ct);
        var request=await db.TeacherDelegations.AsNoTracking().FirstOrDefaultAsync(x=>x.Id==id&&x.AcademicYearId==year.Id,ct)
            ??throw new NotFoundException("Délégation introuvable.");
        Independent(actor,request.OriginalTeacherId,request.RequestedByUserId,request.DelegateTeacherId);
        if(await db.TeacherDelegationDecisions.AnyAsync(x=>x.DelegationId==id,ct))throw new ConflictException("Décision déjà enregistrée.");
        if(request.Date<clock.Today)throw new ConflictException("La séance est passée : aucune approbation rétroactive.");
        if(input.Outcome==TeachingDecision.Approved)
        {
            var s=await SessionAsync(request.SessionId,year.Id,ct);
            if(s.TeacherId!=request.OriginalTeacherId)throw new ConflictException("Le titulaire a changé.");
            await CheckDelegateAvailabilityAsync(s,request.DelegateTeacherId,ct);
        }
        var v=new TeacherDelegationDecision{DelegationId=id,ActorUserId=actor.Id,Outcome=input.Outcome,Reason=Reason(input.Reason)};
        db.TeacherDelegationDecisions.Add(v);audit.Record("delegation.decision","Delegation",id.ToString(),$"{input.Outcome} : {v.Reason}");
        await db.SaveChangesAsync(ct);return new LeadershipActionResult(v.Id);
    },ct);

    public Task<LeadershipActionResult> DeclareDeliveryAsync(DeliveryInput input,CancellationToken ct=default)=>gate.RunAsync(async()=>
    {
        var year=await ItmYearAsync(true,ct);var actor=await ActorAsync(Permissions.MarksEncode,null,ct);
        var s=await SessionAsync(input.SessionId,year.Id,ct);
        var delegated=await ApprovedDelegations().FirstOrDefaultAsync(x=>x.SessionId==s.Id,ct);
        var teacher=delegated?.DelegateTeacherId??s.TeacherId;
        if(actor.StaffMemberId!=teacher||s.Date>clock.Today||!await ActiveStaffAsync(teacher,s.Date,ct))
            throw new ForbiddenException("Seul l'enseignant qui a effectivement assuré la séance peut la déclarer.");
        var topic=input.Topic?.Trim()??"";
        if(input.ActualMinutes is <1 or >720 || topic.Length is <1 or >500)throw new DomainException("prestation","Durée réelle et matière obligatoires.");
        if(await db.TeachingDeliveries.AnyAsync(d=>d.SessionId==s.Id&&
            !db.TeachingDeliveryDecisions.Any(v=>v.DeliveryId==d.Id&&v.Outcome==TeachingDecision.Rejected),ct))
            throw new ConflictException("Séance déjà déclarée ou validée.");
        var item=new TeachingDelivery{AcademicYearId=year.Id,SessionId=s.Id,TeacherId=teacher,Date=s.Date,Minutes=input.ActualMinutes,
            Topic=topic,DelegationId=delegated?.Id,DeclaredByUserId=actor.Id};
        db.TeachingDeliveries.Add(item);audit.Record("prestation.declaree","Seance",s.Id.ToString(),$"{item.Minutes} minutes déclarées.");
        await db.SaveChangesAsync(ct);return new LeadershipActionResult(item.Id);
    },ct);
    public Task<LeadershipActionResult> DecideDeliveryAsync(Guid id,LeadershipDecisionInput input,CancellationToken ct=default)=>gate.RunAsync(async()=>
    {
        Decision(input.Outcome);var year=await ItmYearAsync(true,ct);var actor=await ActorAsync(Permissions.TeacherAttendanceValidate,Role.Prefet,ct);
        var item=await db.TeachingDeliveries.AsNoTracking().FirstOrDefaultAsync(x=>x.Id==id&&x.AcademicYearId==year.Id,ct)
            ??throw new NotFoundException("Prestation introuvable.");
        Independent(actor,item.TeacherId,item.DeclaredByUserId);
        if(await db.TeachingDeliveryDecisions.AnyAsync(x=>x.DeliveryId==id,ct))throw new ConflictException("Décision déjà enregistrée.");
        if(input.Outcome==TeachingDecision.Approved)
        {
            var s=await SessionAsync(item.SessionId,year.Id,ct);
            var delegation=await ApprovedDelegations().FirstOrDefaultAsync(x=>x.SessionId==s.Id,ct);
            if(item.TeacherId!=(delegation?.DelegateTeacherId??s.TeacherId)||item.DelegationId!=delegation?.Id||item.Date>clock.Today)
                throw new ConflictException("Séance, remplaçant ou date incohérents.");
            if(await ApprovedDeliveries().AnyAsync(x=>x.SessionId==item.SessionId,ct))
                throw new ConflictException("Une seule prestation validée est admise pour la séance physique.");
            var daily=await ApprovedDeliveries().Where(x=>x.TeacherId==item.TeacherId&&x.Date==item.Date).SumAsync(x=>x.Minutes,ct);
            if(daily+item.Minutes>1440)throw new DomainException("prestation","Plus de 24 heures pour la même journée.");
        }
        var v=new TeachingDeliveryDecision{DeliveryId=id,ActorUserId=actor.Id,Outcome=input.Outcome,Reason=Reason(input.Reason)};
        db.TeachingDeliveryDecisions.Add(v);audit.Record("prestation.decision","Prestation",id.ToString(),$"{input.Outcome} : {v.Reason}");
        await db.SaveChangesAsync(ct);return new LeadershipActionResult(v.Id);
    },ct);

    public Task<LeadershipActionResult> ValidateDayAsync(DailyTeacherValidationInput input,CancellationToken ct=default)=>gate.RunAsync(async()=>
    {
        var year=await ItmYearAsync(true,ct);var actor=await ActorAsync(Permissions.TeacherAttendanceValidate,Role.Prefet,ct);
        Independent(actor,input.TeacherId);
        if(!Enum.IsDefined(input.Outcome)||input.Date<year.StartDate||input.Date>year.EndDate||input.Date>clock.Today||
            !await ActiveStaffAsync(input.TeacherId,input.Date,ct))throw new DomainException("presence","Journée ou enseignant invalide.");
        if(await db.TeacherDailyValidations.AnyAsync(v=>v.AcademicYearId==year.Id&&v.TeacherId==input.TeacherId&&v.Date==input.Date,ct))
            throw new ConflictException("Journée déjà validée ; aucune décision ne peut être écrasée.");
        var marks=await db.StaffMarks.AsNoTracking().Where(m=>m.StaffMemberId==input.TeacherId&&m.Date==input.Date).ToListAsync(ct);
        var entry=marks.SingleOrDefault(m=>m.Kind==StaffMark.Entree);var exit=marks.SingleOrDefault(m=>m.Kind==StaffMark.Sortie);
        var delegations=await ApprovedDelegations().Where(d=>d.OriginalTeacherId==input.TeacherId&&d.Date==input.Date).ToListAsync(ct);
        Guid? delegation=null;
        if(input.Outcome==TeacherDayOutcome.Present&&(entry is null||exit is null))
            throw new DomainException("presence","Deux signatures enregistrées sont nécessaires pour confirmer la présence.");
        if(input.Outcome==TeacherDayOutcome.Delegated)
        {
            if(input.DelegationId is not { } requested || !delegations.Any(d=>d.Id==requested))
                throw new DomainException("presence","Le remplacement doit avoir été approuvé par le proviseur.");
            delegation=requested;
        }
        if(input.Outcome==TeacherDayOutcome.Absent)
        {
            if(input.Date>=clock.Today||entry is not null&&exit is not null||delegations.Count>0)
                throw new DomainException("presence","Une journée non close, signée ou couverte par délégation ne peut être déclarée absente.");
            var day=(int)input.Date.DayOfWeek;day=day==0?7:day;
            var week=TimetableRules.Monday(input.Date);
            var planned=await (from s in db.WeeklySlots.AsNoTracking() join a in db.CourseAssignments.AsNoTracking() on s.AssignmentId equals a.Id
                where s.WeekStart==week&&s.Day==day&&s.CancelReason==null&&a.TeacherId==input.TeacherId select s.Id).AnyAsync(ct);
            if(!planned&&!StaffAttendanceRules.IsWorkingDay(input.Date))throw new DomainException("presence","Journée non ouvrable sans cours planifié.");
        }
        var item=new TeacherDailyValidation{AcademicYearId=year.Id,TeacherId=input.TeacherId,Date=input.Date,Outcome=input.Outcome,
            EntryMarkId=entry?.Id,ExitMarkId=exit?.Id,DelegationId=delegation,ActorUserId=actor.Id,Reason=Reason(input.Reason)};
        db.TeacherDailyValidations.Add(item);audit.Record("presence.enseignant.validee","Personnel",input.TeacherId.ToString(),$"{item.Date:yyyy-MM-dd} : {item.Outcome}.");
        await db.SaveChangesAsync(ct);return new LeadershipActionResult(item.Id);
    },ct);

    public async Task<IReadOnlyList<CourseProgressRow>> ProgressAsync(Guid? promotionId,string? section,string? approach,CourseSemester? semester,CancellationToken ct=default)
    {
        var year=await ItmYearAsync(false,ct);
        if(!await EffectivePermissions.AllowsAsync(db,user,Permissions.CourseProgressRead,ct)&&!await EffectivePermissions.AllowsAsync(db,user,Permissions.AcademicsRead,ct))
            throw new ForbiddenException("Rapport d'avancement non autorisé.");
        var courses=await(from c in db.Courses.AsNoTracking() join p in db.Promotions.AsNoTracking() on c.PromotionId equals p.Id
            where c.AcademicYearId==year.Id&&p.AcademicYearId==year.Id select new{Course=c,Promotion=p}).ToListAsync(ct);
        var slots=await(from s in db.WeeklySlots.AsNoTracking() join a in db.CourseAssignments.AsNoTracking() on s.AssignmentId equals a.Id
            join c in db.Courses.AsNoTracking() on a.CourseId equals c.Id where c.AcademicYearId==year.Id&&s.WeekStart!=null&&s.JointSessionId!=null&&s.CancelReason==null
            select new{CourseId=c.Id,SessionId=s.JointSessionId!.Value,s.StartMinute,s.EndMinute}).ToListAsync(ct);
        var deliveries=await db.TeachingDeliveries.AsNoTracking().Where(d=>d.AcademicYearId==year.Id&&
            !db.TeachingDeliveryDecisions.Any(v=>v.DeliveryId==d.Id&&v.Outcome==TeachingDecision.Rejected)).ToListAsync(ct);
        var approved=(await ApprovedDeliveries().Where(x=>x.AcademicYearId==year.Id).ToListAsync(ct)).ToDictionary(x=>x.SessionId);
        var declared=deliveries.GroupBy(x=>x.SessionId).ToDictionary(g=>g.Key,g=>g.OrderByDescending(x=>x.CreatedAtUtc).First().Minutes);
        var groups=slots.GroupBy(x=>x.CourseId).ToDictionary(g=>g.Key,g=>g.DistinctBy(x=>x.SessionId).ToList());
        var rows=new List<CourseProgressRow>();
        foreach(var row in courses.Where(r=>groups.ContainsKey(r.Course.Id)&&(!promotionId.HasValue||r.Promotion.Id==promotionId)
            &&(string.IsNullOrWhiteSpace(section)||TextKey.Normalize(r.Promotion.ItmSectionCode)==TextKey.Normalize(section))
            &&(string.IsNullOrWhiteSpace(approach)||TextKey.Normalize(r.Promotion.ItmApproach)==TextKey.Normalize(approach))
            &&(!semester.HasValue||r.Course.Semester==semester)))
        {
            var g=groups[row.Course.Id];
            var coverage=new CourseCoverage(row.Course.Hours*60m,g.Sum(x=>x.EndMinute-x.StartMinute),
                g.Sum(x=>declared.GetValueOrDefault(x.SessionId)),g.Sum(x=>approved.TryGetValue(x.SessionId,out var a)?a.Minutes:0));
            rows.Add(new(row.Course.Id,row.Promotion.Id,row.Promotion.Code,row.Promotion.ItmSectionCode,row.Promotion.ItmApproach,row.Course.Name,row.Course.Semester,
                coverage.OfficialMinutes,coverage.ScheduledMinutes,coverage.DeclaredMinutes,coverage.ValidatedMinutes,coverage.PlannedPercent,
                coverage.ValidatedPercent,coverage.PlannedRemaining,coverage.PlannedExcess,coverage.ValidatedRemaining,coverage.ValidatedExcess));
        }
        return rows.OrderBy(x=>x.Section).ThenBy(x=>x.Promotion).ThenBy(x=>x.Approach).ThenBy(x=>x.Semester).ThenBy(x=>x.Course).ToList();
    }

    public async Task<TableDocument> ExportProgressAsync(Guid? promotionId,string? section,string? approach,CourseSemester? semester,CancellationToken ct=default)
    {
        var rows=await ProgressAsync(promotionId,section,approach,semester,ct);
        var school=await YearContext.SchoolAsync(db,ct);var year=await YearContext.CurrentAsync(db,ct);
        string M(decimal m)=>$"{decimal.Floor(m/60):0}h {m%60:00.##}min";
        string P(decimal? v)=>v is { } n?$"{n:0.##}%":"—";
        var data=rows.Select(r=>(IReadOnlyList<string>)[r.Section??"—",r.Promotion,r.Approach??"—",r.Semester.ToString(),r.Course,
            M(r.OfficialMinutes),M(r.ScheduledMinutes),P(r.PlannedPercent),M(r.PlannedRemaining),M(r.PlannedExcess),
            M(r.ValidatedMinutes),P(r.ValidatedPercent),M(r.ValidatedRemaining),M(r.ValidatedExcess)]).ToList();
        return new TableDocument(PaymentService.Header(school),"ÉTAT D'AVANCEMENT DES COURS",
            $"Année {year.Label} · Temps réel en minutes · Planifié et presté validé distincts",
            ["Section","Promotion","Système","Semestre","Cours","Charge","Aligné","% aligné","Solde","Dépassement","Validé","% validé","Solde","Dépassement"],data,Landscape:true);
    }

    public async Task<IReadOnlyList<LeadershipStaffOption>> StaffOptionsAsync(CancellationToken ct=default)
    {
        await ItmYearAsync(false,ct);
        var privileged=await EffectivePermissions.AllowsAsync(db,user,Permissions.StaffAttendanceRead,ct)||
            await EffectivePermissions.AllowsAsync(db,user,Permissions.PayrollManage,ct)||
            await EffectivePermissions.AllowsAsync(db,user,Permissions.MarksEncode,ct);
        if(!privileged)throw new ForbiddenException("Liste pédagogique non autorisée.");
        var active=await db.Staff.AsNoTracking().Where(s=>s.IsActive).ToListAsync(ct);
        var ids=(await db.CourseAssignments.AsNoTracking().Where(a=>a.EndedOn==null).Select(a=>a.TeacherId).Distinct().ToListAsync(ct)).ToHashSet();
        var reviewer=await DecisionReaderAsync(Role.Prefet,Permissions.TeacherAttendanceValidate,ct);
        return active.Where(s=>ids.Contains(s.Id)||TeacherAccountService.TeachingFunction(s.Function))
            .OrderBy(s=>s.FullName).Select(s=>new LeadershipStaffOption(s.Id,s.FullName,reviewer is not null&&reviewer.StaffMemberId!=s.Id)).ToList();
    }

    private async Task RequireFinanceReaderAsync(CancellationToken ct)
    {
        if(!await EffectivePermissions.AllowsAsync(db,user,Permissions.PayrollManage,ct)&&
            !await EffectivePermissions.AllowsAsync(db,user,Permissions.TeacherAttendanceValidate,ct))
            throw new ForbiddenException("Contrats et rémunérations non autorisés.");
    }
    public async Task<IReadOnlyList<LeadershipContractRow>> ContractsAsync(CancellationToken ct=default)
    {
        await ItmYearAsync(false,ct);await RequireFinanceReaderAsync(ct);
        var rows=await db.TeacherContractVersions.AsNoTracking().OrderByDescending(x=>x.Revision).ToListAsync(ct);
        var decisions=await db.TeacherContractDecisions.AsNoTracking().ToDictionaryAsync(x=>x.ContractId,ct);
        var reviewer=await DecisionReaderAsync(Role.Prefet,Permissions.TeacherAttendanceValidate,ct);
        return rows.Select(x=>new LeadershipContractRow(x.Id,x.TeacherId,x.Revision,x.Kind,x.Currency,x.Amount,x.RateUnit,
            x.EffectiveFrom,x.EffectiveTo,x.SupersedesId,decisions.TryGetValue(x.Id,out var d)?d.Outcome:null,
            !decisions.ContainsKey(x.Id)&&CanDecide(reviewer,x.TeacherId,x.ProposedByUserId))).ToList();
    }
    public async Task<IReadOnlyList<LeadershipPayrollRow>> PayrollDraftsAsync(CancellationToken ct=default)
    {
        await ItmYearAsync(false,ct);await RequireFinanceReaderAsync(ct);
        var rows=await db.TeacherPayrollDrafts.AsNoTracking().OrderByDescending(x=>x.Month).ToListAsync(ct);
        var decisions=await db.TeacherPayrollDraftDecisions.AsNoTracking().ToDictionaryAsync(x=>x.DraftId,ct);
        var reviewer=await DecisionReaderAsync(Role.Prefet,Permissions.TeacherAttendanceValidate,ct);
        return rows.Select(x=>new LeadershipPayrollRow(x.Id,x.TeacherId,x.Month,x.Currency,x.Total,
            decisions.TryGetValue(x.Id,out var d)?d.Outcome:null,!decisions.ContainsKey(x.Id)&&CanDecide(reviewer,x.TeacherId,x.ProposedByUserId))).ToList();
    }

    private IQueryable<TeacherContractVersion> ApprovedContracts() =>
        from c in db.TeacherContractVersions.AsNoTracking() join v in db.TeacherContractDecisions.AsNoTracking() on c.Id equals v.ContractId
        where v.Outcome==TeachingDecision.Approved select c;
    public Task<LeadershipActionResult> ProposeContractAsync(TeacherContractInput input,CancellationToken ct=default)=>gate.RunAsync(async()=>
    {
        var year=await ItmYearAsync(true,ct);var actor=await ActorAsync(Permissions.PayrollManage,null,ct);
        Independent(actor,input.TeacherId);
        var staff=await db.Staff.AsNoTracking().FirstOrDefaultAsync(x=>x.Id==input.TeacherId,ct);
        if(input.EffectiveFrom<year.StartDate||staff is null||!StaffAttendanceRules.InActivity(staff,input.EffectiveFrom)||
            (!TeacherAccountService.TeachingFunction(staff.Function) && !await db.Users.AnyAsync(u=>u.StaffMemberId==staff.Id&&u.IsActive&&
                (u.Role==Role.Enseignant||u.Role==Role.Proviseur||u.Role==Role.Prefet),ct)))
            throw new DomainException("contrat","Personnel enseignant ou prise d'effet invalide pour l'année actuelle.");
        if(await db.TeacherContractVersions.AnyAsync(c=>c.TeacherId==input.TeacherId&&!db.TeacherContractDecisions.Any(d=>d.ContractId==c.Id),ct))
            throw new ConflictException("Une proposition de contrat reste à valider.");
        var latest=await ApprovedContracts().Where(x=>x.TeacherId==input.TeacherId).OrderByDescending(x=>x.EffectiveFrom).FirstOrDefaultAsync(ct);
        if(latest is not null&&(input.SupersedesId!=latest.Id||input.EffectiveFrom<=latest.EffectiveFrom)||latest is null&&input.SupersedesId!=null)
            throw new ConflictException("La nouvelle version doit succéder explicitement au dernier contrat approuvé.");
        var revision=(await db.TeacherContractVersions.Where(x=>x.TeacherId==input.TeacherId).MaxAsync(x=>(int?)x.Revision,ct)??0)+1;
        var item=new TeacherContractVersion{TeacherId=input.TeacherId,Revision=revision,Kind=input.Kind,Currency=(input.Currency??"").Trim().ToUpperInvariant(),
            Amount=input.Amount,RateUnit=input.RateUnit,EffectiveFrom=input.EffectiveFrom,EffectiveTo=input.EffectiveTo,SupersedesId=input.SupersedesId,ProposedByUserId=actor.Id};
        LeadershipTeachingRules.ValidateContract(item);db.TeacherContractVersions.Add(item);
        audit.Record("contrat.enseignant.propose","Personnel",input.TeacherId.ToString(),$"Version {revision} proposée sans paiement.");
        await db.SaveChangesAsync(ct);return new LeadershipActionResult(item.Id);
    },ct);
    public Task<LeadershipActionResult> DecideContractAsync(Guid id,LeadershipDecisionInput input,CancellationToken ct=default)=>gate.RunAsync(async()=>
    {
        Decision(input.Outcome);await ItmYearAsync(true,ct);var actor=await ActorAsync(Permissions.TeacherAttendanceValidate,Role.Prefet,ct);
        var item=await db.TeacherContractVersions.AsNoTracking().FirstOrDefaultAsync(c=>c.Id==id,ct)??throw new NotFoundException("Contrat introuvable.");
        Independent(actor,item.TeacherId,item.ProposedByUserId);
        if(await db.TeacherContractDecisions.AnyAsync(v=>v.ContractId==id,ct))throw new ConflictException("Contrat déjà décidé.");
        if(input.Outcome==TeachingDecision.Approved)
        {
            LeadershipTeachingRules.ValidateContract(item);
            var latest=await ApprovedContracts().Where(x=>x.TeacherId==item.TeacherId).OrderByDescending(x=>x.EffectiveFrom).FirstOrDefaultAsync(ct);
            if(latest is not null&&(item.SupersedesId!=latest.Id||item.EffectiveFrom<=latest.EffectiveFrom)||latest is null&&item.SupersedesId!=null)
                throw new ConflictException("Historique du contrat modifié avant validation.");
        }
        var v=new TeacherContractDecision{ContractId=id,ActorUserId=actor.Id,Outcome=input.Outcome,Reason=Reason(input.Reason)};
        db.TeacherContractDecisions.Add(v);audit.Record("contrat.enseignant.decision","Contrat",id.ToString(),$"{input.Outcome} : {v.Reason}");
        await db.SaveChangesAsync(ct);return new LeadershipActionResult(v.Id);
    },ct);
    public async Task<IReadOnlyList<ContractDraftRow>> PayrollPreviewAsync(Guid teacherId,DateOnly month,CancellationToken ct=default)
    {
        await ItmYearAsync(false,ct);
        if(!await EffectivePermissions.AllowsAsync(db,user,Permissions.PayrollManage,ct)&&
            !await EffectivePermissions.AllowsAsync(db,user,Permissions.TeacherAttendanceValidate,ct))
            throw new ForbiddenException("Brouillon de rémunération non autorisé.");
        if(month.Day!=1||month.Year>9998)throw new DomainException("mois","Sélectionnez le premier jour du mois.");
        var end=month.AddMonths(1).AddDays(-1);
        var contracts=await ApprovedContracts().Where(c=>c.TeacherId==teacherId&&c.EffectiveFrom<=end).OrderBy(c=>c.EffectiveFrom).ToListAsync(ct);
        var parts=new List<ContractDraftRow>();
        var deliveries=await ApprovedDeliveries().Where(x=>x.TeacherId==teacherId&&x.Date>=month&&x.Date<=end).ToListAsync(ct);
        for(var i=0;i<contracts.Count;i++)
        {
            var c=contracts[i];
            var next=i+1<contracts.Count?contracts[i+1].EffectiveFrom.AddDays(-1):end;
            var from=c.EffectiveFrom>month?c.EffectiveFrom:month;
            var until=c.EffectiveTo is { } d&&d<next?d:next;if(until>end)until=end;
            if(from>until)continue;
            var performed=deliveries.Where(d=>d.Date>=from&&d.Date<=until).Select(d=>new ApprovedTeachingCredit(d.SessionId,d.Date,d.Minutes)).ToList();
            var review=c.Kind==TeacherContractKind.FullTime&&(from!=month||until!=end);
            // Aucune proratisation ni retenue inventée ; une mensualité partielle doit être revue manuellement.
            var amount=c.Kind==TeacherContractKind.FullTime?(review?0m:c.Amount):LeadershipTeachingRules.PartTimeDraft(c,performed);
            parts.Add(new(c.Id,c.Revision,c.Kind,c.Currency,c.RateUnit,c.Amount,performed.Count,performed.Sum(x=>x.ActualMinutes),amount,review));
        }
        return parts;
    }
    public Task<TeacherPayrollDraftResult> CreatePayrollDraftAsync(TeacherPayrollDraftInput input,CancellationToken ct=default)=>gate.RunAsync(async()=>
    {
        await ItmYearAsync(true,ct);var actor=await ActorAsync(Permissions.PayrollManage,null,ct);
        Independent(actor,input.TeacherId);
        if(input.Month.Day!=1 || input.Month.Year>9998 || input.Month.AddMonths(1)>clock.Today)
            throw new DomainException("paie","Le mois doit être terminé avant de préparer une rémunération.");
        if(await db.TeacherPayrollDrafts.AnyAsync(d=>d.TeacherId==input.TeacherId&&d.Month==input.Month&&
            !db.TeacherPayrollDraftDecisions.Any(v=>v.DraftId==d.Id&&v.Outcome==TeachingDecision.Rejected),ct))
            throw new ConflictException("Brouillon en attente ou déjà validé pour ce mois.");
        var parts=await PayrollPreviewAsync(input.TeacherId,input.Month,ct);
        if(parts.Count==0||parts.Select(p=>p.Currency).Distinct().Count()!=1)
            throw new DomainException("paie","Contrat approuvé requis dans une seule devise ; aucune conversion automatique.");
        if(parts.Any(p=>p.RequiresManualReview)&&input.Adjustment<=0)
            throw new DomainException("paie","Un temps plein couvrant une fraction de mois requiert un montant explicite, sans proratisation automatique.");
        if(parts.All(p=>p.Kind==TeacherContractKind.PartTime)&&input.Adjustment!=0)
            throw new DomainException("paie","Temps partiel : rémunération basée uniquement sur les prestations validées.");
        if(decimal.Round(input.Adjustment,2)!=input.Adjustment||Math.Abs(input.Adjustment)>1000000000m)
            throw new DomainException("paie","Ajustement à deux décimales maximum.");
        var baseAmount=decimal.Round(parts.Sum(p=>p.DraftAmount),2,MidpointRounding.AwayFromZero);
        var total=baseAmount+input.Adjustment;
        if(total<0||total>1000000000m)throw new DomainException("paie","Montant final invalide.");
        // Snapshot indépendant de l'évolution ultérieure des contrats ou des prestations.
        var draft=new TeacherPayrollDraft{TeacherId=input.TeacherId,Month=input.Month,Currency=parts[0].Currency,
            CalculationSnapshot=JsonSerializer.Serialize(parts),BaseAmount=baseAmount,Adjustment=input.Adjustment,Total=total,
            Reason=Reason(input.Reason),ProposedByUserId=actor.Id};
        db.TeacherPayrollDrafts.Add(draft);audit.Record("paie.enseignant.brouillon","Personnel",input.TeacherId.ToString(),"Brouillon de rémunération, aucun paiement exécuté.");
        await db.SaveChangesAsync(ct);return new TeacherPayrollDraftResult(draft.Id,baseAmount,input.Adjustment,total,draft.Currency);
    },ct);

    public Task<LeadershipActionResult> DecidePayrollDraftAsync(Guid id,LeadershipDecisionInput input,CancellationToken ct=default)=>gate.RunAsync(async()=>
    {
        Decision(input.Outcome);await ItmYearAsync(true,ct);var actor=await ActorAsync(Permissions.TeacherAttendanceValidate,Role.Prefet,ct);
        var draft=await db.TeacherPayrollDrafts.AsNoTracking().FirstOrDefaultAsync(d=>d.Id==id,ct)??throw new NotFoundException("Brouillon introuvable.");
        Independent(actor,draft.TeacherId,draft.ProposedByUserId);
        if(await db.TeacherPayrollDraftDecisions.AnyAsync(v=>v.DraftId==id,ct))throw new ConflictException("Brouillon déjà décidé.");
        // Une validation ne crée ni ligne de paie comptable ni reçu. Contrôler qu'aucun élément n'a évolué depuis le brouillon.
        if(input.Outcome==TeachingDecision.Approved)
        {
            var current=await PayrollPreviewAsync(draft.TeacherId,draft.Month,ct);
            if(JsonSerializer.Serialize(current)!=draft.CalculationSnapshot)
                throw new ConflictException("Contrat ou prestations modifiés : refusez ce brouillon et préparez-en un nouveau.");
        }
        var item=new TeacherPayrollDraftDecision{DraftId=id,ActorUserId=actor.Id,Outcome=input.Outcome,Reason=Reason(input.Reason)};
        db.TeacherPayrollDraftDecisions.Add(item);audit.Record("paie.enseignant.decision","BrouillonPaie",id.ToString(),$"{input.Outcome} (aucun paiement).");
        await db.SaveChangesAsync(ct);return new LeadershipActionResult(item.Id);
    },ct);
}
