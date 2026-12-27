using Scolia.Bureau.Api;
using Scolia.Bureau.ViewModels;

namespace Scolia.Bureau.Tests;

public sealed class ReceiptJournalFilterTests
{
    [Theory]
    [InlineData("grace INF1 A12B3C", true)]
    [InlineData("TX-654 MUKENDI", true)]
    [InlineData("A12X", false)]
    public void Search_is_accent_insensitive_and_combines_disjoint_terms(string term, bool expected)
    {
        var row = new ReceiptRowDto(Guid.NewGuid(), "REC-01", new DateOnly(2026, 12, 23),
            "A12B3C", "MUKENDI Grâce", "INF1", 55000m, "Mobile Money", "Valide", "Test", "tx-654");
        Assert.Equal(expected, ReceiptJournalFilter.MatchesSearch(row, term));
    }

    [Theory]
    [InlineData("Mobile Money", "MobileMoney", true)]
    [InlineData("Espèces", "Especes", true)]
    [InlineData("Chèque", "MobileMoney", false)]
    public void Local_and_remote_payment_methods_match(string actual, string expected, bool matches) =>
        Assert.Equal(matches, ReceiptJournalFilter.MatchesMethod(actual, expected));

    [Theory]
    [InlineData("Annulé", true)]
    [InlineData("Annule", true)]
    [InlineData("Validé", false)]
    [InlineData(null, false)]
    public void Cancellation_is_recognized_for_translated_and_enum_statuses(string? status, bool expected) =>
        Assert.Equal(expected, ReceiptJournalFilter.IsCancelled(status));
}
