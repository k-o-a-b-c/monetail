using Microsoft.UI.Xaml;
using Monetail.Windows.Client.Transport;
using Monetail.Windows.Presentation.Management;
using Monetail.WinUI.Views.Ledgers;

namespace Monetail.WinUI.Views;

public sealed partial class LedgerChoiceView
{
    private LedgerRenameDialog? renameDialog;
    private LedgerDeleteDialog? deleteDialog;
    internal Task RenameClosing { get; private set; } = Task.CompletedTask;
    // 編集はRelease時点で終了する。閉鎖完了までは次のダイアログだけを待たせ、401退避の対象にはしない。
    internal LedgerRenameViewModel? Rename => renameDialog is { IsReleased: false } active ? active.Model : null;
    internal LedgerDeleteViewModel? Delete => deleteDialog?.Model;
    internal bool HasRowDialog => renameDialog is not null || deleteDialog is not null;
    internal Func<bool>? MayOpenRow { get; set; }
    internal Func<Func<LedgerRowActions, Task<LedgerRowActions.Outcome?>>, Action<string>?, Task>? RunRowAction { get; set; }

    private void EditLedger(object sender, RoutedEventArgs args)
    {
        if (MayOpenRow?.Invoke() == true && LedgerChoices.SelectedItem is LedgerInfo row && CanManageRow(row))
            ShowRename(new LedgerRenameViewModel(row));
    }

    internal void ShowRename(LedgerRenameViewModel editor)
    {
        if (HasRowDialog || RunRowAction is not { } run)
            return;
        var dialog = new LedgerRenameDialog(editor, reload => run(actions => actions.RenameAsync(editor, reload), null))
        {
            XamlRoot = XamlRoot
        };
        renameDialog = dialog;
        RenameClosing = ShowAsync();
        async Task ShowAsync()
        {
            try
            {
                await dialog.ShowAsync();
            }
            finally
            {
                if (ReferenceEquals(dialog, renameDialog))
                    renameDialog = null;
            }
        }
    }

    private async void DeleteLedger(object sender, RoutedEventArgs args)
    {
        if (MayOpenRow?.Invoke() != true || LedgerChoices.SelectedItem is not LedgerInfo row || !CanManageRow(row) ||
            RunRowAction is not { } run)
            return;
        var editor = new LedgerDeleteViewModel(row);
        var dialog = new LedgerDeleteDialog(editor, () => run(actions => actions.DeleteAsync(editor), editor.ShowError))
        {
            XamlRoot = XamlRoot
        };
        deleteDialog = dialog;
        try
        {
            await dialog.ShowAsync();
        }
        finally
        {
            if (ReferenceEquals(dialog, deleteDialog))
                deleteDialog = null;
        }
    }

    internal void CloseRowDialog()
    {
        // Hideは閉じ終わりではない。ShowAsyncの完了まで表示中の参照と再入判定を一致させる。
        renameDialog?.Release();
        deleteDialog?.Release();
    }

    internal void Release()
    {
        CloseRowDialog();
        RunRowAction = null;
        MayOpenRow = null;
        OpenRequested = null;
        AddRequested = null;
        RefreshRequested = null;
        LogoutRequested = null;
        ReturnRequested = null;
        OrderRequested = null;
        SaveOrderRequested = null;
        ReloadOrderRequested = null;
        CancelOrderRequested = null;
    }
}
