namespace Scolia.Application.Dtos;

public sealed record WeeklySlotInput(Guid CourseId, int Day, int StartMinute, int EndMinute);
public sealed record WeeklySlotDto(Guid Id, Guid CourseId, string Course, string Promotion, int Day, int StartMinute, int EndMinute);
public sealed record WeeklySlotCancel(string Reason);
