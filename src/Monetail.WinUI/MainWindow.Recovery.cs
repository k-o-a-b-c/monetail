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
        management?.Context is { IsSuspended: true } settings ? (settings.AccountId, settings.Origin, settings.LedgerId) :
        null;

    private bool MatchesWorkspace(Guid accountId, string origin, Guid ledgerId, AuthenticatedAccount? authenticated) =>
        authenticated?.AuthUserId == accountId && connection.Endpoint?.Value == origin && currentLedger?.LedgerId == ledgerId;

    private bool SuspendWorkspaceForAuthentication()
    {
        if (EditorAwaitingLogin)
        {
            if (BalancePage?.ViewModel?.AwaitingLogin == true)
            {
                BalancePage.SuspendForAuthentication();
                recordHome?.Suspend();
            }
            if (management?.Context.IsSuspended == true)
                ManagementPage?.SuspendForAuthentication();
            return true;
        }
        if (ReceiptPage is { ViewModel.Context: not null } receipt)
            receipt.SuspendForAuthentication();
        else if (TransferPage is { ViewModel.Context: not null } transfer)
            transfer.SuspendForAuthentication();
        else if (BalancePage is { ViewModel: not null } balance)
            balance.SuspendForAuthentication();
        else if (ManagementPage?.SuspendForAuthentication() == true)
        {
            ResetRecordHome();
            return true;
        }
        else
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
        var authFlow = authentication;
        var authPage = authFlow?.Page;
        bool CurrentWorkspace() => !closed && ReferenceEquals(api, connection.Api) && ReferenceEquals(page, WorkspaceHost.Content) &&
            MatchesWorkspace(retained.AccountId, retained.Origin, retained.LedgerId, authenticated);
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
        DisplayLedgerHeader(ledger);
        recordHome?.Rebind(api, lifetime.Token);
        // 認証ページの寿命から編集画面の寿命へ移す。各編集画面が離脱時に読取を取り消す。
        try
        {
            if (ReceiptPage is { ViewModel.Context: { } receipt } receiptPage)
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
