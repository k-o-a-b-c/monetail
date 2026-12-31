using System.Net;
using Monetail.Windows.Client.Ledgers;
using Monetail.Windows.Client.Transport;
using Monetail.Windows.Presentation.Lists;
using Monetail.Windows.Presentation.Receipts;
using Monetail.Windows.Presentation.Transfers;
using Xunit;

namespace Monetail.Windows.Presentation.Tests;

public sealed class PagingAdapterTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OverlappingCursorPagesKeepExistingInstancesAndFollowReturnedCursor(bool transfers)
    {
        var calls = new List<string?>();
        if (transfers)
        {
            var source = TransferListViewModelTests.Rows(0, 220);
            using var model = TransferListViewModelTests.Create((q, _) =>
            {
                calls.Add(q.Cursor);
                var (indexes, next) = Page(q.Cursor);
                return Task.FromResult(new TransferListInfo(indexes.Select(i => source[i] with { Memo = q.Cursor }).ToArray(), next));
            });
            await model.StartAsync(new("all"));
            await Verify(model, row => row.TransferId, source.Select(row => row.TransferId).ToArray());
        }
        else
        {
            var source = ReceiptListViewModelTests.Rows(0, 220);
            using var model = ReceiptListViewModelTests.Create((q, _) =>
            {
                calls.Add(q.Cursor);
                var (indexes, next) = Page(q.Cursor);
                return Task.FromResult(new ReceiptListInfo(indexes.Select(i => source[i] with { Memo = q.Cursor }).ToArray(), next));
            });
            await model.StartAsync(new("all"));
            await Verify(model, row => row.ReceiptId, source.Select(row => row.ReceiptId).ToArray());
        }
        Assert.Equal(new string?[] { null, "partial", "repeated", "after-repeat" }, calls);

        static (IEnumerable<int>, string?) Page(string? cursor) => cursor switch
        {
            null => (Enumerable.Range(0, 100), "partial"),
            "partial" => (Enumerable.Range(50, 100).Reverse(), "repeated"),
            "repeated" => (Enumerable.Range(30, 100), "after-repeat"),
            "after-repeat" => (Enumerable.Range(120, 100), null),
            _ => throw new InvalidOperationException()
        };

        static async Task Verify<T>(CursorListViewModel<T, Guid> model, Func<T, Guid> id, Guid[] ids) where T : class
        {
            var selected = model.Rows[68];
            model.SelectedItem = selected;
            model.ViewPosition = new(12, 180);
            await model.ObserveViewportAsync(99, true, true);
            var expected = ids.Take(100).Concat(ids.Skip(100).Take(50).Reverse()).ToArray();
            Assert.Equal(expected, model.Rows.Select(id));
            Assert.False(model.CanContinue);
            await model.ObserveViewportAsync(149, true, true);
            Assert.Equal(expected, model.Rows.Select(id));
            Assert.True(model.CanContinue);
            Assert.Equal(0, model.AutomaticFillCount);
            await model.ContinueAsync();
            Assert.Equal(expected.Concat(ids.Skip(150)), model.Rows.Select(id));
            Assert.False(model.CanContinue);
            Assert.Null(model.NextCursor);
            Assert.Same(selected, model.SelectedItem);
            Assert.Same(selected, model.Rows[68]);
            Assert.Equal(new ListViewportPosition(12, 180), model.ViewPosition);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task StaleResponsesAreRejectedBeforeProjectingMasterNames(bool transfers)
    {
        var projected = 0;
        var calls = 0;
        if (transfers)
        {
            var old = new TaskCompletionSource<TransferListInfo>(TaskCreationOptions.RunContinuationsAsynchronously);
            using var model = new TransferListViewModel((_, _) => ++calls == 1 ? old.Task : Task.FromResult(new TransferListInfo([], null)),
                new(new(2026, 11, 18)), _ => { projected++; return "現金"; });
            var first = model.StartAsync(new("all"));
            await model.StartAsync(new("2026-11"));
            old.SetResult(new(TransferListViewModelTests.Rows(0, 1), "stale"));
            await first;
            Assert.Empty(model.Rows);
            Assert.Null(model.NextCursor);
        }
        else
        {
            var old = new TaskCompletionSource<ReceiptListInfo>(TaskCreationOptions.RunContinuationsAsynchronously);
            using var model = new ReceiptListViewModel((_, _) => ++calls == 1 ? old.Task : Task.FromResult(new ReceiptListInfo([], null)),
                new(new(2026, 11, 18)), _ => { projected++; return "現金"; });
            var first = model.StartAsync(new("all"));
            await model.StartAsync(new("2026-11"));
            old.SetResult(new(ReceiptListViewModelTests.Rows(0, 1), "stale"));
            await first;
            Assert.Empty(model.Rows);
            Assert.Null(model.NextCursor);
        }
        Assert.Equal(0, projected);
        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task Cursor404InAnAllPeriodTransferListDoesNotRestartTheSearch()
    {
        var calls = new List<TransferListQuery>();
        using var model = TransferListViewModelTests.Create((query, _) =>
        {
            calls.Add(query);
            return query.Cursor is null ? Task.FromResult(new TransferListInfo(TransferListViewModelTests.Rows(0, 100), "next"))
                : throw new TransferRequestException(HttpStatusCode.NotFound, "not_found", null);
        });
        await model.StartAsync(new("all"));
        await model.ObserveViewportAsync(99, true, true);
        Assert.Equal(2, calls.Count);
        Assert.Equal("next", calls[^1].Cursor);
        Assert.IsType<TransferRequestException>(model.Failure);
        Assert.Equal(100, model.Rows.Count);
        Assert.True(model.IsContinuationFailure);
    }
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CancellingSavedSearchWithoutSuspendingStopsWithoutRepeatingTheCursor(bool transfers)
    {
        using var cancellation = new CancellationTokenSource();
        var calls = 0;
        if (transfers)
        {
            using var model = TransferListViewModelTests.Create((_, token) =>
            {
                calls++;
                cancellation.Cancel();
                return Task.FromCanceled<TransferListInfo>(token);
            });
            await model.ShowSavedAsync(Guid.NewGuid(), cancellation.Token);
            Assert.False(model.IsFindingSaved);
            Assert.Null(model.Failure);
            Assert.Empty(model.Rows);
        }
        else
        {
            using var model = ReceiptListViewModelTests.Create((_, token) =>
            {
                calls++;
                cancellation.Cancel();
                return Task.FromCanceled<ReceiptListInfo>(token);
            });
            await model.ShowSavedAsync(Guid.NewGuid(), cancellation.Token);
            Assert.False(model.IsFindingSaved);
            Assert.Null(model.Failure);
            Assert.Empty(model.Rows);
        }
        Assert.Equal(1, calls);
    }
}
