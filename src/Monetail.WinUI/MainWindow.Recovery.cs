using System.Net;
using Monetail.Windows.Authentication;
using Monetail.Windows.Client.Transport;
using Monetail.Windows.Presentation.Workspace;

namespace Monetail.WinUI;

public sealed partial class MainWindow
{
    private (Guid AccountId, string Origin, Guid LedgerId)? RetainedWorkspace =>
        ReceiptPage?.ViewModel?.Context is { } receipt ? (receipt.AccountId, receipt.Origin, receipt.LedgerId) :
        TransferPage?.ViewModel?.Context is { } transfer ? (transfer.AccountId, transfer.Origin, transfer.LedgerId) :
        BalancePage?.ViewModel?.Context is { } balance ? (balance.AccountId, balance.Origin, balance.LedgerId) :
        retainedInspection is not null ? retainedInspection :
        paymentMemos is { AwaitingLogin: true, Context: { } memo } ? (memo.AccountId, memo.Origin, memo.LedgerId) :
        management?.Context is { IsSuspended: true } settings ? (settings.AccountId, settings.Origin, settings.LedgerId) :
        retainedReport;

    private bool MatchesWorkspace(Guid accountId, string origin, Guid ledgerId, AuthenticatedAccount? authenticated) =>
        authenticated?.AuthUserId == accountId && connection.Endpoint?.Value == origin && currentLedger?.LedgerId == ledgerId;

    private bool SuspendWorkspaceForAuthentication()
    {
        if (InspectionPage is { ViewModel: { } inspection } page && account is { } inspector &&
            connection.Endpoint is { } address && currentLedger is { } selectedLedger)
        {
            retainedInspection = (inspector.AuthUserId, address.Value, selectedLedger.LedgerId);
            retainedInspectionKind = inspection.Kind;
            // 点検は読取専用。認証復帰に金額やカーソルを退避しない。
            page.Release();
            if (!SuspendMemoPanel())
                ResetMemoPanel();
            recordHome?.SuspendForReportAuthentication();
            return true;
        }
        if (retainedInspection is not null) return true;
        if (ReportsPage is { } report && account is { } owner && connection.Endpoint is { } origin && currentLedger is { } ledger)
        {
            retainedReport = (owner.AuthUserId, origin.Value, ledger.LedgerId);
            report.SuspendForAuthentication();
            recordHome?.SuspendForReportAuthentication();
            return true;
        }
        if (retainedReport is not null) return true;
        var retainedMemo = SuspendMemoPanel();
        // 左右のいずれの401でも両方を退避する。既に退避中の左入力・位置を上書きしない。
        if (ReceiptPage is { ViewModel.Context: not null } receipt)
        {
            if (!receipt.ViewModel!.AwaitingLogin)
                receipt.SuspendForAuthentication();
        }
        else if (TransferPage is { ViewModel.Context: not null } transfer)
        {
            if (!transfer.ViewModel!.AwaitingLogin)
                transfer.SuspendForAuthentication();
        }
        else if (BalancePage is { ViewModel: not null } balance)
            balance.SuspendForAuthentication();
        else if (ManagementPage?.SuspendForAuthentication() == true || management?.Context.IsSuspended == true)
        {
            ResetRecordHome();
            return true;
        }
        else if (!retainedMemo)
            return false;

        recordHome?.Suspend();
        return true;
    }

    private void DiscardAfterEndpointChange()
    {
        if (renameRecovery is { } rename && rename.Origin != connection.Endpoint?.Value)
        {
            renameRecovery = null;
            DiscardAccountOrder();
        }
        if (listRecoveryOwner is { } saved && saved.Origin != connection.Endpoint?.Value)
            DiscardAccountOrder();
        if (creationOwner is { } creation && creation.Origin != connection.Endpoint?.Value)
        {
            EndLedgerCreation();
            ClearLedger();
        }
        if (EditorAwaitingLogin && RetainedWorkspace is { } retained && retained.Origin != connection.Endpoint?.Value)
        {
            DiscardLedgerContents();
            ClearLedger();
        }
    }

    private Task RetryWorkspaceRecoveryAsync() => account is { } authenticated
        ? RunAsync(async () => { await RecoverRetainedWorkspaceAsync(authenticated, lifetime.Token); })
        : Task.CompletedTask;

    private async Task<bool> RecoverRetainedWorkspaceAsync(AuthenticatedAccount authenticated, CancellationToken token)
    {
        if (RetainedWorkspace is not { } retained)
            return false;
        if (!MatchesWorkspace(retained.AccountId, retained.Origin, retained.LedgerId, authenticated))
        {
            DiscardLedgerContents();
            ClearLedger();
            return false;
        }

        var api = connection.Api;
        var page = WorkspaceHost.Content;
        var retainedPanel = paymentMemos;
        var authFlow = authentication;
        var authPage = authFlow?.Page;
        bool SameWorkspace() => !closed && ReferenceEquals(api, connection.Api) &&
            MatchesWorkspace(retained.AccountId, retained.Origin, retained.LedgerId, authenticated);
        bool CurrentWorkspace() => SameWorkspace() && ReferenceEquals(page, WorkspaceHost.Content);
        // 左側の復帰が「対象削除済み」でホームへ遷移しても、同じ記録機能の右パネルは生きている。
        bool CurrentPanel() => SameWorkspace() && authentication is null && ReferenceEquals(account, authenticated) &&
            ReferenceEquals(retainedPanel, paymentMemos);
        bool CurrentBeforeReveal() => CurrentWorkspace() && !token.IsCancellationRequested &&
            ReferenceEquals(authFlow, authentication) && ReferenceEquals(authPage, authentication?.Page) &&
            (authFlow is not null || ReferenceEquals(account, authenticated));
        bool CurrentAfterReveal() => CurrentWorkspace() && authentication is null && ReferenceEquals(account, authenticated);

        if (await ConfirmRecoveryLedgerAsync() is not { } ledger)
            return true;

        if (ManagementPage is { } managementPage && management is { } settings)
        {
            settings.Context.Rebind(api);
            try
            {
                if (await managementPage.ResumeAsync(token, RevealManagement) &&
                    CurrentAfterReveal() && managementPage.MustLeaveParticipants)
                    LeaveParticipantAdministration();
            }
            catch (LedgerRequestException error) when (error.StatusCode == HttpStatusCode.NotFound)
            {
                if (CurrentBeforeReveal())
                    await MembershipRemovedAsync();
            }
            catch (Exception error) when (error is AuthenticationRejectedException or AuthenticationContextChangedException)
            {
                if (CurrentBeforeReveal())
                    StopEditorAuthentication();
            }
            catch (OperationCanceledException) when (!CurrentBeforeReveal()) { }
            catch (Exception error) when (error is ApiConnectionException or (DefiniteApiResponseException and not AuthenticationRejectedException))
            {
                ReportRecoveryFailure("復帰に必要な一覧を取得できませんでした。");
            }

            return true;

            void RevealManagement()
            {
                if (!CurrentBeforeReveal())
                    throw new OperationCanceledException(token);
                account = authenticated;
                settings.AccountName = authenticated.DisplayName;
                settings.DropInaccessibleParticipants();
                DisplayLedgerHeader(ledger);
                NavigateWorkspace(WorkspaceScreen.ManagementPage);
            }
        }

        account = authenticated;
        SynchronizeOpenedLedger(api, ledger);
        // 認証ページの寿命から編集画面の寿命へ移す。各編集画面が離脱時に読取を取り消す。
        try
        {
            if (retainedInspection is not null)
            {
                retainedInspection = null;
                await ShowInspectionAsync(retainedInspectionKind);
            }
            else if (ReportsPage is not null && retainedReport is not null)
            {
                retainedReport = null;
                ShowRetainedEditor();
                await LoadReportAsync();
            }
            else if (ReceiptPage is { ViewModel.Context: { } receipt } receiptPage)
            {
                receipt.Rebind(api);
                ShowRetainedEditor();
                await receiptPage.ResumeAsync(lifetime.Token);
            }
            else if (TransferPage is { ViewModel.Context: { } transfer } transferPage)
            {
                transfer.Rebind(api);
                ShowRetainedEditor();
                await transferPage.ResumeAsync(lifetime.Token);
            }
            else if (BalancePage is { ViewModel: not null } balancePage)
            {
                ShowRetainedEditor();
                await balancePage.ResumeAsync(api, lifetime.Token);
            }
            else if (RecordPage is { } home && paymentMemos?.AwaitingLogin == true)
            {
                ShowRetainedEditor();
                home.Resume();
            }
            if (CurrentPanel() && retainedPanel is { AwaitingLogin: true } panel)
            {
                if (!IsInspectionVisible) MemoPanel.Visibility = Microsoft.UI.Xaml.Visibility.Visible;
                await panel.CheckDateAsync(DateOnly.FromDateTime(DateTime.Today));
                await panel.ResumeAsync(api);
                if (CurrentPanel() && !panel.AwaitingLogin)
                    MemoPanel.RestoreInput();
            }
        }
        catch (Exception error) when (error is AuthenticationRejectedException or AuthenticationContextChangedException)
        {
            if (CurrentAfterReveal())
                StopEditorAuthentication();
        }
        catch (LedgerRequestException error) when (error.StatusCode == HttpStatusCode.NotFound)
        {
            if (CurrentAfterReveal())
                await MembershipRemovedAsync();
        }
        return true;

        async Task<LedgerInfo?> ConfirmRecoveryLedgerAsync()
        {
            try
            {
                var latest = await api.GetLedgerAsync(retained.LedgerId, token);
                return CurrentBeforeReveal() ? latest : null;
            }
            catch (LedgerRequestException error) when (error.StatusCode == HttpStatusCode.NotFound)
            {
                if (CurrentBeforeReveal())
                    await MembershipRemovedAsync();
            }
            catch (Exception error) when (error is AuthenticationRejectedException or AuthenticationContextChangedException)
            {
                if (CurrentBeforeReveal())
                    StopEditorAuthentication();
            }
            catch (Exception error) when (error is LedgerRequestException or ApiConnectionException)
            {
                ReportRecoveryFailure("家計簿への参加状態と権限を確認できませんでした。");
            }
            catch (OperationCanceledException) when (!CurrentBeforeReveal()) { }
            return null;
        }

        Task MembershipRemovedAsync()
        {
            account = authenticated;
            return ShowMembershipAfterRemovalAsync(api, lifetime.Token);
        }

        void ReportRecoveryFailure(string message)
        {
            if (!CurrentBeforeReveal())
                return;
            if (authFlow is not null)
                authFlow.ShowRecoveryFailure(message, next => RecoverRetainedWorkspaceAsync(authenticated, next));
            else
                ShowError(message);
        }
    }
}
