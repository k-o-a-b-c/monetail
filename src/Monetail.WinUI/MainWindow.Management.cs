using Monetail.Windows.Presentation.Management;
using Monetail.Windows.Presentation.Workspace;
using Monetail.WinUI.Views.Workspace;

namespace Monetail.WinUI;

public sealed partial class MainWindow
{
    private ManagementPage? ManagementPage => WorkspaceHost.Content as ManagementPage;
    private bool ManagementDialogOpen => !creationClosing.IsCompleted || deleteDialog is not null || renameDialog is not null || ledgerSwitchDialog is not null || TransferPage?.HasDialog == true || ReceiptPage?.HasDialog == true || ManagementPage?.HasDialog == true;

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
            NavigateWorkspace(WorkspaceScreen.HomePage);
    }

}
