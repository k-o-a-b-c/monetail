using System.Net;
using Monetail.Windows.Authentication;
using Monetail.Windows.Client.Receipts;
using Monetail.Windows.Client.Transport;
using Monetail.Windows.Presentation.Reports;
using Xunit;

namespace Monetail.Windows.Presentation.Tests;

public sealed class CategoryBreakdownViewModelTests
{
    private static CategoryBreakdownRow Row(bool details, Guid? group = null) => new(
        Guid.NewGuid(), group ?? Guid.NewGuid(), Guid.NewGuid(), new(2026, 1, 1, 12, 0, 0),
        "店", null, Guid.NewGuid(), Guid.NewGuid(), "花子", "現金", "全体", "科目", "グループ", true,
        details ? -10 : 0, details ? Guid.NewGuid() : null, details ? "品名" : null,
        details ? 1 : null, details ? "明細" : null);

    [Fact]
    public async Task ExplicitMoreDoesNotPrefetchAndModeChangeStartsAtBeginning()
    {
        var reads = new List<(bool Details, string? Cursor)>();
        var first = Row(false);
        using var model = new CategoryBreakdownViewModel("内訳", (mode, cursor, _) =>
        {
            reads.Add((mode, cursor));
            var rows = cursor is null && !mode ? new[] { first } : new[] { Row(mode, first.GroupId), Row(mode) };
            return Task.FromResult(new CategoryBreakdownInfo(rows, cursor is null && !mode ? "next" : null));
        }, () => first.OwnerPersonId);
        await model.SetModeAsync(false);
        var row = Assert.Single(model.Rows);
        Assert.Equal(("0", "現金", "［仮登録］店"), (row.Amount, row.PaymentName, row.Shop));
        await model.ObserveViewportAsync(0, false, true);
        Assert.Single(reads);
        Assert.True(model.CanContinue);
        await model.ContinueAsync();
        Assert.Equal(2, model.Rows.Count);
        Assert.False(model.CanContinue);
        await model.SetModeAsync(true);
        Assert.Equal(new (bool, string?)[] { (false, null), (false, "next"), (true, null) }, reads);
        Assert.All(model.Rows, r => Assert.Equal(("-10", "（花子）現金", "明細"), (r.Amount, r.PaymentName, r.Row.DetailMemo)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OldModeOrExitedRequestCannotPublishLateRows(bool exit)
    {
        var late = new TaskCompletionSource<CategoryBreakdownInfo>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var model = new CategoryBreakdownViewModel("内訳", (mode, _, _) =>
            mode ? Task.FromResult(new CategoryBreakdownInfo([Row(true)], null)) : late.Task, () => null);
        var old = model.SetModeAsync(false);
        if (exit)
            model.Dispose();
        else
            await model.SetModeAsync(true);
        late.SetResult(new([Row(false)], null));
        await old;
        if (exit)
            Assert.Empty(model.Rows);
        else
            Assert.NotNull(Assert.Single(model.Rows).Row.DetailId);
    }

    private static HttpResponseMessage Parent(HttpRequestMessage req)
    {
        if (req.RequestUri!.AbsolutePath.EndsWith("/people"))
            return ManagementTestContext.Json(new PeopleInfo([], Guid.NewGuid()));
        var months = Enumerable.Repeat("0", 12).ToArray();
        return ManagementTestContext.Json(new { categories = Array.Empty<object>(), total = new { months, annual = (string?)null } });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AuthenticationOrConfirmedRemovalDoesNotRetainTheOldTable(bool login)
    {
        using var f = new ManagementTestContext(req => req.RequestUri!.AbsolutePath.EndsWith("/breakdown")
            ? login ? new(HttpStatusCode.Unauthorized) : ManagementTestContext.IndividualFailure(HttpStatusCode.NotFound)
            : Parent(req), "Viewer");
        var api = f.Context.Api;
        using var vm = new ReportsViewModel(f.Context.LedgerId, api, new ReceiptSearchState(new(2026, 1, 1)));
        await vm.LoadAsync();
        f.RejectPermissionAuthentication = login;
        f.ConfirmedPermissions = new(null, null);
        vm.YearText = "not applied";
        await vm.OpenBreakdownAsync(Assert.Single(vm.Table!.Rows), 12);
        Assert.Null(vm.Table);
        Assert.NotNull(vm.Failure);
        Assert.Equal("not applied", vm.YearText);
        if (login)
        {
            Assert.True(vm.Failure is AuthenticationRejectedException or AuthenticationContextChangedException);
            Assert.Empty(vm.Breakdown!.Rows);
        }
        else
        {
            Assert.Null(vm.Breakdown);
            Assert.Null(api.LedgerPermissions(f.Context.LedgerId)?.CurrentRole);
        }
    }

    [Fact]
    public async Task TotalRowAndDraftYearUseAppliedScopeWithoutRequeryOnBack()
    {
        var reads = new List<Uri>();
        using var f = new ManagementTestContext(req =>
        {
            reads.Add(req.RequestUri!);
            return req.RequestUri!.AbsolutePath.EndsWith("/breakdown")
                ? ManagementTestContext.Json(new { rows = Array.Empty<object>(), nextCursor = (string?)null }) : Parent(req);
        }, "Viewer");
        using var vm = new ReportsViewModel(f.Context.LedgerId, f.Context.Api, new ReceiptSearchState(new(2026, 2, 1)));
        await vm.LoadAsync();
        await vm.FilterDetailsAsync([], true, false);
        var table = vm.Table!;
        vm.YearText = "203";
        await vm.OpenBreakdownAsync(Assert.Single(table.Rows), 1);
        Assert.Contains("year=2026", reads[^1].Query);
        Assert.Contains("exactMatch=true", reads[^1].Query);
        Assert.Contains("month=2", reads[^1].Query);
        Assert.DoesNotContain("categoryId", reads[^1].Query);
        Assert.True(vm.Breakdown!.IsEmpty);
        var count = reads.Count;
        vm.CloseBreakdown();
        Assert.Same(table, vm.Table);
        Assert.Equal("203", vm.YearText);
        Assert.Equal(count, reads.Count);
    }
}
