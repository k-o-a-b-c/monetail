using Monetail.Domain.Ledgers;
using Monetail.Windows.Presentation.Management;
using Monetail.Windows.Presentation.Workspace;
using Monetail.WinUI.Views.Workspace;

namespace Monetail.WinUI;

public sealed partial class MainWindow
{
    private ManagementPage? ManagementPage => WorkspaceHost.Content as ManagementPage;
    private bool ManagementDialogOpen => !departingCreation.IsCompleted || OrderChoices?.HasListDialog == true || orderLeaveDialog is not null || BalancePage?.HasDialog == true || TransferPage?.HasDialog == true || ReceiptPage?.HasDialog == true || ManagementPage?.HasDialog == true;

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

    // 権限が未確認なら留まる。参加者編集・除外は利用者が閉じてからホームへ戻す。
    private bool ReturnFromLostAdministration()
    {
        if (closed || busy || authentication is not null || ManagementPage?.MustLeaveParticipants != true ||
            management?.Context.Permissions?.CurrentRole is not (LedgerRole.Editor or LedgerRole.Viewer))
            return false;
        LeaveParticipantAdministration();
        return true;
    }

    private void LeaveParticipantAdministration()
    {
        var notice = management?.InvitationNoticeOnAccessLoss ?? "参加者・招待を管理する権限がなくなりました。";
        NavigateWorkspace(WorkspaceScreen.HomePage);
        ShowError(notice);
    }

    private void ReturnFromManagement(object? sender, EventArgs args)
    {
        if (!closed && !busy && ReferenceEquals(sender, ManagementPage) && !ManagementDialogOpen)
        {
            if (ReturnFromLostAdministration())
                return;
            NavigateWorkspace(WorkspaceScreen.HomePage);
            // 確認未了のまま閉じた場合は、ダイアログに代わり遷移先で既存の確認操作を示す。
            if (currentLedger is { } ledger && connection.Api.LedgerPermissions(ledger.LedgerId) is null)
                ShowPermissionCheckError(ledger.LedgerId, connection.Api);
        }
    }

}
