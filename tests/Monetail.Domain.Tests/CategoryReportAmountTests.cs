using Monetail.Domain.Analytics;
using Monetail.Domain.Receipts;
using Xunit;

namespace Monetail.Domain.Tests;

public sealed class CategoryReportAmountTests
{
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
        Assert.Equal(40L, CategoryReportAmount.Total([separate, separate]));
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
        Assert.Equal(-300L, CategoryReportAmount.Total(Enumerable.Repeat(ordinary, 30)));
        Assert.Equal(-100m, PersonShareAmount.RoundForDisplay(Enumerable.Repeat(share, 30).Sum()));
    }

    [Fact]
    public void RangeDependsOnFinalPeriodTotalNotInputOrder()
    {
        Assert.Equal(0L, CategoryReportAmount.Total([]));
        Assert.Equal(0L, CategoryReportAmount.Total([-5, 5]));
        Assert.Null(CategoryReportAmount.Total([long.MaxValue, 1]));
        Assert.Null(CategoryReportAmount.Total([long.MinValue, -1]));
        long[] amounts = [long.MaxValue, 1, -1];
        Assert.Equal(long.MaxValue, CategoryReportAmount.Total(amounts));
        Assert.Equal(CategoryReportAmount.Total(amounts), CategoryReportAmount.Total(amounts.Reverse()));
    }
}
