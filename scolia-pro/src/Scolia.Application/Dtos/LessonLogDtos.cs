namespace Scolia.Application.Dtos;
public sealed record LessonLogInput(Guid RequestId, DateOnly Date, int Minutes, string Topic);
public sealed record LessonLogRow(Guid Id, DateOnly Date, int Minutes, string Topic);
public sealed record LessonLogDto(decimal PlannedHours, int CompletedMinutes, IReadOnlyList<LessonLogRow> Sessions);
