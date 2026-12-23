using Monetail.Domain.Analytics;
using Monetail.Domain.Balances;
using Xunit;

namespace Monetail.Domain.Tests;

public sealed class BalanceReportValueTests
{
    private static readonly DateOnly JanuaryEnd = new(2026, 1, 31);
    private static readonly (DateOnly Day, long? Balance, long? Valuation)[] History =
    [
        (new(2026, 2, 1), 900, 90),
        (new(2025, 12, 25), 0, -10),
        (JanuaryEnd, 0, 0),
        (new(2025, 12, 31), null, -12),
        (new(2025, 12, 2), 750, 50),
        (new(2026, 1, 1), 800, null)
    ];

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public void BalanceModesPreferActualMonthEndEvenIfZeroThenUseTheExistingEstimate(bool valuationMode, bool allowsValuation)
    {
        var payment = new Guid("11111111-1111-4111-8111-111111111111");
        var estimate = BalanceEstimateCalculator.Calculate(payment, JanuaryEnd,
            [new(payment, JanuaryEnd.AddDays(-1), 100), new(payment, JanuaryEnd, 0)],
            [new(Guid.Empty, JanuaryEnd.ToDateTime(TimeOnly.MaxValue), payment, 40)], []);
        Assert.Equal((BalanceEstimateStatus.Calculated, (long?)60), estimate);
        Assert.Equal(0L, BalanceReportValue.ForMonth(valuationMode, allowsValuation, JanuaryEnd, estimate.Amount, History));

        (DateOnly Day, long? Balance, long? Valuation)[] noMonthEndBalance =
            [(JanuaryEnd, null, 15), (JanuaryEnd.AddDays(-1), 100, null)];
        Assert.Equal(60L, BalanceReportValue.ForMonth(valuationMode, allowsValuation, JanuaryEnd, estimate.Amount, noMonthEndBalance));
        Assert.Equal(0L, BalanceReportValue.ForMonth(valuationMode, allowsValuation, JanuaryEnd, 0, noMonthEndBalance));
        Assert.Null(BalanceReportValue.ForMonth(valuationMode, allowsValuation, JanuaryEnd, null, noMonthEndBalance));
    }

    [Fact]
    public void MonthlyValuationIncludesMonthEndAndCarriesLatestNonNullValueButNeverUsesTheEstimate()
    {
        Assert.Equal(0L, BalanceReportValue.ForMonth(true, true, JanuaryEnd, 500, History));
        Assert.Equal(-12L, BalanceReportValue.ForMonth(true, true, JanuaryEnd, 500,
            [(new(2025, 12, 25), null, -12), (JanuaryEnd, 45, null), (new(2026, 2, 1), null, 90)]));
        Assert.Null(BalanceReportValue.ForMonth(true, true, JanuaryEnd, 500, [(JanuaryEnd, 45, null)]));
    }

    [Theory]
    [InlineData(false, false, 0L)]
    [InlineData(false, true, 0L)]
    [InlineData(true, false, 0L)]
    [InlineData(true, true, -12L)]
    public void PreviousDecemberUsesLastActualValueOfTheSelectedColumn(bool valuationMode, bool allowsValuation, long expected)
    {
        Assert.Equal(expected, BalanceReportValue.ForPreviousDecember(valuationMode, allowsValuation, JanuaryEnd.Year, History));
        Assert.Null(BalanceReportValue.ForPreviousDecember(valuationMode, allowsValuation, JanuaryEnd.Year,
            [(new(2025, 11, 30), 10, 40), (new(2026, 1, 1), 20, 50)]));
    }

    [Fact]
    public void PreviousDecemberDoesNotSubstituteTheOtherColumnOrEarlierMonths()
    {
        (DateOnly Day, long? Balance, long? Valuation)[] onlyDecemberBalance =
            [(new(2025, 11, 30), 10, 40), (new(2025, 12, 28), 0, null)];
        Assert.Null(BalanceReportValue.ForPreviousDecember(true, true, 2026, onlyDecemberBalance));
        Assert.Equal(40L, BalanceReportValue.ForMonth(true, true, new(2025, 12, 31), null, onlyDecemberBalance));
        Assert.Null(BalanceReportValue.ForPreviousDecember(false, true, 2026,
            [(new(2025, 11, 30), 10, 40), (new(2025, 12, 31), null, 0)]));
        Assert.Equal(0L, BalanceReportValue.ForPreviousDecember(true, true, 2026, [(new(2025, 12, 1), null, 0)]));
    }

    [Fact]
    public void CommonMonthUsesTheLatestCompletedMonthWithAnyValue()
    {
        var september = new DateOnly(2026, 9, 30);
        var october = new DateOnly(2026, 10, 31);
        // 9月は全行、10月は1行だけ0円。前年基準や他行の欠測は候補から外す理由にしない。
        DateOnly[] available = [october, new(2025, 12, 31), new(2026, 11, 15), september];
        Assert.Equal(october, BalanceReportValue.ComparisonMonthEnd(2026, new(2026, 11, 30), available));
        Assert.Equal(september, BalanceReportValue.ComparisonMonthEnd(2026, new(2026, 10, 30), available));
        Assert.Equal(october, BalanceReportValue.ComparisonMonthEnd(2026, october, available));
        Assert.Null(BalanceReportValue.ComparisonMonthEnd(2026, new(2026, 1, 30), available));
        Assert.Null(BalanceReportValue.ComparisonMonthEnd(2026, october, []));
        Assert.Null(BalanceReportValue.ComparisonMonthEnd(2027, october, available));
    }

    [Theory]
    [InlineData(60L, 100L, -40L)]
    [InlineData(0L, -10L, 10L)]
    [InlineData(100L, 100L, 0L)]
    [InlineData(null, 100L, null)]
    [InlineData(0L, null, null)]
    [InlineData(long.MaxValue, 0L, long.MaxValue)]
    [InlineData(long.MinValue, 0L, long.MinValue)]
    [InlineData(long.MaxValue, -1L, null)]
    [InlineData(long.MinValue, 1L, null)]
    public void YearOverYearRequiresBothAmountsAndAnInt64Difference(long? current, long? previous, long? expected)
    {
        Assert.Equal(expected, BalanceReportValue.YearOverYearChange(current, previous));
    }

    [Fact]
    public void TotalRequiresAtLeastOneRowAndAllTargetAmounts()
    {
        Assert.Null(BalanceReportValue.CompleteTotal([]));
        Assert.Null(BalanceReportValue.CompleteTotal([100, null]));
        Assert.Equal(0L, BalanceReportValue.CompleteTotal([0]));
        Assert.Equal(0L, BalanceReportValue.CompleteTotal([100, -100]));
    }

    [Theory]
    [InlineData(long.MaxValue, 1L, -1L)]
    [InlineData(long.MinValue, -1L, 1L)]
    public void TotalChecksTheFinalRangeNotTheInputOrder(long limit, long beyond, long offset)
    {
        Assert.Null(BalanceReportValue.CompleteTotal([limit, beyond]));
        Assert.Equal(limit, BalanceReportValue.CompleteTotal([limit, beyond, offset]));
        Assert.Equal(limit, BalanceReportValue.CompleteTotal([offset, beyond, limit]));
    }

    [Fact]
    public void YearOverYearTotalUsesRowChangesNotTheDifferenceOfColumnTotals()
    {
        var outsideRange = BalanceReportValue.YearOverYearChange(long.MaxValue, -1);
        var opposite = BalanceReportValue.YearOverYearChange(-1, 0);
        Assert.Null(BalanceReportValue.CompleteTotal([outsideRange, opposite]));

        // 月次合計は範囲外でも、各行の差額が有効なら前年比合計を算出できる。
        Assert.Null(BalanceReportValue.CompleteTotal([long.MaxValue, 1]));
        var unchanged = BalanceReportValue.YearOverYearChange(long.MaxValue, long.MaxValue);
        var increase = BalanceReportValue.YearOverYearChange(1, 0);
        Assert.Equal(1L, BalanceReportValue.CompleteTotal([unchanged, increase]));
    }

    [Fact]
    public void CompletedYearAlwaysUsesDecemberEvenWhenAllItsAmountsAreMissing()
    {
        var december = new DateOnly(2026, 12, 31);
        Assert.Equal(december, BalanceReportValue.ComparisonMonthEnd(2026, december, []));
        Assert.Equal(december, BalanceReportValue.ComparisonMonthEnd(2026, new(2027, 1, 1), [new(2026, 11, 30)]));
        Assert.Equal(DateOnly.MaxValue, BalanceReportValue.ComparisonMonthEnd(9999, DateOnly.MaxValue, []));
    }
}
