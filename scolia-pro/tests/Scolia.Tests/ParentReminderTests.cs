using Scolia.Application.Services;
using Scolia.Domain.Finance;
using Scolia.Domain.School;

namespace Scolia.Tests;

public sealed class ParentReminderTests
{
    [Fact]
    public void Two_fees_in_same_month_or_fixed_fee_are_not_two_overdue_months()
    {
        var january = new FeeLineInput(Guid.NewGuid(), "Janvier", 100, new DateOnly(2026, 1, 6), 1);
        var january2 = new FeeLineInput(Guid.NewGuid(), "Frais mensuel janvier", 20, new DateOnly(2026, 1, 12), 2);
        var exam = new FeeLineInput(Guid.NewGuid(), "Examen", 50, new DateOnly(2026, 2, 6), 3, Kind: FeeKind.Examen);
        var february = new FeeLineInput(Guid.NewGuid(), "Février", 100, new DateOnly(2026, 2, 6), 4);
        var march = new FeeLineInput(Guid.NewGuid(), "Mars", 100, new DateOnly(2026, 3, 6), 5);
        var asOf = new DateOnly(2026, 2, 15);
        var none = new Dictionary<Guid, decimal>();
        Assert.Equal(1, ReportService.OverdueMonthlyCount(StudentAccount.Compute([january, january2, exam, march], none, none, asOf)));
        Assert.Equal(2, ReportService.OverdueMonthlyCount(StudentAccount.Compute([january, january2, exam, february, march], none, none, asOf)));
        Assert.Equal(1, ReportService.OverdueMonthlyCount(StudentAccount.Compute([january, february], new Dictionary<Guid, decimal> { [january.FeeItemId] = 100 }, none, asOf)));
        Assert.Equal(2, ReportService.OverdueMonthlyCount(StudentAccount.Compute([january, february], none, new Dictionary<Guid, decimal> { [january.FeeItemId] = 90 }, asOf)));
    }
}
