using System.Net;
using Monetail.Windows.Authentication;
using Monetail.Windows.Client.Ledgers;
using Monetail.Windows.Client.Transport;
using Monetail.Windows.Presentation.Lists;
using Monetail.Windows.Presentation.Receipts;
using Monetail.Windows.Presentation.Transfers;
using Monetail.Windows.Presentation.Workspace;
using Xunit;
using static Monetail.Windows.Presentation.Tests.TransferListViewModelTests;

namespace Monetail.Windows.Presentation.Tests;

public sealed class TransferSavedListTests
{
    [Theory]
    [InlineData(0, false)] [InlineData(351, false)] [InlineData(351, true)]
    public async Task SelectionUsesOnlyTheSingleMonthResult(int count, bool found)
    {
        var queries = new List<TransferListQuery>();
        var rows = Rows(0, count);
        var id = found ? rows[^1].TransferId : Guid.NewGuid();
        using var state = Create((query, _) =>
        {
            queries.Add(query);
            return Task.FromResult(new TransferListInfo(rows, null));
        });

        await state.ShowSavedAsync(id);
        await state.ObserveViewportAsync(count - 1, false, true);
        Assert.Equal(found ? id : (Guid?)null, state.SelectedTransferId);
        Assert.Equal(rows, state.Rows.Select(item => item.Transfer));
        Assert.False(state.IsFindingSaved);
        Assert.False(state.CanContinue);
        Assert.Equal(0, state.AutomaticFillCount);
        Assert.Null(state.NextCursor);
        var query = Assert.Single(queries);
        Assert.Equal("2026-11", query.Month);
        Assert.Null(query.Cursor);
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task FailedSavedMonthRetriesOnlyAfterAnExplicitRequestAndRestoresSelection(bool sameSearch)
    {
        var saved = Rows(0, 1)[0];
        var queries = new List<TransferListQuery>();
        using var model = Create((q, _) =>
        {
            queries.Add(q);
            return queries.Count == 1 ? Task.FromException<TransferListInfo>(new AuthenticationRejectedException())
                : Task.FromResult(new TransferListInfo([saved], null));
        });
        await model.ShowSavedAsync(saved.TransferId);
        Assert.True(model.IsInitialFailure);
        Assert.False(model.IsEmpty);
        Assert.Null(model.SelectedTransferId);
        model.Suspend();
        await model.ResumeAsync();
        Assert.Single(queries);
        if (sameSearch) await model.StartAsync(queries[0]);
        else await model.RetryAsync();
        Assert.Equal(2, queries.Count);
        Assert.Equal(queries[0], queries[1]);
        Assert.Equal(saved.TransferId, model.SelectedTransferId);
        Assert.Null(model.Failure);
    }

    [Fact]
    public async Task ADeleteReloadClearsAnOlderFailedSaveSelection()
    {
        var saved = Rows(0, 1)[0];
        var calls = 0;
        using var model = Create((_, _) => ++calls == 1 ? Task.FromException<TransferListInfo>(new HttpRequestException())
            : Task.FromResult(new TransferListInfo([saved], null)));
        await model.ShowSavedAsync(saved.TransferId);
        Assert.True(model.IsInitialFailure);
        await model.ShowDeletedAsync();
        Assert.Single(model.Rows);
        Assert.Null(model.SelectedItem);
        Assert.Equal(2, calls);
    }

    [Theory]
    [InlineData(ResponseSizeFailure.SearchResult, true)]
    [InlineData(ResponseSizeFailure.FixedResponse, false)]
    public async Task SizeFailuresOnlyRecommendNarrowingTheSuccessfulList(ResponseSizeFailure size, bool recommendSearch)
    {
        using var model = Create((_, _) => throw new ApiConnectionException { SizeFailure = size });
        await model.StartAsync(new("2026-11"));
        Assert.True(model.IsInitialFailure);
        Assert.Contains("上限", model.ErrorText);
        Assert.Equal(recommendSearch, model.ErrorText.Contains("検索条件"));
    }

    [Fact]
    public async Task Month404DoesNotTreatLedgerInaccessibilityAsAMissingSavedTransfer()
    {
        var reads = 0;
        using var model = Create((_, _) =>
        {
            reads++;
            throw new TransferRequestException(HttpStatusCode.NotFound, "not_found", null);
        });
        await model.ShowSavedAsync(Guid.NewGuid());
        Assert.True(model.IsInitialFailure);
        Assert.False(model.IsEmpty);
        Assert.Equal(1, reads);
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task LateSavedReadCannotReplaceANewSearchOrAResumedMonth(bool resume)
    {
        var pending = new TaskCompletionSource<TransferListInfo>(TaskCreationOptions.RunContinuationsAsynchronously);
        var queries = new List<TransferListQuery>();
        var saved = Rows(0, 1)[0];
        using var model = Create((q, _) =>
        {
            queries.Add(q);
            return queries.Count == 1 ? pending.Task
                : Task.FromResult(new TransferListInfo(resume ? [saved] : [], null));
        });
        var old = model.ShowSavedAsync(saved.TransferId);
        model.Suspend();
        if (resume) await model.ResumeAsync();
        else await model.StartAsync(new("2026-12"));
        pending.SetResult(new(Rows(0, 400), null));
        await old;
        Assert.Equal(2, queries.Count);
        Assert.Equal(resume ? queries[0].Month : "2026-12", queries[1].Month);
        Assert.Equal(resume ? 1 : 0, model.Rows.Count);
        Assert.Equal(resume ? saved.TransferId : (Guid?)null, model.SelectedTransferId);
        Assert.False(model.IsFindingSaved);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FinishingTheTransferRestartsOnlyAnInterruptedUnchangedReceiptRead(bool delete)
    {
        var search = new RecordSearchState(new(2026, 11, 10));
        var old = new TaskCompletionSource<ReceiptListInfo>(TaskCreationOptions.RunContinuationsAsynchronously);
        var receipts = ReceiptListViewModelTests.Rows(0, 1);
        var saved = Rows(1, 1)[0];
        var read = 0;
        using var home = new RecordHomeViewModel(search,
            new ReceiptListViewModel((_, _) => ++read == 1 ? old.Task : Task.FromResult(new ReceiptListInfo(receipts, null)), search, _ => "現金"),
            new TransferListViewModel((_, _) => Task.FromResult(new TransferListInfo([saved], null)), search, _ => "振替"), BalanceListViewModelTests.Empty());
        var opening = home.StartAsync();
        home.Suspend();
        if (delete) await home.ShowDeletedTransferAsync();
        else await home.ShowSavedTransferAsync(saved.TransferId, new(saved.TransactionAt, saved.Name, saved.FromPaymentMethodId,
            saved.ToPaymentMethodId, saved.Amount, saved.Memo), new([], []));
        await home.ResumeAsync();
        old.SetResult(new([], null));
        await opening;
        Assert.Equal(2, read);
        Assert.Equal(receipts[0].ReceiptId, Assert.Single(home.Receipts.Rows).ReceiptId);
        Assert.Equal(delete ? (Guid?)null : saved.TransferId, home.Transfers.SelectedTransferId);
    }

    [Theory]
    [InlineData("none")]
    [InlineData("owner")]
    [InlineData("payment")]
    public async Task TransferDeletionRestartsOrResumesOnlyTheCorrectReceiptPage(string cleared)
    {
        var owner = Guid.NewGuid();
        var payment = Guid.NewGuid();
        var search = new RecordSearchState(new(2026, 11, 10));
        search.Receipts.AllPeriods = true;
        search.Receipts.OwnerPersonId = owner;
        search.Receipts.PaymentMethodId = payment;
        var requests = new List<ReceiptListQuery>();
        var transferReads = new List<TransferListQuery>();
        var late = new TaskCompletionSource<ReceiptListInfo>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var home = new RecordHomeViewModel(search, new((q, _) =>
        {
            requests.Add(q);
            return requests.Count == 2 ? late.Task : Task.FromResult(q.Cursor is not null
                ? new ReceiptListInfo(ReceiptListViewModelTests.Rows(100, 1), null)
                : new ReceiptListInfo(ReceiptListViewModelTests.Rows(0, 100), "次"));
        }, search, _ => "現金"), new((q, _) =>
        {
            transferReads.Add(q);
            return Task.FromResult(new TransferListInfo([], null));
        }, search, _ => "現金"), BalanceListViewModelTests.Empty());
        await home.StartAsync();
        var selected = home.Receipts.SelectedItem = home.Receipts.Rows[0];
        var continuation = home.Receipts.ObserveViewportAsync(99, true, true);
        Assert.Equal("次", requests[1].Cursor);
        home.Suspend();
        // 非表示中、取得済みマスタから対象外が確定した状態。
        if (cleared == "owner")
            search.Receipts.OwnerPersonId = null;
        if (cleared == "payment")
            search.Receipts.PaymentMethodId = null;
        await home.ShowDeletedTransferAsync();
        late.SetResult(new ReceiptListInfo(ReceiptListViewModelTests.Rows(150, 1), null));
        await continuation;
        await home.ResumeAsync();

        Assert.Equal(3, requests.Count);
        Assert.Equal(cleared == "owner" ? (Guid?)null : owner, requests[2].OwnerPersonId);
        Assert.Equal(cleared == "payment" ? (Guid?)null : payment, requests[2].PaymentMethodId);
        Assert.Equal(cleared == "none" ? "次" : null, requests[2].Cursor);
        Assert.Equal(cleared == "none" ? 101 : 100, home.Receipts.Rows.Count);
        Assert.Same(cleared == "none" ? selected : null, home.Receipts.SelectedItem);
        Assert.Equal(2, transferReads.Count);
        Assert.Equal(search.TransferQuery(), transferReads[1]);
        Assert.Null(home.Transfers.SelectedItem);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TransferDeletionDoesNotRefetchACompletedOrFailedUnchangedReceiptList(bool failed)
    {
        var search = new RecordSearchState(new(2026, 11, 10));
        var receiptReads = 0;
        using var home = new RecordHomeViewModel(search, new((_, _) =>
        {
            receiptReads++;
            if (failed) throw new IOException();
            return Task.FromResult(new ReceiptListInfo(ReceiptListViewModelTests.Rows(0, 1), null));
        }, search, _ => "現金"), new((_, _) => Task.FromResult(new TransferListInfo([], null)), search, _ => "現金"), BalanceListViewModelTests.Empty());
        await home.StartAsync();
        var row = home.Receipts.SelectedItem = home.Receipts.Rows.FirstOrDefault();
        var error = home.Receipts.Failure;
        home.Suspend();
        await home.ShowDeletedTransferAsync();
        await home.ResumeAsync();
        Assert.Equal(1, receiptReads);
        Assert.Equal(failed, home.Receipts.IsInitialFailure);
        Assert.Same(error, home.Receipts.Failure);
        Assert.Null(home.WriteNotice); // 以前からの取得失敗を今回の削除に帰属させない。
        Assert.Same(row, home.Receipts.SelectedItem);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task HomeOnlyReplacesTheReceiptListIfTheConfirmedConditionsChange(bool change)
    {
        var search = new RecordSearchState(new(2026, 11, 10));
        var saved = Rows(0, 1)[0];
        var owner = Guid.NewGuid();
        var methods = new PaymentMethodsInfo([new(saved.FromPaymentMethodId, owner, "現金", null, null, Guid.NewGuid())], []);
        Assert.True(search.ApplySharedText(change ? "別の振替" : "振替"));
        search.Receipts.OwnerPersonId = owner;
        search.Receipts.PaymentMethodId = saved.ToPaymentMethodId;
        var receipts = new List<ReceiptListQuery>();
        var transfers = new List<TransferListQuery>();
        using var home = new RecordHomeViewModel(search,
            new ReceiptListViewModel((q, _) =>
            {
                receipts.Add(q);
                return Task.FromResult(new ReceiptListInfo(ReceiptListViewModelTests.Rows(0, 1), null));
            }, search, _ => "現金"),
            new TransferListViewModel((q, _) =>
            {
                transfers.Add(q);
                return Task.FromResult(new TransferListInfo([saved], null));
            }, search, _ => "銀行"), BalanceListViewModelTests.Empty());
        await home.StartAsync();
        var oldReceipt = home.Receipts.SelectedItem = home.Receipts.Rows[0];
        var position = home.Receipts.ViewPosition = new ListViewportPosition(2, 30);
        home.Keyword = "未確定下書き";
        home.Suspend();
        receipts.Clear();
        transfers.Clear();
        await home.ShowSavedTransferAsync(saved.TransferId, new(saved.TransactionAt, saved.Name, saved.FromPaymentMethodId,
            saved.ToPaymentMethodId, saved.Amount, saved.Memo), methods);

        var list = Assert.Single(transfers);
        Assert.Equal("2026-11", list.Month);
        Assert.Equal(owner, list.OwnerPersonId);
        Assert.Equal(saved.ToPaymentMethodId, list.PaymentMethodId);
        Assert.Equal(change ? "" : "振替", list.Q);
        Assert.Equal(list.Q, home.Keyword);
        Assert.Null(list.Cursor);
        Assert.Equal(saved.TransferId, home.Transfers.SelectedTransferId);
        if (change)
        {
            Assert.Equal(list.Q, Assert.Single(receipts).Q);
            Assert.Null(home.Receipts.SelectedItem);
        }
        else
        {
            Assert.Empty(receipts);
            Assert.Same(oldReceipt, home.Receipts.SelectedItem);
            Assert.Equal(position, home.Receipts.ViewPosition);
        }
    }
}
