using Monetail.Domain.Masters;
using Monetail.Windows.Authentication;
using Monetail.Windows.Client.Input;
using Monetail.Windows.Client.Transport;
using Monetail.Windows.Presentation.Lists;

namespace Monetail.Windows.Presentation.Balances;

public sealed partial class BalanceEditorViewModel
{
    private enum ReadState { Idle, Loading, Ready, Failed, Duplicate }
    private ReadState dayState, estimateState;
    private CancellationTokenSource reads = new();
    private bool refreshingMasters;
    // GETに成功した推算を同じ確定日・読取世代だけで保持し、失敗したマスタ取得だけを再試行する。
    private BalanceEstimateInfo[]? estimatesAwaitingMasters;
    private bool MasterBlocked => needsMasters || estimatesAwaitingMasters is not null;
    private string? dayFailure, estimateFailure;
    internal bool HasEstimates => estimateState == ReadState.Ready;
    internal bool EstimateLoading => estimateState == ReadState.Loading;
    internal bool EstimateFailed => estimateState == ReadState.Failed;
    private bool CanRead => Active && !MasterBlocked && Permissions?.CurrentRole is not null;
    public bool CanRetryDay => CanRead && !IsBusy && DateIsConfirmed && dayState == ReadState.Failed;
    public bool CanRetryEstimate => CanRead && !IsBusy && DateIsConfirmed && EstimateFailed;
    public bool CanRetryMasters => Active && !IsBusy && !refreshingMasters && (needsMasters || estimatesAwaitingMasters is not null && EstimateFailed || Permissions is null || denial.HasValue);
    public bool CanOpenExisting => CanEditInputs && OriginalDate is null && DateIsConfirmed && dayState == ReadState.Duplicate;
    public bool CanReload => Active && !stopped && conflict && !IsBusy && pending is null && !MasterBlocked && Permissions?.CurrentRole is not null;
    public string? EstimateMessage => EstimateFailed && DateIsConfirmed ? estimateFailure : null;
    public string? DayMessage => !DateIsConfirmed ? null : dayState switch
    {
        ReadState.Loading => "登録済みの日付か確認しています。",
        ReadState.Failed => dayFailure,
        ReadState.Duplicate => OriginalDate.HasValue ? "変更先の日付は登録済みです。別の日付を指定してください。" : "登録済みの日付です。",
        _ => null
    };

    private void InvalidateReads()
    {
        var old = reads;
        reads = new();
        estimatesAwaitingMasters = null;
        dayState = estimateState = ReadState.Idle;
        dayRead = estimateRead = Task.CompletedTask;
        old.Cancel();
        old.Dispose();
        foreach (var row in Rows) row.Estimate = null;
    }

    private Task dayRead = Task.CompletedTask;
    private Task estimateRead = Task.CompletedTask;

    public Task StartAsync(CancellationToken token = default)
    {
        if (!CanRead || !DateIsConfirmed || token.IsCancellationRequested) return Task.CompletedTask;
        if (dayState == ReadState.Idle) dayRead = ReadDateAsync(false, token);
        if (estimateState == ReadState.Idle) estimateRead = ReadDateAsync(true, token);
        return Task.WhenAll(dayRead, estimateRead);
    }

    public Task CommitDateAsync(CancellationToken token = default) => CommitDate(token, waitForEstimates: true);
    public Task CommitDateForSaveAsync(CancellationToken token = default) => CommitDate(token, waitForEstimates: false);

    private Task CommitDate(CancellationToken token, bool waitForEstimates)
    {
        if (!CanChangeDate) return Task.CompletedTask;
        var parsed = DateTimeInput.TryNormalizeDate(dateText, false, DateOnly.FromDateTime(DateTime.Today), out var date);
        DateError = parsed ? null : "日付を正しく入力してください。";
        if (parsed) dateText = DateTimeInput.FormatDate(date);
        if (date == Date)
        {
            Refresh();
            return dayRead;
        }
        InvalidateReads();
        Date = date;
        if (date.HasValue && OriginalDate == date) dayState = ReadState.Ready;
        if (date.HasValue) MastersChanged();
        Refresh();
        var started = StartAsync(token);
        return waitForEstimates ? started : dayRead;
    }

    public Task RetryDayAsync(CancellationToken token = default) => CanRetryDay ? dayRead = ReadDateAsync(false, token) : Task.CompletedTask;
    public Task RetryEstimateAsync(CancellationToken token = default) => CanRetryEstimate ? estimateRead = ReadDateAsync(true, token) : Task.CompletedTask;
    private async Task ReadDateAsync(bool estimates, CancellationToken token)
    {
        var api = Context.Api;
        if (Date is not { } day || !CanRead || token.IsCancellationRequested) return;
        var source = reads;
        using var operation = CancellationTokenSource.CreateLinkedTokenSource(source.Token, token);
        bool Current() => Active && ReferenceEquals(reads, source) && ReferenceEquals(api, Context.Api) && Date == day;
        void State(ReadState state)
        {
            if (estimates) estimateState = state;
            else dayState = state;
        }
        State(ReadState.Loading);
        Refresh();
        try
        {
            if (estimates)
            {
                await UpdateEstimatesAsync(api, day, operation.Token, Current);
            }
            else
            {
                var stored = await api.GetBalancesByDateAsync(Context.LedgerId, day, operation.Token);
                if (Current() && !operation.IsCancellationRequested) dayState = stored.Length == 0 ? ReadState.Ready : ReadState.Duplicate;
            }
        }
        catch (Exception e) when (IsAuth(e))
        {
            if (Current() && !operation.IsCancellationRequested) RequestLogin();
        }
        catch (Exception e) when (ReadFailure(e))
        {
            if (!Current() || operation.IsCancellationRequested) return;
            if (Permissions is { CurrentRole: null })
            {
                EndMembership();
                return;
            }
            State(ReadState.Failed);
            var detail = RecordReadError.Describe(e, (e as BalanceRequestException)?.StatusCode);
            if (estimates && estimatesAwaitingMasters is not null)
            {
                notice = "マスタ情報を取得できませんでした。入力を保持しています。";
                estimateFailure = null;
            }
            else if (estimates) estimateFailure = "推算残高を取得できませんでした。" + detail;
            else dayFailure = "登録済みの日付か確認できませんでした。" + detail;
        }
        finally
        {
            if (Current())
            {
                if (operation.IsCancellationRequested) State(ReadState.Idle);
                Refresh();
            }
        }
    }
    private async Task UpdateEstimatesAsync(MonetailApiClient api, DateOnly day, CancellationToken token, Func<bool> current)
    {
        var result = await api.GetBalanceEstimatesAsync(Context.LedgerId, day, token);
        if (!current() || token.IsCancellationRequested) return;
        var people = api.CachedPeople(Context.LedgerId);
        var methods = api.CachedPayments(Context.LedgerId);
        if (people is null || methods is null || !MatchesActiveMethods(result, day, people, methods))
        {
            estimatesAwaitingMasters = result;
            Refresh();
            (people, methods) = await api.RefreshTransferMastersAsync(Context.LedgerId, token);
            if (!current() || token.IsCancellationRequested) return;
            estimatesAwaitingMasters = null;
            Rebuild(people, methods, assessLoss: true);
            if (!MatchesActiveMethods(result, day, people, methods)) throw new ApiConnectionException();
        }
        ApplyEstimates(result);
    }

    private void ApplyEstimates(BalanceEstimateInfo[] result)
    {
        var byId = result.ToDictionary(e => e.PaymentMethodId);
        foreach (var row in Rows) row.Estimate = byId.GetValueOrDefault(row.PaymentMethodId);
        estimateState = ReadState.Ready;
    }

    // 配列から消えた有効行をno_dataと解釈しない。マスタの世代差であれば一度だけ再照合する。
    private static bool MatchesActiveMethods(BalanceEstimateInfo[] estimates, DateOnly day, PeopleInfo people, PaymentMethodsInfo methods)
    {
        var owners = people.People.ToDictionary(p => p.PersonId);
        return methods.PaymentMethods.Where(m => owners.TryGetValue(m.OwnerPersonId, out var p) &&
            PaymentMethodAvailability.IsActiveOn(day, (m.ValidFrom, m.ValidTo), (p.ValidFrom, p.ValidTo)))
            .Select(m => m.PaymentMethodId).ToHashSet().SetEquals(estimates.Select(e => e.PaymentMethodId));
    }

    private static bool IsAuth(Exception e) => e is AuthenticationRejectedException or AuthenticationContextChangedException;
    private static bool ReadFailure(Exception e) => e is BalanceRequestException or DefiniteApiResponseException or ApiConnectionException or
        HttpRequestException or IOException or OperationCanceledException or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException;

    public Task ReloadAsync(CancellationToken token = default) => CanReload ? LoadLatestAsync(OriginalDate ?? Date ?? initialDate, false, token) : Task.CompletedTask;
    public Task OpenExistingAsync(CancellationToken token = default) => CanOpenExisting ? LoadLatestAsync(Date, true, token) : Task.CompletedTask;

    private async Task LoadLatestAsync(DateOnly? target, bool openExisting, CancellationToken token)
    {
        if (target is not { } day) return;
        busy = true;
        var api = Context.Api;
        var source = reads;
        using var operation = CancellationTokenSource.CreateLinkedTokenSource(token, source.Token);
        bool Current() => Active && ReferenceEquals(reads, source) && !operation.IsCancellationRequested && ReferenceEquals(api, Context.Api);
        Refresh();
        try
        {
            var stored = await api.GetBalancesByDateAsync(Context.LedgerId, day, operation.Token);
            if (!Current() || stopped) return;
            if (stored.Length == 0 && (OriginalDate.HasValue || openExisting))
            {
                MissingOnReload = completed = true;
                if (Completed is { } done) await done(day, true);
                return;
            }
            var (people, methods) = await LoadReferencedAsync(Context, stored, operation.Token);
            if (!Current() || stopped || !Writable(Permissions)) return;
            capacity.Reset();
            Initialize(openExisting ? day : OriginalDate, !openExisting && OriginalDate is null ? [] : stored, people, methods);
        }
        catch (Exception e) when (IsAuth(e)) { if (Current()) RequestLogin(); }
        catch (Exception e) when (ReadFailure(e))
        {
            if (Current())
            {
                if (Permissions is { CurrentRole: null }) EndMembership();
                else notice = "最新の残高を取得できませんでした。入力を保持しています。再試行してください。";
            }
            return;
        }
        finally
        {
            busy = false;
            Refresh();
        }
        await StartAsync(token);
    }

    private void RequestLogin()
    {
        if (!Active) return;
        SuspendForAuthentication();
        AuthenticationRequired?.Invoke();
    }
    public void SuspendForAuthentication()
    {
        if (suspended || released) return;
        suspended = true;
        var previous = reads;
        reads = new();
        if (dayState == ReadState.Loading) dayState = ReadState.Idle;
        if (estimateState == ReadState.Loading) estimateState = ReadState.Idle;
        estimatesAwaitingMasters = null;
        previous.Cancel();
        previous.Dispose();
        Refresh();
    }
    public Task ResumeAsync(MonetailApiClient api, CancellationToken token = default)
    {
        if (released || !suspended) return Task.CompletedTask;
        Context.Rebind(api);
        suspended = false;
        needsMasters = true;
        return RetryMastersAsync(token);
    }
    public async Task RetryMastersAsync(CancellationToken token = default)
    {
        if (!CanRetryMasters) return;
        var api = Context.Api;
        var source = reads;
        using var operation = CancellationTokenSource.CreateLinkedTokenSource(token, source.Token);
        bool Current() => Active && ReferenceEquals(reads, source) && ReferenceEquals(api, Context.Api) && !operation.IsCancellationRequested;
        var stale = MasterBlocked;
        refreshingMasters = needsMasters = true;
        Refresh();
        try
        {
            if (Permissions is null) await api.GetLedgerAsync(Context.LedgerId, operation.Token);
            if (!Current()) return;
            if (Permissions is { CurrentRole: null })
            {
                EndMembership();
                return;
            }
            var people = api.CachedPeople(Context.LedgerId);
            var methods = api.CachedPayments(Context.LedgerId);
            if (stale || people is null || methods is null)
                (people, methods) = await api.RefreshTransferMastersAsync(Context.LedgerId, operation.Token);
            if (!Current()) return;
            needsMasters = false;
            Rebuild(people, methods, assessLoss: true);
            bool wasDenied = denial.HasValue;
            ResolveDenial();
            if (estimatesAwaitingMasters is { } values && Date is { } day)
            {
                estimatesAwaitingMasters = null;
                if (MatchesActiveMethods(values, day, people, methods)) ApplyEstimates(values);
                else
                {
                    estimateState = ReadState.Failed;
                    estimateFailure = "推算残高の支払方法が一致しません。推算残高を再取得してください。";
                }
            }
            if (!wasDenied && !conflict && !stopped) notice = pending is null ? "マスタを再取得しました。入力内容を確認してください。" :
                "元の要求を保持しています。保存は再開していません。";
        }
        catch (Exception e) when (IsAuth(e)) { if (Current()) RequestLogin(); }
        catch (Exception e) when (ReadFailure(e))
        {
            if (Current())
            {
                if (Permissions is { CurrentRole: null }) EndMembership();
                else
                {
                    needsMasters = stale || Permissions is not null;
                    notice = "マスタまたは参加権限を確認できませんでした。入力を保持しています。";
                }
            }
        }
        finally
        {
            refreshingMasters = false;
            Refresh();
        }
        await StartAsync(token);
    }
}
