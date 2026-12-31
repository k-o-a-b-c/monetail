using Monetail.Domain.Receipts;
using Monetail.Windows.Authentication;
using Monetail.Windows.Client.Ledgers;
using Monetail.Windows.Client.Transport;
using Monetail.Windows.Presentation.Workspace;
using Xunit;

namespace Monetail.Windows.Presentation.Tests;

public sealed class RecordWriteRefreshTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DeleteNoticeStaysUntilReadSucceedsOrAppliedConditionsChange(bool change)
    {
        var transferReads = 0;
        var receiptReads = 0;
        var rows = TransferListViewModelTests.Rows(0, 2);
        var retry = new TaskCompletionSource<TransferListInfo>(TaskCreationOptions.RunContinuationsAsynchronously);
        var search = new RecordSearchState(new(2026, 11, 1));
        using var home = new RecordHomeViewModel(search, new((_, _) =>
        {
            receiptReads++;
            return Task.FromResult(new ReceiptListInfo(ReceiptListViewModelTests.Rows(0, 2), null));
        }, search, _ => "現金"), new((_, _) => ++transferReads switch
        {
            2 => Task.FromException<TransferListInfo>(new ApiConnectionException(new HttpRequestException("非表示の接続情報"))),
            3 => retry.Task,
            _ => Task.FromResult(new TransferListInfo(rows, null))
        }, search, _ => "銀行"), BalanceListViewModelTests.Empty());
        await home.StartAsync();
        var selectedReceipt = home.Receipts.SelectedItem = home.Receipts.Rows[1];
        home.Transfers.SelectedItem = home.Transfers.Rows[0];

        await home.ShowDeletedTransferAsync();
        Assert.Equal("削除しました。一覧を更新できませんでした", home.WriteNotice);
        Assert.Equal("サーバーと通信できませんでした。", home.Transfers.ErrorText);
        Assert.Same(selectedReceipt, home.Receipts.SelectedItem);
        home.Keyword = "未確定";
        var recovering = home.Transfers.RetryAsync();
        Assert.True(home.Transfers.IsLoading);
        Assert.NotNull(home.WriteNotice);
        if (change)
        {
            await home.ApplyKeywordCommand.ExecuteAsync(null);
            Assert.Null(home.WriteNotice);
            Assert.Equal(2, receiptReads);
            retry.SetException(new HttpRequestException());
        }
        else
        {
            Assert.Equal(1, receiptReads);
            retry.SetResult(new(rows, null));
        }
        await recovering;
        Assert.Null(home.WriteNotice);
        Assert.Null(home.Transfers.Failure);
        Assert.Null(home.Transfers.SelectedItem);
        Assert.Equal(change ? 4 : 3, transferReads);
        if (!change)
            Assert.Same(selectedReceipt, home.Receipts.SelectedItem);
    }

    [Fact]
    public async Task SameConditionSearchDuringRetryStillShowsTheSavedRowAndIgnoresTheLateRead()
    {
        var rows = TransferListViewModelTests.Rows(0, 2);
        var saved = rows[1];
        var calls = 0;
        var late = new TaskCompletionSource<TransferListInfo>(TaskCreationOptions.RunContinuationsAsynchronously);
        var search = new RecordSearchState(new(2026, 11, 1));
        using var home = new RecordHomeViewModel(search, new((_, _) => Task.FromResult(new ReceiptListInfo([], null)), search, _ => ""),
            new((_, _) => ++calls switch
            {
                2 => Task.FromException<TransferListInfo>(new ApiConnectionException()),
                3 => late.Task,
                _ => Task.FromResult(new TransferListInfo(rows, null))
            }, search, _ => ""), BalanceListViewModelTests.Empty());
        await home.StartAsync();
        await home.ShowSavedTransferAsync(saved.TransferId, new(saved.TransactionAt, saved.Name,
            saved.FromPaymentMethodId, saved.ToPaymentMethodId, saved.Amount, saved.Memo), new([], []));
        Assert.Equal("保存しました。一覧を更新できませんでした", home.WriteNotice);
        var retry = home.Transfers.RetryAsync();
        var showSavedRow = false;
        home.Transfers.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(home.Transfers.SelectedItem) && home.Transfers.SelectedTransferId == saved.TransferId)
                showSavedRow = home.Transfers.IsFindingSaved;
        };
        await home.ApplyKeywordCommand.ExecuteAsync(null);
        Assert.True(showSavedRow);
        Assert.Null(home.WriteNotice);
        late.SetException(new HttpRequestException());
        await retry;
        Assert.Equal(4, calls);
        Assert.Equal(saved.TransferId, home.Transfers.SelectedTransferId);
        Assert.Null(home.WriteNotice);
        Assert.Null(home.Transfers.Failure);
    }

    [Theory]
    [InlineData("save", true)]
    [InlineData("delete", true)]
    [InlineData("save", false)]
    [InlineData("other-month", true)]
    public async Task ASecondWriteKeepsOnlyUnrecoveredReadsUnderTheSameConditions(string operation, bool receiptFailed)
    {
        var rows = TransferListViewModelTests.Rows(0, 2);
        var receiptReads = 0;
        var transferReads = 0;
        var updated = new TaskCompletionSource<TransferListInfo>(TaskCreationOptions.RunContinuationsAsynchronously);
        var search = new RecordSearchState(new(2026, 11, 1));
        search.Receipts.AllPeriods = true;
        using var home = new RecordHomeViewModel(search,
            new((_, _) => ++receiptReads == 2 && receiptFailed
                ? Task.FromException<ReceiptListInfo>(new ApiConnectionException())
                : Task.FromResult(new ReceiptListInfo([], null)), search, _ => ""),
            new((_, _) => ++transferReads switch
            {
                2 => Task.FromException<TransferListInfo>(new ApiConnectionException()),
                3 => updated.Task,
                _ => Task.FromResult(new TransferListInfo(rows, null))
            }, search, _ => ""), BalanceListViewModelTests.Empty());
        Task Saved(TransferSummaryInfo row) => home.ShowSavedTransferAsync(row.TransferId, new(row.TransactionAt,
            row.Name, row.FromPaymentMethodId, row.ToPaymentMethodId, row.Amount, row.Memo), new([], []));
        await home.StartAsync();
        await Saved(rows[0]);
        Assert.Equal("保存しました。一覧を更新できませんでした", home.WriteNotice);
        var deleted = operation == "delete";
        var changed = operation == "other-month";
        var notice = deleted ? "削除しました。一覧を更新できませんでした" : "保存しました。一覧を更新できませんでした";

        var second = deleted ? home.ShowDeletedTransferAsync() : Saved(changed
            ? rows[1] with { TransactionAt = rows[1].TransactionAt.AddMonths(1) } : rows[1]);
        Assert.Equal(changed ? null : notice, home.WriteNotice);
        Assert.Equal(changed ? 3 : 2, receiptReads);
        updated.SetResult(new(rows, null));
        await second;
        Assert.Equal((!changed && receiptFailed) ? notice : null, home.WriteNotice);
        Assert.Equal(deleted ? (Guid?)null : rows[1].TransferId, home.Transfers.SelectedTransferId);
        if (!changed && receiptFailed)
        {
            Assert.True(home.Receipts.CanRetry);
            await home.Receipts.RetryAsync();
            Assert.Equal(3, receiptReads);
            Assert.Null(home.WriteNotice);
        }
        Assert.Equal(3, transferReads);
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public async Task CrossTypeWritesKeepTheOtherListsFailureUntilItsOwnRetry(bool firstReceipt, bool delete)
    {
        var search = new RecordSearchState(new(2026, 11, 10));
        var receipts = ReceiptListViewModelTests.Rows(0, 2);
        var transfers = TransferListViewModelTests.Rows(0, 2);
        var receiptReads = 0;
        var transferReads = 0;
        using var home = new RecordHomeViewModel(search,
            new((_, _) => ++receiptReads == 2 && firstReceipt ? throw new ApiConnectionException()
                : Task.FromResult(new ReceiptListInfo(receipts, null)), search, _ => ""),
            new((_, _) => ++transferReads == 2 && !firstReceipt ? throw new ApiConnectionException()
                : Task.FromResult(new TransferListInfo(transfers, null)), search, _ => ""), BalanceListViewModelTests.Empty());
        var r = receipts[1];
        var t = transfers[1];
        Task SaveReceipt() => home.ShowSavedReceiptAsync(r.ReceiptId, new(r.TransactionAt, r.ShopName, r.ShopLocation,
            r.PaymentMethodId, TaxInclusionMode.Inclusive, TaxRoundingMode.Floor, null, null, null, [], false), new([], []));
        Task SaveTransfer() => home.ShowSavedTransferAsync(t.TransferId, new(t.TransactionAt, t.Name,
            t.FromPaymentMethodId, t.ToPaymentMethodId, t.Amount, t.Memo), new([], []));
        await home.StartAsync();
        await (firstReceipt ? SaveReceipt() : SaveTransfer());
        Assert.Equal("保存しました。一覧を更新できませんでした", home.WriteNotice);
        await (firstReceipt ? delete ? home.ShowDeletedTransferAsync() : SaveTransfer()
                           : delete ? home.ShowDeletedReceiptAsync() : SaveReceipt());

        Assert.Equal(delete ? "削除しました。一覧を更新できませんでした" : "保存しました。一覧を更新できませんでした", home.WriteNotice);
        Assert.Equal((2, 2), (receiptReads, transferReads));
        await (firstReceipt ? home.Receipts.RetryAsync() : home.Transfers.RetryAsync());
        Assert.Equal(firstReceipt ? (3, 2) : (2, 3), (receiptReads, transferReads));
        Assert.Null(home.WriteNotice);
        Assert.Equal(delete && !firstReceipt ? (Guid?)null : r.ReceiptId, home.Receipts.SelectedReceiptId);
        Assert.Equal(delete && firstReceipt ? (Guid?)null : t.TransferId, home.Transfers.SelectedTransferId);
    }

    [Theory]
    [InlineData("timeout", "通信がタイムアウトしました。")]
    [InlineData("network", "サーバーと通信できませんでした。")]
    [InlineData("invalid", "サーバーから正常な応答を取得できませんでした。")]
    public async Task ReadFailuresExposeOnlySafeReasonsOnBothLists(string kind, string reason)
    {
        var cause = kind switch
        {
            "timeout" => new ApiConnectionException(new TaskCanceledException("非表示")),
            "network" => new ApiConnectionException(new IOException("非表示")),
            _ => new ApiConnectionException()
        };
        var search = new RecordSearchState(new(2026, 11, 1));
        using var home = new RecordHomeViewModel(search, new((_, _) => throw cause, search, _ => ""),
            new((_, _) => throw cause, search, _ => ""), BalanceListViewModelTests.Empty());
        await home.StartAsync();
        Assert.Equal(reason, home.Receipts.ErrorText);
        Assert.Equal(reason, home.Transfers.ErrorText);
        Assert.Null(home.WriteNotice);
    }
}
