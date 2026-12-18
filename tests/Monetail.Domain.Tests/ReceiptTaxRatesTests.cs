using Monetail.Domain.Receipts;
using Xunit;

namespace Monetail.Domain.Tests;

public sealed class ReceiptTaxRatesTests
{
    private static readonly DateOnly Start = new(2026, 12, 10);
    private static readonly DateOnly End = new(2026, 12, 18);

    [Theory]
    [InlineData(0, true)]
    [InlineData(1, false)]
    [InlineData(3, false)]
    public void WithinOneCategoryOverlapsIncludeTheBoundaryDayButAllowGaps(int daysAfterEnd, bool expected)
    {
        TaxRatePeriod[] history =
        [
            new("Standard", End.AddDays(daysAfterEnd), null, 8m),
            new("Standard", Start, End, 10m)
        ];

        Assert.Equal(expected, ReceiptTaxRates.HasOverlappingPeriods(history));
    }

    [Fact]
    public void AnOpenEndedPeriodOverlapsLaterRowsOfItsOwnCategoryOnly()
    {
        var open = new TaxRatePeriod("ReducedFood", Start, null, 8m);

        Assert.False(ReceiptTaxRates.HasOverlappingPeriods([]));
        Assert.False(ReceiptTaxRates.HasOverlappingPeriods([open, new("ReducedNewspaper", Start, null, 8m)]));
        Assert.True(ReceiptTaxRates.HasOverlappingPeriods([new("ReducedFood", End, End, 0m), open]));
    }

    [Fact]
    public void UsesBothPeriodEndsAndDeduplicatesTheSameRateAcrossCategories()
    {
        TaxRatePeriod[] history =
        [
            new("Standard", Start, End, 0m),
            new("ReducedFood", Start, null, 8m),
            new("ReducedNewspaper", End, End, 8m),
            new("Exempt", Start, null, null)
        ];

        Assert.True(ReceiptTaxRates.TaxedOn(Start, history).SetEquals([0m, 8m]));
        Assert.True(ReceiptTaxRates.TaxedOn(End, history).SetEquals([0m, 8m]));
        Assert.True(ReceiptTaxRates.TaxedOn(End.AddDays(1), history).SetEquals([8m]));
        Assert.Empty(ReceiptTaxRates.TaxedOn(Start.AddDays(-1), history));
    }

    [Fact]
    public void NonTaxableIsAlwaysAllowedButZeroNeedsApplicableHistory()
    {
        var noRates = ReceiptTaxRates.TaxedOn(Start, []);
        var zeroRate = ReceiptTaxRates.TaxedOn(Start, [new("Standard", Start, End, 0m)]);

        Assert.True(ReceiptTaxRates.IsAllowed(null, noRates));
        Assert.False(ReceiptTaxRates.IsAllowed(0m, noRates));
        Assert.True(ReceiptTaxRates.IsAllowed(0m, zeroRate));
        Assert.False(ReceiptTaxRates.IsAllowed(10m, zeroRate));
    }

    [Fact]
    public void InitialRateDistinguishesMissingHistoryFromNonTaxableAndZero()
    {
        TaxRatePeriod[] history =
        [
            new("Standard", Start, End, 0m),
            new("ReducedNewspaper", Start, End, null)
        ];

        Assert.Equal((false, (decimal?)null), ReceiptTaxRates.InitialOn("ReducedFood", Start, history));
        Assert.Equal((true, (decimal?)null), ReceiptTaxRates.InitialOn("ReducedNewspaper", Start, history));
        Assert.Equal((true, (decimal?)0m), ReceiptTaxRates.InitialOn("Standard", End, history));
        Assert.Equal((false, (decimal?)null), ReceiptTaxRates.InitialOn("Standard", End.AddDays(1), history));
        Assert.Equal((false, (decimal?)null), ReceiptTaxRates.InitialOn("Standard", null, history));
        Assert.Equal((true, (decimal?)null), ReceiptTaxRates.InitialOn("Exempt", null, []));
    }
}
