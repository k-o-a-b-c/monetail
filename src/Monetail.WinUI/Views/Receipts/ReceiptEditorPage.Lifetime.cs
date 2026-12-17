using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Monetail.Windows.Client.Receipts;
using Monetail.Windows.Client.Transport;
using Monetail.Windows.Presentation.Receipts;

namespace Monetail.WinUI.Views.Receipts;

public sealed partial class ReceiptEditorPage
{
    private ContentDialog? confirmation;
    private bool leaving;
    private sealed record EditPosition(Control? Focus, int SelectionStart, int SelectionLength, (ScrollViewer Viewer, double X, double Y)[] Scrolls);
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
        var group = model.Editor.SelectedGroup;
        var dialog = kind == ReceiptEditorConfirmation.UnappliedDetail
            ? new ContentDialog
            {
                Title = "未反映の明細があります",
                Content = "現在の明細入力をどうしますか？",
                PrimaryButtonText = model.Editor.SelectedDetailKey is null ? "追加して移動" : "更新して移動",
                SecondaryButtonText = "入力を破棄して移動",
                CloseButtonText = "編集に戻る"
            }
            : new ContentDialog
            {
                Title = "科目を削除",
                Content = $"「{model.SelectedGroup?.Name}」と明細{group?.Details.Count}件を削除しますか？",
                PrimaryButtonText = "削除",
                CloseButtonText = "キャンセル"
            };
        var choice = await ShowConfirmationAsync(dialog);
        if (!ReferenceEquals(model, ViewModel) || model.IsReadOnly)
            return ReceiptDraftChoice.Stay;
        return choice switch
        {
            ContentDialogResult.Primary => ReceiptDraftChoice.ApplyAndMove,
            ContentDialogResult.Secondary => ReceiptDraftChoice.DiscardAndMove,
            _ => ReceiptDraftChoice.Stay
        };
    }
    public async Task<bool> TryLeaveAsync()
    {
        if (leaving || HasDialog || ViewModel?.IsTransitioning == true)
            return false;
        if (ViewModel is not { } model)
            return true;
        Synchronize();
        var version = model.RecoveryVersion;
        leaving = true;
        SuppressCompletion(true);
        try
        {
            if (!NeedsLeaveConfirmation)
                return true;
            var choice = await ShowConfirmationAsync(new ContentDialog
            {
                Title = "未保存の内容があります",
                Content = "保存はまだ利用できません。入力内容を破棄して移動しますか？",
                PrimaryButtonText = model.IsReadOnly ? "破棄して閉じる" : "破棄して移動",
                CloseButtonText = "編集に戻る"
            });
            return choice == ContentDialogResult.Primary && ReferenceEquals(model, ViewModel) && !model.AwaitingLogin;
        }
        finally
        {
            if (ReferenceEquals(ViewModel, model) && model.RecoveryVersion == version)
                SuppressCompletion(false);
            leaving = false;
        }
    }
    public void RememberPosition()
    {
        if (ViewModel is null || position is not null)
            return;
        Synchronize();
        var focus = XamlRoot is { } root ? FocusManager.GetFocusedElement(root) as Control : null;
        position = new(focus, (focus as TextBox)?.SelectionStart ?? 0, (focus as TextBox)?.SelectionLength ?? 0,
            Visuals(this).OfType<ScrollViewer>().Select(v => (v, v.HorizontalOffset, v.VerticalOffset)).ToArray());
    }
    public void ForgetPosition() => position = null;
    private static IEnumerable<DependencyObject> Visuals(DependencyObject root)
    {
        yield return root;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            foreach (var item in Visuals(VisualTreeHelper.GetChild(root, i)))
                yield return item;
    }
    public void SuspendForAuthentication()
    {
        RememberPosition();
        SuppressCompletion(true);
        ViewModel?.SuspendForAuthentication();
        confirmation?.Hide();
        RefreshRecovery();
    }
    private void RestorePosition(Func<bool> current)
    {
        if (position is { } saved)
            RestorePosition(saved.Focus, saved.SelectionStart, saved.SelectionLength, saved.Scrolls, current);
    }
    public void MastersChanged()
    {
        if (ViewModel is not { Context: { } context } model)
            return;
        model.RefreshPermissions(context.Api.CachedPayments(context.LedgerId));
        if (!model.IsReadOnly)
            RefreshMasters(false);
    }
    public async Task ResumeAsync(CancellationToken token)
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
            RefreshMasters(true);
        RefreshRecovery();
        RestorePosition(() => Current() && IsLoaded && Visibility == Visibility.Visible);
        if (!model.ShowRetryMasters)
            ForgetPosition();
    }
    public void Release()
    {
        if (ViewModel is not { } model)
            return;
        ViewModel = null;
        model.ConfirmationRequested -= ConfirmAsync;
        ModelChanged(model, null);
        Bindings.StopTracking();
        model.Discard();
        confirmation?.Hide();
        Visibility = Microsoft.UI.Xaml.Visibility.Collapsed;
        IsCancellationTarget = null;
        position = null;
        Clear();
    }
}
