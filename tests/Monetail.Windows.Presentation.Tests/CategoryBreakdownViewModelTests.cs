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

    [Theory]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    public async Task RetryOnlyStartsFromFirstPageWhenMembershipCheckClearedRows(HttpStatusCode denial)
    {
        var queries = new List<string>();
        var rows = Enumerable.Range(0, 101).Select(_ => Row(false) with { ReferenceAmount = null }).ToArray();
        using var f = new ManagementTestContext(req =>
        {
            if (!req.RequestUri!.AbsolutePath.EndsWith("/breakdown"))
                return Parent(req);
            queries.Add(req.RequestUri.Query);
            if (queries.Count == 2)
                return denial == HttpStatusCode.ServiceUnavailable ? ManagementTestContext.StoreUnavailable() :
                    ManagementTestContext.IndividualFailure(denial);
            var more = req.RequestUri.Query.Contains("cursor=");
            return ManagementTestContext.Json(new { rows = more ? rows[100..] : rows[..100], nextCursor = more ? null : "next" });
        }, "Viewer");
        var api = f.Context.Api;
        using var vm = new ReportsViewModel(f.Context.LedgerId, api, new ReceiptSearchState(new(2026, 1, 1)));
        await vm.LoadAsync();
        await vm.OpenBreakdownAsync(Assert.Single(vm.Table!.Rows), 12);
        var detail = vm.Breakdown!;
        Assert.Equal(100, detail.Rows.Count);
        // Shellと同じ通知経路で、参加資格の未確認時に旧行を非表示にする。
        var notifications = new List<Task>();
        api.MastersChanged += (_, _, _) => notifications.Add(vm.MastersChangedAsync());
        await detail.ContinueAsync();
        await Task.WhenAll(notifications);
        Assert.Same(detail, vm.Breakdown);
        if (denial == HttpStatusCode.ServiceUnavailable)
        {
            Assert.Equal(HttpStatusCode.ServiceUnavailable, Assert.IsType<ReportRequestException>(detail.Failure).StatusCode);
            Assert.Equal(0, f.PermissionReads);
            Assert.Equal(100, detail.Rows.Count);
            Assert.True(detail.IsContinuationFailure);
            await detail.RetryAsync();
            Assert.Equal(rows.Select(r => r.GroupId), detail.Rows.Select(r => r.Row.GroupId));
            Assert.Equal(new[] { false, true, true }, queries.Select(q => q.Contains("cursor=next")));
            return;
        }
        Assert.Equal(1, f.PermissionReads);
        Assert.Empty(detail.Rows);
        Assert.True(detail.IsInitialFailure);
        Assert.Null(detail.NextCursor);
        await detail.RetryAsync();
        Assert.Equal(rows[..100].Select(r => r.GroupId), detail.Rows.Select(r => r.Row.GroupId));
        await detail.ContinueAsync();
        Assert.Equal(rows.Select(r => r.GroupId), detail.Rows.Select(r => r.Row.GroupId));
        Assert.Equal(new[] { false, true, false, true }, queries.Select(q => q.Contains("cursor=next")));
    }

    [Theory]
    [InlineData(CashFlowBreakdownKind.Income, "income", 0)]
    [InlineData(CashFlowBreakdownKind.Expense, "expense", 11)]
    [InlineData(CashFlowBreakdownKind.Net, "net", 12)]
    public async Task CashFlowCellKeepsAppliedScopeInBothModesAndReturnsWithoutARead(
        CashFlowBreakdownKind kind, string queryKind, int column)
    {
        var owner = Guid.NewGuid();
        var reads = new List<Uri>();
        using var f = new ManagementTestContext(req =>
        {
            var uri = req.RequestUri!;
            reads.Add(uri);
            if (uri.AbsolutePath.EndsWith("/people"))
                return ManagementTestContext.Json(new PeopleInfo([new(owner, "人物", null, null, Guid.NewGuid())], Guid.NewGuid()));
            if (uri.AbsolutePath.EndsWith("/breakdown"))
                return ManagementTestContext.Json(new { rows = Array.Empty<object>(), nextCursor = (string?)null });
            Assert.EndsWith("/reports/cash-flow", uri.AbsolutePath);
            var amounts = new { income = "0", expense = "0", net = (string?)null };
            return ManagementTestContext.Json(new { months = Enumerable.Repeat(amounts, 12), annual = amounts });
        }, "Viewer");
        var shared = new ReceiptSearchState(new(2026, 2, 1)) { OwnerPersonId = owner };
        using var vm = new ReportsViewModel(f.Context.LedgerId, f.Context.Api, shared)
            { Filters = new(ReportKind.CashFlow, new HashSet<Guid> { owner }, false, true) };
        await vm.LoadAsync();
        var parent = vm.Report;
        Assert.NotNull(parent);
        vm.YearText = "203";
        await vm.OpenCashFlowBreakdownAsync(kind, column);
        Assert.True(vm.Breakdown!.IsEmpty);
        var expected = $"?year=2026&ownerPersonId={owner:D}&kind={queryKind}" + (column == 12 ? "" : $"&month={column + 1}");
        Assert.Equal(expected, reads[^1].Query);
        Assert.EndsWith("/reports/cash-flow/breakdown", reads[^1].AbsolutePath);
        await vm.Breakdown.SetModeAsync(true);
        Assert.Equal(expected + "&details=true", reads[^1].Query);
        var count = reads.Count;
        vm.CloseBreakdown();
        Assert.Same(parent, vm.Report);
        Assert.Equal("203", vm.YearText);
        Assert.Equal(count, reads.Count);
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
