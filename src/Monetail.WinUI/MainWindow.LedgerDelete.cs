using System.Net;
using Monetail.Domain.Ledgers;
using Monetail.Windows.Authentication;
using Monetail.Windows.Client.Transport;
using Monetail.Windows.Presentation.Management;
using Monetail.WinUI.Views;
using Monetail.WinUI.Views.Ledgers;
using DeleteOperation = Monetail.WinUI.Views.Ledgers.LedgerDeleteDialog.Operation;

namespace Monetail.WinUI;

public sealed partial class MainWindow
{
    private LedgerDeleteDialog? deleteDialog;

    private async void BeginLedgerDelete(object? sender, LedgerInfo target)
    {
        if (closed || busy || authentication is not null || ManagementDialogOpen ||
            sender is not LedgerChoiceView page || !ReferenceEquals(page, OrderChoices) ||
            page.SelectedId != target.LedgerId || !page.CanManageRow(target))
            return;

        var dialog = new LedgerDeleteDialog(target, (confirmation, operation) => SubmitLedgerDeleteAsync(page, confirmation, operation))
        {
            XamlRoot = page.XamlRoot
        };
        deleteDialog = dialog;
        try
        {
            await dialog.ShowAsync();
        }
        finally
        {
            if (ReferenceEquals(deleteDialog, dialog))
                deleteDialog = null;
        }
    }

    private Task SubmitLedgerDeleteAsync(LedgerChoiceView page, LedgerDeleteDialog dialog, DeleteOperation operation)
    {
        var api = connection.Api;
        var target = dialog.Target;
        bool Current() => !closed && authentication is null && ReferenceEquals(deleteDialog, dialog) &&
            ReferenceEquals(page, OrderChoices) && ReferenceEquals(api, connection.Api);

        return RunAsync(async () =>
        {
            if (!Current())
                return;
            if (operation == DeleteOperation.Delete)
            {
                if (!page.Ledgers.Any(row => row.LedgerId == target.LedgerId && page.CanManageRow(row)))
                {
                    dialog.ShowNotice("この家計簿を削除する権限を確認できません。", DeleteOperation.CheckPermission);
                    return;
                }
                try
                {
                    var saved = await api.DeleteLedgerAsync(target, lifetime.Token);
                    if (Current())
                    {
                        dialog.Release();
                        AcceptLedgerList(api, saved, deletedLedger: target.LedgerId);
                    }
                    return;
                }
                catch (LedgerRevisionConflictException)
                {
                    if (Current())
                    {
                        memberships.MarkTargetUnverified(target.LedgerId);
                        page.Render(memberships);
                        dialog.ShowNotice("ほかの操作で家計簿が更新されています。再読込すると最新の内容で削除を確認します。", DeleteOperation.Reload);
                    }
                    return;
                }
                catch (LedgerRequestException error) when (error.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.NotFound)
                {
                    if (!Current())
                        return;
                    memberships.MarkTargetUnverified(target.LedgerId);
                    page.Render(memberships);
                    if (currentLedger?.LedgerId == target.LedgerId)
                        SynchronizeOpenedLedger(api);
                    operation = DeleteOperation.CheckPermission;
                }
                catch (LedgerRequestException error) when (error.StatusCode == HttpStatusCode.Conflict)
                {
                    if (Current())
                        dialog.ShowNotice("レシート・振替・残高・支払メモが残っている家計簿は削除できません。");
                    return;
                }
                catch (Exception error) when (error is ApiConnectionException or OperationCanceledException)
                {
                    if (Current())
                        await ReadAfterUnknownDeleteAsync();
                    return;
                }
            }

            await ReadLedgerActionTargetAsync(page, api, target.LedgerId, Current, verified =>
            {
                if (verified.Role != LedgerRole.Admin)
                    dialog.ShowNotice("この家計簿を削除する権限がありません。", allowDelete: false);
                else if (operation == DeleteOperation.Reload)
                {
                    dialog.ShowTarget(verified);
                }
                else
                    dialog.ShowNotice("削除は拒否されました。現在の管理権限を確認しました。");
            }, dialog.Release, () => dialog.ShowNotice(operation == DeleteOperation.Reload
                ? "再読込できませんでした。削除確認の対象と元の版を保持しています。"
                : ManagementContext.PermissionCheckFailure, operation));
        }, message =>
        {
            if (Current())
                dialog.ShowNotice(message);
        });

        async Task ReadAfterUnknownDeleteAsync()
        {
            const string unknown = "削除結果を確認できませんでした。";
            memberships.BeginRefresh();
            page.Render(memberships);
            try
            {
                var latest = await api.ListLedgersAsync(lifetime.Token);
                if (!Current())
                    return;
                dialog.Release();
                AcceptLedgerList(api, latest);
                ShowError(unknown);
            }
            catch (Exception error) when (error is AuthenticationRejectedException or AuthenticationContextChangedException)
            {
                if (!Current())
                    return;
                if (account is { } owner && connection.Endpoint is { } origin)
                    listRecoveryOwner = (owner.AuthUserId, origin.Value, unknown);
                throw;
            }
            catch (Exception error) when (error is LedgerRequestException or ApiConnectionException or OperationCanceledException)
            {
                if (!Current())
                    return;
                dialog.Release();
                FailMembershipRead();
                ShowError(unknown + " 所属一覧を再取得できませんでした。");
            }
        }
    }
}
