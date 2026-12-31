using System.Net;
using Monetail.Windows.Authentication;
using Monetail.Windows.Client.Ledgers;
using Monetail.Windows.Client.Transport;
using Monetail.Windows.Presentation.Balances;
using Monetail.Windows.Presentation.Lists;
using Monetail.Windows.Presentation.Workspace;
using Xunit;

namespace Monetail.Windows.Presentation.Tests;

public sealed class BalanceListViewModelTests
{
    internal static BalanceListViewModel Empty() => new((_, _) => Task.FromResult(new BalanceListInfo([], null)));
    private static readonly DateOnly Today = new(2026, 11, 10);
    private static BalanceInfo Row(DateOnly date) => new(Guid.NewGuid(), date, Guid.NewGuid(), 0, null, null, Guid.NewGuid());

    [Fact]
    public async Task DatesAreThePageAndSelectionKeysEvenWhenOneDayContainsMoreThan100Balances()
    {
        var calls = new List<string?>();
        using var balances = new BalanceListViewModel((query, _) =>
        {
            calls.Add(query.Cursor);
            return Task.FromResult(query.Cursor switch
            {
                null => new BalanceListInfo([.. Enumerable.Range(0, 101).Select(_ => Row(Today)),
                    .. Enumerable.Range(1, 99).Select(i => Row(Today.AddDays(-i)))], "next"),
                "next" => new([Row(Today.AddDays(-99))], "after-duplicate"),
                "after-duplicate" => new([Row(Today.AddDays(-100))], "last"),
                _ => new([Row(Today.AddDays(-101))], null)
            });
        });
        await balances.StartAsync(new("all"));
        Assert.Equal(100, balances.Rows.Count);
        var selected = balances.SelectedItem = balances.Rows[99];
        await balances.ObserveViewportAsync(99, false, false);
        Assert.Equal(100, balances.Rows.Count);
        Assert.Equal("after-duplicate", balances.NextCursor);
        await balances.ObserveViewportAsync(99, false, false);
        Assert.Equal(101, balances.Rows.Count);
        Assert.True(balances.CanContinue);
        await balances.ObserveViewportAsync(100, false, false);
        Assert.Equal(3, calls.Count);
        await balances.ContinueAsync();
        Assert.Equal(102, balances.Rows.Count);
        Assert.Same(selected, balances.SelectedItem);
        Assert.Equal(Today.AddDays(-99), balances.SelectedDate);
        Assert.Null(balances.NextCursor);
        Assert.Equal(new string?[] { null, "next", "after-duplicate", "last" }, calls);
    }

    [Fact]
    public async Task InvalidCursorReloadsTheFirstPageOnlyOnce()
    {
        var calls = new List<string?>();
        using var balances = new BalanceListViewModel((query, _) =>
        {
            calls.Add(query.Cursor);
            return query.Cursor is null
                ? Task.FromResult(new BalanceListInfo([Row(Today)], "next"))
                : throw new BalanceRequestException(HttpStatusCode.BadRequest, "invalid_cursor");
        });
        await balances.StartAsync(new("all"));
        balances.SelectedItem = balances.Rows[0];
        await balances.ObserveViewportAsync(0, true, true);
        Assert.Null(balances.SelectedDate);
        Assert.Null(balances.Failure);
        await balances.ObserveViewportAsync(0, true, true);
        Assert.IsType<BalanceRequestException>(balances.Failure);
        Assert.True(balances.IsInitialFailure);
        Assert.Equal(new string?[] { null, "next", null, "next" }, calls);
    }

    [Fact]
    public async Task KeywordOnlyChangeKeepsBalanceSelectionAndViewportButRepeatSearchRestoresOnlyVisibleDate()
    {
        var selectedDate = Today;
        var search = new RecordSearchState(Today);
        var receipts = 0;
        var transfers = 0;
        var requests = new List<BalanceListQuery>();
        using var home = new RecordHomeViewModel(search,
            new((_, _) =>
            {
                receipts++;
                return Task.FromResult(new ReceiptListInfo([], null));
            }, search, _ => ""),
            new((_, _) =>
            {
                transfers++;
                return Task.FromResult(new TransferListInfo([], null));
            }, search, _ => ""),
            new((q, _) =>
            {
                requests.Add(q);
                return Task.FromResult(new BalanceListInfo([Row(selectedDate)], "next"));
            }));
        await home.SetPeriodCommand.ExecuteAsync(true);
        var selected = home.Balances.SelectedItem = home.Balances.Rows[0];
        home.Balances.ViewPosition = new(0, 120);
        home.Keyword = "新しい店";
        await home.ApplyKeywordCommand.ExecuteAsync(null);
        Assert.Equal((2, 2, 1), (receipts, transfers, requests.Count));
        Assert.Same(selected, home.Balances.SelectedItem);
        Assert.Equal(new ListViewportPosition(0, 120), home.Balances.ViewPosition);
        await home.ApplyKeywordCommand.ExecuteAsync(null);
        Assert.Equal((3, 3, 2), (receipts, transfers, requests.Count));
        Assert.Equal(Today, home.Balances.SelectedDate);
        selectedDate = Today.AddDays(-1);
        await home.ApplyKeywordCommand.ExecuteAsync(null);
        Assert.Null(home.Balances.SelectedDate);
        Assert.All(requests, query => Assert.Null(query.Cursor));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SaveSelectsTheMonthWithoutClearingActiveFiltersOrFetchingAnExcludedDate(bool present)
    {
        var date = Today.AddMonths(1);
        var owner = Guid.NewGuid();
        var payment = Guid.NewGuid();
        var search = new RecordSearchState(Today);
        search.Receipts.AllPeriods = true;
        search.Receipts.OwnerPersonId = owner;
        search.Receipts.PaymentMethodId = payment;
        Assert.True(search.ApplySharedText("適用済み"));
        var requests = new List<BalanceListQuery>();
        var receipts = 0;
        var transfers = 0;
        using var home = new RecordHomeViewModel(search,
            new((_, _) =>
            {
                receipts++;
                return Task.FromResult(new ReceiptListInfo([], null));
            }, search, _ => ""),
            new((_, _) =>
            {
                transfers++;
                return Task.FromResult(new TransferListInfo([], null));
            }, search, _ => ""),
            new((q, _) =>
            {
                requests.Add(q);
                return Task.FromResult(new BalanceListInfo(q.Month == "all" ? [Row(Today)] :
                    present ? [Row(date), Row(date.AddDays(-1))] : [Row(date.AddDays(-1))], null));
            }));
        await home.StartAsync();
        home.Balances.SelectedItem = home.Balances.Rows[0];
        home.Keyword = "適用しない下書き";
        await home.ShowSavedBalanceAsync(date);
        Assert.False(home.AllPeriods);
        Assert.Equal("2026-12", home.MonthText);
        Assert.Equal("適用済み", home.Keyword);
        Assert.Equal("適用済み", search.Receipts.AppliedShop);
        Assert.Equal("適用済み", search.AppliedTransferName);
        Assert.Equal(new[] { "all", "2026-12" }, requests.Select(q => q.Month));
        Assert.All(requests, q =>
        {
            Assert.Equal(owner, q.OwnerPersonId);
            Assert.Equal(payment, q.PaymentMethodId);
            Assert.Null(q.Cursor);
        });
        Assert.Equal(present ? date : (DateOnly?)null, home.Balances.SelectedDate);
        Assert.Equal((2, 2), (receipts, transfers));
    }

    [Fact]
    public async Task RetryAfterBalanceSaveAndDateDeleteOnlyFetchesBalancesWithoutReplayingAWrite()
    {
        var search = new RecordSearchState(Today);
        var receiptGets = 0;
        var transferGets = 0;
        var balanceGets = 0;
        using var home = new RecordHomeViewModel(search,
            new((_, _) =>
            {
                receiptGets++;
                return Task.FromResult(new ReceiptListInfo(ReceiptListViewModelTests.Rows(0, 2), null));
            }, search, _ => ""),
            new((_, _) =>
            {
                transferGets++;
                return Task.FromResult(new TransferListInfo(TransferListViewModelTests.Rows(0, 2), null));
            }, search, _ => ""),
            new((_, _) => ++balanceGets == 2 ? throw new ApiConnectionException() :
                Task.FromResult(new BalanceListInfo([Row(Today)], null))));
        await home.StartAsync();
        var receipt = home.Receipts.SelectedItem = home.Receipts.Rows[1];
        var transfer = home.Transfers.SelectedItem = home.Transfers.Rows[1];
        home.Receipts.ViewPosition = new(0, 70);
        home.Transfers.ViewPosition = new(0, 85);
        await home.ShowSavedBalanceAsync(Today);
        Assert.Equal("保存しました。一覧を更新できませんでした", home.WriteNotice);
        Assert.Null(home.Balances.SelectedItem);
        await home.Balances.RetryAsync();
        Assert.Equal(Today, home.Balances.SelectedDate);
        Assert.Null(home.WriteNotice);
        // 別の支払方法が同日に追加された場合、削除後の一覧にその日が残っても選択しない。
        await home.ShowDeletedBalanceAsync();
        Assert.Single(home.Balances.Rows);
        Assert.Null(home.Balances.SelectedItem);
        Assert.Equal((1, 1, 4), (receiptGets, transferGets, balanceGets));
        Assert.Same(receipt, home.Receipts.SelectedItem);
        Assert.Same(transfer, home.Transfers.SelectedItem);
        Assert.Equal(new ListViewportPosition(0, 70), home.Receipts.ViewPosition);
        Assert.Equal(new ListViewportPosition(0, 85), home.Transfers.ViewPosition);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SavingOtherRecordsRestartsBalancesOnlyUnderChangedConditionsAndRetainsUnresolvedFailures(bool receipt)
    {
        var search = new RecordSearchState(Today);
        search.Receipts.AllPeriods = true;
        var requests = new List<BalanceListQuery>();
        var receiptReads = 0;
        var transferReads = 0;
        using var home = new RecordHomeViewModel(search,
            new((_, _) =>
            {
                receiptReads++;
                return Task.FromResult(new ReceiptListInfo([], null));
            }, search, _ => ""),
            new((_, _) =>
            {
                transferReads++;
                return Task.FromResult(new TransferListInfo([], null));
            }, search, _ => ""),
            new((query, _) =>
            {
                requests.Add(query);
                return requests.Count == 2 ? throw new ApiConnectionException(new IOException()) :
                    Task.FromResult(new BalanceListInfo([Row(Today)], null));
            }));
        await home.StartAsync();
        var t = TransferListViewModelTests.Rows(0, 1)[0];
        var r = ReceiptListViewModelTests.Rows(0, 1)[0];
        var time = Today.AddMonths(1).ToDateTime(TimeOnly.MinValue);
        Task Save() => receipt
            ? home.ShowSavedReceiptAsync(r.ReceiptId, new(time, r.ShopName, r.ShopLocation, r.PaymentMethodId,
                Monetail.Domain.Receipts.TaxInclusionMode.Inclusive, Monetail.Domain.Receipts.TaxRoundingMode.Floor,
                null, null, null, [], false), new([], []))
            : home.ShowSavedTransferAsync(t.TransferId, new(time, t.Name, t.FromPaymentMethodId, t.ToPaymentMethodId,
                t.Amount, t.Memo), new([], []));
        await Save();
        Assert.True(home.Balances.IsInitialFailure);
        Assert.Equal("保存しました。一覧を更新できませんでした", home.WriteNotice);
        await Save();
        Assert.Equal("保存しました。一覧を更新できませんでした", home.WriteNotice);
        Assert.Equal(new[] { "all", "2026-12" }, requests.Select(q => q.Month));
        var totals = (receiptReads, transferReads);
        await home.Balances.RetryAsync();
        Assert.Null(home.WriteNotice);
        Assert.Equal(totals, (receiptReads, transferReads));
        Assert.Equal(new[] { "all", "2026-12", "2026-12" }, requests.Select(q => q.Month));
    }

    [Fact]
    public async Task LeavingAndDeletingAnotherRecordResumesOnlyInterruptedCursorAndDropsItsLateResponse()
    {
        var search = new RecordSearchState(Today);
        search.Receipts.AllPeriods = true;
        var late = new TaskCompletionSource<BalanceListInfo>(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = new List<string?>();
        using var home = new RecordHomeViewModel(search,
            new((_, _) => Task.FromResult(new ReceiptListInfo([], null)), search, _ => ""),
            new((_, _) => Task.FromResult(new TransferListInfo([], null)), search, _ => ""),
            new((query, _) =>
            {
                calls.Add(query.Cursor);
                return calls.Count switch
                {
                    1 => Task.FromResult(new BalanceListInfo([Row(Today)], "next")),
                    2 => late.Task,
                    3 => throw new ApiConnectionException(),
                    _ => Task.FromResult(new BalanceListInfo([Row(Today.AddDays(-2))], null))
                };
            }));
        await home.StartAsync();
        var old = home.Balances.ObserveViewportAsync(0, true, true);
        home.Suspend();
        await home.ShowDeletedReceiptAsync();
        Assert.True(home.Balances.IsContinuationFailure);
        Assert.Equal("削除しました。一覧を更新できませんでした", home.WriteNotice);
        late.SetResult(new([Row(Today.AddDays(-1))], "old"));
        await old;
        Assert.Single(home.Balances.Rows);
        await home.Balances.RetryAsync();
        Assert.Null(home.WriteNotice);
        Assert.Equal(new[] { Today, Today.AddDays(-2) }, home.Balances.Rows.Select(row => row.Date));
        Assert.Equal(new string?[] { null, "next", "next", "next" }, calls);
    }
}
