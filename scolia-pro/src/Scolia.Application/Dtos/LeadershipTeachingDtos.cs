using Scolia.Domain.Academics;
using Scolia.Domain.Deliberation;

namespace Scolia.Application.Dtos;
public sealed record DelegationInput(Guid SessionId, Guid DelegateTeacherId, string Reason);
public sealed record LeadershipDecisionInput(TeachingDecision Outcome,string Reason);
public sealed record DeliveryInput(Guid SessionId,int ActualMinutes,string Topic);
public sealed record DailyTeacherValidationInput(Guid TeacherId,DateOnly Date,TeacherDayOutcome Outcome,string Reason,Guid? DelegationId=null);
public sealed record TeacherContractInput(Guid TeacherId,TeacherContractKind Kind,string Currency,decimal Amount,TeacherRateUnit RateUnit,
    DateOnly EffectiveFrom,DateOnly? EffectiveTo=null,Guid? SupersedesId=null);
public sealed record LeadershipActionResult(Guid Id);
public sealed record LeadershipDelegationRow(Guid Id,Guid SessionId,DateOnly Date,Guid OriginalTeacherId,Guid DelegateTeacherId,string Reason,
    TeachingDecision? Decision,bool CanDecide=false);
public sealed record LeadershipDeliveryRow(Guid Id,Guid SessionId,Guid TeacherId,DateOnly Date,int Minutes,string Topic,TeachingDecision? Decision,bool CanDecide=false);
public sealed record CourseProgressRow(Guid CourseId,Guid PromotionId,string Promotion,string? Section,string? Approach,
    string Course,CourseSemester Semester,decimal OfficialMinutes,int ScheduledMinutes,int DeclaredMinutes,int ValidatedMinutes,
    decimal? PlannedPercent,decimal? ValidatedPercent,decimal PlannedRemaining,decimal PlannedExcess,decimal ValidatedRemaining,decimal ValidatedExcess);
public sealed record ContractDraftRow(Guid ContractId,int Revision,TeacherContractKind Kind,string Currency,TeacherRateUnit RateUnit,
    decimal Rate,int ValidatedSessions,int ValidatedMinutes,decimal DraftAmount,bool RequiresManualReview);

public sealed record TeacherPayrollDraftInput(Guid TeacherId,DateOnly Month,decimal Adjustment,string Reason);
public sealed record TeacherPayrollDraftResult(Guid Id,decimal BaseAmount,decimal Adjustment,decimal Total,string Currency);

public sealed record LeadershipStaffOption(Guid Id,string Name,bool CanValidate=false);
public sealed record LeadershipContractRow(Guid Id,Guid TeacherId,int Revision,TeacherContractKind Kind,string Currency,decimal Amount,TeacherRateUnit RateUnit,
    DateOnly EffectiveFrom,DateOnly? EffectiveTo,Guid? SupersedesId,TeachingDecision? Decision,bool CanDecide=false);
public sealed record LeadershipPayrollRow(Guid Id,Guid TeacherId,DateOnly Month,string Currency,decimal Total,TeachingDecision? Decision,bool CanDecide=false);
