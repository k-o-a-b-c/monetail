using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Monetail.Windows.Client.Receipts;
using Monetail.Windows.Client.Transport;
using Monetail.Windows.Presentation.Receipts;
using Monetail.WinUI.Input;

namespace Monetail.WinUI.Views.Receipts;

public sealed partial class ReceiptEditorPage
{
    private ContentDialog? confirmation;
    private bool leaving;
    private bool restoringReceiptFocus;
    private sealed record EditPosition(Control? Focus, int SelectionStart, int SelectionLength, (ScrollViewer Viewer, double X, double Y)[] Scrolls)
    {
        public bool Retained { get; set; }
    }
    private EditPosition? position;
    public bool HasDialog => confirmation is not null;

    private async Task<ContentDialogResult> ShowConfirmationAsync(ContentDialog dialog)
    {
        if (HasDialog || ViewModel is not { } model || XamlRoot is null)
            return ContentDialogResult.None;
        confirmation = dialog;
        var version = model.RecoveryVersion;
        bool Current() => ReferenceEquals(ViewModel, model) && model.RecoveryVersion == version;
        model.SetDialogOpen(true);
        dialog.XamlRoot = XamlRoot;
        dialog.DefaultButton = ContentDialogButton.Close;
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
                model.SetDialogOpen(false);
        }
    }
    private async Task<ReceiptDraftChoice> ConfirmAsync(ReceiptEditorConfirmation kind)
    {
        if (ViewModel is not { } model || HasDialog)
            return ReceiptDraftChoice.Stay;
        var readOnly = model.IsReadOnly;
        var group = model.Editor.SelectedGroup;
        var dialog = kind == ReceiptEditorConfirmation.UnappliedDetail
            ? new ContentDialog
            {
                Title = "未反映の明細があります",
                Content = "現在の明細入力をどうしますか？",
                PrimaryButtonText = "入力を破棄して移動",
                CloseButtonText = "編集に戻る"
            }
            : new ContentDialog
            {
                Title = "科目を削除",
                Content = $"「{model.SelectedGroup?.Name}」と明細{group?.Details.Count}件を削除しますか？" +
                    (kind == ReceiptEditorConfirmation.RemoveCategoryWithUnapplied ? "未反映の明細入力も破棄します。" : ""),
                PrimaryButtonText = "削除",
                CloseButtonText = "キャンセル"
            };
        var choice = await ShowConfirmationAsync(dialog);
        if (!ReferenceEquals(model, ViewModel) || (model.IsReadOnly &&
            !(readOnly && model.CanInspectRows && kind == ReceiptEditorConfirmation.UnappliedDetail)))
            return ReceiptDraftChoice.Stay;
        return choice == ContentDialogResult.Primary ? ReceiptDraftChoice.DiscardAndMove : ReceiptDraftChoice.Stay;
    }
    public async Task<bool> TryLeaveAsync()
    {
        if (leaving || HasDialog || ViewModel is { IsTransitioning: true } or { IsSending: true } or { IsReloadingConflict: true })
            return false;
        if (ViewModel is not { } model)
            return true;
        CancelShopSave();
        Synchronize();
        var version = model.RecoveryVersion;
        leaving = true;
        SuppressCompletion(true);
        try
        {
            if (model.HasUnknownWrite)
                return await ShowConfirmationAsync(new ContentDialog
                {
                    Title = "結果未確認の操作があります",
                    Content = "保存結果を確認できていません。離れてもサーバー側の処理は取り消されません。",
                    PrimaryButtonText = "結果未確認のまま離れる",
                    CloseButtonText = "結果の確認に戻る"
                }) == ContentDialogResult.Primary;
            if (!NeedsLeaveConfirmation)
                return true;
            var writable = !model.IsReadOnly;
            var choice = await ShowConfirmationAsync(new ContentDialog
            {
                Title = "未保存の内容があります",
                Content = writable ? "入力内容を保存して移動しますか？" : "入力内容を破棄して閉じますか？",
                PrimaryButtonText = writable ? "保存して移動" : "破棄して閉じる",
                SecondaryButtonText = writable ? "破棄して移動" : "",
                CloseButtonText = "編集に戻る"
            });
            if (choice == ContentDialogResult.None || !ReferenceEquals(model, ViewModel) || model.AwaitingLogin)
                return false;
            return choice != ContentDialogResult.Primary || !writable || await SaveReceiptAsync(false);
        }
        finally
        {
            if (ReferenceEquals(ViewModel, model) && model.RecoveryVersion == version)
                SuppressCompletion(false);
            leaving = false;
        }
    }
    private EditPosition? RememberPosition()
    {
        if (ViewModel is null || position is not null)
            return null;
        Synchronize();
        var focus = XamlRoot is { } root ? FocusManager.GetFocusedElement(root) as Control : null;
        return position = new(focus, (focus as TextBox)?.SelectionStart ?? 0, (focus as TextBox)?.SelectionLength ?? 0,
            Visuals(this).OfType<ScrollViewer>().Select(v => (v, v.HorizontalOffset, v.VerticalOffset)).ToArray());
    }
    internal Action? RememberProvisionalPosition()
    {
        if (RememberPosition() is not { } saved)
            return null;
        return () =>
        {
            if (ReferenceEquals(position, saved) && !saved.Retained)
                position = null;
        };
    }
    private static IEnumerable<DependencyObject> Visuals(DependencyObject root)
    {
        yield return root;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            foreach (var item in Visuals(VisualTreeHelper.GetChild(root, i)))
                yield return item;
    }
    private Action? cancelRecoveryCaretScroll;
    public void SuspendForAuthentication()
    {
        // 退避からフォーカスの復元までの一時的なLostFocusは、利用者による店名確定ではない。
        restoringReceiptFocus = true;
        cancelRecoveryCaretScroll?.Invoke();
        RememberPosition();
        CloseHistoryInputs();
        if (position is { } saved)
            saved.Retained = true;
        CancelShopSave();
        SuppressCompletion(true);
        ViewModel?.SuspendForAuthentication();
        confirmation?.Hide();
        RefreshRecovery();
    }
    public void MastersChanged()
    {
        // 再ログイン中の所属確認は退避した画面へ反映しない。再表示後のResumeAsyncが最新状態を反映する。
        if (ViewModel is not { AwaitingLogin: false, Context: { } context } model)
            return;
        model.RefreshPermissions(context.Api.CachedPayments(context.LedgerId));
        if (!model.IsReadOnly)
            RefreshMasters();
        RefreshRecovery();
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
        if (loaded && model.ReturnToListOnMissing && ReturnRequested is { } back)
        {
            await back(true);
            return;
        }
        if (loaded)
            RefreshMasters();
        RefreshRecovery();
        if (position is not { } saved)
        {
            restoringReceiptFocus = false;
            return;
        }
        saved.Retained = true;
        var completed = loaded && !model.ShowRetryMasters;
        if (schedule is null)
            DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, Restore);
        else
            schedule(Restore);

        bool CanRestore() => Current() && ReferenceEquals(position, saved) && IsLoaded && Visibility == Visibility.Visible;
        void Restore()
        {
            if (!CanRestore())
                return;
            ReceiptInputScroller.UpdateLayout();
            if (!CanRestore())
                return;
            var bringIntoView = ReceiptInputScroller.BringIntoViewOnFocusChange;
            try
            {
                restoringReceiptFocus = true;
                ReceiptInputScroller.BringIntoViewOnFocusChange = false;
                if (saved.Focus is { IsLoaded: true, IsEnabled: true, Visibility: Visibility.Visible } focus)
                {
                    // 標準のGotFocusが遅れて届いても、認証復帰を履歴欄への明示的な再入場としない。
                    focusedHistory = HistoryBoxes.FirstOrDefault(box => ReferenceEquals(box, focus) || ReferenceEquals(HistoryTextBox(box), focus));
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
                ReceiptInputScroller.BringIntoViewOnFocusChange = bringIntoView;
                restoringReceiptFocus = false;
            }
            // フォーカスと文字選択による表示更新のあとで、保存した位置を適用する。
            DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, RestoreScroll);
        }
        void RestoreScroll()
        {
            if (!CanRestore())
                return;
            ReceiptInputScroller.UpdateLayout();
            foreach (var (viewer, x, y) in saved.Scrolls)
            {
                if (!CanRestore())
                    return;
                if (viewer.IsLoaded)
                    viewer.ChangeView(x, y, null, true);
            }
            if (!CanRestore())
                return;
            SuppressCompletion(false);
            if (completed && CanRestore())
                position = null;
        }
    }
    public void Release()
    {
        cancelRecoveryCaretScroll?.Invoke();
        cancelRecoveryCaretScroll = null;
        if (ViewModel is not { } model)
            return;
        CancelShopSave();
        CloseHistoryInputs();
        ViewModel = null;
        ModelChanged(model, null);
        Bindings.StopTracking();
        model.Discard();
        confirmation?.Hide();
        Visibility = Microsoft.UI.Xaml.Visibility.Collapsed;
        IsCancellationTarget = null;
        ReturnRequested = null;
        RetryMastersRequested = CategoryUnavailable = null;
        AuthenticationRequired = null;
        Saved = null;
        position = null;
        Clear();
    }
}
