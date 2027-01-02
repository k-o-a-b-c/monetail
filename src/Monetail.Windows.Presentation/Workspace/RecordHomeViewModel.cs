using Monetail.Domain.Masters;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Monetail.Windows.Client.Transport;
using Monetail.Windows.Client.Ledgers;
using Monetail.Windows.Client.Receipts;
using Monetail.Windows.Presentation.Balances;
using Monetail.Windows.Presentation.Lists;
using Monetail.Windows.Presentation.Inspections;
using Monetail.Windows.Presentation.Receipts;
using Monetail.Windows.Presentation.Transfers;

namespace Monetail.Windows.Presentation.Workspace;

public sealed record RecordFilterChoice(Guid? Id, string Name);
public sealed record RecordOpeningNotice(string Message, bool Loading, bool CanRetry);
/// <summary>共通検索の正本と既存一覧VMを所有する。View/Windowや業務入力を複製しない。</summary>
public sealed partial class RecordHomeViewModel : ObservableObject, IDisposable
{
    public RecordSearchState Search
    {
        get;
    }
    public ReceiptListViewModel Receipts
    {
        get;
    }
    public TransferListViewModel Transfers
    {
        get;
    }

    public BalanceListViewModel Balances { get; }

    private readonly Guid ledgerId;
    private MonetailApiClient? client;
    private CancellationToken windowLifetime;

    public RecordHomeViewModel(RecordSearchState search, ReceiptListViewModel receipts, TransferListViewModel transfers, BalanceListViewModel balances)
    {
        Search = search;
        Receipts = receipts;
        Transfers = transfers;
        Balances = balances;
        ObserveWriteRefresh();
    }

    public RecordHomeViewModel(Guid ledgerId, DateOnly today,
        MonetailApiClient api, CancellationToken token = default)
    {
        this.ledgerId = ledgerId;
        client = api;
        windowLifetime = token;
        Search = new(today);
        Receipts = new(async (query, cancellation) =>
        {
            using var wait = CancellationTokenSource.CreateLinkedTokenSource(cancellation, windowLifetime);
            var current = await GetMastersAsync(wait.Token);
            return await current.ListReceiptsAsync(ledgerId, query, wait.Token);
        }, Search, id => client?.PaymentName(ledgerId, id) ?? "支払方法名未取得");
        Transfers = new(async (query, cancellation) =>
        {
            using var wait = CancellationTokenSource.CreateLinkedTokenSource(cancellation, windowLifetime);
            var current = await GetMastersAsync(wait.Token);
            return await current.ListTransfersAsync(ledgerId, query, wait.Token);
        }, Search, id => client?.PaymentName(ledgerId, id) ?? "支払方法名未取得");
        Balances = new(async (query, cancellation) =>
        {
            using var wait = CancellationTokenSource.CreateLinkedTokenSource(cancellation, windowLifetime);
            var current = await GetMastersAsync(wait.Token);
            return await current.ListBalancesAsync(ledgerId, query, wait.Token);
        });
        ObserveWriteRefresh();
        MastersChanged(ledgerId);
    }

    // 家計簿/本人/接続先の一致はShellが確認する。保持した一覧を再構成せず通信先だけを更新する。
    public void Rebind(MonetailApiClient api, CancellationToken token)
    {
        if (disposed || client is null || ReferenceEquals(client, api))
            return;
        Suspend();
        windowLifetime = token;
        client = api;
    }

    private async Task<MonetailApiClient> GetMastersAsync(CancellationToken token)
    {
        var current = client ?? throw new InvalidOperationException();
        var (people, methods) = await current.LoadTransferMastersAsync(ledgerId, token);
        token.ThrowIfCancellationRequested();
        if (disposed || !ReferenceEquals(current, client))
            throw new OperationCanceledException(token);
        // キャッシュ通知がUIキューに残っていても、無効な条件の業務GETを先に送らない。
        if (ClearMissingChoices(people, methods))
        {
            RefreshCachedChoices();
            await ApplyChangedFiltersAsync();
            token.ThrowIfCancellationRequested();
        }
        return current;
    }

    public bool MastersChanged(Guid ledger)
    {
        if (disposed || reportActive || client is null || ledger != ledgerId)
            return false;
        var changed = RefreshCachedChoices();
        Receipts.RefreshNames();
        Transfers.RefreshNames();
        return changed;
    }

    // 同じ支払者でも記録は月、集計は年で候補を判定する。非表示の記録が選択を解除しないようにする。
    private bool reportActive, restoreReportPayments;
    public void SetReportActive(bool active)
    {
        if (disposed || reportActive == active)
            return;
        reportActive = active;
        if (active)
            Suspend();
        else
            MastersChanged(ledgerId);
    }

    private bool disposed;
    private IReadOnlyList<RecordFilterChoice> owners = [], payments = [];
    public IReadOnlyList<RecordFilterChoice> Owners => owners;
    public IReadOnlyList<RecordFilterChoice> Payments => payments;
    public RecordFilterChoice? Owner => owners.FirstOrDefault(p => p.Id == Search.Receipts.OwnerPersonId);
    public RecordFilterChoice? Payment => payments.FirstOrDefault(p => p.Id == Search.Receipts.PaymentMethodId);

    public string MonthText
    {
        get => Search.Receipts.MonthText;
        set
        {
            if (MonthText != value)
            {
                Search.Receipts.MonthText = value;
                OnPropertyChanged();
            }
        }
    }

    public string Keyword
    {
        get => Search.TransferText;
        set
        {
            if (Keyword != value)
            {
                Search.TransferText = value;
                OnPropertyChanged();
            }
        }
    }

    public bool AllPeriods => Search.Receipts.AllPeriods;
    public string? MonthError => Search.Receipts.MonthError;
    public string AppliedMonth => "適用中：" + (AllPeriods ? "全期間" : Search.Receipts.AppliedMonth);
    public bool CanMovePrevious => Search.Receipts.CanMove(-1);
    public bool CanMoveNext => Search.Receipts.CanMove(1);

    private RecordOpeningNotice? receiptOpening, transferOpening, balanceOpening;
    public RecordOpeningNotice? ReceiptOpening
    {
        get => receiptOpening; set => SetProperty(ref receiptOpening, value);
    }
    public RecordOpeningNotice? TransferOpening
    {
        get => transferOpening; set => SetProperty(ref transferOpening, value);
    }

    public RecordOpeningNotice? BalanceOpening
    {
        get => balanceOpening; set => SetProperty(ref balanceOpening, value);
    }

    public event Func<Task>? RetryBalanceRequested;
    [RelayCommand]
    private Task RetryBalanceAsync() => RetryBalanceRequested?.Invoke() ?? Task.CompletedTask;
    public event Func<Task>? RetryReceiptRequested;
    public event Func<Task>? RetryTransferRequested;
    [RelayCommand]
    private Task RetryReceiptAsync() => RetryReceiptRequested?.Invoke() ?? Task.CompletedTask;
    [RelayCommand]
    private Task RetryTransferAsync() => RetryTransferRequested?.Invoke() ?? Task.CompletedTask;
    public Task StartAsync(CancellationToken token = default) => ReadFiltersAsync(search: true, token: token);

    public Task ApplyChangedFiltersAsync() => ReadFiltersAsync();

    private bool SameConditions(ReceiptListQuery receipts) =>
        receipts == Receipts.Conditions && Search.TransferQuery() == Transfers.Conditions && Search.BalanceQuery() == Balances.Conditions;

    private Task ReadFiltersAsync(bool search = false, bool resume = false, CancellationToken token = default)
    {
        if (disposed || reportActive || token.IsCancellationRequested)
            return Task.CompletedTask;
        ClearChangedWriteRefresh();
        var receiptQuery = Search.Receipts.Query();
        // 同じ条件での明示検索だけは、3一覧を先頭から読み、結果内にある選択を維持する。
        var repeat = search && SameConditions(receiptQuery);
        var receipt = repeat || receiptQuery != Receipts.Conditions
            ? Receipts.StartAsync(receiptQuery, token, repeat)
            : resume ? Receipts.ResumeAsync(token) : Task.CompletedTask;
        if (disposed || token.IsCancellationRequested)
            return receipt;
        var transferQuery = Search.TransferQuery();
        var transfer = repeat || transferQuery != Transfers.Conditions
            ? Transfers.StartAsync(transferQuery, token, repeat)
            : resume ? Transfers.ResumeAsync(token) : Task.CompletedTask;
        return Task.WhenAll(receipt, transfer, ReadBalancesAsync(repeat, resume, token));
    }

    private Task ReadBalancesAsync(bool repeat, bool resume, CancellationToken token)
    {
        if (disposed || token.IsCancellationRequested)
            return Task.CompletedTask;
        var query = Search.BalanceQuery();
        return repeat || query != Balances.Conditions
            ? Balances.StartAsync(query, token, repeat)
            : resume ? Balances.ResumeAsync(token) : Task.CompletedTask;
    }

    public Task ShowSavedReceiptAsync(Guid savedId, ReceiptSnapshot saved, PaymentMethodsInfo methods, CancellationToken token = default)
    {
        if (disposed || token.IsCancellationRequested) return Task.CompletedTask;
        Search.ApplySavedReceipt(saved, methods);
        return RefreshAfterWriteAsync(RecordKind.Receipt, savedId, null, token);
    }

    public void InvalidateAfterInspection(InspectionKind kind)
    {
        if (kind == InspectionKind.Receipts)
            Receipts.InvalidateForReturn();
        else
            Balances.InvalidateForReturn();
    }

    public Task ShowDeletedReceiptAsync(CancellationToken token = default) =>
        RefreshAfterWriteAsync(RecordKind.Receipt, null, null, token);

    public Task ShowSavedTransferAsync(Guid savedId, TransferSnapshot saved, PaymentMethodsInfo methods, CancellationToken token = default)
    {
        if (disposed || token.IsCancellationRequested) return Task.CompletedTask;
        Search.ApplySavedTransfer(saved, methods);
        return RefreshAfterWriteAsync(RecordKind.Transfer, savedId, null, token);
    }

    public Task ShowDeletedTransferAsync(CancellationToken token = default) =>
        RefreshAfterWriteAsync(RecordKind.Transfer, null, null, token);

    public Task ShowSavedBalanceAsync(DateOnly savedDate, CancellationToken token = default)
    {
        if (disposed || token.IsCancellationRequested)
            return Task.CompletedTask;
        Search.Receipts.SelectMonth(savedDate);
        Search.ApplySharedText(Search.AppliedTransferName);
        return RefreshAfterWriteAsync(RecordKind.Balance, null, savedDate, token);
    }

    public Task ShowDeletedBalanceAsync(CancellationToken token = default) =>
        RefreshAfterWriteAsync(RecordKind.Balance, null, null, token);

    private enum RecordKind { Receipt, Transfer, Balance }
    private Task RefreshAfterWriteAsync(RecordKind written, Guid? savedId, DateOnly? savedDate, CancellationToken token)
    {
        if (disposed || token.IsCancellationRequested)
            return Task.CompletedTask;
        RefreshCachedChoices();
        BeginWriteRefresh(written, deleted: savedId is null && savedDate is null);
        // 書込対象は成功時だけ再取得し、条件に一致した保存行を選択する。他の一覧は条件変更時に先頭から、同条件なら未完了の読取だけを再開する。
        var primary = written switch
        {
            RecordKind.Receipt => savedId is Guid r ? Receipts.ShowSavedAsync(r, token) : Receipts.ShowDeletedAsync(token),
            RecordKind.Transfer => savedId is Guid t ? Transfers.ShowSavedAsync(t, token) : Transfers.ShowDeletedAsync(token),
            _ => Balances.AfterWriteAsync(Search.BalanceQuery(), savedDate, token)
        };
        if (disposed || token.IsCancellationRequested)
            return primary;
        var receiptQuery = Search.Receipts.Query();
        var receipt = written == RecordKind.Receipt ? Task.CompletedTask : receiptQuery == Receipts.Conditions
            ? Receipts.ResumeAsync(token) : Receipts.StartAsync(receiptQuery, token);
        if (disposed || token.IsCancellationRequested)
            return Task.WhenAll(primary, receipt);
        var transferQuery = Search.TransferQuery();
        var transfer = written == RecordKind.Transfer ? Task.CompletedTask : transferQuery == Transfers.Conditions
            ? Transfers.ResumeAsync(token) : Transfers.StartAsync(transferQuery, token);
        var balance = written == RecordKind.Balance ? Task.CompletedTask : ReadBalancesAsync(repeat: false, resume: true, token);
        return Task.WhenAll(primary, receipt, transfer, balance);
    }

    public async Task ResumeAsync(CancellationToken token = default)
    {
        if (disposed || reportActive || token.IsCancellationRequested)
            return;
        // 集計で再認証したときは人物だけが復元される。一覧の読取があればそこで支払方法も取得する。
        var restore = restoreReportPayments && client is not null && client.CachedPayments(ledgerId) is null &&
            client.LedgerPermissions(ledgerId)?.CurrentRole is not null && SameConditions(Search.Receipts.Query()) &&
            !Receipts.NeedsResume && !Transfers.NeedsResume && !Balances.NeedsResume;
        try
        {
            // 補完に失敗しても、既存一覧の再試行・追加読込は可能にする。
            await ReadFiltersAsync(resume: true, token: token);
            if (restore)
            {
                using var wait = CancellationTokenSource.CreateLinkedTokenSource(token, windowLifetime);
                await GetMastersAsync(wait.Token);
                MastersChanged(ledgerId);
            }
        }
        finally
        {
            // 離脱で中断した場合だけ次回に持ち越す。通信失敗は明示操作を待つ。
            if (!token.IsCancellationRequested && !reportActive)
                restoreReportPayments = false;
        }
    }

    public static string ResumeError(Exception error) =>
        RecordReadError.Classify(error) == ReadFailure.Unhandled
            ? "一覧を表示できませんでした。"
            : RecordReadError.Describe(error, error switch
            {
                PaymentMethodRequestException payment => payment.StatusCode,
                PeopleRequestException people => people.StatusCode,
                LedgerRequestException ledger => ledger.StatusCode,
                _ => null
            });

    public void SuspendForReportAuthentication()
    {
        // 所属一覧の更新でも呼ばれるRebindでは、補完を予約しない。
        restoreReportPayments = true;
        Suspend();
    }

    public void Suspend()
    {
        Receipts.Suspend();
        Transfers.Suspend();
        Balances.Suspend();
    }

    private bool InAppliedPeriod(DateOnly? from, DateOnly? to)
    {
        var month = Search.Receipts.Month;
        return AllPeriods || new ValidityPeriod(from, to).Overlaps(new(month,
            new DateOnly(month.Year, month.Month, DateTime.DaysInMonth(month.Year, month.Month))));
    }

    private bool ClearMissingChoices(PeopleInfo people, PaymentMethodsInfo methods)
    {
        var filter = Search.Receipts;
        var changed = false;
        if (filter.OwnerPersonId is { } owner && !people.People.Any(p => p.PersonId == owner && InAppliedPeriod(p.ValidFrom, p.ValidTo)))
        {
            filter.OwnerPersonId = null;
            changed = true;
        }
        if (filter.PaymentMethodId is { } id && !methods.PaymentMethods.Any(p => p.PaymentMethodId == id && InAppliedPeriod(p.ValidFrom, p.ValidTo)))
        {
            filter.PaymentMethodId = null;
            changed = true;
        }
        return changed;
    }

    private bool RefreshCachedChoices()
    {
        var people = client?.CachedPeople(ledgerId);
        var methods = client?.CachedPayments(ledgerId);
        var permissions = client?.LedgerPermissions(ledgerId);
        // 未取得・認証中のキャッシュ消去は削除ではない。旧条件のIDを勝手に解除しない。
        var changed = permissions?.CurrentRole is not null && people is not null && methods is not null &&
            ClearMissingChoices(people, methods);
        var persons = (people?.People ?? []).OrderByDescending(p => p.PersonId == permissions?.MyPersonId).ToArray();
        var order = persons.Select((p, i) => (p.PersonId, i)).ToDictionary(p => p.PersonId, p => p.i);
        owners = [new(null, "全員"), .. persons.Where(p => InAppliedPeriod(p.ValidFrom, p.ValidTo))
            .Select(p => new RecordFilterChoice(p.PersonId, p.Name))];
        // 支払方法は所有人物の期間や支払者の選択では絞らず、人物順・所有者内保存順を保つ。
        payments = [new(null, "全件"), .. (methods?.PaymentMethods ?? []).Where(p => InAppliedPeriod(p.ValidFrom, p.ValidTo))
            .OrderBy(p => order.GetValueOrDefault(p.OwnerPersonId, int.MaxValue))
            .Select(p => new RecordFilterChoice(p.PaymentMethodId, Receipts.PaymentDisplayName(p.PaymentMethodId)))];
        OnPropertyChanged(nameof(Owners));
        OnPropertyChanged(nameof(Payments));
        RefreshSearch();
        return changed;
    }

    public void RefreshSearch()
    {
        ClearChangedWriteRefresh();
        foreach (var name in new[]
        {
            nameof(MonthText),
            nameof(Keyword),
            nameof(AllPeriods),
            nameof(MonthError),
            nameof(AppliedMonth),
            nameof(CanMovePrevious),
            nameof(CanMoveNext),
            nameof(Owner),
            nameof(Payment)
        }

        )
            OnPropertyChanged(name);
    }

    public Task ReloadAsync(CancellationToken token = default)
    {
        RefreshCachedChoices();
        return StartAsync(token);
    }

    [RelayCommand(AllowConcurrentExecutions = true)]
    private Task ApplyMonthAsync()
    {
        if (Search.Receipts.ApplyMonthText())
            return ApplyPeriodChangeAsync();
        RefreshSearch();
        return Task.CompletedTask;
    }

    [RelayCommand(AllowConcurrentExecutions = true)]
    private Task ApplyKeywordAsync()
    {
        if (Search.ApplySharedText(Keyword))
            return ReloadAsync();
        RefreshSearch();
        return Task.CompletedTask;
    }

    [RelayCommand(AllowConcurrentExecutions = true)]
    private Task MoveMonthAsync(int delta)
    {
        if (!Search.Receipts.MoveMonth(delta))
            return Task.CompletedTask;
        return ApplyPeriodChangeAsync();
    }

    [RelayCommand(AllowConcurrentExecutions = true)]
    private Task SetPeriodAsync(bool all)
    {
        Search.Receipts.AllPeriods = all;
        return ApplyPeriodChangeAsync();
    }

    private Task ApplyPeriodChangeAsync()
    {
        RefreshCachedChoices();
        return ApplyChangedFiltersAsync();
    }

    [RelayCommand(AllowConcurrentExecutions = true)]
    private Task SetOwnerAsync(RecordFilterChoice choice)
    {
        Search.Receipts.OwnerPersonId = choice.Id;
        RefreshSearch();
        return ApplyChangedFiltersAsync();
    }

    [RelayCommand(AllowConcurrentExecutions = true)]
    private Task SetPaymentAsync(RecordFilterChoice choice)
    {
        Search.Receipts.PaymentMethodId = choice.Id;
        RefreshSearch();
        return ApplyChangedFiltersAsync();
    }

    public void Dispose()
    {
        if (disposed)
            return;
        disposed = true;
        Receipts.ReadCompleted -= ReceiptReadCompleted;
        Transfers.ReadCompleted -= TransferReadCompleted;
        Balances.ReadCompleted -= BalanceReadCompleted;
        SetWriteRefresh(null);
        Receipts.Dispose();
        Transfers.Dispose();
        Balances.Dispose();
        RetryReceiptRequested = null;
        RetryTransferRequested = null;
        RetryBalanceRequested = null;
    }
}
