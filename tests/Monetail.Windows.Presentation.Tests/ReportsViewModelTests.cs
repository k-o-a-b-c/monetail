using System.Net;
using Monetail.Windows.Client.Receipts;
using Monetail.Windows.Client.Transport;
using Monetail.Windows.Presentation.Reports;
using Xunit;

namespace Monetail.Windows.Presentation.Tests;

public sealed class ReportsViewModelTests
{
    private static PersonInfo Person(DateOnly? from = null, DateOnly? to = null) =>
        new(Guid.NewGuid(), "人物", from, to, Guid.NewGuid());
    private static HttpResponseMessage People(params PersonInfo[] people) =>
        ManagementTestContext.Json(new PeopleInfo(people, Guid.NewGuid()));
    private static HttpResponseMessage Table(string amount)
    {
        var row = new { income = amount, expense = "0", net = amount };
        return ManagementTestContext.Json(new { months = Enumerable.Repeat(row, 12), annual = row });
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CategoryNamesResolveOnceAndOnlyExplicitRetryRepeatsReport(bool available)
    {
        var id = Guid.NewGuid();
        var reads = new List<string>();
        using var fixture = new ManagementTestContext(req =>
        {
            var path = req.RequestUri!.AbsolutePath;
            if (path.EndsWith("/people")) return People();
            reads.Add(path);
            if (path.EndsWith("/reports/categories"))
                return Categories(id);
            Assert.EndsWith("/categories", path);
            var category = new CategoryInfo(available ? id : Guid.NewGuid(), "食費",
                Monetail.Domain.Masters.IncomeExpenseKind.Expense, "Standard", null, null, Guid.NewGuid());
            return ManagementTestContext.Json(new CategoriesInfo([category], Guid.NewGuid()));
        }, "Viewer");
        using var vm = new ReportsViewModel(fixture.Context.LedgerId, fixture.Context.Api, new(new(2026, 1, 1)));
        await vm.LoadAsync();
        Assert.Equal(2, reads.Count);
        if (!available)
        {
            Assert.Null(vm.Table);
            Assert.NotNull(vm.Failure);
            available = true;
            await vm.LoadAsync();
            Assert.Equal(4, reads.Count);
        }
        Assert.Null(vm.Failure);
        Assert.Equal(new[] { "食費", "計" }, vm.Table!.Rows.Select(r => r.Name));
        Assert.Equal("—", vm.Table!.Rows[0].Cells[12]);
        await vm.LoadAsync();
        Assert.EndsWith("/reports/categories", reads.Last());
    }

    private static HttpResponseMessage Categories(Guid? id = null)
    {
        var months = Enumerable.Repeat("0", 12).ToArray();
        var annual = (string?)null;
        return ManagementTestContext.Json(new
        {
            categories = id.HasValue ? new[] { new { categoryId = id.Value, months, annual } } : [],
            total = new { months, annual }
        });
    }

    [Fact]
    public async Task DetailConditionsSurviveSwitchAndAuthenticationButDropExpiredSelections()
    {
        var mine = Person(to: new(2026, 1, 1));
        var other = Person();
        var queries = new List<string>();
        using var f = new ManagementTestContext(req =>
        {
            var uri = req.RequestUri!;
            if (uri.AbsolutePath.EndsWith("/people")) return People(other, mine);
            queries.Add(uri.Query);
            return uri.AbsolutePath.EndsWith("/cash-flow") ? Table("3") : Categories();
        }, "Viewer", mine.PersonId);
        var shared = new ReceiptSearchState(new(2026, 4, 1));
        using var vm = new ReportsViewModel(f.Context.LedgerId, f.Context.Api, shared);
        await vm.LoadAsync();
        Assert.Equal("計", Assert.Single(vm.Table!.Rows).Name);
        Assert.Equal("?year=2026", Assert.Single(queries));
        await vm.FilterDetailsAsync([mine.PersonId], false, true);
        Assert.Contains($"personIds={mine.PersonId:D}&onePerson=true", queries.Last());
        await vm.SelectReportAsync(ReportKind.CashFlow);
        Assert.Null(vm.Table);
        Assert.Equal("?year=2026", queries.Last());
        using var restored = new ReportsViewModel(f.Context.LedgerId, f.Context.Api, shared) { Filters = vm.Filters };
        await restored.LoadAsync();
        Assert.NotNull(restored.Report);
        await restored.SelectReportAsync(ReportKind.Categories);
        Assert.Equal(queries[1], queries.Last());
        await restored.MoveYearAsync(1);
        Assert.Equal("?year=2027", queries.Last());
        Assert.Empty(restored.Filters.People);
        Assert.False(restored.Filters.OnePerson);
        await restored.FilterDetailsAsync([], true, false);
        Assert.Equal("?year=2027&exactMatch=true", queries.Last());
        Assert.Equal(7, queries.Count);
    }

    [Fact]
    public async Task ConfirmedYearAndOwnerAreSharedWithoutApplyingDraftsOrFetchingEveryMaster()
    {
        var mine = Person(to: new(2026, 1, 1)); var later = Person(from: new(2027, 12, 31)); var other = Person();
        var queries = new List<string>(); var reads = 0;
        using var f = new ManagementTestContext(req =>
        {
            if (req.RequestUri!.AbsolutePath.EndsWith("/people")) { reads++; return People(other, mine, later); }
            Assert.EndsWith("/reports/cash-flow", req.RequestUri.AbsolutePath);
            queries.Add(req.RequestUri.Query);
            return Table("0");
        }, "Viewer", mine.PersonId);
        var shared = new ReceiptSearchState(new(2026, 11, 1)) { OwnerPersonId = mine.PersonId, AllPeriods = true, ShopText = "下書き" };
        using var vm = new ReportsViewModel(f.Context.LedgerId, f.Context.Api, shared) { Filters = new(ReportKind.CashFlow, new HashSet<Guid>(), false, false) };
        await vm.LoadAsync();
        Assert.Equal(new Guid?[] { null, mine.PersonId, other.PersonId }, vm.Owners.Select(c => c.Id));
        var first = vm.Report;
        Assert.NotNull(first);
        vm.YearText = "202";
        await vm.ApplyYearAsync();
        Assert.NotNull(vm.YearError); Assert.Same(first, vm.Report); Assert.Single(queries);
        vm.YearText = "2027";
        await vm.ApplyYearAsync();
        Assert.Null(vm.OwnerPersonId); Assert.Equal(2027, shared.Month.Year); Assert.Equal(11, shared.Month.Month);
        Assert.True(shared.AllPeriods); Assert.Equal("下書き", shared.ShopText);
        Assert.Equal(new Guid?[] { null, other.PersonId, later.PersonId }, vm.Owners.Select(c => c.Id));
        await vm.SelectOwnerAsync(later.PersonId);
        await vm.ApplyYearAsync();
        Assert.Equal(1, reads);
        Assert.Equal(new[] { $"?year=2026&ownerPersonId={mine.PersonId:D}", "?year=2027",
            $"?year=2027&ownerPersonId={later.PersonId:D}", $"?year=2027&ownerPersonId={later.PersonId:D}" }, queries);
        Assert.Equal(0L, vm.Report!.Annual.Net);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task NotFoundConfirmsMembershipOnceAndIsNeverDisplayedAsZero(bool failPeople)
    {
        using var f = new ManagementTestContext(req => !failPeople && req.RequestUri!.AbsolutePath.EndsWith("/people")
            ? People() : ManagementTestContext.IndividualFailure(HttpStatusCode.NotFound), "Viewer");
        f.ConfirmedPermissions = new(null, null);
        using var vm = new ReportsViewModel(f.Context.LedgerId, f.Context.Api, new(new(2026, 2, 3))) { Filters = new(ReportKind.CashFlow, new HashSet<Guid>(), false, false) };
        await vm.LoadAsync();
        Assert.Equal(1, f.PermissionReads);
        Assert.Equal(HttpStatusCode.NotFound, Assert.IsType<LedgerRequestException>(vm.Failure).StatusCode);
        Assert.Null(vm.Report);
        Assert.NotEmpty(vm.ErrorText);
    }

    [Fact]
    public async Task LateReplyCannotReplaceAnotherYearOrReopenDisposedReport()
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var f = new ManagementTestContext(req =>
        {
            if (req.RequestUri!.AbsolutePath.EndsWith("/people")) return People();
            if (req.RequestUri.Query == "?year=2027") return Table("2");
            return new(HttpStatusCode.OK) { Content = new DelayedBody(started, gate) };
        });
        using var model = new ReportsViewModel(f.Context.LedgerId, f.Context.Api, new(new(2026, 1, 1))) { Filters = new(ReportKind.CashFlow, new HashSet<Guid>(), false, false) };
        var old = model.LoadAsync();
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var next = model.MoveYearAsync(1);
        Assert.Equal(2027, model.AppliedYear);
        Assert.Null(model.Report);
        gate.SetResult();
        await Task.WhenAll(old, next).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(2L, model.Report!.Annual.Net);
        model.Dispose();
        Assert.Null(model.Report);
        await model.ApplyYearAsync();
        Assert.Null(model.Report);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PermissionChangeWhileReadingPreventsShowingEvenAValidTable(bool removed)
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var f = new ManagementTestContext(req => req.RequestUri!.AbsolutePath.EndsWith("/people") ? People() :
            new(HttpStatusCode.OK) { Content = new DelayedBody(started, gate) });
        var api = f.Context.Api; var ledger = f.Context.LedgerId;
        using var model = new ReportsViewModel(ledger, api, new(new(2026, 1, 1))) { Filters = new(ReportKind.CashFlow, new HashSet<Guid>(), false, false) };
        var read = model.LoadAsync();
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        if (removed)
            api.Masters.ConfirmPermissions(api.Masters.Capture(), ledger, new(null, null), default);
        else
            api.Masters.InvalidatePermissions(api.Masters.Capture(), ledger, default);
        await model.MastersChangedAsync();
        gate.SetResult();
        await read;
        Assert.Null(model.Report);
        Assert.NotNull(model.Failure);
        Assert.Equal(0, f.PermissionReads);
    }

    [Fact]
    public async Task RetryRechecksUnconfirmedMembershipThenReadsReportWithoutRegettingPeople()
    {
        var reports = 0; var peopleReads = 0;
        using var f = new ManagementTestContext(req =>
        {
            if (req.RequestUri!.AbsolutePath.EndsWith("/people")) { peopleReads++; return People(); }
            return ++reports == 1 ? ManagementTestContext.IndividualFailure(HttpStatusCode.NotFound) : Table("2");
        }, "Viewer");
        var api = f.Context.Api; var ledger = f.Context.LedgerId;
        using var model = new ReportsViewModel(ledger, api, new(new(2026, 1, 1))) { Filters = new(ReportKind.CashFlow, new HashSet<Guid>(), false, false) };
        f.FailPermissionCheck = true;
        await model.LoadAsync();
        Assert.NotNull(model.Failure);
        Assert.Null(api.LedgerPermissions(ledger));
        Assert.Null(model.Report);
        Assert.Equal(1, f.PermissionReads);
        f.FailPermissionCheck = false;
        await model.LoadAsync();
        Assert.Null(model.Failure);
        Assert.Equal(2L, model.Report!.Annual.Income);
        Assert.Equal(2, reports); Assert.Equal(1, peopleReads); Assert.Equal(2, f.PermissionReads);
        await model.LoadAsync();
        Assert.Equal(3, reports); Assert.Equal(2, f.PermissionReads);
    }

    [Fact]
    public async Task ExternalPermissionCheckHidesIdleTableAndKeepsExplicitRetryAfterRecovery()
    {
        using var f = new ManagementTestContext(req => req.RequestUri!.AbsolutePath.EndsWith("/people") ? People() : Table("0"));
        var api = f.Context.Api; var ledger = f.Context.LedgerId;
        using var model = new ReportsViewModel(ledger, api, new(new(2026, 1, 1))) { Filters = new(ReportKind.CashFlow, new HashSet<Guid>(), false, false) };
        await model.LoadAsync();
        Assert.NotNull(model.Report);
        api.Masters.InvalidatePermissions(api.Masters.Capture(), ledger, default);
        await model.MastersChangedAsync();
        Assert.Null(model.Report);
        Assert.NotEmpty(model.ErrorText);
        f.SetPermissions("Viewer", null);
        await model.MastersChangedAsync();
        Assert.Null(model.Report); Assert.NotEmpty(model.ErrorText);
        await model.LoadAsync();
        Assert.Equal(0L, model.Report!.Annual.Net);
        Assert.Empty(model.ErrorText);
        Assert.Equal(0, f.PermissionReads);
    }

    [Theory]
    [InlineData("self", "現金")]
    [InlineData("other", "（父 / 子）現金")]
    [InlineData("unmapped", "（父 / 子）現金")]
    public async Task BalanceViewUsesServerNamesAmountsAndSourcesAndRetainsModeAcrossSwitchAndRecovery(
        string mapping, string expectedName)
    {
        var owner = Person();
        Guid? myPersonId = mapping switch { "self" => owner.PersonId, "other" => Guid.NewGuid(), _ => null };
        var id = Guid.NewGuid();
        var requests = new List<Uri>();
        var fail = false;
        using var f = new ManagementTestContext(req =>
        {
            var uri = req.RequestUri!;
            requests.Add(uri);
            if (uri.AbsolutePath.EndsWith("/people")) return People(owner);
            if (uri.AbsolutePath.EndsWith("/reports/cash-flow")) return Table("2");
            Assert.EndsWith("/reports/balances", uri.AbsolutePath);
            if (fail) return new(HttpStatusCode.ServiceUnavailable);
            var valuation = uri.Query.Contains("valuation=true");
            object Cell(string? amount, string? source) => new { amount, source };
            var months = Enumerable.Repeat(Cell(null, null), 12).ToArray();
            months[0] = Cell("0", "recorded");
            months[1] = Cell("1", valuation ? "carried" : "estimated");
            var yearOverYear = Cell(null, null);
            var row = new { paymentMethodId = id, ownerPersonId = owner.PersonId, ownerName = "父 / 子", name = "現金", months, yearOverYear };
            return ManagementTestContext.Json(new { comparisonMonth = 2, paymentMethods = new[] { row },
                total = new { months, yearOverYear } });
        }, "Viewer", myPersonId);
        var shared = new ReceiptSearchState(new(2026, 2, 1)) { OwnerPersonId = owner.PersonId };
        using var vm = new ReportsViewModel(f.Context.LedgerId, f.Context.Api, shared) { Filters = ReportFilters.Initial with { Kind = ReportKind.Balances } };
        await vm.LoadAsync();
        Assert.Null(vm.Failure);
        Assert.Equal(2, vm.Table!.ComparisonMonth);
        Assert.Equal(new[] { expectedName, "計" }, vm.Table.Rows.Select(r => r.DisplayName));
        Assert.Equal("0", vm.Table.Rows[0].Cells[0]);
        Assert.Equal("1（推算）", vm.Table.Rows[0].Cells[1]);
        Assert.Equal("—", vm.Table.Rows[0].Cells[2]);
        Assert.Equal("1（推算含む）", vm.Table.Rows[1].Cells[1]);
        Assert.Equal("—", vm.Table.Rows[1].Cells[12]);
        await vm.SetValuationAsync(true);
        Assert.Equal("1（繰越）", vm.Table!.Rows[0].Cells[1]);
        Assert.Equal("1（繰越含む）", vm.Table.Rows[1].Cells[1]);
        await vm.SelectReportAsync(ReportKind.CashFlow);
        Assert.Null(vm.Table);
        Assert.NotNull(vm.Report);
        fail = true;
        await vm.SelectReportAsync(ReportKind.Balances);
        Assert.Null(vm.Table);
        Assert.Null(vm.Report);
        Assert.NotNull(vm.Failure);
        fail = false;
        using var restored = new ReportsViewModel(f.Context.LedgerId, f.Context.Api, shared) { Filters = vm.Filters };
        await restored.LoadAsync();
        Assert.True(restored.Filters.Valuation);
        Assert.NotNull(restored.Table);
        Assert.Single(requests, uri => uri.AbsolutePath.EndsWith("/people"));
        var reports = requests.Where(uri => uri.AbsolutePath.EndsWith("/reports/balances")).ToArray();
        Assert.Equal(4, reports.Length);
        Assert.Equal($"?year=2026&ownerPersonId={owner.PersonId:D}", reports[0].Query);
        Assert.All(reports.Skip(1), uri => Assert.Equal(reports[0].Query + "&valuation=true", uri.Query));
        Assert.Equal(6, requests.Count);
    }

    private sealed class DelayedBody : HttpContent
    {
        private readonly TaskCompletionSource started, gate;
        public DelayedBody(TaskCompletionSource started, TaskCompletionSource gate)
        {
            this.started = started; this.gate = gate; Headers.ContentType = new("application/json");
        }
        protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context)
        {
            started.TrySetResult(); await gate.Task;
            using var response = Table("1");
            await response.Content.CopyToAsync(stream);
        }
        protected override bool TryComputeLength(out long length) { length = 0; return false; }
    }
}
