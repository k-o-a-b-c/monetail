using Monetail.Windows.Presentation.Management;
using Monetail.Windows.Presentation.Workspace;
using Monetail.WinUI.Views.Workspace;

namespace Monetail.WinUI;

public sealed partial class MainWindow
{
    private ManagementPage? ManagementPage => WorkspaceHost.Content as ManagementPage;
    private bool ManagementDialogOpen => !departingCreation.IsCompleted || OrderChoices?.HasListDialog == true || orderLeaveDialog is not null || TransferPage?.HasDialog == true || ReceiptPage?.HasDialog == true || ManagementPage?.HasDialog == true;

    private void EnsureManagement()
    {
        if (management is not null || account is null || currentLedger is null || connection.Endpoint is null)
            return;
        var context = new ManagementContext(connection.Api, currentLedger.Value.LedgerId, currentLedger.Value.Name, account.AuthUserId, connection.Endpoint.Value, RunAsync, lifetime.Token)
        {
            IsBusy = busy
        };
        management = new(context, () => !busy && !ManagementDialogOpen, ConnectAsync, LogoutAsync, account.DisplayName);
    }

    private void DiscardManagement()
    {
        ManagementPage?.Release();
        management?.Dispose();
        management = null;
    }

    private void ReturnFromManagement(object? sender, EventArgs args)
    {
        if (!closed && !busy && ReferenceEquals(sender, ManagementPage) && !ManagementDialogOpen)
        {
            NavigateWorkspace(WorkspaceScreen.HomePage);
            // 確認未了のまま閉じた場合は、ダイアログに代わり遷移先で既存の確認操作を示す。
            if (currentLedger is { } ledger && connection.Api.LedgerPermissions(ledger.LedgerId) is null)
                ShowPermissionCheckError(ledger.LedgerId, connection.Api);
        }
    }

}
