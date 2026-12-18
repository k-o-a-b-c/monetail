using Monetail.Domain.Balances;
using Monetail.Domain.Transfers;
using Xunit;

namespace Monetail.Domain.Tests;

public sealed class BalanceEstimateCalculatorTests
{
    private static readonly Guid Account = new("11111111-1111-4111-8111-111111111111");
    private static readonly Guid Other = new("22222222-2222-4222-8222-222222222222");
    private static readonly Guid First = new("7fffffff-0000-4000-8000-000000000001");
    private static readonly Guid Last = new("80000000-0000-4000-8000-000000000002");
    private static readonly DateOnly Day = new(2026, 12, 18);
    private static readonly DateTime EndOfDay = Day.ToDateTime(new TimeOnly(23, 59, 59));

    [Fact]
    public void UsesLatestEarlierBalanceAndAppliesOnlyTheAccountsTransactions()
    {
        var result = BalanceEstimateCalculator.Calculate(Account, Day,
            [new(Account, Day.AddDays(-3), 900), new(Account, Day.AddDays(-2), 100), new(Account, Day.AddDays(-1), null),
             new(Account, Day, 500), new(Other, Day.AddDays(-1), 800)],
            [new(First, Day.AddDays(-2).ToDateTime(TimeOnly.MinValue), Account, 99),
             new(First, Day.AddDays(-1).ToDateTime(TimeOnly.MinValue), Account, 30),
             new(Last, EndOfDay, Account, -50), new(Last, EndOfDay, Other, 99),
             new(Last, Day.AddDays(1).ToDateTime(TimeOnly.MinValue), Account, 99)],
            [new(First, EndOfDay, new(Account, Other, 20)), new(Last, EndOfDay, new(Other, Account, 10))]);

        Assert.Equal((BalanceEstimateStatus.Calculated, (long?)110), result);
    }

    [Fact]
    public void CalendarExtremesKeepZeroDistinctFromNoDataAndWidenReceiptBeforeNegation()
    {
        var earliest = BalanceEstimateCalculator.Calculate(Account, DateOnly.MinValue,
            [new(Account, DateOnly.MinValue, 42)], [], []);
        var zeroBasis = BalanceEstimateCalculator.Calculate(Account, DateOnly.MaxValue,
            [new(Account, DateOnly.MinValue, 0)], [], []);
        var zeroTransaction = BalanceEstimateCalculator.Calculate(Account, DateOnly.MaxValue,
            [], [new(First, DateTime.MaxValue, Account, 0)], []);
        var widened = BalanceEstimateCalculator.Calculate(Account, DateOnly.MaxValue,
            [], [new(First, DateTime.MaxValue, Account, int.MinValue)], []);

        Assert.Equal((BalanceEstimateStatus.NoData, (long?)null), earliest);
        Assert.Equal((BalanceEstimateStatus.Calculated, (long?)0), zeroBasis);
        Assert.Equal((BalanceEstimateStatus.Calculated, (long?)0), zeroTransaction);
        Assert.Equal((BalanceEstimateStatus.Calculated, (long?)2147483648), widened);
    }

    [Fact]
    public void SameTimeReceiptsPrecedeTransfersAndIntermediateOverflowDoesNotCancel()
    {
        var result = BalanceEstimateCalculator.Calculate(Account, Day,
            [new(Account, Day.AddDays(-1), long.MaxValue)],
            [new(Last, EndOfDay, Account, -1)], [new(First, EndOfDay, new(Account, Other, 1))]);

        Assert.Equal((BalanceEstimateStatus.Overflow, (long?)null), result);
    }

    [Fact]
    public void SameTimeAndKindUseBinaryIdOrderRegardlessOfInputOrder()
    {
        var result = BalanceEstimateCalculator.Calculate(Account, Day,
            [new(Account, Day.AddDays(-1), long.MinValue)],
            [new(Last, EndOfDay, Account, -1), new(First, EndOfDay, Account, 1)], []);

        Assert.Equal((BalanceEstimateStatus.Overflow, (long?)null), result);
    }
}
