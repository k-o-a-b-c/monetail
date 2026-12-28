using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Monetail.Windows.Client.Transport;
using Monetail.Windows.Client.Ledgers;
using Monetail.Windows.Client.Receipts;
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

    private readonly Guid ledgerId;
    private MonetailApiClient? client;
    private CancellationToken windowLifetime;

    public RecordHomeViewModel(RecordSearchState search, ReceiptListViewModel receipts, TransferListViewModel transfers)
    {
        Search = search;
        Receipts = receipts;
        Transfers = transfers;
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
        await current.LoadTransferMastersAsync(ledgerId, token);
        token.ThrowIfCancellationRequested();
        if (!ReferenceEquals(current, client))
            throw new OperationCanceledException(token);
        return current;
    }

    public void MastersChanged(Guid ledger)
    {
        if (disposed || client is not { } api || ledger != ledgerId)
            return;
        RefreshChoices(api.CachedPeople(ledgerId), api.CachedPayments(ledgerId), api.LedgerPermissions(ledgerId)?.MyPersonId);
        Receipts.RefreshNames();
        Transfers.RefreshNames();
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

    private RecordOpeningNotice? receiptOpening, transferOpening;
    public RecordOpeningNotice? ReceiptOpening
    {
        get => receiptOpening; set => SetProperty(ref receiptOpening, value);
    }
    public RecordOpeningNotice? TransferOpening
    {
        get => transferOpening; set => SetProperty(ref transferOpening, value);
    }

    public event Func<Task>? RetryReceiptRequested;
    public event Func<Task>? RetryTransferRequested;
    [RelayCommand]
    private Task RetryReceiptAsync() => RetryReceiptRequested?.Invoke() ?? Task.CompletedTask;
    [RelayCommand]
    private Task RetryTransferAsync() => RetryTransferRequested?.Invoke() ?? Task.CompletedTask;
    public Task StartAsync(CancellationToken token = default)
    {
        if (disposed)
            return Task.CompletedTask;
        var first = Receipts.StartAsync(Search.Receipts.Query(), token);
        return Task.WhenAll(first, disposed ? Task.CompletedTask : Transfers.StartAsync(Search.TransferQuery(), token));
    }

    public Task ShowSavedReceiptAsync(Guid savedId, ReceiptSnapshot saved, PaymentMethodsInfo methods, CancellationToken token = default)
    {
        if (disposed || token.IsCancellationRequested) return Task.CompletedTask;
        var previousTransfer = Search.TransferQuery();
        Search.ApplySavedReceipt(saved, methods);
        RefreshSearch();
        var nextTransfer = Search.TransferQuery();
        var receipt = Receipts.ShowSavedAsync(savedId, token);
        return !disposed && nextTransfer != previousTransfer
            ? Task.WhenAll(receipt, Transfers.StartAsync(nextTransfer, token))
            : receipt;
    }

    public Task ShowSavedTransferAsync(Guid savedId, TransferSnapshot saved, PaymentMethodsInfo methods, CancellationToken token = default)
    {
        if (disposed || token.IsCancellationRequested) return Task.CompletedTask;
        var previousReceipt = Search.Receipts.Query();
        Search.ApplySavedTransfer(saved, methods);
        RefreshSearch();
        var nextReceipt = Search.Receipts.Query();
        var transfer = Transfers.ShowSavedAsync(savedId, token);
        if (disposed) return transfer;
        var receipt = previousReceipt != nextReceipt ? Receipts.StartAsync(nextReceipt, token) : Receipts.ResumeAsync(token);
        return Task.WhenAll(transfer, receipt);
    }

    public Task ShowDeletedTransferAsync(CancellationToken token = default)
    {
        if (disposed || token.IsCancellationRequested) return Task.CompletedTask;
        var transfer = Transfers.ShowDeletedAsync(token);
        return disposed ? transfer : Task.WhenAll(transfer, Receipts.ResumeAsync(token));
    }

    public Task ResumeAsync(CancellationToken token = default) => disposed ? Task.CompletedTask : !Receipts.HasStarted ? StartAsync(token) : Task.WhenAll(Receipts.ResumeAsync(token), Transfers.ResumeAsync(token));
    public void Suspend()
    {
        Receipts.Suspend();
        Transfers.Suspend();
    }

    private void RefreshChoices(PeopleInfo? people, PaymentMethodsInfo? methods, Guid? mine)
    {
        var persons = (people?.People ?? []).OrderByDescending(p => p.PersonId == mine).ToArray();
        owners = new[]
        {
            new RecordFilterChoice(null, "全員")
        }.Concat(persons.Select(p => new RecordFilterChoice(p.PersonId, p.Name))).ToArray();
        var order = persons.Select((p, i) => (p.PersonId, i)).ToDictionary(p => p.PersonId, p => p.i);
        payments = new[]
        {
            new RecordFilterChoice(null, "全件")
        }.Concat((methods?.PaymentMethods ?? []).OrderBy(p => order.GetValueOrDefault(p.OwnerPersonId, int.MaxValue)).Select(p => new RecordFilterChoice(p.PaymentMethodId, Receipts.PaymentDisplayName(p.PaymentMethodId)))).ToArray();
        OnPropertyChanged(nameof(Owners));
        OnPropertyChanged(nameof(Payments));
        RefreshSearch();
    }

    public void RefreshSearch()
    {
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
        RefreshSearch();
        return StartAsync(token);
    }

    [RelayCommand(AllowConcurrentExecutions = true)]
    private Task ApplyMonthAsync()
    {
        var valid = Search.Receipts.ApplyMonthText();
        RefreshSearch();
        return valid ? StartAsync() : Task.CompletedTask;
    }

    [RelayCommand(AllowConcurrentExecutions = true)]
    private Task ApplyKeywordAsync()
    {
        var valid = Search.ApplySharedText(Keyword);
        RefreshSearch();
        return valid ? StartAsync() : Task.CompletedTask;
    }

    [RelayCommand(AllowConcurrentExecutions = true)]
    private Task MoveMonthAsync(int delta)
    {
        if (!Search.Receipts.MoveMonth(delta))
            return Task.CompletedTask;
        return ReloadAsync();
    }

    [RelayCommand(AllowConcurrentExecutions = true)]
    private Task SetPeriodAsync(bool all)
    {
        Search.Receipts.AllPeriods = all;
        return ReloadAsync();
    }

    [RelayCommand(AllowConcurrentExecutions = true)]
    private Task SetOwnerAsync(RecordFilterChoice choice)
    {
        Search.Receipts.OwnerPersonId = choice.Id;
        return ReloadAsync();
    }

    [RelayCommand(AllowConcurrentExecutions = true)]
    private Task SetPaymentAsync(RecordFilterChoice choice)
    {
        Search.Receipts.PaymentMethodId = choice.Id;
        return ReloadAsync();
    }

    public void Dispose()
    {
        if (disposed)
            return;
        disposed = true;
        Receipts.Dispose();
        Transfers.Dispose();
        RetryReceiptRequested = null;
        RetryTransferRequested = null;
    }
}
