namespace Scolia.Bureau.Api;

/// <summary>Classeur de transfert anonyme, sans identité nominative ni cote vide.</summary>
public sealed record MarkTransferRow(Guid PromotionId, Guid CourseId, Guid EnrollmentId, string Code,
    string Kind, decimal Value, decimal MaxScore, string Promotion, string Course);
public sealed record MarkTransferRequest(int SchemaVersion, string AcademicYear, Guid TeacherId,
    IReadOnlyList<MarkTransferRow> Rows, bool Apply = false);
public sealed record MarkTransferLineResult(int Line, string Code, Guid CourseId, string Kind, decimal Value,
    string Status, decimal? Previous, string? Message = null);
public sealed record MarkTransferResult(bool Applied, int Saved, int Ready, int Unchanged, int Problems,
    IReadOnlyList<MarkTransferLineResult> Lines);
