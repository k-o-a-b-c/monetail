using System.Net;
using Monetail.Windows.Authentication;
using Monetail.Windows.Client.Transport;
using Monetail.Windows.Presentation.Lists;

namespace Monetail.Windows.Presentation.PaymentMemos;

public sealed partial class PaymentMemoPanelViewModel
{
    private enum State { Idle, Loading, Ready, Failed }
    private State memoState, estimateState;
    private CancellationTokenSource? memoRead, estimateRead, masterRead;
    private Task<bool>? masterTask;
    private bool LoadingMasters => masterRead is not null;
    private PaymentMemoInfo[]? stagedMemos;
    private BalanceEstimateInfo[]? stagedEstimates;
    public bool MemosLoading => memoState == State.Loading;
    public bool EstimatesLoading => estimateState == State.Loading;
    internal bool EstimatesFailed => estimateState == State.Failed;
    public bool CanRetryMemos => expanded && Active && !IsBusy && !conflict && memoState == State.Failed && MasterError is null;
    public bool CanRetryEstimate => expanded && Active && estimateState == State.Failed && MasterError is null;
    public bool CanRetryMasters => expanded && Active && !IsBusy && !LoadingMasters && (MasterError is not null || Permissions is null);
    public bool CanReload => expanded && Active && conflict && !ended && !IsBusy && !MemosLoading && !LoadingMasters
        && Permissions?.CurrentRole is not null;

    private static bool IsAuth(Exception e) => e is AuthenticationRejectedException or AuthenticationContextChangedException;
    private static bool Expected(Exception e) => e is DefiniteApiResponseException or ApiConnectionException or HttpRequestException
        or IOException or OperationCanceledException or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException;
    private static void CancelRead(ref CancellationTokenSource? field)
    {
        var old = field;
        field = null;
        old?.Cancel(); // 所有するasyncメソッドのusingでDisposeする。
    }
    private void CancelReads()
    {
        CancelRead(ref memoRead);
        CancelRead(ref estimateRead);
        CancelRead(ref masterRead);
        masterTask = null;
        if (MemosLoading) memoState = State.Idle;
        if (EstimatesLoading) estimateState = State.Idle;
    }

    public Task RetryMemosAsync() => CanRetryMemos ? ReadMemosAsync() : Task.CompletedTask;
    public Task RetryEstimateAsync() => CanRetryEstimate ? ReadEstimatesAsync() : Task.CompletedTask;
    public Task ReloadAsync() => CanReload ? ReadMemosAsync() : Task.CompletedTask;
    public async Task RetryMastersAsync()
    {
        if (!CanRetryMasters || !await LoadMastersAsync(true)) return;
        ResolveDenial();
        await ContinueReadsAsync();
    }

    private Task ContinueReadsAsync() => !expanded || !Active || MasterError is not null ? Task.CompletedTask : Task.WhenAll(
        memoState == State.Idle && !IsBusy && pending is null && (conflict || !IsDirty) ? ReadMemosAsync() : Task.CompletedTask,
        estimateState == State.Idle ? ReadEstimatesAsync() : Task.CompletedTask);

    private Task<bool> LoadMastersAsync(bool force, bool entering = false)
    {
        if (LoadingMasters && masterTask is not null) return masterTask;
        return masterTask = LoadAsync();

        async Task<bool> LoadAsync()
        {
            using var source = CancellationTokenSource.CreateLinkedTokenSource(Context.WindowToken);
            masterRead = source;
            Notify();
            bool refreshEstimate = false;
            var api = Api;
            bool Current() => Active && ReferenceEquals(masterRead, source) && ReferenceEquals(api, Api);
            try
            {
                if (Permissions is null) await api.GetLedgerAsync(Ledger, source.Token);
                if (!Current()) return false;
                if (Permissions is { CurrentRole: null })
                {
                    EndMembership();
                    return false;
                }
                if (denial.HasValue && !ReplayRole)
                {
                    MasterError = null;
                    Rebuild();
                    return true;
                }
                if (force) await api.RefreshTransferMastersAsync(Ledger, source.Token);
                else await api.LoadTransferMastersAsync(Ledger, source.Token);
                if (!Current()) return false;
                MasterError = null;
                ApplyStaged();
                Rebuild();
                refreshEstimate = !entering && estimateState == State.Ready && !activeMethods.SetEquals(estimates.Keys);
                return true;
            }
            catch (Exception e) when (IsAuth(e)) { if (Current()) Login(); }
            catch (Exception e) when (Expected(e))
            {
                if (Current())
                {
                    if (Permissions is { CurrentRole: null }) EndMembership();
                    else MasterError = "マスタまたは参加権限を確認できませんでした。入力を保持しています。";
                }
            }
            finally
            {
                if (ReferenceEquals(masterRead, source))
                {
                    masterRead = null;
                    Notify();
                    if (refreshEstimate) await InvalidateEstimateAsync();
                }
            }
            return false;
        }
    }

    private bool MemosMatch(PaymentMemoInfo[] result)
    {
        if (Methods is not { } methods || People is not { } people) return false;
        var owners = people.People.Select(p => p.PersonId).ToHashSet();
        var ids = methods.PaymentMethods.Where(m => owners.Contains(m.OwnerPersonId)).Select(m => m.PaymentMethodId).ToHashSet();
        return result.All(m => ids.Contains(m.PaymentMethodId));
    }
    private bool EstimatesMatch(BalanceEstimateInfo[] result) => People is { } p && Methods is { } m &&
        CurrentActiveMethods(p, m).SetEquals(result.Select(e => e.PaymentMethodId));

    private void AcceptMemos(PaymentMemoInfo[] result)
    {
        saved = result;
        memoState = State.Ready;
        MemoError = null;
        Message = null;
        conflict = ended = false;
        capacity.Reset();
        Rebuild(replace: true);
    }
    private void AcceptEstimates(BalanceEstimateInfo[] result)
    {
        estimates = result.ToDictionary(e => e.PaymentMethodId);
        estimateState = State.Ready;
        EstimateError = null;
        foreach (var row in Rows) row.Estimate = estimates.GetValueOrDefault(row.PaymentMethodId);
    }
    private void ApplyStaged()
    {
        if (stagedMemos is { } memos)
        {
            stagedMemos = null;
            if (MemosMatch(memos)) AcceptMemos(memos);
            else
            {
                memoState = State.Failed;
                MemoError = "支払メモの支払方法を確認できませんでした。";
            }
        }
        if (stagedEstimates is { } result)
        {
            stagedEstimates = null;
            if (EstimatesMatch(result)) AcceptEstimates(result);
            else
            {
                estimateState = State.Failed;
                EstimateError = "推算残高の支払方法が一致しません。";
            }
        }
    }
    private async Task HandleReadFailureAsync(bool estimate, Exception e)
    {
        if (Permissions is { CurrentRole: null })
        {
            EndMembership();
            return;
        }
        var status = e is BalanceRequestException balance ? balance.StatusCode : (e as PaymentMemoRequestException)?.StatusCode;
        var detail = RecordReadError.Describe(e, status);
        if (estimate)
        {
            estimateState = State.Failed;
            EstimateError = "推算残高を取得できませんでした。" + detail;
        }
        else
        {
            memoState = State.Failed;
            MemoError = "支払メモを取得できませんでした。" + detail;
        }
        if (Permissions is null) MasterError = "家計簿の参加状態を確認できませんでした。";
        else if (status is HttpStatusCode.Forbidden or HttpStatusCode.NotFound && ReplayRole)
            await LoadMastersAsync(true);
    }

    private Task ReadMemosAsync() => ReadAsync(false);
    private Task ReadEstimatesAsync() => ReadAsync(true);

    private async Task ReadAsync(bool estimate)
    {
        if (!Active || !expanded || Permissions?.CurrentRole is null) return;
        using var source = CancellationTokenSource.CreateLinkedTokenSource(Context.WindowToken);
        var api = Api;
        bool Current() => Active && ReferenceEquals(api, Api) && ReferenceEquals(estimate ? estimateRead : memoRead, source);
        if (estimate)
        {
            CancelRead(ref estimateRead);
            stagedEstimates = null;
            estimateRead = source;
            estimateState = State.Loading;
            EstimateError = null;
        }
        else
        {
            CancelRead(ref memoRead);
            stagedMemos = null;
            memoRead = source;
            memoState = State.Loading;
            MemoError = null;
        }
        Notify();
        try
        {
            if (estimate)
            {
                var result = await api.GetBalanceEstimatesAsync(Ledger, Today, source.Token);
                if (!Current()) return;
                if (EstimatesMatch(result)) AcceptEstimates(result);
                else stagedEstimates = result;
            }
            else
            {
                var result = await api.GetPaymentMemosAsync(Ledger, source.Token);
                if (!Current()) return;
                if (MasterError is null && MemosMatch(result)) AcceptMemos(result);
                else stagedMemos = result;
            }
            if (estimate ? stagedEstimates is not null : stagedMemos is not null)
            {
                if (!await LoadMastersAsync(true) && Current())
                {
                    if (estimate) estimateState = State.Failed;
                    else memoState = State.Failed;
                }
            }
        }
        catch (Exception e) when (IsAuth(e)) { if (Current()) Login(); }
        catch (Exception e) when (Expected(e))
        {
            if (!Current()) return;
            await HandleReadFailureAsync(estimate, e);
        }
        finally
        {
            if (Current())
            {
                if (estimate) estimateRead = null;
                else memoRead = null;
                Notify();
            }
        }
    }
}
