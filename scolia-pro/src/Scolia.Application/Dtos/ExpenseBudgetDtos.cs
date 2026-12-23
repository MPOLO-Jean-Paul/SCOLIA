namespace Scolia.Application.Dtos;

public sealed record ExpenseBudgetInput(Guid AcademicYearId, string Category, decimal? Amount, long? ExpectedVersion, string? Reason);
public sealed record ExpenseBudgetLineDto(string Category, decimal? Budget, decimal Actual, decimal? Remaining, long? Version);
public sealed record ExpenseBudgetReportDto(Guid AcademicYearId, string AcademicYear, string CurrencySymbol, bool CanEdit,
    decimal Planned, decimal Actual, decimal Unbudgeted, IReadOnlyList<ExpenseBudgetLineDto> Lines);
