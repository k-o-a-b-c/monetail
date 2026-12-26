using Monetail.Windows.Client.Transfers;
using Monetail.Windows.Client.Transport;
using Monetail.Windows.Presentation.Records;
using Xunit;

namespace Monetail.Windows.Presentation.Tests;

public sealed class TransferConflictScopeTests
{
    private readonly Guid account = Guid.NewGuid(), ledger = Guid.NewGuid();
    private const string Origin = "https://example.test";
    private static TransferInfo Saved() => new(Guid.CreateVersion7(), new(2026, 12, 1), "振替",
        Guid.NewGuid(), Guid.NewGuid(), 100, null, Guid.NewGuid());

    [Fact]
    public void SameMembershipRetainsRejectedVersionsAcrossEditorAndOtherLedger()
    {
        var scope = new TransferConflictScope();
        var saved = Saved();
        var latest = saved with { Revision = Guid.NewGuid() };
        var conflicts = scope.ForLedger(account, Origin, ledger);
        var editor = TransferEditorState.Edit(saved, conflicts);
        editor.RegisterConflict(latest);
        var otherLedger = Guid.NewGuid();
        Assert.False(TransferEditorState.Edit(saved, scope.ForLedger(account, Origin, otherLedger)).IsReadOnly);
        Assert.False(TransferEditorState.Edit(saved with { TransferId = Guid.CreateVersion7() }, conflicts).IsReadOnly);
        Assert.False(TransferEditorState.Edit(latest, conflicts).IsReadOnly);

        scope.Bind(account, Origin); // 同じ本人・接続先への認証復帰
        scope.AcceptMembership([ledger, otherLedger]);
        var reopened = TransferEditorState.Edit(saved, scope.ForLedger(account, Origin, ledger));
        Assert.Equal(TransferReadOnlyReason.Conflict, reopened.ReadOnlyReason);
        Assert.Throws<InvalidOperationException>(() => reopened.PrepareSave(TransferSaveKind.Update));
        Assert.Throws<InvalidOperationException>(() => reopened.PrepareDelete());
        reopened.ReloadAfterConflict(latest);
        Assert.Equal(latest.Revision, reopened.PrepareDelete().Revision);

        // 最新版の採用や別対象の編集でも、以前に否定された版の履歴を消去しない。
        Assert.True(TransferEditorState.Edit(saved, scope.ForLedger(account, Origin, ledger)).IsReadOnly);
    }

    [Theory]
    [InlineData("account")]
    [InlineData("origin")]
    [InlineData("logout")]
    [InlineData("membership-removed")]
    [InlineData("individual-removal")]
    public void LossOfIdentityOrMembershipDoesNotInheritOldRejectedRevision(string boundary)
    {
        var scope = new TransferConflictScope();
        var saved = Saved();
        var old = scope.ForLedger(account, Origin, ledger);
        TransferEditorState.Edit(saved, old).RegisterConflict(saved with { Revision = Guid.NewGuid() });
        switch (boundary)
        {
            case "account":
                scope.Bind(Guid.NewGuid(), Origin);
                break;
            case "origin":
                scope.ChangeOrigin("https://other.test");
                break;
            case "logout":
                scope.Clear();
                break;
            case "membership-removed":
                scope.AcceptMembership([]);
                break;
            case "individual-removal":
                scope.RemoveLedger(ledger);
                break;
        }

        var current = scope.ForLedger(account, Origin, ledger);
        Assert.NotSame(old, current);
        Assert.False(TransferEditorState.Edit(saved, current).IsReadOnly);
        // 破棄済み文脈の遅着競合は新しい所属の台帳を復活させない。
        var different = saved with { Revision = Guid.NewGuid() };
        TransferEditorState.Edit(different, old).RegisterConflict(saved);
        Assert.False(TransferEditorState.Edit(different, current).IsReadOnly);
    }
}
