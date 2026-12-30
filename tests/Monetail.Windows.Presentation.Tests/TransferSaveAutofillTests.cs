using System.Net;
using Monetail.Windows.Client.Ledgers;
using Monetail.Windows.Client.Transfers;
using Monetail.Windows.Client.Transport;
using Monetail.Windows.Presentation.Transfers;
using Xunit;

namespace Monetail.Windows.Presentation.Tests;

public sealed class TransferSaveAutofillTests
{
    private readonly Guid owner = Guid.NewGuid(), cash = Guid.NewGuid(), bank = Guid.NewGuid(), card = Guid.NewGuid();
    private readonly DateOnly day = new(2026, 12, 30);

    private TransferEditorViewModel Create(Func<TransferAutofillQuery, CancellationToken, Task<TransferAutofillInfo>> read)
    {
        var model = new TransferEditorViewModel(TransferEditorState.Create(day), static () => new(false, false, false, false, true),
            id => id.ToString(), (_, _) => throw new InvalidOperationException("候補検索は不要"), read)
        {
            Context = TransferPermissionFixture.Create(owner)
        };
        model.UpdateMasters(new([new(owner, "本人", null, null, Guid.NewGuid())], Guid.NewGuid()),
            new([new(cash, owner, "現金", null, null, Guid.NewGuid()), new(bank, owner, "銀行", null, null, Guid.NewGuid()),
                new(card, owner, "カード", null, null, Guid.NewGuid())], []));
        model.Editor.Draft.SetAmount(800);
        model.EditTransferName("振替");
        return model;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SaveWaitsForTheCurrentConfirmationEvenIfBothSidesBecomeManual(bool refuse)
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var response = new TaskCompletionSource<TransferAutofillInfo>(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        var model = Create((_, _) =>
        {
            calls++;
            started.SetResult();
            return response.Task;
        });
        model.Editor.SelectFrom(cash);
        var confirming = model.ConfirmAutofillAsync(true);
        await started.Task;
        model.Editor.SelectTo(card);
        var saving = model.ConfirmAutofillAsync(true);
        Assert.Same(confirming, saving);
        Assert.False(saving.IsCompleted);
        if (refuse)
            response.SetException(new TransferRequestException(HttpStatusCode.TooManyRequests, null, null));
        else
            response.SetResult(new(cash, bank));
        Assert.True(await saving);
        Assert.True(await model.ConfirmAutofillAsync(true));
        Assert.Equal(1, calls);
        Assert.Equal(card, model.PrepareSave(false).Snapshot.ToPaymentMethodId);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DiscardedResponseDoesNotSuppressTheNextExplicitConfirmation(bool invalidDate)
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var response = new TaskCompletionSource<TransferAutofillInfo>(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        var model = Create((_, _) =>
        {
            if (++calls != 1)
                return Task.FromResult(new TransferAutofillInfo(cash, card));
            started.SetResult();
            return response.Task;
        });
        model.Editor.SelectFrom(cash);
        var first = model.ConfirmAutofillAsync(true);
        await started.Task;
        if (invalidDate)
            model.Editor.Draft.SetDate(null, "未確定");
        else
            model.SetDialogOpen(true);
        response.SetResult(new(cash, bank));
        await first;
        Assert.Null(model.Editor.Draft.To.PaymentMethodId);
        model.SetDialogOpen(false);
        model.Editor.Draft.SetDate(day);
        Assert.Equal(1, calls);
        Assert.True(await model.ConfirmAutofillAsync(true, explicitRetry: true));
        Assert.Equal(2, calls);
        Assert.Equal(card, model.Editor.Draft.To.PaymentMethodId);
    }

    [Fact]
    public async Task FullyManualBeforeConfirmationSkipsTheRequest()
    {
        var model = Create((_, _) => throw new InvalidOperationException("全項目が手動なら補完しない"));
        model.Editor.SelectFrom(cash);
        model.Editor.SelectTo(bank);
        Assert.True(await model.ConfirmAutofillAsync(true));
        Assert.Equal(bank, model.PrepareSave(false).Snapshot.ToPaymentMethodId);
    }

    [Fact]
    public async Task SaveTimeChangeDropsOnlyOldAutomaticValuesAndUsesTheNewPair()
    {
        var calls = 0;
        var model = Create((_, _) => Task.FromResult(++calls == 1
            ? new TransferAutofillInfo(cash, bank) : new TransferAutofillInfo(bank, card)));
        Assert.True(await model.ConfirmAutofillAsync(true));
        Assert.True(model.CanSave);
        model.EditTransferName("新しい振替");
        Assert.True(model.CanSave);
        Assert.True(await model.ConfirmAutofillAsync(true));
        var saved = model.PrepareSave(false).Snapshot;
        Assert.Equal("新しい振替", saved.Name);
        Assert.Equal((bank, card), (saved.FromPaymentMethodId, saved.ToPaymentMethodId));
        Assert.Equal(2, calls);
    }
}
