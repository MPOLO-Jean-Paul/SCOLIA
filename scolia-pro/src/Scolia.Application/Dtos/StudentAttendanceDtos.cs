namespace Scolia.Application.Dtos;

public sealed record DailyAttendancePromotion(Guid Id, string Code, string Name);
public sealed record DailyAttendancePromotions(Guid SchoolId, Guid AcademicYearId, DateOnly Today,
    IReadOnlyList<DailyAttendancePromotion> Promotions);
public sealed record DailyAttendanceRow(string RowToken, string FullName, string? Status, bool Excluded);
public sealed record DailyAttendanceSheet(Guid SchoolId, Guid AcademicYearId, Guid PromotionId, DateOnly Date,
    Guid? DayId, long Revision, string RosterFingerprint, bool Finalized, bool CanWrite, bool YearOpen,
    IReadOnlyList<DailyAttendanceRow> Rows);
public sealed record DailyAttendanceChange(string RowToken, string Status);
public sealed record DailyAttendanceInput(Guid OperationId, Guid SchoolId, Guid AcademicYearId, DateOnly Date,
    Guid? ExpectedDayId, long ExpectedRevision, string RosterFingerprint, bool Finalize,
    IReadOnlyList<DailyAttendanceChange> Changes);
public sealed record DailyAttendanceReceipt(Guid OperationId, Guid DayId, DateOnly Date, long Revision, bool Finalized);
