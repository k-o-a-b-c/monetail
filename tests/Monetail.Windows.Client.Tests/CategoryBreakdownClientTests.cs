using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Monetail.Windows.Authentication;
using Monetail.Windows.Client.Transport;
using Xunit;
using Fixture = Monetail.Windows.Client.Tests.ReceiptsClientTests.Fixture;

namespace Monetail.Windows.Client.Tests;

public sealed class CategoryBreakdownClientTests
{
    private static readonly Guid Ledger = Guid.NewGuid(), Owner = Guid.NewGuid(), Category = Guid.NewGuid(), Person = Guid.NewGuid();

    private static JsonObject Row(bool details = false) => new()
    {
        ["receiptId"] = Guid.NewGuid().ToString("D"),
        ["groupId"] = Guid.NewGuid().ToString("D"),
        ["categoryId"] = Category.ToString("D"),
        ["transactionAt"] = "2026-12-31T23:58:09",
        ["shopName"] = "店名",
        ["shopLocation"] = null,
        ["paymentMethodId"] = Guid.NewGuid().ToString("D"),
        ["ownerPersonId"] = Owner.ToString("D"),
        ["ownerName"] = "花子",
        ["paymentMethodName"] = "現金",
        ["receiptMemo"] = "レシートメモ",
        ["categoryName"] = "科目",
        ["groupMemo"] = "科目メモ",
        ["isProvisional"] = true,
        ["referenceAmount"] = "-9223372036854775808",
        ["detailId"] = details ? Guid.NewGuid().ToString("D") : null,
        ["name"] = details ? "品名" : null,
        ["quantity"] = details ? (int?)2 : null,
        ["detailMemo"] = details ? "明細メモ" : null,
        ["future"] = new JsonObject { ["extra"] = true }
    };

    private static HttpResponseMessage Page(IEnumerable<JsonObject> rows, string? cursor = null) =>
        new(HttpStatusCode.OK) { Content = JsonContent.Create(new { rows, nextCursor = cursor, extra = true }) };

    private static Task<CategoryBreakdownInfo> Read(Fixture f, bool details = false, string? cursor = null,
        CancellationToken token = default) =>
        f.Api.GetCategoryBreakdownAsync(Ledger, 2026, Owner, new HashSet<Guid> { Person },
            false, true, 12, Category, details, cursor, token);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GetsOnlyOneRequestedPageAndValidatesTheSelectedRowShape(bool details)
    {
        const string cursor = "続/+?&=";
        var data = Enumerable.Range(0, 100).Select(_ => Row(details)).ToArray();
        // 同じ取引・科目の購入明細は別々の行。
        if (details)
        {
            data[1]["receiptId"] = data[0]["receiptId"]!.DeepClone();
            data[1]["groupId"] = data[0]["groupId"]!.DeepClone();
        }
        data[1]["referenceAmount"] = null;
        data[2]["referenceAmount"] = "0";
        using var f = new Fixture(r =>
        {
            Assert.Equal(HttpMethod.Get, r.Method);
            Assert.Null(r.Content);
            Assert.Equal("old", r.Headers.Authorization?.Parameter);
            Assert.Equal($"/ledgers/{Ledger:D}/reports/categories/breakdown?year=2026&ownerPersonId={Owner:D}" +
                $"&personIds={Person:D}&onePerson=true&month=12&categoryId={Category:D}" +
                (details ? "&details=true" : "") + "&cursor=" + Uri.EscapeDataString(cursor), r.RequestUri!.PathAndQuery);
            return Page(data, "次ページ");
        });
        var page = await Read(f, details, cursor);
        Assert.Equal(100, page.Rows.Length);
        Assert.Equal("次ページ", page.NextCursor);
        Assert.True(page.Rows[0].IsProvisional);
        Assert.Equal(long.MinValue, page.Rows[0].ReferenceAmount);
        Assert.Null(page.Rows[1].ReferenceAmount);
        Assert.Equal(0L, page.Rows[2].ReferenceAmount);
        Assert.Equal("レシートメモ", page.Rows[0].ReceiptMemo);
        Assert.Equal("科目メモ", page.Rows[0].GroupMemo);
        Assert.Equal(details ? "明細メモ" : null, page.Rows[0].DetailMemo);
        Assert.Equal(details ? 2 : (int?)null, page.Rows[0].Quantity);
        Assert.Single(f.Requests);
    }

    [Theory]
    [InlineData(CashFlowBreakdownKind.Income, "income", false)]
    [InlineData(CashFlowBreakdownKind.Expense, "expense", true)]
    [InlineData(CashFlowBreakdownKind.Net, "net", true)]
    public async Task CashFlowCellUsesItsOwnScopeAndTheSharedPageContract(
        CashFlowBreakdownKind kind, string queryKind, bool details)
    {
        var row = Row(details);
        using var f = new Fixture(r =>
        {
            Assert.Equal(HttpMethod.Get, r.Method);
            Assert.Equal($"/ledgers/{Ledger:D}/reports/cash-flow/breakdown?year=2026&ownerPersonId={Owner:D}&kind={queryKind}" +
                (details ? "&month=12&details=true&cursor=%2B%2F" : ""), r.RequestUri!.PathAndQuery);
            return Page([row]);
        });
        var result = await f.Api.GetCashFlowBreakdownAsync(Ledger, 2026, Owner, kind, details ? 12 : null, details, details ? "+/" : null);
        Assert.Equal(long.MinValue, Assert.Single(result.Rows).ReferenceAmount);
        row["ownerPersonId"] = Guid.NewGuid().ToString("D");
        await Assert.ThrowsAsync<ApiConnectionException>(() =>
            f.Api.GetCashFlowBreakdownAsync(Ledger, 2026, Owner, kind, details ? 12 : null, details, details ? "+/" : null));
    }

    [Fact]
    public async Task AllCategoriesAnnualAndZeroPersonExactMatchHaveNoRowIdOrMonth()
    {
        using var f = new Fixture(r =>
        {
            Assert.Equal($"/ledgers/{Ledger:D}/reports/categories/breakdown?year=0001&exactMatch=true", r.RequestUri!.PathAndQuery);
            return Page([]);
        });
        var page = await f.Api.GetCategoryBreakdownAsync(Ledger, 1, null, new HashSet<Guid>(), true, false, null, null, false, null);
        Assert.Empty(page.Rows);
        Assert.Null(page.NextCursor);
    }

    [Fact]
    public async Task InvalidSelectionCannotSendARequestForOtherRows()
    {
        using var f = new Fixture(_ => throw new InvalidOperationException());
        Task<CategoryBreakdownInfo> Get(int? month, Guid? category, bool share) =>
            f.Api.GetCategoryBreakdownAsync(Ledger, 2026, null, new HashSet<Guid>(), false, share, month, category, false, null);
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => Get(0, Category, false));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => Get(13, null, false));
        await Assert.ThrowsAsync<ArgumentException>(() => Get(12, Guid.Empty, false));
        await Assert.ThrowsAsync<ArgumentException>(() => Get(null, null, true));
        Assert.Empty(f.Requests);
    }

    [Theory]
    [InlineData(false, "detailId", "\"ae2bd47d-4007-45ec-a1d2-52de7dc65cce\"")]
    [InlineData(false, "detailMemo", "\"別の階層\"")]
    [InlineData(true, "detailId", "null")]
    [InlineData(true, "quantity", "0")]
    [InlineData(true, "name", "null")]
    [InlineData(true, "detailMemo", null)]
    [InlineData(false, "receiptMemo", null)]
    [InlineData(false, "groupMemo", null)]
    [InlineData(false, "referenceAmount", "12")]
    [InlineData(false, "referenceAmount", "\"9223372036854775808\"")]
    [InlineData(false, "transactionAt", "\"2026-11-30T00:00:00\"")]
    [InlineData(false, "transactionAt", "\"2025-12-31T23:58:09\"")]
    [InlineData(false, "receiptId", "\"00000000-0000-0000-0000-000000000000\"")]
    [InlineData(false, "categoryId", "\"ae2bd47d-4007-45ec-a1d2-52de7dc65cce\"")]
    [InlineData(false, "ownerPersonId", "\"ae2bd47d-4007-45ec-a1d2-52de7dc65cce\"")]
    public async Task InvalidAmountModeFilterOrMissingKeyRejectsEntirePage(bool details, string field, string? value)
    {
        var invalid = Row(details);
        if (value is null)
            invalid.Remove(field);
        else
            invalid[field] = JsonNode.Parse(value);
        using var f = new Fixture(_ => Page([Row(details), invalid]));
        await Assert.ThrowsAsync<ApiConnectionException>(() => Read(f, details));
    }

    [Theory]
    [InlineData(101, null, false)]
    [InlineData(1, "続き", false)]
    [InlineData(100, "", false)]
    [InlineData(100, "送信済み", false)]
    [InlineData(2, null, true)]
    public async Task RejectsBrokenPageAndNoProgressCursor(int count, string? next, bool duplicate)
    {
        var rows = Enumerable.Range(0, count).Select(_ => Row()).ToArray();
        if (duplicate)
            rows[1]["groupId"] = rows[0]["groupId"]!.DeepClone();
        using var f = new Fixture(_ => Page(rows, next));
        await Assert.ThrowsAsync<ApiConnectionException>(() => Read(f, cursor: "送信済み"));
    }

    [Fact]
    public async Task FormalCursorFailureIsOnlyAcceptedOnContinuation()
    {
        using var f = new Fixture(_ => CursorProblemResponse.Create());
        var failure = await Assert.ThrowsAsync<ReportRequestException>(() => Read(f, cursor: "続き"));
        Assert.Equal("invalid_cursor", failure.Code);
        await Assert.ThrowsAsync<ApiConnectionException>(() => Read(f));
    }

    [Fact]
    public async Task RejectsMalformed404WithoutLosingMembershipAndChecksMembershipForFormal404()
    {
        var malformed = true;
        using var f = new Fixture(r => r.RequestUri!.AbsolutePath.EndsWith("/breakdown", StringComparison.Ordinal)
            ? malformed ? LedgerClientTests.InvalidNotFound("wrongStatus") : LedgerClientTests.IndividualFailure(HttpStatusCode.NotFound)
            : new(HttpStatusCode.OK) { Content = JsonContent.Create(new
                { ledgerId = Ledger, name = "家計簿", role = "Viewer", myPersonId = Owner, revision = Guid.NewGuid() }) });
        await f.Api.OpenLedgerAsync(Ledger);
        await Assert.ThrowsAsync<ApiConnectionException>(() => Read(f));
        Assert.Equal(2, f.Requests.Count);
        malformed = false;
        var failure = await Assert.ThrowsAsync<ReportRequestException>(() => Read(f));
        Assert.Equal(HttpStatusCode.NotFound, failure.StatusCode);
        Assert.Equal(4, f.Requests.Count);
        Assert.EndsWith($"/ledgers/{Ledger:D}", f.Requests[^1].Uri);
    }

    [Fact]
    public async Task CallerCancellationDuringReadNeverReturnsLatePageOrStartsAnotherGet()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var f = new Fixture(async (_, ct) =>
        {
            started.SetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, ct);
            return Page([]);
        });
        using var cts = new CancellationTokenSource();
        var read = Read(f, token: cts.Token);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await cts.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => read);
        Assert.Single(f.Requests);
    }
}
