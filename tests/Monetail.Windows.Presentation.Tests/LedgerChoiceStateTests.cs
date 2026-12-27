using Monetail.Domain.Ledgers;
using Monetail.Windows.Client.Transport;
using Monetail.Windows.Presentation.Management;
using Xunit;

namespace Monetail.Windows.Presentation.Tests;

public sealed class LedgerChoiceStateTests
{
    private readonly LedgerInfo first = new(Guid.NewGuid(), "家庭", LedgerRole.Admin, Guid.NewGuid(), null);
    private readonly LedgerInfo second = new(Guid.NewGuid(), "仕事", LedgerRole.Admin, Guid.NewGuid(), null);

    [Fact]
    public void FailedFullRefreshPreservesDisplayedRowsAndVersionWithoutReenablingWrites()
    {
        var state = new LedgerChoiceState();
        var old = new LedgerList([first, second], Guid.NewGuid());
        state.AcceptList(old);
        state.BeginRefresh();
        Assert.False(state.CanStartOrder);
        Assert.False(state.CanManageRow(first));
        Assert.False(state.ShowRetry);
        state.FailRefresh();
        Assert.True(state.NeedsListRetry);
        Assert.Same(old, state.List);
        Assert.True(state.ShowRetry);

        // 画面を作り直しても、表示用の一覧や個別GETだけでは並び順と編集を再開しない。
        state.AcceptPermission(first);
        Assert.False(state.CanStartOrder);
        Assert.False(state.CanManageRow(first));
        Assert.True(state.ShowRetry);
        Assert.Equal(old.OrderRevision, state.List!.OrderRevision);
        state.BeginRefresh();
        Assert.False(state.CanStartOrder);
        var empty = new LedgerList([], Guid.NewGuid());
        state.AcceptList(empty);
        Assert.Same(empty, state.List);
        Assert.True(state.CanStartOrder);
        Assert.False(state.ShowRetry);
        Assert.False(state.CanManageRow(first));
    }

    [Fact]
    public void IndividualRecoveryChangesOnlyThatMemberAndUsesItsCurrentRow()
    {
        var state = new LedgerChoiceState();
        var list = new LedgerList([first, second], Guid.NewGuid());
        state.AcceptList(list);
        state.MarkTargetUnverified(first.LedgerId);
        Assert.False(state.NeedsListRetry);
        Assert.True(state.ShowRetry);
        Assert.False(state.CanManageRow(first));
        Assert.True(state.CanManageRow(second));
        Assert.True(state.CanStartOrder);
        state.MarkTargetUnverified(second.LedgerId);

        var viewer = first with { Role = LedgerRole.Viewer, Name = "別の端末の名", Revision = Guid.NewGuid() };
        state.AcceptPermission(viewer);
        Assert.True(state.ShowRetry);
        Assert.False(state.CanManageRow(first));
        Assert.False(state.CanManageRow(viewer));
        Assert.False(state.CanManageRow(second));
        Assert.Equal(list.OrderRevision, state.List!.OrderRevision);
        Assert.Equal([viewer, second], state.List.Ledgers);

        state.AcceptPermission(second);
        Assert.False(state.ShowRetry);
        Assert.True(state.CanManageRow(second));
        state.MarkTargetUnverified(second.LedgerId);
        state.AcceptList(new LedgerList([second, viewer], Guid.NewGuid()));
        Assert.False(state.ShowRetry);
        Assert.True(state.CanManageRow(second));
        Assert.False(state.CanManageRow(first));
    }

    [Fact]
    public void StaleOrderDoesNotBlockUnrelatedRenamesOrAccidentallyConfirmARow()
    {
        var state = new LedgerChoiceState();
        var list = new LedgerList([first, second], Guid.NewGuid());
        state.AcceptList(list);
        state.MarkTargetUnverified(first.LedgerId);
        state.InvalidateOrder();
        Assert.False(state.CanStartOrder);
        Assert.False(state.CanManageRow(first));
        Assert.True(state.CanManageRow(second));

        state.AcceptPermission(first);
        Assert.False(state.CanStartOrder);
        Assert.True(state.CanManageRow(first));
        state.FailRefresh();
        state.InvalidateOrder();
        Assert.False(state.CanManageRow(second));
        state.AcceptList(list);
        Assert.True(state.CanStartOrder);
        Assert.True(state.CanManageRow(second));
    }

    [Fact]
    public void ConfirmedLossKeepsOtherRowsVisibleButNotWritableUntilTheFullListIsVerified()
    {
        var state = new LedgerChoiceState();
        var list = new LedgerList([first, second], Guid.NewGuid());
        state.AcceptList(list);
        state.MarkTargetUnverified(first.LedgerId);
        state.RemoveTarget(first.LedgerId);
        state.FailRefresh();
        state.AcceptPermission(first);
        state.AcceptPermission(second);
        Assert.Equal([second], state.List!.Ledgers);
        Assert.Equal(list.OrderRevision, state.List.OrderRevision);
        Assert.False(state.CanStartOrder);
        Assert.False(state.CanManageRow(first));
        Assert.False(state.CanManageRow(second));
        Assert.True(state.ShowRetry);
        state.AcceptList(new LedgerList([second], Guid.NewGuid()));
        Assert.True(state.CanManageRow(second));
        Assert.False(state.CanManageRow(first));
        Assert.False(state.ShowRetry);
    }

    [Fact]
    public void ClearingOwnerDropsMembershipFreshnessAndPendingPermissionTogether()
    {
        var state = new LedgerChoiceState();
        state.AcceptList(new LedgerList([first], Guid.NewGuid()));
        state.MarkTargetUnverified(first.LedgerId);
        state.FailRefresh();
        state.Clear();
        Assert.Null(state.List);
        Assert.False(state.CanStartOrder);
        Assert.False(state.CanManageRow(first));
        Assert.False(state.ShowRetry);
        state.AcceptPermission(first);
        Assert.Null(state.List);
        state.AcceptList(new LedgerList([second], Guid.NewGuid()));
        Assert.False(state.CanManageRow(first));
        Assert.True(state.CanManageRow(second));
        Assert.False(state.ShowRetry);
    }
}
