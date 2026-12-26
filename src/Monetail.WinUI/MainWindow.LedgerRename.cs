using System.Net;
using Monetail.Windows.Authentication;
using Monetail.Windows.Client.Transport;
using Monetail.Windows.Presentation.Management;
using Monetail.WinUI.Views;
using Monetail.WinUI.Views.Ledgers;

namespace Monetail.WinUI;

public sealed partial class MainWindow
{
    private LedgerRenameViewModel? ledgerRename;
    private LedgerRenameDialog? renameDialog;
    private Task renameClosing = Task.CompletedTask;
    private (Guid AccountId, string Origin)? renameOwner;

    private void BeginLedgerRename(object? sender, LedgerInfo row)
    {
        if (closed || busy || authentication is not null || ledgerRename is not null ||
            sender is not LedgerChoiceView page || !ReferenceEquals(page, OrderChoices) || !page.CanStartOrder ||
            page.SelectedId != row.LedgerId || !page.CanRename(row))
            return;
        ledgerRename = new(row);
        PresentLedgerRename(page, ledgerRename);
    }

    private void PresentLedgerRename(LedgerChoiceView page, LedgerRenameViewModel editor)
    {
        var dialog = new LedgerRenameDialog(editor, () => SubmitLedgerRenameAsync(page, editor)) { XamlRoot = page.XamlRoot };
        renameDialog = dialog;
        renameClosing = ShowAsync();
        async Task ShowAsync()
        {
            try
            {
                await dialog.ShowAsync();
            }
            finally
            {
                if (ReferenceEquals(renameDialog, dialog))
                    EndLedgerRename();
            }
        }
    }

    private void HideRenameDialog()
    {
        var dialog = renameDialog;
        renameDialog = null;
        dialog?.Release();
    }

    private void EndLedgerRename()
    {
        ledgerRename = null;
        renameOwner = null;
        HideRenameDialog();
    }

    private Task SubmitLedgerRenameAsync(LedgerChoiceView page, LedgerRenameViewModel editor)
    {
        var api = connection.Api;
        bool Current() => !closed && authentication is null && ReferenceEquals(ledgerRename, editor) &&
            ReferenceEquals(page, OrderChoices) && ReferenceEquals(api, connection.Api);
        if (!Current())
            return Task.CompletedTask;
        return RunAsync(async () =>
        {
            if (!editor.NeedsPermissionCheck)
            {
                try
                {
                    var saved = await editor.SaveAsync(api, lifetime.Token);
                    if (saved is not null && Current())
                    {
                        ledgerList = saved;
                        page.Ledgers = saved.Ledgers;
                        page.AcceptMembershipList();
                        if (currentLedger?.LedgerId == editor.Target.LedgerId)
                            DisplayLedgerHeader(saved.Ledgers.Single(row => row.LedgerId == editor.Target.LedgerId));
                        EndLedgerRename();
                    }
                    return;
                }
                catch (LedgerRequestException error) when (error.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.NotFound)
                {
                    if (!Current())
                        return;
                    editor.PermissionCheckFailed();
                }
            }

            try
            {
                var verified = await api.ReadLedgerRenameTargetAsync(editor.Target.LedgerId, currentLedger?.LedgerId, lifetime.Token);
                if (!Current())
                    return;
                editor.ApplyPermission(verified);
                page.SetRenamePermissionChecked(verified.LedgerId, true);
                if (ledgerList is { } previous)
                {
                    ledgerList = WithVerifiedRow(previous, verified);
                    page.Ledgers = ledgerList.Ledgers;
                    page.SelectLedger(verified.LedgerId);
                }
                if (currentLedger?.LedgerId == verified.LedgerId)
                    RebindLedgerAfterRenameCheck(api, verified);
            }
            catch (LedgerRequestException error) when (error.StatusCode == HttpStatusCode.NotFound)
            {
                if (!Current())
                    return;
                EndLedgerRename();
                if (currentLedger?.LedgerId == editor.Target.LedgerId)
                    await ShowMembershipAfterRemovalAsync(api, lifetime.Token);
                else
                    await RefreshAfterRenameTargetLossAsync(page, api, editor.Target.LedgerId);
            }
            catch (Exception error) when (error is ApiConnectionException or LedgerRequestException)
            {
                if (Current())
                {
                    editor.PermissionCheckFailed();
                    page.SetRenamePermissionChecked(editor.Target.LedgerId, false);
                    page.ShowRefreshRetry(true);
                }
            }
        });
    }

    // 名前・権限の照合では本人の保存順と順序版を更新しない。
    private static LedgerList WithVerifiedRow(LedgerList list, LedgerInfo target) =>
        list with { Ledgers = list.Ledgers.Select(row => row.LedgerId == target.LedgerId ? target : row).ToArray() };

    private void RebindLedgerAfterRenameCheck(MonetailApiClient api, LedgerInfo opened)
    {
        DisplayLedgerHeader(opened);
        if (management is { } settings)
        {
            settings.Context.Rebind(api);
            settings.DropInaccessibleParticipants();
        }
    }

    private async Task RefreshAfterRenameTargetLossAsync(LedgerChoiceView page, MonetailApiClient api, Guid lost)
    {
        const string removed = "この家計簿には参加していないか、家計簿が存在しません。";
        bool Current() => !closed && authentication is null && ReferenceEquals(page, OrderChoices) && ReferenceEquals(api, connection.Api);
        // 参加喪失を確認した行は一覧再取得失敗時にも表示しない。古い順序版で書き込まない。
        page.CanStartOrder = false;
        page.Ledgers = page.Ledgers.Where(row => row.LedgerId != lost).ToArray();
        ledgerList = null;
        try
        {
            var latest = await api.ListLedgersAsync(lifetime.Token);
            if (!Current())
                return;
            ledgerList = latest;
            page.Ledgers = latest.Ledgers;
            page.AcceptMembershipList();
            ShowError(removed);
        }
        catch (Exception error) when (error is ApiConnectionException or LedgerRequestException)
        {
            if (!Current())
                return;
            page.ShowRefreshRetry(true);
            ShowError(removed + " 所属一覧を再取得できませんでした。");
        }
    }

    private async Task<bool> RecoverLedgerRenameAsync(AuthenticatedAccount authenticated, CancellationToken token)
    {
        if (renameOwner is not { } owner)
            return false;
        if (owner.AccountId != authenticated.AuthUserId || owner.Origin != connection.Endpoint?.Value ||
            ledgerRename is not { } editor || OrderChoices is not { } original)
        {
            EndLedgerRename();
            DiscardAccountOrder();
            return false;
        }
        var api = connection.Api;
        var flow = authentication;
        var step = flow?.Page;
        bool Current() => !closed && !token.IsCancellationRequested && renameOwner == owner &&
            ReferenceEquals(editor, ledgerRename) && ReferenceEquals(original, OrderChoices) && ReferenceEquals(api, connection.Api) &&
            ReferenceEquals(flow, authentication) && ReferenceEquals(step, flow?.Page);
        try
        {
            await renameClosing.WaitAsync(token);
            var list = await api.ReadAccountOrderRecoveryAsync(currentLedger?.LedgerId, token);
            if (!Current())
                return true;
            LedgerInfo? verified;
            try
            {
                verified = await api.ReadLedgerRenameTargetAsync(editor.Target.LedgerId, currentLedger?.LedgerId, token);
            }
            catch (LedgerRequestException error) when (error.StatusCode == HttpStatusCode.NotFound)
            {
                verified = null;
            }
            if (!Current())
                return true;
            if (verified is not null && !list.Ledgers.Any(row => row.LedgerId == verified.LedgerId))
            {
                // 所属一覧を読んだ後に再参加した場合、未掲載の対象や推測した順序版で編集を再開しない。
                flow?.ShowRecoveryFailure("確認中に参加状態が変更されました。所属一覧を再確認してください。",
                    next => RecoverLedgerRenameAsync(authenticated, next));
                return true;
            }
            account = authenticated;
            renameOwner = null;
            if (verified is not null)
            {
                editor.ApplyPermission(verified);
                list = WithVerifiedRow(list, verified);
            }
            else
                EndLedgerRename();

            var opened = list.Ledgers.FirstOrDefault(row => row.LedgerId == currentLedger?.LedgerId);
            if (currentLedger is not null && (opened is null || verified is null && opened.LedgerId == editor.Target.LedgerId))
            {
                DiscardLedgerContents();
                ClearLedger();
                ledgerList = list;
                NavigateWorkspace(WorkspaceScreen.LedgerChoicePage);
            }
            else
            {
                ReleaseAuthentication();
                WorkspaceHost.Visibility = Microsoft.UI.Xaml.Visibility.Visible;
                WorkspaceHeader.Visibility = currentLedger is null ? Microsoft.UI.Xaml.Visibility.Collapsed : Microsoft.UI.Xaml.Visibility.Visible;
                if (opened is not null)
                {
                    RebindLedgerAfterRenameCheck(api, opened);
                    if (management is not null)
                        management.AccountName = authenticated.DisplayName;
                    recordHome?.Rebind(api, lifetime.Token);
                }
            }
            var page = OrderChoices!;
            ledgerList = list;
            page.Ledgers = list.Ledgers;
            page.AcceptMembershipList();
            if (verified is not null)
            {
                page.SelectLedger(verified.LedgerId);
                PresentLedgerRename(page, editor);
            }
            else if (list.Ledgers.Any(row => row.LedgerId == editor.Target.LedgerId))
                await RefreshAfterRenameTargetLossAsync(page, api, editor.Target.LedgerId);
            else
                ShowError("この家計簿には参加していないか、家計簿が存在しません。");
        }
        catch (Exception error) when (error is AuthenticationRejectedException or AuthenticationContextChangedException)
        {
            if (Current())
                ShowLogin("ログインを継続できません。家計簿名の入力を保持しています。");
            else if (!closed && authentication is null && ReferenceEquals(api, connection.Api))
                NavigateToLogin();
        }
        catch (Exception error) when (error is ApiConnectionException or DefiniteApiResponseException or OperationCanceledException)
        {
            if (Current())
                flow?.ShowRecoveryFailure("家計簿への参加状態と権限を確認できませんでした。", next => RecoverLedgerRenameAsync(authenticated, next));
        }
        return true;
    }
}
