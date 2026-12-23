using Scolia.Bureau.Api;
using Scolia.Bureau.ViewModels;
using Xunit;

namespace Scolia.Bureau.Tests;

public sealed class StudentDossierYearTests
{
    private static EnrollmentDto Row(string year, string status, int dateYear) =>
        new(Guid.NewGuid(), Guid.NewGuid(), year, Guid.NewGuid(), "INF1", "Promotion fictive",
            new DateOnly(dateYear, 9, 1), status, null, null, false);

    [Fact]
    public void Current_school_year_is_used_even_when_another_year_has_an_active_enrollment()
    {
        var current = Row("2026-2027", "Suspendu", 2026);
        var future = Row("2027-2028", "Actif", 2027);
        var previous = Row("2025-2026", "Actif", 2025);
        Assert.Equal(current.Id, StudentDetailPage.OperationalEnrollment([future, previous, current], "2026-2027")!.Id);
    }

    [Fact]
    public void Historical_enrollment_cannot_be_selected_for_current_year_operations()
    {
        var previous = Row("2025-2026", "Actif", 2025);
        Assert.Null(StudentDetailPage.OperationalEnrollment([previous], "2026-2027"));
    }

    [Fact]
    public void When_no_current_year_is_reported_latest_active_year_is_chosen()
    {
        var old = Row("2025-2026", "Actif", 2025);
        var newer = Row("2026-2027", "Actif", 2026);
        Assert.Equal(newer.Id, StudentDetailPage.OperationalEnrollment([old, newer], null)!.Id);
    }
}
