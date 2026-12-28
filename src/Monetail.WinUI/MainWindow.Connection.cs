using Monetail.Windows.Authentication;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Monetail.Windows.Client;
using Monetail.Windows.Client.Transport;
using Monetail.Windows.Presentation.Connection;
using Monetail.WinUI.Views;
using Monetail.WinUI.Views.Connection;
using Monetail.WinUI.Authentication;

namespace Monetail.WinUI;

public sealed partial class MainWindow
{
    private readonly ClientConnection connection;
    private readonly CancellationTokenSource lifetime = new();
    private AuthenticatedAccount? account;
    private bool busy;
    private bool closed;

    private AuthenticationFlow? authentication;

    private AuthenticationFlow GetAuthentication() => authentication ??= new AuthenticationFlow(
        connection, lifetime.Token, RunAuthenticationAsync, () => !busy && !closed,
        AuthenticatedAsync, DiscardAfterEndpointChange, NavigateToLogin, ShowConnectionAsync, AuthenticationNotice, Close);

    private AuthenticationFlow? ShowAuthentication()
    {
        if (closed || RecordEditorActive && !EditorAwaitingLogin)
            return null;
        if (creationOwner is null)
            ReleaseLedgerPage();
        else
            LedgerPageHost.Visibility = Visibility.Collapsed;
        HideWorkspace();
        var flow = GetAuthentication();
        AuthenticationHost.Content = flow.View;
        AuthenticationHost.Visibility = Visibility.Visible;
        return flow;
    }

    private void ReleaseAuthentication()
    {
        var flow = authentication;
        authentication = null;
        AuthenticationHost.Content = null;
        AuthenticationHost.Visibility = Visibility.Collapsed;
        flow?.Dispose();
    }

    private object? CurrentPage => authentication?.Page ?? (LedgerPageHost.Content as Frame)?.Content ?? WorkspaceHost.Content;

    internal async Task StartAsync()
    {
        if (authentication is not { } flow)
            return;

        try
        {
            await flow.StartAsync();
        }
        catch (Exception startupFailure)
        {
            CloseAfterStartupFailure(startupFailure);
            throw;
        }
    }

    internal void CloseAfterStartupFailure(Exception startupFailure)
    {
        if (closed)
            return;
        try
        {
            Close();
        }
        catch (Exception closeFailure)
        {
            throw new AggregateException(startupFailure, closeFailure);
        }
    }

    private Task RunAuthenticationAsync(Func<Task> action, Action<string> failed) => RunAsync(action, message =>
    {
        if (ShowAuthentication() is not null)
            failed(message);
    });

    private async Task AuthenticatedAsync(AuthenticatedAccount authenticated, CancellationToken token, bool fromBrowser)
    {
        token.ThrowIfCancellationRequested();
        if (await RecoverLedgerRenameAsync(authenticated, token) || await RecoverMembershipListAsync(authenticated, token))
        {
            if (fromBrowser && !closed)
                BringToFront();
            return;
        }
        if (creationOwner is { } owner)
        {
            creationOwner = null;
            if (owner.AccountId == authenticated.AuthUserId && owner.Origin == connection.Endpoint?.Value && CreationView is { } creation)
            {
                account = authenticated;
                ReleaseAuthentication();
                LedgerPageHost.Visibility = Visibility.Visible;
                ErrorNotice.ActionButton = null;
                if (creation.MembershipPending)
                    ShowCreationMembershipRetry(creation, connection.Api);
                else if (creation.CreationInitiallyRejected)
                    ShowError("作成要求の内容が一致しません。この要求は終了しています。");
                else
                    ShowError(creation.CreationEnded
                        ? "作成結果を確認できませんでした。この要求の再試行は終了しています。"
                        : "再ログインしました。作成するには入力を確認し、作成または再試行を選択してください。");
                if (fromBrowser && !closed)
                    BringToFront();
                return;
            }
            ReleaseLedgerPage();
            ClearLedger();
        }
        if (!await RecoverRetainedWorkspaceAsync(authenticated, token))
        {
            account = authenticated;
            await OpenInitialLedgerAsync(token);
        }
        if (fromBrowser && !closed)
            BringToFront();
    }

    private void AuthenticationNotice(string? message)
    {
        if (message is not null)
            ShowError(message);
        else
        {
            ErrorNotice.ActionButton = null;
        ErrorNotice.IsOpen = false;
            ErrorNotice.Visibility = Visibility.Collapsed;
        }
    }

    private async Task ShowConnectionAsync()
    {
        if (!EditorAwaitingLogin && !await LeaveRecordEditorAsync()) return;
        if (account is not null && currentLedger is not null)
        {
            NavigateWorkspace(WorkspaceScreen.ManagementPage);
            if (ManagementPage is { } page)
                await page.OpenSectionAsync(Monetail.Windows.Presentation.Workspace.ManagementSection.Connection);
            return;
        }
        OpenConnectionSetup();
    }

    private void OpenConnectionSetup() => ShowAuthentication()?.ShowConnectionSetup();

    private async Task ConnectAsync(ApiEndpoint candidate, CancellationToken token)
    {
        if (!EditorAwaitingLogin && !await LeaveRecordEditorAsync()) return;
        if (!closed && !token.IsCancellationRequested)
            await GetAuthentication().ConnectAsync(candidate, token);
    }

    private bool EditorAwaitingLogin => TransferPage?.ViewModel?.AwaitingLogin == true || ReceiptPage?.ViewModel?.AwaitingLogin == true || management?.Context.IsSuspended == true;

    // ログインへの移動準備。画面表示だけでは編集状態を破棄しない。
    private void NavigateToLogin(string? message = null)
    {
        if (closed)
            return;
        if (CreationView is not null && account is { } creator && connection.Endpoint is { } endpoint)
            creationOwner = (creator.AuthUserId, endpoint.Value);
        var openingFromList = selectingLedger && currentLedger is null && CurrentPage is LedgerChoiceView;
        if ((openingFromList || OrderChoices?.Order is not null || deleteDialog is not null) &&
            account is { } owner && connection.Endpoint is { } origin)
        {
            listRecoveryOwner ??= (owner.AuthUserId, origin.Value, null);
            if (openingFromList)
            {
                // 起動時一覧に復帰する。古い所属・選択は退避せず、open-lastによる自動選択もしない。
                memberships.Clear();
                OrderChoices?.Render(memberships, clearSelection: true);
            }
        }
        if (ledgerRename is not null && account is { } editor && connection.Endpoint is { } address)
        {
            renameOwner ??= (editor.AuthUserId, address.Value);
            HideRenameDialog();
        }
        deleteDialog?.Release();
        var suspended = renameOwner is not null || listRecoveryOwner is not null || creationOwner is not null || SuspendWorkspaceForAuthentication();
        account = null;
        if (!suspended)
        {
            DiscardLedgerContents();
            ClearLedger();
        }
        ShowLogin(message);
    }

    private void ShowLogin(string? message = null)
    {
        if (closed || RecordEditorActive && !EditorAwaitingLogin)
            return;
        ShowAuthentication()?.ShowLogin(message);
    }

    private async Task LogoutAsync()
    {
        if (!await LeaveRecordEditorAsync() || !await ConfirmOrderLeaveAsync())
            return;
        ReturnFromReleasedEditor();
        await RunAsync(async () =>
    {
        await connection.Session.LogoutAsync(lifetime.Token);
        account = null;
        DiscardLedgerContents();
        ClearLedger();
        ShowLogin();
    });
    }

    // 例外分類・busy・認証退避は共通。認証側だけが失敗の表示先を渡す。
    private async Task RunAsync(Func<Task> action, Action<string>? failed = null)
    {
        if (busy || closed)
            return;
        Action<string> report = failed ?? ShowError;
        var forgetPosition = ReceiptPage?.RememberProvisionalPosition() ?? TransferPage?.RememberProvisionalPosition();
        busy = true;
        ErrorNotice.IsOpen = false;
        ErrorNotice.Visibility = Visibility.Collapsed;
        SetOperationsEnabled(false);
        try
        {
            await action();
        }
        catch (OperationCanceledException) when (closed) { }
        catch (ObjectDisposedException) when (closed) { }
        catch (AuthenticationRejectedException)
        {
            NavigateToLogin("ログインを継続できません。もう一度ログインしてください。");
        }
        catch (AuthenticationContextChangedException error)
        {
            NavigateToLogin(error.Message);
        }
        catch (LedgerRequestException error)
        {
            var message = error.StatusCode switch
            {
                HttpStatusCode.NotFound => "この家計簿は開けません。参加状態を確認してください。",
                HttpStatusCode.Forbidden => "この操作を行う権限がありません。",
                HttpStatusCode.ServiceUnavailable => "サーバーが一時的に利用できません。",
                HttpStatusCode.TooManyRequests => "操作回数の上限に達しました。しばらく待って再試行してください。",
                _ => "家計簿の操作を完了できませんでした。内容を確認して再試行してください。"
            };
            report(message);
        }
        catch (Exception error) when (error is CategoryRequestException { StatusCode: HttpStatusCode.ServiceUnavailable }
            or PeopleRequestException { StatusCode: HttpStatusCode.ServiceUnavailable }
            or ParticipantRequestException { StatusCode: HttpStatusCode.ServiceUnavailable }
            or PaymentMethodRequestException { StatusCode: HttpStatusCode.ServiceUnavailable })
        {
            report("サーバーが一時的に利用できません。");
        }
        catch (CategoryRequestException)
        {
            report("科目一覧を取得できませんでした。参加状態と権限を確認してください。");
        }
        catch (PaymentMethodRequestException)
        {
            report("支払方法一覧を取得できませんでした。参加状態と権限を確認してください。");
        }
        catch (PeopleRequestException error)
        {
            report(error.StatusCode == HttpStatusCode.TooManyRequests
                ? "操作回数の上限に達しました。しばらく待って再試行してください。"
                : "人物一覧を取得できませんでした。家計簿への参加状態と権限を確認してください。");
        }
        catch (Exception error) when (error is ApiConnectionException or HttpRequestException or OperationCanceledException
            or IOException or UnauthorizedAccessException or CryptographicException or SocketException)
        {
            var message = error is IOException or UnauthorizedAccessException or CryptographicException
                ? "設定・認証情報を読み書きできませんでした。保存先へのアクセスを確認してください。"
                : "サーバーに接続できませんでした。接続先と通信状態を確認してください。";
            report(message);
        }
        finally
        {
            busy = false;
            forgetPosition?.Invoke();
            if (!closed)
            {
                SetOperationsEnabled(true);
                if (CreationView is null && OrderChoices is null && account is not null && currentLedger is { } ledger)
                {
                    var api = connection.Api;
                    var permissions = api.LedgerPermissions(ledger.LedgerId);
                    if (permissions is { CurrentRole: null })
                        await ShowMembershipAfterRemovalAsync(api, lifetime.Token);
                    else if (permissions is null && !EditorAwaitingLogin &&
                        ManagementPage?.ViewModel.Participants.InvitationReplayNotFound != true)
                        ShowPermissionCheckError(ledger.LedgerId, api);
                }
            }
        }
    }

    private void ShowPermissionCheckError(Guid ledger, MonetailApiClient api)
    {
        ShowError("家計簿への参加状態と権限を確認できませんでした。");
        var retry = new Button { Content = "再試行" };
        retry.Click += async (_, _) =>
        {
            if (currentLedger?.LedgerId == ledger && ReferenceEquals(api, connection.Api))
                await RunAsync(async () => { await api.GetLedgerAsync(ledger, lifetime.Token); });
        };
        ErrorNotice.ActionButton = retry;
    }

    private void SetOperationsEnabled(bool enabled)
    {
        Operations.IsEnabled = enabled;
        if (CreationView is { } creation)
            creation.IsEnabled = enabled;
        authentication?.SetOperationsEnabled();
        if (management is not null)
            management.Context.IsBusy = !enabled;
        var showProgress = !enabled && authentication?.IsStarting != true;
        BusyProgress.IsActive = showProgress;
        BusyProgress.Visibility = showProgress ? Visibility.Visible : Visibility.Collapsed;
    }

    private void SuspendRecordReads()
    {
        CancelReceiptOpening();
        CancelTransferOpening();
        if (RecordPage is { } page)
            page.Suspend();
        else
            recordHome?.Suspend();
    }

    private void ShowError(string message)
    {
        ErrorNotice.Message = message;
        ErrorNotice.Visibility = Visibility.Visible;
        ErrorNotice.IsOpen = true;
    }

    private void CloseError(InfoBar sender, InfoBarClosedEventArgs args)
    {
        if (!sender.IsOpen) sender.Visibility = Visibility.Collapsed;
    }

    private void CloseConnection(object sender, WindowEventArgs args)
    {
        if (closed)
            return;
        closed = true;
        try
        {
            AppWindow.Closing -= ConfirmWindowClosing;
            deleteDialog?.Release();
            EndLedgerRename();
            RecordPage?.Suspend();
            ReleaseAuthentication();
            ReleaseLedgerPage();
            ResetTransferEditor();
            ResetReceiptEditor();
            ResetRecordHome();
            ReleaseWorkspace();
            connection.MastersChanged -= ReceiptMasterChanged;
            DiscardManagement();
        }
        finally
        {
            try
            {
                lifetime.Cancel();
            }
            finally
            {
                releaseWindowServices();
            }
        }
    }
}
