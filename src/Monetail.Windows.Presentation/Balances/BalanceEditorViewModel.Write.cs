using System.Net;
using Monetail.Domain.Ledgers;
using Monetail.Windows.Authentication;
using Monetail.Windows.Client.Ledgers;
using Monetail.Windows.Client.Transport;

namespace Monetail.Windows.Presentation.Balances;

public sealed partial class BalanceEditorViewModel
{
    private BalanceWriteRequest? pending;
    public IReadOnlyList<Guid> SavedEstimateChanges { get; private set; } = [];
    private DateOnly pendingDate;
    private bool pendingDelete, unknown;
    private HttpStatusCode? denial;
    private readonly WriteCapacity capacity = new();
    public bool HasUnknownWrite => pending is not null && unknown;
    private bool ReplayRole => Permissions?.CurrentRole is LedgerRole.Admin or LedgerRole.Editor;
    public bool CanRetryWrite => Active && !IsBusy && !MasterBlocked && denial is null && pending is not null &&
        capacity.Allows(pending.BodyByteCount) && (unknown ? ReplayRole : !IsReadOnly && !conflict);

    private BalanceWriteRequest Prepare(bool delete) => BalanceWriteRequest.Create(Context.LedgerId,
        delete ? saved.Select(r => new BalanceWriteRow(r.BalanceId, r.Date, r.PaymentMethodId, null, null, null, r.Revision)).ToArray() :
        Rows.Where(r => r.Owned && r.Changed(Date!.Value)).Select(r => r.WriteRow(Date!.Value)).ToArray());
    private bool CapacityAllows(bool delete) => !capacity.HasRejection || capacity.Allows(Prepare(delete).BodyByteCount);

    public Task SaveAsync(bool delete, CancellationToken token = default)
    {
        if (token.IsCancellationRequested || !(delete ? CanDelete : CanSave)) return Task.CompletedTask;
        pending = Prepare(delete);
        pendingDate = (delete ? OriginalDate : Date)!.Value;
        pendingDelete = delete;
        return SendAsync();
    }

    public Task RetryWriteAsync(CancellationToken token = default) =>
        !token.IsCancellationRequested && CanRetryWrite ? SendAsync() : Task.CompletedTask;

    private async Task SendAsync()
    {
        var request = pending!;
        var api = Context.Api;
        bool Current() => !released && !completed && ReferenceEquals(request, pending) && ReferenceEquals(api, Context.Api);
        busy = true;
        notice = null;
        Refresh();
        bool success = false;
        try
        {
            // Pageの読取は中断できるが、一度送ったPATCHを画面移動で未送信と扱わない。
            await api.WriteBalancesAsync(request, Context.WindowToken, status => { if (Current()) denial = status; });
            success = true;
        }
        catch (Exception e) when (IsAuth(e))
        {
            if (Current())
            {
                if (e is AuthenticationContextChangedException && denial is null) unknown = true;
                RequestLogin();
            }
        }
        catch (BalanceRequestException e)
        {
            if (Current()) Reject(e);
        }
        catch (Exception e) when (e is BalanceWriteUncertainException || ReadFailure(e))
        {
            if (Current())
            {
                if (Permissions is { CurrentRole: null }) EndMembership();
                else
                {
                    unknown = true;
                    notice = "保存結果を確認できませんでした。同じ要求で再試行してください。";
                    if (Permissions is not null && !ReplayRole) StopForLostAccess();
                }
            }
        }
        finally
        {
            busy = false;
            Refresh();
        }
        if (success && Current())
        {
            var date = pendingDate;
            var deleted = pendingDelete;
            SavedEstimateChanges = request.ChangedEstimateMethods(saved, DateOnly.FromDateTime(DateTime.Today));
            completed = true;
            ClearPending();
            if (Completed is { } done) await done(date, deleted);
        }
        else if (CanRetryMasters && denial is null && needsMasters && refreshAfterInvalidInput)
        {
            refreshAfterInvalidInput = false;
            await RetryMastersAsync();
        }
    }

    private bool refreshAfterInvalidInput;
    private void Reject(BalanceRequestException error)
    {
        if (error.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.NotFound)
        {
            MastersChanged();
            if (!Active || pending is null) return;
            denial = error.StatusCode;
            ResolveDenial();
            return;
        }
        if (error.StatusCode == HttpStatusCode.Conflict)
        {
            var wasUnknown = unknown;
            ClearPending();
            if (error.Code == "duplicate_balance" && (OriginalDate is null || OriginalDate != Date))
            {
                dayState = ReadState.Duplicate;
                notice = wasUnknown ? "前回の保存結果は未確認です。登録済みの日付です。" : null;
            }
            else if (error.Code is "revision_conflict" or "duplicate_balance")
            {
                conflict = true;
                notice = (wasUnknown ? "前回の保存結果を確認できませんでした。" : "") +
                    "他の操作で残高が変更されています。編集を再開するには入力を破棄して再読込してください。";
            }
            return;
        }
        if (error.StatusCode == HttpStatusCode.UnprocessableEntity)
        {
            ClearPending();
            stopped = true;
            notice = "要求を確認できません。入力を保持して書込を停止しました。";
            return;
        }
        if (error.StatusCode == HttpStatusCode.RequestEntityTooLarge) capacity.Reject(pending!.BodyByteCount);
        if (!unknown) ClearPending();
        if (error.Code == "invalid_input" && error.Field is { } path && path.StartsWith("balances[", StringComparison.Ordinal) &&
            (path.EndsWith("].paymentMethodId", StringComparison.Ordinal) || path.EndsWith("].valuationAmount", StringComparison.Ordinal)))
        {
            needsMasters = refreshAfterInvalidInput = true;
            notice = "支払方法または所有者の情報が変更されています。入力を保持して再取得します。";
            return;
        }
        notice = error.StatusCode switch
        {
            HttpStatusCode.RequestEntityTooLarge => WriteCapacity.Reduce,
            HttpStatusCode.UnsupportedMediaType => WriteCapacity.Format,
            HttpStatusCode.TooManyRequests => "操作回数の上限に達しました。",
            HttpStatusCode.ServiceUnavailable => "保存先を利用できません。",
            _ => "入力内容を確認してください。"
        };
        if (unknown) notice += " " + WriteCapacity.Unknown;
    }

    // PATCH拒否に続く参加確認が401・通信失敗でも、確定した拒否を再送しない。
    private void ResolveDenial()
    {
        if (denial is not { } status) return;
        if (Permissions is null)
        {
            notice = "家計簿への参加状態と権限を確認できませんでした。";
            return;
        }
        if (Permissions.CurrentRole is null)
        {
            EndMembership();
            return;
        }
        denial = null;
        if (HasUnknownWrite && status == HttpStatusCode.Forbidden)
        {
            if (!ReplayRole) StopForLostAccess();
            else notice = "再試行は拒否されました。保存結果は未確認です。元の要求を保持しています。";
            return;
        }
        ClearPending();
        if (status == HttpStatusCode.NotFound && OriginalDate is not null && !stopped)
        {
            conflict = true;
            notice = "対象の残高が見つかりません。入力を保持しています。最新を読み込んでください。";
        }
        else if (!conflict)
        {
            notice = IsReadOnly ? "編集権限がなくなりました。" : "この保存は拒否されました。入力内容と権限を確認してください。";
        }
    }

    private void ClearPending()
    {
        pending = null;
        unknown = false;
        denial = null;
    }
}
