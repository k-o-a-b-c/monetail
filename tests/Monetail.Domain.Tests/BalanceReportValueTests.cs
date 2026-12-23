using Monetail.Domain.Analytics;
using Xunit;

namespace Monetail.Domain.Tests;

public sealed class BalanceReportValueTests
{
    private static readonly DateOnly ReportDate = new(2026, 1, 31);
    private static readonly (DateOnly Day, long? Valuation)[] History =
    [
        (new(2026, 2, 1), 90),
        (new(2025, 12, 25), -10),
        (ReportDate, 0),
        (new(2025, 12, 31), null),
        (new(2025, 12, 2), 50),
        (new(2026, 1, 1), null)
    ];

    [Theory]
    [InlineData(false, false, 0L)]
    [InlineData(false, true, null)]
    [InlineData(true, false, -12L)]
    public void OtherModesUseResolvedBalancesEvenWithValuationHistory(bool valuationMode, bool allowsValuation, long? balance)
    {
        Assert.Equal(balance, BalanceReportValue.ForMonth(valuationMode, allowsValuation, balance, ReportDate, History));
        Assert.Equal(balance, BalanceReportValue.ForPreviousDecember(valuationMode, allowsValuation, balance, ReportDate.Year, History));
    }

    [Fact]
    public void MonthlyValuationSkipsMissingEntriesAndIncludesTheReferenceDay()
    {
        Assert.Equal(-10L, BalanceReportValue.ForMonth(true, true, 500, new(2026, 1, 30), History));
        Assert.Equal(0L, BalanceReportValue.ForMonth(true, true, 500, ReportDate, History));
        Assert.Null(BalanceReportValue.ForMonth(true, true, 500, new(2025, 12, 1), History));
    }

    [Fact]
    public void OnlyValuationsInPreviousDecemberCanBecomeTheBasis()
    {
        Assert.Equal(-10L, BalanceReportValue.ForPreviousDecember(true, true, 500, ReportDate.Year, History));
        (DateOnly Day, long? Valuation)[] noDecemberValue =
        [
            (new(2025, 11, 30), 40),
            (new(2025, 12, 28), null),
            (new(2026, 1, 1), 50)
        ];
        Assert.Null(BalanceReportValue.ForPreviousDecember(true, true, 500, ReportDate.Year, noDecemberValue));
        Assert.Equal(40L, BalanceReportValue.ForMonth(true, true, 500, new(2025, 12, 31), noDecemberValue));
        Assert.Equal(0L, BalanceReportValue.ForPreviousDecember(true, true, null, ReportDate.Year, [(new(2025, 12, 1), 0L)]));
    }
}
