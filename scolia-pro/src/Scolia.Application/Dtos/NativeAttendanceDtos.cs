namespace Scolia.Application.Dtos;

public sealed record NativeLocationFix(double Latitude, double Longitude, double Accuracy, long MeasuredAt);
public sealed record NativeAttendanceZoneDto(Guid SchoolId, Guid? Version, double? Latitude, double? Longitude,
    int? RadiusMeters, double? AccuracyMeters, DateTime? UpdatedUtc);
public sealed record NativeAttendanceZoneInput(Guid SchoolId, Guid? ExpectedVersion, int RadiusMeters,
    NativeLocationFix? Fix, string? CurrentPassword);
public sealed record NativeAttendanceStatusDto(Guid SchoolId, Guid? ZoneVersion, int? RadiusMeters,
    string? StaffName, bool Active, StaffDayDto? Today);
public sealed record NativeAttendancePositionInput(Guid SchoolId, Guid ZoneVersion, NativeLocationFix? Fix);
public sealed record NativeAttendancePositionDto(double DistanceMeters, double AccuracyMeters, int RadiusMeters);
public sealed record NativeAttendanceLinkInput(Guid SchoolId, Guid? StaffMemberId, string? CurrentPassword);
