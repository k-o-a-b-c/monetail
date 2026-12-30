using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Monetail.Windows.Client.Transfers;
using Monetail.Windows.Client.Ledgers;
using Monetail.Windows.Client.Transport;
using Monetail.Windows.Presentation.Transfers;
using Monetail.WinUI.Input;

namespace Monetail.WinUI.Views.Transfers;

public sealed partial class TransferEditorPage
{
    private ContentDialog? confirmation;
    private bool transferLeaving;
    private CancellationTokenSource? transferSaveWait;
    private void CancelTransferSaveWait()
    {
        if (transferSaveWait is not { } wait)
            return;
        transferSaveWait = null;
        wait.Cancel();
        IsEnabled = true;
    }
    public bool HasDialog => confirmation is not null;
    private Task ExecuteActionAsync(TransferEditorAction action) => action switch
    {
        TransferEditorAction.Back => ReturnRequested?.Invoke() ?? Task.CompletedTask,
        TransferEditorAction.Save => SaveTransferAsync(false),
        TransferEditorAction.Reuse => SaveTransferAsync(true),
        TransferEditorAction.Delete => DeleteTransferAsync(),
        TransferEditorAction.RetryWrite => RetryTransferWriteAsync(),
        TransferEditorAction.RetryMasters => RetryMastersAsync(),
        TransferEditorAction.LoadLatest => LoadLatestTransferAsync(),
        _ => Task.CompletedTask
    };
    public event Func<Task>? RetryMastersRequested;
    private Task RetryMastersAsync() => RetryMastersRequested?.Invoke() ?? Task.CompletedTask;
    private TransferSavePreparation PrepareTransfer(bool reuse) => ViewModel?.PrepareSave(reuse)
        ?? throw new TransferInputException("master", "マスタ情報を取得してください。");
    private void TransferNotice(string message) => ViewModel?.ShowNotice(message);
    private async Task<ContentDialogResult> ConfirmTransferAsync(string title, string message, string primary, string secondary = "", string close = "キャンセル")
    {
        if (HasDialog || ViewModel is not { } model || XamlRoot is null)
            return ContentDialogResult.None;
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = title,
            Content = message,
            PrimaryButtonText = primary,
            SecondaryButtonText = secondary,
            CloseButtonText = close,
            DefaultButton = ContentDialogButton.Close
        };
        confirmation = dialog;
        var version = model.RecoveryVersion;
        bool Current() => ReferenceEquals(ViewModel, model) && model.RecoveryVersion == version;
        model.SetDialogOpen(true);
        SetDialogOpen(true);
        try
        {
            var choice = await dialog.ShowAsync();
            return Current() ? choice : ContentDialogResult.None;
        }
        finally
        {
            if (ReferenceEquals(confirmation, dialog))
                confirmation = null;
            if (Current())
            {
                model.SetDialogOpen(false);
                SetDialogOpen(false);
            }
        }
    }
    private async Task<bool> SendPendingTransferAsync()
    {
        if (ViewModel is not { } model)
            return false;
        var version = model.RecoveryVersion;
        CancelRequests();
        var result = await model.SendPendingAsync();
        if (!ReferenceEquals(model, ViewModel) || model.RecoveryVersion != version)
            return false;
        if (model.Context is { } context && context.Api.LedgerPermissions(context.LedgerId) is { CurrentRole: null })
        {
            await RetryMastersAsync();
            return false;
        }
        if (result.RefreshMasters)
        {
            await RetryMastersAsync();
            if (!ReferenceEquals(model, ViewModel) || model.RecoveryBlocked)
                return false;
        }
        if (!TransferFrozen && result.Field is not null)
            FocusField(result.Field);
        if (result.Completion is not { } completion)
            return false;
        return Saved is { } saved && await saved(completion);
    }
    private async Task<bool> SaveTransferAsync(bool reuse)
    {
        if (transferEditor is not { } state || ViewModel is not { } model || ViewModel?.Context is null ||
            TransferFrozen || HasDialog || model.IsPreparingSave || transferKeyboard.IsComposing)
            return false;
        // TextChangedは非同期。プレビュー表示を読み戻さず、利用者入力の通知を先に処理する。
        var version = model.RecoveryVersion;
        bool Current() => ReferenceEquals(model, ViewModel) && version == model.RecoveryVersion;
        using var wait = CancellationTokenSource.CreateLinkedTokenSource(model.Context.WindowToken);
        transferSaveWait = wait;
        model.SetPreparingSave(true);
        Action? forgetPosition = null;
        try
        {
            var delivered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            if (!DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () => { delivered.TrySetResult(true); }))
                return false;
            await delivered.Task.WaitAsync(wait.Token);
            if (!Current() || model.Context is null || TransferFrozen || transferKeyboard.IsComposing)
                return false;
            CompleteInput();
            if (!state.IsExisting)
            {
                DismissTransferNames();
                model.EditTransferName(nameInput?.Text ?? TransferName.Text);
                var applying = model.ConfirmAutofillAsync(confirmName: true);
                RestoreTransferTypedName();
                if (!applying.IsCompleted && Current())
                {
                    forgetPosition = RememberProvisionalPosition();
                    IsEnabled = false;
                }
                if (!await applying.WaitAsync(wait.Token) || !Current() || TransferFrozen)
                    return false;
            }
        }
        catch (OperationCanceledException) when (wait.IsCancellationRequested)
        {
            return false;
        }
        finally
        {
            // 権限確認で世代が進んだ場合も解除。認証退避後の別操作は解除しない。
            if (ReferenceEquals(transferSaveWait, wait))
            {
                transferSaveWait = null;
                IsEnabled = true;
                model.SetPreparingSave(false);
            }
            forgetPosition?.Invoke();
        }
        TransferSavePreparation prepared;
        try
        {
            prepared = PrepareTransfer(reuse);
        }
        catch (TransferInputException error) { TransferNotice(error.Message); FocusField(error.Field); return false; }
        var warnings = new List<string>();
        if (reuse)
            warnings.Add("現在の入力内容を別の振替として登録します。元の振替は変更しません。");
        else if (state.IsExisting)
            warnings.Add("この振替を更新しますか？");
        if (!reuse && state.HasSavedDateChanged == true)
            warnings.Add("保存済みの日付から取引日が変更されています。");
        if (state.IsMidnight == true)
            warnings.Add("時刻が00:00:00です。このまま保存しますか？");
        if (warnings.Count != 0 && await ConfirmTransferAsync(reuse ? "流用登録の確認" : state.IsExisting ? "更新の確認" : "時刻の確認", string.Join("\n", warnings), reuse ? "流用登録" : state.IsExisting ? "更新" : "登録") != ContentDialogResult.Primary)
            return false;
        if (!Current() || TransferFrozen || model.Context is null)
            return false;
        try
        {
            prepared = PrepareTransfer(reuse);
        }
        catch (TransferInputException error)
        {
            TransferNotice(error.Message);
            FocusField(error.Field);
            return false;
        }
        model.PrepareWrite(model.Context!.LedgerId, prepared);
        return await SendPendingTransferAsync();
    }
    private async Task DeleteTransferAsync()
    {
        if (transferEditor is not { } state || ViewModel is not { } model || ViewModel?.Context is null ||
            TransferFrozen || HasDialog || model.IsPreparingSave)
            return;
        if (await ConfirmTransferAsync("振替の削除", $"「{state.Draft.Name}」を削除しますか？", "削除") != ContentDialogResult.Primary || !ReferenceEquals(state, transferEditor) || TransferFrozen)
            return;
        model.PrepareDeleteWrite(model.Context!.LedgerId);
        await SendPendingTransferAsync();
    }
    private async Task RetryTransferWriteAsync()
    {
        if (ViewModel?.CanRetryPendingWrite == true && ViewModel?.IsSending == false)
            await SendPendingTransferAsync();
    }
    private async Task LoadLatestTransferAsync()
    {
        if (ViewModel is not { CanLoadLatest: true } model)
            return;
        CancelRequests();
        var result = await model.ReloadConflictAsync();
        if (!ReferenceEquals(ViewModel, model) || model.AwaitingLogin)
            return;
        if (model.Context is { } context && context.Api.LedgerPermissions(context.LedgerId) is { CurrentRole: null })
        {
            await RetryMastersAsync();
            return;
        }
        if (result == TransferConflictReloadResult.Missing)
        {
            if (ReturnRequested is { } leave)
                await leave();
            return;
        }
        if (result != TransferConflictReloadResult.Reloaded)
            return;
        position = null;
        ChangeModel();
        Populate();
        TransferInputScroller.ChangeView(null, 0, null, true);
        FocusField("transactionAt");
    }
    public async Task<bool> TryLeaveAsync()
    {
        if (ViewModel is { IsSending: true } or { IsPreparingSave: true } or { IsReloadingConflict: true } || HasDialog || transferLeaving)
            return false;
        if (transferEditor is not { } state || ViewModel?.ConflictTargetMissing == true)
            return true;
        SynchronizeInput();
        transferLeaving = true;
        try
        {
            if (ViewModel?.HasUnknownWrite == true)
            {
                if (await ConfirmTransferAsync("結果未確認の操作があります", "保存結果を確認できていません。離れてもサーバー側の処理は取り消されません。", "結果未確認のまま離れる", close: "結果の確認に戻る") != ContentDialogResult.Primary)
                    return false;
            }
            else if (state.NeedsLeaveConfirmation)
            {
                var writable = !TransferFrozen;
                var answer = await ConfirmTransferAsync("未保存の内容があります", writable ? "入力内容を保存して移動しますか？" : "入力内容を破棄して閉じますか？", writable ? "保存して移動" : "破棄して閉じる", writable ? "破棄して移動" : "", "編集に戻る");
                if (answer == ContentDialogResult.None)
                    return false;
                if (writable && answer == ContentDialogResult.Primary)
                    return await SaveTransferAsync(false);
            }

            return true;
        }
        finally { transferLeaving = false; }
    }
    private Action? cancelRecoveryCaretScroll;
    public void SuspendForAuthentication()
    {
        cancelRecoveryCaretScroll?.Invoke();
        SynchronizeInput();
        RememberPosition();
        if (position is { } saved)
            saved.Retained = true;
        ViewModel?.SuspendForAuthentication();
        confirmation?.Hide();
        Suspend();
        CancelTransferSaveWait();
    }
    public void MastersChanged()
    {
        if (ViewModel is not { Context: { } context, RecoveryBlocked: false } model)
            return;
        model.UpdateMasters(context.Api.CachedPeople(context.LedgerId), context.Api.CachedPayments(context.LedgerId));
        RefreshChoices();
    }
    internal async Task ResumeAsync(CancellationToken token, Action<DispatcherQueueHandler>? schedule = null)
    {
        if (ViewModel is not { Context: { } context } model)
            return;
        var api = context.Api;
        var previous = model.RecoveryVersion;
        var load = model.LoadRecoveryMastersAsync(token);
        var version = model.RecoveryVersion;
        bool Current() => version != previous && !token.IsCancellationRequested && ReferenceEquals(ViewModel, model) &&
            ReferenceEquals(model.Context, context) && ReferenceEquals(context.Api, api) && model.RecoveryVersion == version &&
            !model.AwaitingLogin;
        var loaded = await load;
        if (!Current())
            return;
        if (loaded)
            RefreshChoices();
        if (position is not { } saved)
            return;
        saved.Retained = true;
        if (schedule is null)
            DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, Restore);
        else
            schedule(Restore);

        bool CanRestore() => Current() && ReferenceEquals(position, saved) && IsLoaded && Visibility == Visibility.Visible;
        void Restore()
        {
            if (!CanRestore())
                return;
            TransferInputScroller.UpdateLayout();
            if (!CanRestore())
                return;
            transferRestoringRecoveryView = true;
            var bringIntoView = TransferInputScroller.BringIntoViewOnFocusChange;
            try
            {
                TransferInputScroller.BringIntoViewOnFocusChange = false;
                if (saved.Focus is { IsLoaded: true, IsEnabled: true, Visibility: Visibility.Visible } focus)
                {
                    focus.Focus(FocusState.Programmatic);
                    if (CanRestore() && focus is TextBox text)
                    {
                        text.Select(saved.SelectionStart, saved.SelectionLength);
                        if (CanRestore())
                        {
                            cancelRecoveryCaretScroll?.Invoke();
                            cancelRecoveryCaretScroll = RecoveryCaretScroll.SuppressNext(text);
                        }
                    }
                }
            }
            finally
            {
                TransferInputScroller.BringIntoViewOnFocusChange = bringIntoView;
                transferRestoringRecoveryView = false;
            }
            // フォーカスと文字選択による表示更新のあとで、保存した位置を適用する。
            DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, RestoreScroll);
        }
        void RestoreScroll()
        {
            if (!CanRestore())
                return;
            TransferInputScroller.UpdateLayout();
            if (!CanRestore())
                return;
            TransferInputScroller.ChangeView(null, saved.ScrollOffset, null, true);
            if (!CanRestore())
                return;
            SetDialogOpen(false);
            if (loaded && CanRestore())
                position = null;
        }
    }
    public void Release()
    {
        cancelRecoveryCaretScroll?.Invoke();
        cancelRecoveryCaretScroll = null;
        if (ViewModel is not { } model)
            return;
        ViewModel = null;
        model.ActionRequested -= ExecuteActionAsync;
        model.AutofillChanged -= RefreshAutofill;
        CancelTransferSaveWait();
        Bindings.StopTracking();
        model.Release();
        TransferName.Loaded -= ObserveNameInput;
        TransferName.UnregisterPropertyChangedCallback(AutoSuggestBox.IsSuggestionListOpenProperty, suggestionCallback);
        if (nameInput is { } input)
        {
            input.TextCompositionStarted -= NameCompositionStarted;
            input.TextCompositionEnded -= NameCompositionEnded;
            nameInput = null;
        }
        CancelRequests();
        confirmation?.Hide();
        Loaded -= InitialFocus;
        Visibility = Microsoft.UI.Xaml.Visibility.Collapsed;
        ReturnRequested = null;
        RetryMastersRequested = null;
        Saved = null;
        IsCancellationTarget = null;
        Discard();
    }
}
