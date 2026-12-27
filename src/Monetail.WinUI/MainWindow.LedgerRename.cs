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
        if (closed || busy || authentication is not null || ManagementDialogOpen ||
            sender is not LedgerChoiceView page || !ReferenceEquals(page, OrderChoices) ||
            page.SelectedId != row.LedgerId || !page.CanManageRow(row))
            return;
        ledgerRename = new(row);
        PresentLedgerRename(page, ledgerRename);
    }

    private void PresentLedgerRename(LedgerChoiceView page, LedgerRenameViewModel editor)
    {
        var dialog = new LedgerRenameDialog(editor, reload => SubmitLedgerRenameAsync(page, editor, reload)) { XamlRoot = page.XamlRoot };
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

    private Task SubmitLedgerRenameAsync(LedgerChoiceView page, LedgerRenameViewModel editor, bool reload)
    {
        var api = connection.Api;
        bool Current() => !closed && authentication is null && ReferenceEquals(ledgerRename, editor) &&
            ReferenceEquals(page, OrderChoices) && ReferenceEquals(api, connection.Api);
        if (!Current() || reload && !editor.CanReload)
            return Task.CompletedTask;
        return RunAsync(async () =>
        {
            if (!reload && !editor.NeedsPermissionCheck)
            {
                try
                {
                    var saved = await editor.SaveAsync(api, lifetime.Token);
                    if (!Current())
                        return;
                    if (saved is not null)
                    {
                        EndLedgerRename();
                        AcceptLedgerList(api, saved);
                    }
                    else if (editor.IsConflicted)
                    {
                        memberships.MarkTargetUnverified(editor.Target.LedgerId);
                        page.Render(memberships);
                    }
                    return;
                }
                catch (LedgerRequestException error) when (error.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.NotFound)
                {
                    if (!Current())
                        return;
                    editor.PermissionCheckFailed();
                    memberships.MarkTargetUnverified(editor.Target.LedgerId);
                    page.Render(memberships);
                    if (currentLedger?.LedgerId == editor.Target.LedgerId)
                        SynchronizeOpenedLedger(api);
                }
            }

            await ReadLedgerActionTargetAsync(page, api, editor.Target.LedgerId, Current, verified =>
            {
                if (reload)
                    editor.ReloadVerified(verified);
                else
                    editor.ApplyPermission(verified);
            }, EndLedgerRename, () =>
            {
                if (reload)
                    editor.ReloadFailed();
                else
                    editor.PermissionCheckFailed();
            });
        });
    }

    // 競合の明示再読込と403・404後の権限確認。選択対象と開いている家計簿を区別する。
    private async Task ReadLedgerActionTargetAsync(LedgerChoiceView page, MonetailApiClient api, Guid targetId,
        Func<bool> current, Action<LedgerInfo> accept, Action close, Action failed)
    {
        try
        {
            var verified = await api.ReadLedgerManagementTargetAsync(targetId, currentLedger?.LedgerId, lifetime.Token);
            if (!current())
                return;
            memberships.AcceptPermission(verified);
            page.Render(memberships);
            page.SelectLedger(verified.LedgerId);
            if (currentLedger?.LedgerId == verified.LedgerId)
                SynchronizeOpenedLedger(api, verified);
            accept(verified);
        }
        catch (LedgerRequestException error) when (error.StatusCode == HttpStatusCode.NotFound)
        {
            if (!current())
                return;
            close();
            if (currentLedger?.LedgerId == targetId)
                await ShowMembershipAfterRemovalAsync(api, lifetime.Token);
            else
                await RefreshAfterTargetLossAsync(page, api, targetId);
        }
        catch (Exception error) when (error is ApiConnectionException or LedgerRequestException or OperationCanceledException)
        {
            if (!current())
                return;
            memberships.MarkTargetUnverified(targetId);
            page.Render(memberships);
            failed();
        }
    }

    private async Task RefreshAfterTargetLossAsync(LedgerChoiceView page, MonetailApiClient api, Guid lost)
    {
        bool Current() => !closed && authentication is null && ReferenceEquals(page, OrderChoices) && ReferenceEquals(api, connection.Api);
        // 参加喪失を確認した行は一覧再取得失敗時にも表示しない。古い順序版で書き込まない。
        memberships.RemoveTarget(lost);
        page.Render(memberships, clearSelection: true);
        try
        {
            var latest = await api.ListLedgersAsync(lifetime.Token);
            if (!Current())
                return;
            AcceptLedgerList(api, latest);
            ShowError(MembershipLost);
        }
        catch (Exception error) when (error is ApiConnectionException or LedgerRequestException)
        {
            if (!Current())
                return;
            FailMembershipRead();
            ShowError(MembershipLost + " 所属一覧を再取得できませんでした。");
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
                verified = await api.ReadLedgerManagementTargetAsync(editor.Target.LedgerId, currentLedger?.LedgerId, token);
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
            ReleaseAuthentication();
            // 個別GETは一覧より新しい。確認済みのアクセス喪失を古い一覧行で復活させない。
            var missingFromNewerRead = verified is null && list.Ledgers.Any(row => row.LedgerId == editor.Target.LedgerId);
            if (missingFromNewerRead)
                list = list with { Ledgers = list.Ledgers.Where(row => row.LedgerId != editor.Target.LedgerId).ToArray() };
            else if (verified is not null)
                list = list with { Ledgers = list.Ledgers.Select(row => row.LedgerId == verified.LedgerId ? verified : row).ToArray() };

            if (!AcceptLedgerList(api, list))
                RevealMembershipWorkspace();
            var page = OrderChoices!;
            if (verified is not null)
            {
                editor.ApplyPermission(verified);
                page.SelectLedger(verified.LedgerId);
                PresentLedgerRename(page, editor);
            }
            else
            {
                EndLedgerRename();
                if (missingFromNewerRead)
                    await RefreshAfterTargetLossAsync(page, api, editor.Target.LedgerId);
                else
                    ShowError(MembershipLost);
            }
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
