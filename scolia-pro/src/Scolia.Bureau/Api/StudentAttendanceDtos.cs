namespace Scolia.Bureau.Api;
public sealed record DailyAttendancePromotionDto(Guid Id, string Code, string Name);
public sealed record DailyAttendancePromotionsDto(Guid SchoolId, Guid AcademicYearId, DateOnly Today, IReadOnlyList<DailyAttendancePromotionDto> Promotions);
public sealed record DailyAttendanceRowDto(string RowToken, string FullName, string? Status, bool Excluded);
public sealed record DailyAttendanceSheetDto(Guid SchoolId, Guid AcademicYearId, Guid PromotionId, DateOnly Date, Guid? DayId,
    long Revision, string RosterFingerprint, bool Finalized, bool CanWrite, bool YearOpen, IReadOnlyList<DailyAttendanceRowDto> Rows,
    bool Pending = false, bool OfflineTemplate = false, DateOnly? SourceDate = null);
public sealed record DailyAttendanceChangeDto(string RowToken, string Status);
public sealed record DailyAttendanceInputDto(Guid OperationId, Guid SchoolId, Guid AcademicYearId, DateOnly Date, Guid? ExpectedDayId,
    long ExpectedRevision, string RosterFingerprint, bool Finalize, IReadOnlyList<DailyAttendanceChangeDto> Changes);
public sealed record DailyAttendanceReceiptDto(Guid OperationId, Guid DayId, DateOnly Date, long Revision, bool Finalized);
