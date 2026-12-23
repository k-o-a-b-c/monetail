using Monetail.Domain.Analytics;
using Monetail.Domain.Receipts;
using Xunit;

namespace Monetail.Domain.Tests;

public sealed class PersonShareAmountTests
{
    private static readonly Guid A = new("00000000-0000-0000-0000-000000000001");
    private static readonly Guid B = new("00000000-0000-0000-0000-000000000002");
    private static readonly Guid C = new("00000000-0000-0000-0000-000000000003");

    [Theory]
    [InlineData(10, 100)]
    [InlineData(-10, -100)]
    public void AnnualTotalUsesUnroundedContributionsNotDisplayedMonths(int net, int expected)
    {
        IReadOnlySet<Guid> people = new HashSet<Guid> { A, B, C };
        var detail = (NetAmount: (decimal)net, TaxRate: (decimal?)null, PersonIds: people);
        var one = PersonShareAmount.CalculateUnroundedGroup(A, TaxInclusionMode.Inclusive, [detail]);
        var thirtyInOneGroup = PersonShareAmount.CalculateUnroundedGroup(A, TaxInclusionMode.Inclusive,
            Enumerable.Repeat(detail, 30));
        Assert.Equal((decimal)expected, PersonShareAmount.RoundForDisplay(thirtyInOneGroup));

        // 4件の月を4回、2件の月を7回。月表示は13円／7円だが、年計は表示済み月額では作らない。
        var months = Enumerable.Repeat(one * 4, 4).Concat(Enumerable.Repeat(one * 2, 7)).ToArray();
        Assert.Equal((decimal)expected, PersonShareAmount.RoundForDisplay(months.Sum()));
        Assert.NotEqual((decimal)expected, months.Sum(PersonShareAmount.RoundForDisplay));
    }

    [Theory]
    [InlineData(TaxInclusionMode.Exclusive, 2841)]
    [InlineData(TaxInclusionMode.Inclusive, 2650)]
    public void SelectsByIdentityAndAppliesTaxOnlyToExclusiveTaxableShares(TaxInclusionMode mode, int expectedHundredths)
    {
        IReadOnlySet<Guid> both = new HashSet<Guid> { A, B };
        (decimal NetAmount, decimal? TaxRate, IReadOnlySet<Guid> PersonIds)[] details =
        [
            (19m, 10m, both),
            (24m, 8m, both),
            (3m, 0m, both),
            (7m, null, both),
            (100m, 10m, new HashSet<Guid> { B }),
            (300m, 10m, new HashSet<Guid>())
        ];
        Assert.Equal(expectedHundredths / 100m,
            PersonShareAmount.CalculateUnroundedGroup(A, mode, details));
        Assert.Equal(0m, PersonShareAmount.CalculateUnroundedGroup(C, mode, details));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(-1)]
    public void RepeatingSharesCanReachEitherSideOfTheDisplayBoundary(int sign)
    {
        IReadOnlySet<Guid> three = new HashSet<Guid> { A, B, C };
        IReadOnlySet<Guid> two = new HashSet<Guid> { A, B };
        var total = PersonShareAmount.CalculateUnroundedGroup(A, TaxInclusionMode.Inclusive,
            [(sign, null, three), (sign, null, three), (sign, null, three), (sign, null, two)]);

        // 1/3 + 1/3 + 1/3 + 1/2 は数学上1.5円。有限精度の誤差そのものを期待値にはしない。
        Assert.Equal(sign * 1.5m, total, precision: 1);
        Assert.InRange(sign * PersonShareAmount.RoundForDisplay(total), 1m, 2m);
    }

    [Theory]
    [InlineData(5, 3)]
    [InlineData(-5, -3)]
    public void HalfYenIsRoundedAwayFromZeroOnlyForDisplay(int net, int expected)
    {
        var contribution = PersonShareAmount.CalculateUnroundedGroup(A, TaxInclusionMode.Inclusive,
            [(net, null, new HashSet<Guid> { A, B })]);
        Assert.Equal(net / 2m, contribution);
        Assert.Equal((decimal)expected, PersonShareAmount.RoundForDisplay(contribution));
    }

    [Theory]
    [InlineData(TaxInclusionMode.Inclusive, TaxRoundingMode.Floor, 5, 2)]
    [InlineData(TaxInclusionMode.Inclusive, TaxRoundingMode.HalfUp, 5, 3)]
    [InlineData(TaxInclusionMode.Inclusive, TaxRoundingMode.Floor, -5, -3)]
    [InlineData(TaxInclusionMode.Inclusive, TaxRoundingMode.HalfUp, -5, -3)]
    [InlineData(TaxInclusionMode.Exclusive, TaxRoundingMode.Floor, 19, 10)]
    [InlineData(TaxInclusionMode.Exclusive, TaxRoundingMode.HalfUp, 19, 11)]
    [InlineData(TaxInclusionMode.Exclusive, TaxRoundingMode.Floor, -19, -11)]
    [InlineData(TaxInclusionMode.Exclusive, TaxRoundingMode.HalfUp, -19, -11)]
    public void GroupDisplayUsesReceiptTaxThenItsFinalYenRounding(TaxInclusionMode inclusion,
        TaxRoundingMode rounding, int net, int expected)
    {
        IReadOnlySet<Guid> both = new HashSet<Guid> { A, B };
        Assert.Equal((decimal)expected, PersonShareAmount.CalculateGroupForDisplay(A, inclusion, rounding,
            [(net, 10m, both), (999m, 10m, new HashSet<Guid> { B }), (999m, null, new HashSet<Guid>())]));
    }

    [Fact]
    public void GroupDisplayRoundsRateBucketsIndependentlyButNeverFeedsPeriodTotals()
    {
        IReadOnlySet<Guid> both = new HashSet<Guid> { A, B };
        (decimal NetAmount, decimal? TaxRate, IReadOnlySet<Guid> PersonIds)[] details =
            [(5m, 10m, both), (1m, null, both)];

        // 課税分は先に Floor(2.5 × 1.1) = 2。非課税0.5を足し、最後に2円。
        Assert.Equal(2m, PersonShareAmount.CalculateGroupForDisplay(A, TaxInclusionMode.Exclusive, TaxRoundingMode.Floor, details));
        Assert.Equal(3.25m, PersonShareAmount.CalculateUnroundedGroup(A, TaxInclusionMode.Exclusive, details));
        Assert.Equal(0m, PersonShareAmount.CalculateGroupForDisplay(C, TaxInclusionMode.Exclusive, TaxRoundingMode.Floor, details));

        // 同じ10%の2明細は按分後に合算。課税0%と非課税は合算しない。
        Assert.Equal(5m, PersonShareAmount.CalculateGroupForDisplay(A, TaxInclusionMode.Exclusive, TaxRoundingMode.Floor,
            [(5m, 10m, both), (5m, 10m, both)]));
        Assert.Equal(4m, PersonShareAmount.CalculateGroupForDisplay(A, TaxInclusionMode.Exclusive, TaxRoundingMode.Floor,
            [(5m, 8m, both), (5m, 10m, both)]));
        Assert.Equal(-1m, PersonShareAmount.CalculateGroupForDisplay(A, TaxInclusionMode.Exclusive, TaxRoundingMode.Floor,
            [(-1m, 0m, both), (1m, null, both)]));
    }

    [Fact]
    public void TakesTheCalculatedNetWithoutChangingReceiptAmounts()
    {
        var detail = new ReceiptCalculationDetail("品目", 200, 3, 100, 10m, 10m, ExpenseType.Variable,
            OccurrenceType.Irregular);
        var input = new ReceiptCalculationInput(new DateTime(2026, 1, 1), "店", null, TaxInclusionMode.Exclusive,
            TaxRoundingMode.Floor, null, null, [new(A, [detail])]);
        var receipt = ReceiptCalculator.Calculate(input);
        var net = Assert.Single(Assert.Single(receipt.Groups).Details).NetAmount;
        Assert.Equal(450m, net);
        Assert.Equal(495, receipt.TotalAmount);

        var share = PersonShareAmount.CalculateUnroundedGroup(A, input.TaxInclusionMode,
            [(net, detail.TaxRate, new HashSet<Guid> { A, B })]);
        Assert.Equal(165m, PersonShareAmount.CalculateUnroundedGroup(A, input.TaxInclusionMode,
            [(net, detail.TaxRate, new HashSet<Guid> { A, B, C })]));
        Assert.Equal(247.5m, share);
        Assert.Equal(248m, PersonShareAmount.RoundForDisplay(share));
        Assert.NotEqual((decimal)receipt.TotalAmount, 2 * PersonShareAmount.RoundForDisplay(share));
    }
}
