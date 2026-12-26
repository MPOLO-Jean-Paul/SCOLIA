namespace Scolia.Bureau.Api;

public sealed record NativeAttendanceZoneDto(Guid SchoolId, Guid? Version, double? Latitude, double? Longitude,
    int? RadiusMeters, double? AccuracyMeters, DateTime? UpdatedUtc);
public sealed record NativeAttendanceStatusDto(Guid SchoolId, Guid? ZoneVersion, int? RadiusMeters,
    string? StaffName, bool Active, StaffDayDto? Today);
public sealed record NativeAttendancePositionDto(double DistanceMeters, double AccuracyMeters, int RadiusMeters);
