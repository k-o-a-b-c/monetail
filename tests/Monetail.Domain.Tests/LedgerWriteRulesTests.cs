using Monetail.Domain.Ledgers;
using Xunit;

namespace Monetail.Domain.Tests;

public sealed class LedgerWriteRulesTests
{
    [Theory]
    [InlineData(LedgerRole.Admin, false, false, true, true, true)]
    [InlineData(LedgerRole.Editor, true, true, true, true, true)]
    [InlineData(LedgerRole.Editor, true, false, true, false, false)]
    [InlineData(LedgerRole.Editor, false, false, false, false, false)]
    [InlineData(LedgerRole.Viewer, true, true, false, false, true)]
    [InlineData(LedgerRole.Viewer, true, false, false, false, false)]
    [InlineData(null, true, true, false, false, false)]
    [InlineData((LedgerRole)99, true, true, false, false, false)]
    public void DistinguishesStartingARecordWritingForAnOwnerAndRenamingAPerson(
        LedgerRole? role, bool mapped, bool isTarget, bool canStart, bool canWrite, bool canRename)
    {
        var target = Guid.NewGuid();
        Guid? mine = !mapped ? null : isTarget ? target : Guid.NewGuid();

        Assert.Equal(canStart, LedgerWriteRules.CanStartPaymentRecord(role, mine));
        Assert.Equal(canWrite, LedgerWriteRules.CanWriteForPaymentOwner(role, mine, target));
        Assert.Equal(canRename, LedgerWriteRules.CanRenamePerson(role, mine, target));
    }
}
