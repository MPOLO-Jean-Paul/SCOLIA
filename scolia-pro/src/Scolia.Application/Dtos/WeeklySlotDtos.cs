using Scolia.Domain.Academics;
using Scolia.Domain.Deliberation;

namespace Scolia.Application.Dtos;

public sealed record WeeklySlotInput(Guid CourseId, int Day, int StartMinute, int EndMinute);
public sealed record WeeklySlotDto(Guid Id, Guid CourseId, string Course, string Promotion, int Day, int StartMinute, int EndMinute, DateOnly? WeekStart = null, string? Room = null, Guid? JointSessionId = null, CourseSemester? Semester = null);
public sealed record WeeklySlotCancel(string Reason);

public sealed record WeeklyPlanInput(DateOnly WeekStart, int Day, int StartMinute, int EndMinute, string Room,
    CourseSemester Semester, IReadOnlyList<Guid> CourseIds);
public sealed record WeeklyPlanRow(Guid Id, Guid SessionId, Guid CourseId, Guid PromotionId, string Promotion, string Course,
    Guid TeacherId, string Teacher, string? Section, string? Approach, CourseSemester CourseSemester, CourseSemester? PlanningSemester,
    DateOnly? WeekStart, int Day, int StartMinute, int EndMinute, string? Room);
public sealed record TimetableGridInput(IReadOnlyList<TimetableBlock> Blocks);
public sealed record WeeklyPlanDto(DateOnly WeekStart, DateOnly WeekEnd, IReadOnlyList<TimetableBlock> Grid, IReadOnlyList<WeeklyPlanRow> Rows);
public sealed record WeeklyCatalogueRow(Guid CourseId,Guid PromotionId,string Promotion,string Course,Guid TeacherId,string Teacher,
    string? Section,string? Approach,CourseSemester Semester);
