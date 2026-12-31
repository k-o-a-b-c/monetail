using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json.Nodes;
using Monetail.Domain.Ledgers;
using Monetail.Windows.Authentication;
using Monetail.Windows.Client.Ledgers;
using Monetail.Windows.Client.Transport;
using Xunit;
using Fixture = Monetail.Windows.Client.Tests.ReceiptsClientTests.Fixture;

namespace Monetail.Windows.Client.Tests;

public sealed class BalanceListClientTests
{
    private static readonly Guid Ledger = Guid.NewGuid(), Owner = Guid.NewGuid(), Method = Guid.NewGuid(), Revision = Guid.NewGuid();
    private static readonly DateOnly Date = new(2026, 12, 31);
    private static JsonObject Row(DateOnly? date = null, Guid? method = null) => new()
    {
        ["balanceId"] = Guid.NewGuid().ToString("D"),
        ["date"] = (date ?? Date).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
        ["paymentMethodId"] = (method ?? Method).ToString("D"),
        ["balance"] = "0",
        ["valuationAmount"] = null,
        ["memo"] = null,
        ["revision"] = Revision.ToString("D")
    };
    private static HttpResponseMessage Json(object body) => new(HttpStatusCode.OK) { Content = JsonContent.Create(body) };
    private static HttpResponseMessage Page(IEnumerable<JsonObject> rows, string? cursor = null) => Json(new { balances = rows, nextCursor = cursor });
    private static HttpResponseMessage LedgerRow() => Json(new { ledgerId = Ledger, name = "家計簿", role = "Viewer", myPersonId = Owner, revision = Revision });

    [Fact]
    public async Task SendsOnlyBalanceConditionsAndRoundTripsNullableInt64WithoutPrecisionLoss()
    {
        const string cursor = "続/+?&=";
        var first = Row();
        first["balance"] = "-9223372036854775808";
        first["valuationAmount"] = "9223372036854775807";
        first["memo"] = "𠮷";
        first["future"] = new JsonObject { ["items"] = new JsonArray("文字") };
        var last = Row(Date.AddDays(-1));
        last["balance"] = null;
        last["valuationAmount"] = "0";
        using var f = new Fixture(request =>
        {
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Null(request.Content);
            Assert.Equal($"/ledgers/{Ledger:D}/balances", request.RequestUri!.AbsolutePath);
            Assert.Equal($"?month=all&ownerPersonId={Owner:D}&paymentMethodId={Method:D}&cursor={Uri.EscapeDataString(cursor)}", request.RequestUri.Query);
            Assert.Equal("old", request.Headers.Authorization?.Parameter);
            Assert.Equal(new[] { "zstd", "identity" }, request.Headers.AcceptEncoding.Select(value => value.Value));
            return Page([first, last], "別の不透明な続き");
        });
        var result = await f.Api.ListBalancesAsync(Ledger, new("all", Owner, Method, cursor));
        Assert.Equal("別の不透明な続き", result.NextCursor);
        Assert.Collection(result.Balances,
            row =>
            {
                Assert.Equal(long.MinValue, row.Balance);
                Assert.Equal(long.MaxValue, row.ValuationAmount);
                Assert.Equal("𠮷", row.Memo);
                Assert.Equal(Date, row.Date);
                Assert.Equal(Revision, row.Revision);
            },
            row =>
            {
                Assert.Null(row.Balance);
                Assert.Equal(0L, row.ValuationAmount);
                Assert.Null(row.Memo);
            });
        Assert.Single(f.Requests);
    }

    [Theory]
    [InlineData(false, 0)]
    [InlineData(false, 240)]
    [InlineData(true, 100)]
    [InlineData(true, 240)]
    public async Task MonthHasNoRowCapAndAllDoesNotSplitFinalDate(bool all, int count)
    {
        var rows = Enumerable.Range(0, count).Select(i => Row(all ? Date.AddDays(-Math.Min(i, 99)) : Date, Guid.NewGuid()));
        using var f = new Fixture(request =>
        {
            Assert.Equal(all ? "?month=all" : "?month=2026-12", request.RequestUri!.Query);
            return Page(rows, all ? "more" : null);
        });
        var result = await f.Api.ListBalancesAsync(Ledger, new(all ? "all" : "2026-12"));
        Assert.Equal(count, result.Balances.Length);
        Assert.Single(f.Requests);
    }

    [Theory]
    [InlineData("101days")]
    [InlineData("order")]
    [InlineData("otherMonth")]
    [InlineData("monthCursor")]
    [InlineData("duplicateId")]
    [InlineData("otherMethod")]
    public async Task RejectsInconsistentPageWithoutPartialResults(string defect)
    {
        var row = Row();
        using var f = new Fixture(_ => defect switch
        {
            "101days" => Page(Enumerable.Range(0, 101).Select(i => Row(Date.AddDays(-i)))),
            "order" => Page([Row(Date.AddDays(-1)), row]),
            "otherMonth" => Page([Row(Date.AddMonths(-1))]),
            "monthCursor" => Page([row], "more"),
            "duplicateId" => Page([row, row]),
            _ => Page([row])
        });
        var month = defect is "otherMonth" or "monthCursor" ? "2026-12" : "all";
        await Assert.ThrowsAsync<ApiConnectionException>(() => f.Api.ListBalancesAsync(Ledger,
            new(month, PaymentMethodId: defect == "otherMethod" ? Guid.NewGuid() : null)));
    }

    [Theory]
    [InlineData("balanceId")]
    [InlineData("date")]
    [InlineData("paymentMethodId")]
    [InlineData("balance")]
    [InlineData("valuationAmount")]
    [InlineData("memo")]
    [InlineData("revision")]
    public async Task RequiresEveryRowKeyEvenForNullableValues(string key)
    {
        var row = Row();
        row.Remove(key);
        using var f = new Fixture(_ => Page([row]));
        await Assert.ThrowsAsync<ApiConnectionException>(() => f.Api.ListBalancesAsync(Ledger, new("all")));
    }

    [Theory]
    [InlineData("balance", "123")]
    [InlineData("balance", "\"9223372036854775808\"")]
    [InlineData("balance", "\"0\\u0000\"")]
    [InlineData("valuationAmount", "\"1.5\"")]
    [InlineData("valuationAmount", "\"1e5\"")]
    [InlineData("balance", "null")]
    [InlineData("balanceId", "\"00000000-0000-0000-0000-000000000000\"")]
    [InlineData("date", "\"2026-02-29\"")]
    [InlineData("memo", "[]")]
    [InlineData("revision", "null")]
    public async Task RejectsInvalidKnownFields(string key, string value)
    {
        var row = Row();
        row[key] = JsonNode.Parse(value);
        using var f = new Fixture(_ => Page([row]));
        await Assert.ThrowsAsync<ApiConnectionException>(() => f.Api.ListBalancesAsync(Ledger, new("all")));
    }

    [Theory]
    [InlineData("""{"balances":[]}""")]
    [InlineData("""{"nextCursor":null}""")]
    [InlineData("""{"balances":null,"nextCursor":null}""")]
    [InlineData("""{"balances":[null],"nextCursor":null}""")]
    [InlineData("""{"balances":[],"nextCursor":null,"unknown":{"k":1,"k":2}}""")]
    [InlineData("""{"balances":[],"nextCursor":null,"unknown":["\uD800"]}""")]
    public async Task RejectsMalformedEnvelopesAndExtensions(string json)
    {
        using var f = new Fixture(_ => new(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") });
        await Assert.ThrowsAsync<ApiConnectionException>(() => f.Api.ListBalancesAsync(Ledger, new("all")));
    }

    [Fact]
    public async Task AcceptsInvalidCursorOnlyAfterSendingOne()
    {
        using var f = new Fixture(_ => CursorProblemResponse.Create());
        var error = await Assert.ThrowsAsync<BalanceRequestException>(() => f.Api.ListBalancesAsync(Ledger, new("all", Cursor: "x")));
        Assert.Equal("invalid_cursor", error.Code);
        Assert.Equal(HttpStatusCode.BadRequest, error.StatusCode);
        await Assert.ThrowsAsync<ApiConnectionException>(() => f.Api.ListBalancesAsync(Ledger, new("all")));
        Assert.Equal(2, f.Requests.Count);
    }

    [Theory]
    [InlineData(403)]
    [InlineData(429)]
    public async Task SupportsHtmlBoundaryDenialsButRejectsMalformedJsonAtTheSameStatus(int status)
    {
        var media = "text/html";
        using var f = new Fixture(_ => new((HttpStatusCode)status)
        {
            Content = new StringContent("<html>拒否</html>", Encoding.UTF8, media)
        });
        var refusal = await Assert.ThrowsAsync<BalanceRequestException>(() => f.Api.ListBalancesAsync(Ledger, new("all")));
        Assert.Equal((HttpStatusCode)status, refusal.StatusCode);
        media = "application/json";
        await Assert.ThrowsAsync<ApiConnectionException>(() => f.Api.ListBalancesAsync(Ledger, new("all")));
    }

    [Fact]
    public async Task KeepsNetworkFailureCauseAndDoesNotRetryWithoutUserAction()
    {
        using var f = new Fixture(_ => throw new HttpRequestException("synthetic interruption"));
        var error = await Assert.ThrowsAsync<ApiConnectionException>(() => f.Api.ListBalancesAsync(Ledger, new("all")));
        Assert.IsType<HttpRequestException>(error.InnerException);
        Assert.Single(f.Requests);
    }

    [Fact]
    public async Task VerifiesMembershipAfterFormal404ButNotAfterMalformed404()
    {
        var malformed = true;
        using var f = new Fixture(request => request.RequestUri!.AbsolutePath.EndsWith("/balances", StringComparison.Ordinal)
            ? malformed ? LedgerClientTests.InvalidNotFound("wrongStatus") : LedgerClientTests.IndividualFailure(HttpStatusCode.NotFound)
            : LedgerRow());
        await f.Api.OpenLedgerAsync(Ledger);
        await Assert.ThrowsAsync<ApiConnectionException>(() => f.Api.ListBalancesAsync(Ledger, new("all")));
        Assert.Equal(2, f.Requests.Count);
        Assert.Equal(LedgerRole.Viewer, f.Api.LedgerPermissions(Ledger)?.CurrentRole);
        malformed = false;
        var failure = await Assert.ThrowsAsync<BalanceRequestException>(() => f.Api.ListBalancesAsync(Ledger, new("all")));
        Assert.Equal(HttpStatusCode.NotFound, failure.StatusCode);
        Assert.Equal(4, f.Requests.Count);
        Assert.EndsWith($"/ledgers/{Ledger:D}", f.Requests[^1].Uri);
        Assert.Equal(LedgerRole.Viewer, f.Api.LedgerPermissions(Ledger)?.CurrentRole);
    }

    [Fact]
    public async Task AppliesSearchResultSizeFailureAndRefusesUnexpectedSuccessMedia()
    {
        using var big = new Fixture(_ =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([1]) };
            response.Content.Headers.ContentType = new("application/json");
            response.Content.Headers.ContentLength = 16 * 1024 * 1024 + 1;
            return response;
        });
        var error = await Assert.ThrowsAsync<ApiConnectionException>(() => big.Api.ListBalancesAsync(Ledger, new("all")));
        Assert.Equal(ResponseSizeFailure.SearchResult, error.SizeFailure);
        using var media = new Fixture(_ => new(HttpStatusCode.OK) { Content = new StringContent("""{"balances":[],"nextCursor":null}""") });
        await Assert.ThrowsAsync<ApiConnectionException>(() => media.Api.ListBalancesAsync(Ledger, new("all")));
    }
}
