using System.Net;
using Monetail.Domain.Receipts;
using Monetail.Windows.Authentication;
using Monetail.Windows.Client.Ledgers;
using Monetail.Windows.Client.Transport;
using Monetail.Windows.Presentation.Lists;
using Monetail.Windows.Presentation.Receipts;
using Monetail.Windows.Presentation.Transfers;
using Monetail.Windows.Presentation.Workspace;
using Xunit;
using static Monetail.Windows.Presentation.Tests.ReceiptListViewModelTests;

namespace Monetail.Windows.Presentation.Tests;

public sealed class ReceiptSavedListTests
{
    [Theory]
    [InlineData(0, false)] [InlineData(351, false)] [InlineData(351, true)]
    public async Task SelectionUsesOnlyTheSingleMonthResult(int count, bool found)
    {
        var queries = new List<ReceiptListQuery>();
        var rows = Rows(0, count);
        var id = found ? rows[^1].ReceiptId : Guid.NewGuid();
        using var state = Create((query, _) =>
        {
            queries.Add(query);
            return Task.FromResult(new ReceiptListInfo(rows, null));
        });

        await state.ShowSavedAsync(id);
        await state.ObserveViewportAsync(count - 1, false, true);
        Assert.Equal(found ? id : (Guid?)null, state.SelectedReceiptId);
        Assert.Equal(rows, state.Rows.Select(item => item.Receipt));
        Assert.False(state.IsFindingSaved);
        Assert.False(state.IsFocused);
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
        var queries = new List<ReceiptListQuery>();
        using var model = Create((q, _) =>
        {
            queries.Add(q);
            return queries.Count == 1 ? Task.FromException<ReceiptListInfo>(new AuthenticationRejectedException())
                : Task.FromResult(new ReceiptListInfo([saved], null));
        });
        await model.ShowSavedAsync(saved.ReceiptId);
        Assert.True(model.IsInitialFailure);
        Assert.False(model.IsEmpty);
        Assert.Null(model.SelectedReceiptId);
        model.Suspend();
        await model.ResumeAsync();
        Assert.Single(queries);
        if (sameSearch) await model.StartAsync(queries[0]);
        else await model.RetryAsync();
        Assert.Equal(2, queries.Count);
        Assert.Equal(queries[0], queries[1]);
        Assert.Equal(saved.ReceiptId, model.SelectedReceiptId);
        Assert.Null(model.Failure);
    }

    [Fact]
    public async Task Month404DoesNotTreatLedgerInaccessibilityAsAMissingSavedReceipt()
    {
        var reads = 0;
        using var model = Create((_, _) =>
        {
            reads++;
            throw new ReceiptRequestException(HttpStatusCode.NotFound, "not_found", null);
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
        var pending = new TaskCompletionSource<ReceiptListInfo>(TaskCreationOptions.RunContinuationsAsynchronously);
        var queries = new List<ReceiptListQuery>();
        var saved = Rows(0, 1)[0];
        using var model = Create((q, _) =>
        {
            queries.Add(q);
            return queries.Count == 1 ? pending.Task
                : Task.FromResult(new ReceiptListInfo(resume ? [saved] : [], null));
        });
        var old = model.ShowSavedAsync(saved.ReceiptId);
        model.Suspend();
        if (resume) await model.ResumeAsync();
        else await model.StartAsync(new("2026-12"));
        pending.SetResult(new(Rows(0, 400), null));
        await old;
        Assert.Equal(2, queries.Count);
        Assert.Equal(resume ? queries[0].Month : "2026-12", queries[1].Month);
        Assert.Equal(resume ? 1 : 0, model.Rows.Count);
        Assert.Equal(resume ? saved.ReceiptId : (Guid?)null, model.SelectedReceiptId);
        Assert.False(model.IsFindingSaved);
    }

    [Theory]
    [InlineData("none")] [InlineData("owner")] [InlineData("payment")] [InlineData("keyword")]
    [InlineData("all")] [InlineData("month")]
    public async Task HomeUsesTheSavedMonthAndOnlyRefreshesTransfersWhenTheirConditionsChange(string change)
    {
        var search = new RecordSearchState(new(2026, change == "month" ? 10 : 11, 10));
        var saved = Rows(0, 1)[0];
        var owner = Guid.NewGuid();
        var methods = new PaymentMethodsInfo([new(saved.PaymentMethodId, owner, "現金", null, null, Guid.NewGuid())], []);
        var keyword = change == "keyword" ? "一致しない" : "店舗";
        Assert.True(search.ApplySharedText(keyword));
        search.Receipts.AllPeriods = change == "all";
        search.Receipts.OwnerPersonId = change == "owner" ? Guid.NewGuid() : owner;
        search.Receipts.PaymentMethodId = change == "payment" ? Guid.NewGuid() : saved.PaymentMethodId;
        var reads = new List<ReceiptListQuery>();
        var transfers = new List<TransferListQuery>();
        var transferRows = TransferListViewModelTests.Rows(0, 1);
        using var home = new RecordHomeViewModel(search,
            new ReceiptListViewModel((q, _) =>
            {
                reads.Add(q);
                return Task.FromResult(new ReceiptListInfo([saved], null));
            }, search, _ => "現金"),
            new TransferListViewModel((q, _) =>
            {
                transfers.Add(q);
                return Task.FromResult(new TransferListInfo(transferRows, null));
            }, search, _ => "現金"));
        await home.StartAsync();
        home.Transfers.SelectedItem = home.Transfers.Rows[0];
        home.Transfers.ViewPosition = new(7, 31);
        reads.Clear();
        transfers.Clear();
        search.Receipts.ShopText = home.Keyword = "未確定の下書き";
        home.MonthText = "9999-01";

        await home.ShowSavedReceiptAsync(saved.ReceiptId, new(saved.TransactionAt, saved.ShopName, saved.ShopLocation, saved.PaymentMethodId,
            TaxInclusionMode.Inclusive, TaxRoundingMode.Floor, null, null, null, [], false), methods);

        var receipt = Assert.Single(reads);
        Assert.Equal("2026-11", receipt.Month);
        Assert.Equal(receipt.Month, home.MonthText);
        Assert.False(home.AllPeriods);
        Assert.Equal(change == "owner" ? (Guid?)null : owner, receipt.OwnerPersonId);
        Assert.Equal(change == "payment" ? (Guid?)null : saved.PaymentMethodId, receipt.PaymentMethodId);
        Assert.Equal(change == "keyword" ? "" : keyword, receipt.Q);
        Assert.Equal(receipt.Q, home.Keyword);
        Assert.Equal(receipt.Q, search.Receipts.ShopText);
        Assert.Equal(receipt.Q, search.TransferQuery().Q);
        Assert.Equal(saved.ReceiptId, home.Receipts.SelectedReceiptId);
        if (change == "none")
        {
            Assert.Empty(transfers);
            Assert.Equal(transferRows[0].TransferId, home.Transfers.SelectedTransferId);
            Assert.Equal(new ListViewportPosition(7, 31), home.Transfers.ViewPosition);
        }
        else Assert.Equal(search.TransferQuery(), Assert.Single(transfers));
    }
}
