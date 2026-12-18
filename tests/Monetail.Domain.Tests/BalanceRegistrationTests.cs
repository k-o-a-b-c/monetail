using Monetail.Domain.Balances;
using Xunit;

namespace Monetail.Domain.Tests;

public sealed class BalanceRegistrationTests
{
    [Theory]
    [InlineData(false, 0L, null, true, BalanceRegistrationAction.Save)]
    [InlineData(true, null, 0L, false, BalanceRegistrationAction.Save)]
    [InlineData(false, long.MinValue, long.MaxValue, false, BalanceRegistrationAction.Save)]
    [InlineData(true, null, null, false, BalanceRegistrationAction.Delete)]
    [InlineData(false, null, null, false, BalanceRegistrationAction.NoOperation)]
    [InlineData(true, null, null, true, BalanceRegistrationAction.RejectMemoOnly)]
    [InlineData(false, null, null, true, BalanceRegistrationAction.RejectMemoOnly)]
    public void ZeroAndAnUnsetValueLeadToDifferentActions(bool hasExisting, long? balance, long? valuation,
        bool hasMemo, BalanceRegistrationAction expected)
    {
        Assert.Equal(expected, BalanceRegistration.Decide(hasExisting, balance, valuation, hasMemo));
    }
}
