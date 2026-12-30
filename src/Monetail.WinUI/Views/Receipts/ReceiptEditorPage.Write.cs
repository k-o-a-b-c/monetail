using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Monetail.Windows.Client.Ledgers;
using Monetail.Windows.Client.Receipts;
using Monetail.Windows.Presentation.Receipts;

namespace Monetail.WinUI.Views.Receipts;

public sealed partial class ReceiptEditorPage
{
    public event Func<ReceiptWriteCompletion, Task<bool>>? Saved;
    public event Func<bool, Task>? ReturnRequested;
    public event Func<Task>? RetryMastersRequested, CategoryUnavailable;
    public event Action? AuthenticationRequired;
    private void RequireLogin() => AuthenticationRequired?.Invoke();
    private Task RetryMastersAsync() => RetryMastersRequested?.Invoke() ?? Task.CompletedTask;
    private Task RunActionAsync(ReceiptEditorAction action) => action switch
    {
        ReceiptEditorAction.Back => ReturnRequested?.Invoke(false) ?? Task.CompletedTask,
        ReceiptEditorAction.CategoryUnavailable => CategoryUnavailable?.Invoke() ?? Task.CompletedTask,
        ReceiptEditorAction.RetryMasters => RetryMastersAsync(),
        ReceiptEditorAction.Save => SaveReceiptAsync(false),
        ReceiptEditorAction.Reuse => SaveReceiptAsync(true),
        ReceiptEditorAction.Delete => DeleteReceiptAsync(),
        ReceiptEditorAction.RetryWrite when ViewModel?.CanRetryPendingWrite == true => SendPendingAsync(),
        ReceiptEditorAction.LoadLatest => LoadLatestAsync(),
        _ => Task.CompletedTask
    };

    // 保存を押した時点の操作を、補完応答後の別画面や別の入力に持ち越さない。
    private CancellationTokenSource? savingShop;

    private void CancelShopSave()
    {
        if (savingShop is not { } save)
            return;
        save.Cancel();
        IsEnabled = true;
        savingShop = null;
    }

    private async Task<bool> ConfirmShopBeforeWriteAsync(ReceiptEditorViewModel model)
    {
        using var save = new CancellationTokenSource();
        savingShop = save;
        Action? forgetPosition = null;
        try
        {
            var confirmation = model.ConfirmShopForSaveAsync(HistoryText(ReceiptShopName), save.Token);
            if (!confirmation.IsCompleted && !save.IsCancellationRequested)
            {
                // 読取中だけ編集を止める。401の場合は無効化前の欄・選択・スクロールを復元する。
                forgetPosition = RememberProvisionalPosition();
                IsEnabled = false;
            }
            return await confirmation && !save.IsCancellationRequested && ReferenceEquals(ViewModel, model) &&
                !model.AwaitingLogin && !model.IsReadOnly;
        }
        finally
        {
            if (ReferenceEquals(savingShop, save))
            {
                IsEnabled = true;
                savingShop = null;
            }
            forgetPosition?.Invoke();
        }
    }

    private async Task<bool> SaveReceiptAsync(bool reuse)
    {
        if (savingShop is not null || HasDialog || receiptEditorKeyboard.IsComposing || ViewModel is not { Context: { } context, IsReadOnly: false, IsTransitioning: false } model)
            return false;
        var dayOk = ReceiptDate.TryComplete(out var day);
        var timeOk = ReceiptTime.TryComplete(out var time);
        Synchronize();
        if (!dayOk || !timeOk)
        {
            (dayOk ? (Control)ReceiptTime : ReceiptDate).Focus(FocusState.Programmatic);
            return false;
        }
        try
        {
            CloseHistoryInputs();
            if (!await ConfirmShopBeforeWriteAsync(model))
                return false;
            // 補完で支払方法・税設定・正式額が変わり得る。保存内容は適用後にだけ確定する。
            var prepared = model.PrepareSave(reuse);
            var warnings = new List<string>();
            if (reuse)
                warnings.Add("現在の入力内容を別のレシートとして登録します。元のレシートは変更しません。");
            else if (model.IsExisting)
            {
                warnings.Add("このレシートを更新しますか？");
                if (model.Editor.SavedTransactionDate != day)
                    warnings.Add("保存済みの日付から取引日が変更されています。");
            }
            if (time == TimeOnly.MinValue)
                warnings.Add("時刻が00:00:00です。このまま保存しますか？");
            if (warnings.Count != 0)
            {
                var choice = await ShowConfirmationAsync(new ContentDialog
                {
                    Title = reuse ? "流用登録の確認" : model.IsExisting ? "更新の確認" : "時刻の確認",
                    Content = string.Join("\n", warnings),
                    PrimaryButtonText = reuse ? "流用登録" : model.IsExisting ? "更新" : "登録",
                    CloseButtonText = "キャンセル"
                });
                if (choice != ContentDialogResult.Primary || !ReferenceEquals(model, ViewModel) || model.IsReadOnly)
                    return false;
                // 確認中にマスタが更新された場合にも、現在の業務条件を使う。
                prepared = model.PrepareSave(reuse);
            }
            model.PrepareWrite(context.LedgerId, prepared);
        }
        catch (ReceiptInputException error)
        {
            model.ShowNotice(error.Message);
            FocusWriteField(error.Field);
            return false;
        }
        return await SendPendingAsync();
    }

    private async Task DeleteReceiptAsync()
    {
        if (ViewModel is not { Context: { } context, CanDelete: true } model)
            return;
        if (await ShowConfirmationAsync(new ContentDialog
        {
            Title = "レシートの削除",
            Content = $"「{model.Editor.Header.ShopName}」のレシート全体を削除しますか？",
            PrimaryButtonText = "削除",
            CloseButtonText = "キャンセル"
        }) != ContentDialogResult.Primary || !ReferenceEquals(ViewModel, model) || !model.CanDelete)
            return;
        model.PrepareDeleteWrite(context.LedgerId);
        await SendPendingAsync();
    }

    private async Task<bool> SendPendingAsync()
    {
        if (ViewModel is not { Context: { } context } model)
            return false;
        var version = model.RecoveryVersion;
        var result = await model.SendPendingAsync();
        if (!ReferenceEquals(model, ViewModel) || model.AwaitingLogin || model.RecoveryVersion != version)
            return false;
        if (context.Api.LedgerPermissions(context.LedgerId) is { CurrentRole: null } || result.RefreshMasters)
            await RetryMastersAsync();
        if (!ReferenceEquals(model, ViewModel) || model.AwaitingLogin)
            return false;
        if (result.Field is { } field && !model.IsReadOnly)
            FocusWriteField(field);
        return result.Completion is { } completion && Saved is { } saved && await saved(completion);
    }

    private async Task LoadLatestAsync()
    {
        if (ViewModel is not { CanLoadLatest: true, Context: { } context } model)
            return;
        var latest = await model.ReloadConflictAsync();
        if (!ReferenceEquals(ViewModel, model) || model.AwaitingLogin)
        {
            latest?.Discard();
            return;
        }
        if (latest is null)
        {
            if (context.Api.LedgerPermissions(context.LedgerId) is { CurrentRole: null })
                await RetryMastersAsync();
            else if (model.ReturnToListOnMissing && ReturnRequested is { } back)
                await back(true); // 入力の破棄は再読込ボタンで明示済み。
            return;
        }
        CloseHistoryInputs();
        cancelRecoveryCaretScroll?.Invoke();
        position = null;
        ViewModel = latest;
        ModelChanged(model, latest);
        model.Discard();
        // 旧画面の確定エラーを新しいGET結果へ引き継がない。
        ReceiptDate.Description = ReceiptTime.Description = null;
        Populate();
        ReceiptInputScroller.ChangeView(null, 0, null, true);
        ReceiptDate.Focus(FocusState.Programmatic);
    }

    private void FocusWriteField(string field)
    {
        Control target = field switch
        {
            "transactionAt" => ReceiptDate,
            "shopName" => ReceiptShopName,
            "shopLocation" => ReceiptShopLocation,
            "memo" => ReceiptMemo,
            "paymentMethodId" => ReceiptEditorPayment,
            "recurrenceInterval" or "recurrenceUnit" => ReceiptInterval,
            "detailDraft" => ReceiptItemName,
            _ => ReceiptCategories
        };
        target.Focus(FocusState.Programmatic);
    }
}
