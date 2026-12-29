using System.Net;
using Monetail.Windows.Authentication;
using Monetail.Windows.Client.Transport;
using Monetail.Windows.Presentation.Management;
using Monetail.WinUI.Views;

namespace Monetail.WinUI;

public sealed partial class MainWindow
{
    // 401で画面を離れる場合だけ、同じ本人・接続先に限って改名の入力を退避する。
    private (Guid AccountId, string Origin, LedgerRenameViewModel Editor, Task Closing)? renameRecovery;

    private Task RunLedgerRowActionAsync(LedgerChoiceView page,
        Func<LedgerRowActions, Task<LedgerRowActions.Outcome?>> action, Action<string>? failed)
    {
        var api = connection.Api;
        var owner = account?.AuthUserId;
        var opened = currentLedger?.LedgerId;
        var rename = page.Rename;
        var delete = page.Delete;
        bool Current() => !closed && authentication is null && account?.AuthUserId == owner &&
            currentLedger?.LedgerId == opened && ReferenceEquals(api, connection.Api) && ReferenceEquals(page, OrderChoices) &&
            ReferenceEquals(rename, page.Rename) && ReferenceEquals(delete, page.Delete);
        return RunAsync(async () =>
        {
            if (!Current())
                return;
            LedgerRowActions.Outcome? result;
            try
            {
                result = await action(new(api, memberships, opened, lifetime.Token, Current, selected =>
                {
                    page.Render(memberships);
                    if (selected is Guid id)
                        page.SelectLedger(id);
                }, verified => SynchronizeOpenedLedger(api, verified)));
            }
            catch (Exception error) when (!Current() && error is AuthenticationRejectedException or AuthenticationContextChangedException)
            {
                return;
            }
            if (!Current() || result is null)
                return;
            page.CloseRowDialog();
            switch (result)
            {
                case LedgerRowActions.Outcome.Saved saved:
                    AcceptLedgerList(api, saved.List, deletedLedger: saved.Deleted);
                    break;
                case LedgerRowActions.Outcome.Missing missing:
                    if (opened == missing.Id)
                        await ShowMembershipAfterRemovalAsync(api, lifetime.Token);
                    else
                        await RefreshAfterTargetLossAsync(page, api, missing.Id);
                    break;
                case LedgerRowActions.Outcome.UnknownDelete { List: { } latest }:
                    AcceptLedgerList(api, latest);
                    ShowError(LedgerDeleteViewModel.UnknownNotice);
                    break;
                case LedgerRowActions.Outcome.UnknownDelete:
                    FailMembershipRead();
                    ShowError(LedgerDeleteViewModel.UnknownNotice + " 所属一覧を再取得できませんでした。");
                    break;
            }
        }, message =>
        {
            if (Current())
                (failed ?? ShowError)(message);
        });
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
        if (renameRecovery is not { } owner)
            return false;
        if (owner.AccountId != authenticated.AuthUserId || owner.Origin != connection.Endpoint?.Value ||
            OrderChoices is not { } original)
        {
            renameRecovery = null;
            DiscardAccountOrder();
            return false;
        }
        var api = connection.Api;
        var editor = owner.Editor;
        var flow = authentication;
        var step = flow?.Page;
        bool Current() => !closed && !token.IsCancellationRequested && renameRecovery == owner &&
            ReferenceEquals(original, OrderChoices) && ReferenceEquals(api, connection.Api) &&
            ReferenceEquals(flow, authentication) && ReferenceEquals(step, flow?.Page);
        try
        {
            await owner.Closing.WaitAsync(token);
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
            renameRecovery = null;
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
                page.ShowRename(editor);
            }
            else
            {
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
