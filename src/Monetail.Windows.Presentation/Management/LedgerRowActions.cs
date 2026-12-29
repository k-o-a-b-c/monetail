using System.Net;
using Monetail.Windows.Authentication;
using Monetail.Windows.Client.Transport;

namespace Monetail.Windows.Presentation.Management;

// ダイアログの一操作。所属一覧は複製せず、起動時と管理画面で同じ状態・対象確認を使う。
public sealed class LedgerRowActions(MonetailApiClient api, LedgerChoiceState choices, Guid? opened,
    CancellationToken token, Func<bool> current, Action<Guid?> render, Action<LedgerInfo?> synchronizeOpened)
{
    public abstract record Outcome
    {
        public sealed record Saved(LedgerList List, Guid? Deleted = null) : Outcome;
        public sealed record Missing(Guid Id) : Outcome;
        public sealed record UnknownDelete(LedgerList? List) : Outcome;
    }

    public async Task<Outcome?> RenameAsync(LedgerRenameViewModel editor, bool reload)
    {
        if (!current() || reload && !editor.CanReload)
            return null;
        if (!reload && !editor.NeedsPermissionCheck)
        {
            try
            {
                var saved = await editor.SaveAsync(api, token);
                if (!current())
                    return null;
                if (saved is not null)
                    return new Outcome.Saved(saved);
                if (editor.IsConflicted)
                    MarkUnverified(editor.Target.LedgerId);
                return null;
            }
            catch (LedgerRequestException error) when (error.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.NotFound)
            {
                if (!current())
                    return null;
                editor.PermissionCheckFailed();
                MarkUnverified(editor.Target.LedgerId, sync: true);
            }
        }
        return await ReadTargetAsync(editor.Target.LedgerId,
            reload ? editor.ReloadVerified : editor.ApplyPermission,
            reload ? editor.ReloadFailed : editor.PermissionCheckFailed);
    }

    public async Task<Outcome?> DeleteAsync(LedgerDeleteViewModel editor)
    {
        if (!current())
            return null;
        var id = editor.Target.LedgerId;
        if (editor.Retry is null)
        {
            if (!editor.CanDelete)
                return null;
            if (choices.List?.Ledgers.Any(row => row.LedgerId == id && choices.CanManageRow(row)) != true)
            {
                editor.NotVerified();
                return null;
            }
            try
            {
                var saved = await api.DeleteLedgerAsync(editor.Target, token);
                return current() ? new Outcome.Saved(saved, id) : null;
            }
            catch (LedgerRevisionConflictException)
            {
                if (current())
                {
                    MarkUnverified(id);
                    editor.Conflict();
                }
                return null;
            }
            catch (LedgerRequestException error) when (error.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.NotFound)
            {
                if (!current())
                    return null;
                MarkUnverified(id, sync: true);
            }
            catch (LedgerRequestException error) when (error.StatusCode == HttpStatusCode.Conflict)
            {
                if (current())
                    editor.HasRecords();
                return null;
            }
            catch (Exception error) when (error is ApiConnectionException or OperationCanceledException)
            {
                if (!current())
                    return null;
                editor.CheckingUnknownDelete = true;
                choices.BeginRefresh();
                render(null);
                try
                {
                    var latest = await api.ListLedgersAsync(token);
                    return current() ? new Outcome.UnknownDelete(latest) : null;
                }
                catch (Exception failure) when (failure is LedgerRequestException or ApiConnectionException or OperationCanceledException)
                {
                    return current() ? new Outcome.UnknownDelete(null) : null;
                }
            }
        }
        return await ReadTargetAsync(id, editor.AcceptPermission, editor.ReadFailed);
    }

    private void MarkUnverified(Guid id, bool sync = false)
    {
        choices.MarkTargetUnverified(id);
        render(null);
        if (sync && opened == id)
            synchronizeOpened(null);
    }

    // 更新拒否の確認では入力・元版を採用し直さない。競合後の明示再読込だけが再初期化する。
    private async Task<Outcome?> ReadTargetAsync(Guid id, Action<LedgerInfo> accept, Action failed)
    {
        try
        {
            var verified = await api.ReadLedgerManagementTargetAsync(id, opened, token);
            if (current())
            {
                choices.AcceptPermission(verified);
                render(verified.LedgerId);
                if (opened == verified.LedgerId)
                    synchronizeOpened(verified);
                accept(verified);
            }
        }
        catch (LedgerRequestException error) when (error.StatusCode == HttpStatusCode.NotFound)
        {
            return current() ? new Outcome.Missing(id) : null;
        }
        catch (Exception error) when (error is ApiConnectionException or LedgerRequestException or OperationCanceledException)
        {
            if (current())
            {
                MarkUnverified(id);
                failed();
            }
        }
        return null;
    }
}
