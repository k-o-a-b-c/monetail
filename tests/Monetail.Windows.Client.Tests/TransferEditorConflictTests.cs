using Monetail.Windows.Client.Ledgers;
using Monetail.Windows.Client.Transfers;
using Xunit;

namespace Monetail.Windows.Client.Tests;

public sealed partial class TransferEditorStateTests
{
    [Fact]
    public void TransferEditorConflictKeepsOldInputAndRevisionUntilExplicitReload()
    {
        var saved = Saved(); var state = TransferEditorState.Edit(saved);
        state.Draft.Name = "未保存"; state.Draft.SetDate(null, "2026/"); state.Draft.SetAmount(null, "1a"); state.Draft.Memo = "入力メモ";
        var latest = saved with { TransactionAt = At.AddDays(2), Name = "最新", FromPaymentMethodId = Other, ToPaymentMethodId = From, Amount = 888, Memo = "保存メモ", Revision = Guid.NewGuid() };
        state.RegisterConflict(latest); Assert.Equal("未保存", state.Draft.Name); Assert.Equal("2026/", state.Draft.UnresolvedDateText); Assert.Equal(saved.Revision, state.Revision);
        Assert.True(state.IsReadOnly); var before = Capture(state);
        Assert.Throws<TransferInputException>(() => state.ReloadAfterConflict(latest with { TransferId = Guid.CreateVersion7() }));
        Assert.Equal(before, Capture(state));
        Assert.Equal("revision", Assert.Throws<TransferInputException>(() => state.ReloadAfterConflict(saved)).Field);
        Assert.Equal(before, Capture(state));
        latest = latest with { Revision = Guid.NewGuid() };
        state.ReloadAfterConflict(latest); Assert.False(state.IsReadOnly); Assert.False(state.HasUnsavedChanges);
        Assert.Equal(latest.Revision, state.Revision); Assert.Equal(latest.TransferId, state.TransferId); Assert.Equal(latest.TransactionAt, state.Draft.TransactionAt);
        Assert.Equal(latest.Name, state.Draft.Name); Assert.Equal(888, state.Draft.Amount); Assert.Equal(latest.Memo, state.Draft.Memo);
        Assert.Equal(Other, state.Draft.From.PaymentMethodId); Assert.Equal(From, state.Draft.To.PaymentMethodId); Assert.Equal(TransferSelectionSource.Saved, state.Draft.From.Source);
        Assert.False(state.HasSavedDateChanged); Assert.Equal(latest.Revision, state.PrepareSave(TransferSaveKind.Update).Revision);
        Assert.Throws<InvalidOperationException>(() => state.ReloadAfterConflict(saved));
    }

    [Fact]
    public void TransferEditorRejectsEveryConflictedRevisionDuringTheSameEdit()
    {
        var first = Saved();
        var second = first with { Revision = Guid.NewGuid(), Name = "二版目" };
        var third = second with { Revision = Guid.NewGuid(), Name = "三版目" };
        var state = TransferEditorState.Edit(first);
        state.Draft.Name = "初回入力";
        state.RegisterConflict(second);
        state.ReloadAfterConflict(second);
        state.Draft.Name = "二回目入力";
        state.RegisterConflict(third);
        var before = Capture(state);

        foreach (var rejected in new[] { first, second })
        {
            Assert.Equal("revision", Assert.Throws<TransferInputException>(() => state.ReloadAfterConflict(rejected)).Field);
            Assert.Equal(before, Capture(state));
            Assert.Throws<InvalidOperationException>(() => state.PrepareSave(TransferSaveKind.Update));
            Assert.Throws<InvalidOperationException>(() => state.PrepareDelete());
        }

        state.ReloadAfterConflict(third);
        Assert.Equal(third.Name, state.Draft.Name);
        Assert.Equal(third.Revision, state.PrepareSave(TransferSaveKind.Update).Revision);
        Assert.False(state.HasUnsavedChanges);

        // 別の編集セッションへ履歴を共有しない。
        var reopened = TransferEditorState.Edit(second);
        reopened.RegisterConflict(third);
        reopened.ReloadAfterConflict(first);
        Assert.Equal(first.Revision, reopened.PrepareDelete().Revision);
    }

    [Theory]
    [InlineData(TransferReadOnlyReason.Conflict)] [InlineData(TransferReadOnlyReason.Forbidden)] [InlineData(TransferReadOnlyReason.NotFound)]
    public void TransferEditorReadOnlyKeepsReadableValuesAndBlocksEveryMutationAndPreparation(TransferReadOnlyReason reason)
    {
        var state = TransferEditorState.Edit(Saved()); state.Draft.Name = "未保存"; state.EnterReadOnly(reason); var before = Capture(state);
        Action[] changes = [() => state.Draft.Name = "変更", () => state.Draft.Memo = "変更", () => state.Draft.SetDate(Day), () => state.Draft.SetTime(TimeOnly.MinValue),
            () => state.Draft.SetAmount(1), () => state.SelectFrom(Other), () => state.SelectTo(Other), () => state.PrepareSave(TransferSaveKind.Update),
            () => state.PrepareSave(TransferSaveKind.ReuseRegistration), () => state.PrepareSave(TransferSaveKind.Register), () => state.PrepareDelete()];
        foreach (var change in changes) { Assert.Throws<InvalidOperationException>(change); Assert.Equal(before, Capture(state)); }
        Assert.Null(state.BeginAutofill()); Assert.Equal("未保存", state.Draft.Name); Assert.True(state.NeedsLeaveConfirmation); Assert.Equal(reason, state.ReadOnlyReason);
    }

    [Theory]
    [InlineData("other-id")] [InlineData("v7-revision")] [InlineData("variant")] [InlineData("same-payments")] [InlineData("invalid-amount")]
    public void TransferEditorInvalidLatestCannotDestroyUnsavedInputOrChangeBaseline(string invalid)
    {
        var saved = Saved(); var state = TransferEditorState.Edit(saved); state.Draft.Name = "入力保持";
        var latest = invalid switch { "other-id" => saved with { TransferId = Guid.CreateVersion7() }, "v7-revision" => saved with { Revision = Guid.CreateVersion7() },
            "variant" => saved with { Revision = Guid.Parse("01234567-89ab-4def-0123-456789abcdef") }, "same-payments" => saved with { ToPaymentMethodId = From }, _ => saved with { Amount = 0 } };
        var before = Capture(state); Assert.Throws<TransferInputException>(() => state.RegisterConflict(latest)); Assert.Equal(before, Capture(state));
    }

    [Theory]
    [InlineData(TransferReadOnlyReason.Forbidden)] [InlineData(TransferReadOnlyReason.NotFound)]
    public void TransferEditorAccessLossDoesNotPermitOldConflictToRestoreWriting(TransferReadOnlyReason reason)
    {
        var saved = Saved(); var state = TransferEditorState.Edit(saved); state.RegisterConflict(saved with { Revision = Guid.NewGuid() }); state.EnterReadOnly(reason); var before = Capture(state);
        Assert.Throws<InvalidOperationException>(() => state.ReloadAfterConflict(saved)); Assert.Throws<InvalidOperationException>(() => state.RegisterConflict(saved));
        Assert.Throws<InvalidOperationException>(() => state.EnterReadOnly(TransferReadOnlyReason.Conflict)); Assert.Equal(before, Capture(state));
    }

    [Fact]
    public void TransferEditorReadOnlyInvalidatesPendingAutofillAndInvalidSelectionsAreAtomic()
    {
        var state = AutofillNew(); var before = Capture(state);
        Assert.Throws<TransferInputException>(() => state.SelectFrom(Guid.Empty)); Assert.Throws<TransferInputException>(() => state.SelectTo(Guid.Empty)); Assert.Equal(before, Capture(state));
        Assert.Throws<ArgumentOutOfRangeException>(() => state.EnterReadOnly(TransferReadOnlyReason.None)); Assert.Throws<ArgumentOutOfRangeException>(() => state.EnterReadOnly((TransferReadOnlyReason)99)); Assert.Equal(before, Capture(state));
        var context = state.BeginAutofill()!; state.EnterReadOnly(TransferReadOnlyReason.Forbidden); before = Capture(state);
        Assert.False(state.TryApplyAutofill(context, new(From, To))); Assert.Equal(before, Capture(state));
        Assert.Throws<TransferInputException>(() => New().RegisterConflict(Saved()));
    }
}
