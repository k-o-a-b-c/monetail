using Monetail.Domain.Balances;
using Xunit;

namespace Monetail.Domain.Tests;

public sealed class BalanceEstimateCalculatorTests
{
    [Fact]
    public void ZeroBasisAndZeroTransactionAreBothData()
    {
        var zero = new BalanceEstimateCalculator(0);
        Assert.Equal(BalanceEstimateStatus.Calculated, zero.Status);
        Assert.Equal(0L, zero.Amount);

        var empty = new BalanceEstimateCalculator(null);
        Assert.Equal(BalanceEstimateStatus.NoData, empty.Status);
        Assert.Null(empty.Amount);
        empty.Apply(0, subtract: false);
        Assert.Equal(BalanceEstimateStatus.Calculated, empty.Status);
        Assert.Equal(0L, empty.Amount);
    }

    [Theory]
    [InlineData(100L, 20, true, 80L)]
    [InlineData(100L, 20, false, 120L)]
    [InlineData(0L, int.MinValue, true, 2147483648L)]
    [InlineData(long.MaxValue - 1, 1, false, long.MaxValue)]
    [InlineData(long.MinValue + 1, 1, true, long.MinValue)]
    public void AppliesSignedAmountsWithinInt64(long basis, int amount, bool subtract, long expected)
    {
        var estimate = new BalanceEstimateCalculator(basis);
        estimate.Apply(amount, subtract);
        Assert.Equal(BalanceEstimateStatus.Calculated, estimate.Status);
        Assert.Equal(expected, estimate.Amount);
    }

    [Theory]
    [InlineData(long.MaxValue, false)]
    [InlineData(long.MinValue, true)]
    public void IntermediateOverflowCannotBeCancelledByTheNextTransaction(long limit, bool subtract)
    {
        var estimate = new BalanceEstimateCalculator(limit);
        estimate.Apply(1, subtract);
        Assert.Equal(BalanceEstimateStatus.Overflow, estimate.Status);
        Assert.Null(estimate.Amount);

        estimate.Apply(1, !subtract);
        Assert.Equal(BalanceEstimateStatus.Overflow, estimate.Status);
        Assert.Null(estimate.Amount);
    }
}
