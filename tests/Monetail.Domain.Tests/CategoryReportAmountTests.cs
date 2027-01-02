using Monetail.Domain.Analytics;
using Monetail.Domain.Receipts;
using Xunit;

namespace Monetail.Domain.Tests;

public sealed class CategoryReportAmountTests
{
    private static long? Total(IEnumerable<long> amounts)
    {
        var year = new CategoryReportYear(onePerson: false);
        foreach (var amount in amounts)
            year.Add(1, amount);
        return year.Annual;
    }

    private static long? ShareTotal(IEnumerable<decimal> amounts)
    {
        var year = new CategoryReportYear(onePerson: true);
        foreach (var amount in amounts)
            year.AddShare(1, amount);
        return year.Annual;
    }

    [Fact]
    public void YearUsesOriginalGroupsEvenWhenMonthOverflowsOrRounds()
    {
        var ordinary = new CategoryReportYear(false);
        ordinary.Add(1, long.MaxValue);
        ordinary.Add(1, 1);
        ordinary.Add(12, -1);
        Assert.Null(ordinary.Month(1));
        Assert.Equal(-1L, ordinary.Month(12));
        Assert.Equal(long.MaxValue, ordinary.Annual);

        var share = new CategoryReportYear(true);
        share.AddShare(1, 0.5m);
        share.AddShare(12, 0.5m);
        Assert.Equal(1L, share.Month(1));
        Assert.Equal(1L, share.Month(12));
        Assert.Equal(1L, share.Annual);
    }

    [Fact]
    public void MatchesPeopleBeforeCombiningNetAmountsByRate()
    {
        var a = Guid.NewGuid();
        var b = Guid.NewGuid();
        var both = new HashSet<Guid> { a, b };
        var one = new HashSet<Guid> { a };
        var none = new HashSet<Guid>();
        (decimal NetAmount, decimal? TaxRate, IReadOnlySet<Guid> People)[] details =
            [(19m, 10m, both), (19m, 10m, one), (5m, null, none)];

        long Group(IReadOnlySet<Guid> selected, bool exact) => CategoryReportAmount.ForReceiptGroup(
            TaxInclusionMode.Exclusive, TaxRoundingMode.Floor,
            details.Where(d => DetailPersonFilter.Matches(selected, d.People, exact))
                .Select(d => (d.NetAmount, d.TaxRate)));

        Assert.Equal(41L, Group(one, false));
        Assert.Equal(20L, Group(one, true));
        Assert.Equal(20L, Group(both, true));
        Assert.Equal(46L, Group(none, false));
        Assert.Equal(5L, Group(none, true));
        Assert.Equal(0L, Group(new HashSet<Guid> { Guid.NewGuid() }, false));
        var separate = CategoryReportAmount.ForReceiptGroup(TaxInclusionMode.Exclusive, TaxRoundingMode.Floor, [(19m, 10m)]);
        Assert.Equal(40L, Total([separate, separate]));
    }

    [Theory]
    [InlineData(-30, 10, -20)]
    [InlineData(5, 0, 5)]
    [InlineData(-5, 0, -5)]
    [InlineData(5, -10, -5)]
    public void UsesSavedSignWithoutClassifyingByAmount(int first, int second, long expected)
    {
        var actual = CategoryReportAmount.ForReceiptGroup(TaxInclusionMode.Inclusive, TaxRoundingMode.Floor,
            [(first, 10m), (second, null)]);
        Assert.Equal(expected, actual);
    }

    [Theory]
    [InlineData(TaxInclusionMode.Exclusive, TaxRoundingMode.Floor, -5)]
    [InlineData(TaxInclusionMode.Exclusive, TaxRoundingMode.HalfUp, -3)]
    [InlineData(TaxInclusionMode.Inclusive, TaxRoundingMode.Floor, -4)]
    public void KeepsRateBucketsAndParentReceiptSettings(TaxInclusionMode inclusion, TaxRoundingMode rounding, long expected)
    {
        // 10%の+6円、8%の−6円、0%の−5円、非課税の+1円。
        var actual = CategoryReportAmount.ForReceiptGroup(inclusion, rounding,
            [(6m, 10m), (-6m, 8m), (-5m, 0m), (1m, null)]);
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void OrdinaryAmountAndOnePersonShareAreSeparate()
    {
        var a = Guid.NewGuid();
        IReadOnlySet<Guid> people = new HashSet<Guid> { a, Guid.NewGuid(), Guid.NewGuid() };
        var ordinary = CategoryReportAmount.ForReceiptGroup(TaxInclusionMode.Inclusive, TaxRoundingMode.Floor,
            [(-10m, null)]);
        var share = PersonShareAmount.CalculateUnroundedGroup(a, TaxInclusionMode.Inclusive, [(-10m, null, people)]);
        Assert.Equal(-300L, Total(Enumerable.Repeat(ordinary, 30)));
        Assert.Equal(-100m, PersonShareAmount.RoundForDisplay(Enumerable.Repeat(share, 30).Sum()));
    }

    [Fact]
    public void AllCategoriesAddSignedReceiptGroupsWithoutRecomputingTax()
    {
        long Group(decimal net, decimal? rate) =>
            CategoryReportAmount.ForReceiptGroup(TaxInclusionMode.Exclusive, TaxRoundingMode.Floor, [(net, rate)]);

        Assert.Equal(-15L, Total([Group(-20, null), Group(5, null)]));
        Assert.Equal(40L, Total([Group(19, 10), Group(19, 10)]));
        long[] categoryAboveRange = [long.MaxValue, 1];
        Assert.Null(Total(categoryAboveRange));
        Assert.Equal(long.MaxValue, Total(categoryAboveRange.Append(-1L)));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(-1)]
    public void AllCategoriesRoundOnePersonSharesAfterAddingThem(int sign)
    {
        var a = Guid.NewGuid();
        IReadOnlySet<Guid> people = new HashSet<Guid> { a, Guid.NewGuid() };
        var share = PersonShareAmount.CalculateUnroundedGroup(a, TaxInclusionMode.Inclusive, [(sign, null, people)]);
        Assert.Equal((decimal)sign, PersonShareAmount.RoundForDisplay(share));
        Assert.Equal((long)sign, ShareTotal([share, share]));
    }

    [Fact]
    public void OnePersonReportTestsRangeAfterSummationAndRounding()
    {
        Assert.Equal(0L, ShareTotal([]));
        Assert.Equal(0L, ShareTotal([1.5m, -1.5m]));
        Assert.Equal(long.MaxValue, ShareTotal([long.MaxValue, 0.49m]));
        Assert.Equal(long.MinValue, ShareTotal([long.MinValue, -0.49m]));
        Assert.Null(ShareTotal([long.MaxValue, 0.5m]));
        Assert.Null(ShareTotal([long.MinValue, -0.5m]));
        Assert.Equal(long.MaxValue, ShareTotal([long.MaxValue, 1m, -1m]));
    }

    [Fact]
    public void DisplaySignIsAppliedAfterTaxAndBeforeTheInt64RangeCheck()
    {
        long Reversed(decimal amount, decimal? rate = null) => CategoryReportAmount.ForReceiptGroup(
            TaxInclusionMode.Exclusive, TaxRoundingMode.Floor, [(amount, rate)], negate: true);

        Assert.Equal(2L, Reversed(-1m, 10m));
        Assert.Equal(long.MinValue, Reversed(-(decimal)long.MinValue));
        Assert.Throws<OverflowException>(() => Reversed(long.MinValue));
    }

    [Fact]
    public void RangeDependsOnFinalPeriodTotalNotInputOrder()
    {
        Assert.Equal(0L, Total([]));
        Assert.Equal(0L, Total([-5, 5]));
        Assert.Null(Total([long.MaxValue, 1]));
        Assert.Null(Total([long.MinValue, -1]));
        long[] amounts = [long.MaxValue, 1, -1];
        Assert.Equal(long.MaxValue, Total(amounts));
        Assert.Equal(Total(amounts), Total(amounts.Reverse()));
    }
}
