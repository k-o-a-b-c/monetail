using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Monetail.Domain.Balances;
using Monetail.Windows.Authentication;
using Monetail.Windows.Client.Ledgers;
using Monetail.Windows.Client.Transport;
using Xunit;
using Fixture = Monetail.Windows.Client.Tests.ReceiptsClientTests.Fixture;

namespace Monetail.Windows.Client.Tests;

public sealed class BalanceEditorTransportTests
{
    private static readonly Guid Ledger = Guid.NewGuid(), Method = Guid.NewGuid(), Existing = Guid.NewGuid(), Revision = Guid.NewGuid();
    private static readonly DateOnly Day = new(2026, 12, 31);
    private static BalanceWriteRow Add(long? balance = 0) => new(null, Day, Method, balance, null, "  店\n名　", null);
    private static BalanceWriteRow Update() => new(Existing, Day, Guid.NewGuid(), null, long.MinValue, null, Revision);
    private static object Row(Guid id, Guid payment, DateOnly date) => new { balanceId = id, date, paymentMethodId = payment, balance = "0", valuationAmount = (string?)null, memo = (string?)null, revision = Revision };
    private static HttpResponseMessage Json(object body) => new(HttpStatusCode.OK) { Content = JsonContent.Create(body) };

    // 日付は推算対象日からの相対日。旧日付nullは未登録を表す。
    [Theory]
    [InlineData(null, null, -1, 0L, true)]
    [InlineData(null, null, 0, 0L, false)]
    [InlineData(null, null, 1, 0L, false)]
    [InlineData(-1, 0L, -1, -1L, true)]
    [InlineData(0, 5L, 0, 6L, false)]
    [InlineData(-1, 0L, -1, null, true)]
    [InlineData(1, 0L, 1, null, false)]
    [InlineData(-2, null, -2, 0L, true)]
    [InlineData(-2, 0L, -1, 0L, true)]
    [InlineData(-1, 0L, 1, 0L, true)]
    [InlineData(1, 0L, -1, 0L, true)]
    [InlineData(1, 0L, 0, 0L, false)]
    [InlineData(-1, 7L, -1, 7L, false)]
    [InlineData(-2, null, -1, null, false)]
    public void EstimateInvalidationUsesOnlySubmittedBalancesBeforeTarget(
        int? oldOffset, long? oldAmount, int newOffset, long? newAmount, bool invalidates)
    {
        BalanceInfo[] original = oldOffset is int offset
            ? [new(Existing, Day.AddDays(offset), Method, oldAmount, 5, "元のメモ", Revision)]
            : [];
        BalanceWriteRow[] changes = [new(oldOffset.HasValue ? Existing : null, Day.AddDays(newOffset), Method,
            newAmount, newAmount.HasValue ? 9 : null, newAmount.HasValue ? "変更後" : null, oldOffset.HasValue ? Revision : null)];
        var request = BalanceWriteRequest.Create(Ledger, changes);
        // 送信後に別の入力を始めても、失効させるのは成功した固定要求が変更した支払方法だけ。
        changes[0] = Add(100) with { Date = Day.AddDays(-5), PaymentMethodId = Guid.NewGuid() };

        Assert.Equal(invalidates ? new[] { Method } : Array.Empty<Guid>(), request.ChangedEstimateMethods(original, Day));
    }

    [Theory]
    [InlineData(1L, "新メモ")]
    [InlineData(2L, "元のメモ")]
    public void MetadataOnlyPatchDoesNotInvalidateEstimate(long valuation, string memo)
    {
        BalanceInfo[] original = [new(Existing, Day.AddDays(-1), Method, 0, 1, "元のメモ", Revision)];
        var request = BalanceWriteRequest.Create(Ledger,
            [new(Existing, Day.AddDays(-1), Method, 0, valuation, memo, Revision)]);
        Assert.Empty(request.ChangedEstimateMethods(original, Day));
    }

    [Theory]
    [InlineData("ok")] [InlineData("empty")] [InlineData("date")] [InlineData("cursor")]
    [InlineData("repeatedMethod")] [InlineData("repeatedId")]
    public async Task DateQueryReadsAllMethodsWithoutReusingListFilters(string sample)
    {
        var rows = new List<object>();
        if (sample != "empty")
        {
            rows.Add(Row(Existing, Method, Day));
            rows.Add(Row(sample == "repeatedId" ? Existing : Guid.NewGuid(), sample == "repeatedMethod" ? Method : Guid.NewGuid(), sample == "date" ? Day.AddDays(-1) : Day));
        }
        using var f = new Fixture(req =>
        {
            Assert.Equal(HttpMethod.Get, req.Method);
            Assert.Equal($"/ledgers/{Ledger:D}/balances?date=2026-12-31", req.RequestUri!.PathAndQuery);
            Assert.Null(req.Content);
            return Json(new { balances = rows, nextCursor = sample == "cursor" ? "next" : null });
        });
        if (sample is "ok" or "empty")
            Assert.Equal(rows.Count, (await f.Api.GetBalancesByDateAsync(Ledger, Day)).Length);
        else await Assert.ThrowsAsync<ApiConnectionException>(() => f.Api.GetBalancesByDateAsync(Ledger, Day));
        Assert.Single(f.Requests);
    }

    [Theory]
    [InlineData("calculated", "0", true)] [InlineData("calculated", "-9223372036854775808", true)]
    [InlineData("no_data", null, true)] [InlineData("overflow", null, true)]
    [InlineData("calculated", null, false)] [InlineData("no_data", "0", false)]
    [InlineData("overflow", "123", false)] [InlineData("unknown", null, false)]
    [InlineData("calculated", "9223372036854775808", false)]
    public async Task EstimationPreservesZeroMissingAndOverflow(string status, string? amount, bool valid)
    {
        using var f = new Fixture(req =>
        {
            Assert.Equal(HttpMethod.Get, req.Method);
            Assert.Equal($"/ledgers/{Ledger:D}/balances/estimates?date=2026-12-31", req.RequestUri!.PathAndQuery);
            return Json(new { date = Day, estimates = new[] { new { paymentMethodId = Method, status, amount, extension = "未来" } } });
        });
        if (!valid) await Assert.ThrowsAsync<ApiConnectionException>(() => f.Api.GetBalanceEstimatesAsync(Ledger, Day));
        else
        {
            var row = Assert.Single(await f.Api.GetBalanceEstimatesAsync(Ledger, Day));
            Assert.Equal(Method, row.PaymentMethodId);
            Assert.Equal(status switch { "no_data" => BalanceEstimateStatus.NoData, "overflow" => BalanceEstimateStatus.Overflow, _ => BalanceEstimateStatus.Calculated }, row.Status);
            Assert.Equal(amount, row.Amount?.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }
    }

    [Theory]
    [InlineData(true)] [InlineData(false)]
    public async Task EstimateRejectsStaleDateOrDuplicateMethod(bool stale)
    {
        var row = new { paymentMethodId = Method, status = "no_data", amount = (string?)null };
        using var f = new Fixture(req => Json(new { date = stale ? Day.AddDays(1) : Day, estimates = stale ? new[] { row } : [row, row] }));
        await Assert.ThrowsAsync<ApiConnectionException>(() => f.Api.GetBalanceEstimatesAsync(Ledger, Day));
    }

    [Fact]
    public async Task UncertainPatchRetriesOnlyOnRequestWithOriginalNormalizedBytesOrderAndKey()
    {
        var source = new[] { Add(), Update(), new BalanceWriteRow(Guid.NewGuid(), Day, Guid.NewGuid(), null, null, null, Guid.NewGuid()) };
        var fixedRequest = BalanceWriteRequest.Create(Ledger, source);
        var bodies = new List<byte[]>();
        using var f = new Fixture(async (req, ct) =>
        {
            Assert.Equal(HttpMethod.Patch, req.Method);
            Assert.Equal($"/ledgers/{Ledger:D}/balances", req.RequestUri!.PathAndQuery);
            Assert.Equal($"\"{fixedRequest.RequestId:D}\"", Assert.Single(req.Headers.GetValues("Idempotency-Key")));
            Assert.Equal("application/json", req.Content!.Headers.ContentType!.MediaType);
            bodies.Add(await req.Content.ReadAsByteArrayAsync(ct));
            if (bodies.Count == 1) throw new HttpRequestException("送信後に切断");
            return new(HttpStatusCode.NoContent);
        });
        var error = await Assert.ThrowsAsync<BalanceWriteUncertainException>(() => f.Api.WriteBalancesAsync(fixedRequest));
        Assert.Equal(BalanceWriteFailureKind.Connection, error.Kind);
        Assert.Single(bodies);
        Array.Reverse(source);
        source[0] = Add(999);
        await f.Api.WriteBalancesAsync(fixedRequest);
        Assert.Equal(bodies[0], bodies[1]);
        Assert.Equal(bodies[0].Length, fixedRequest.BodyByteCount);
        using var json = JsonDocument.Parse(bodies[0]);
        var rows = json.RootElement.GetProperty("balances");
        Assert.Equal(3, rows.GetArrayLength());
        Assert.Equal(7, rows[0].EnumerateObject().Count());
        Assert.Equal(JsonValueKind.Null, rows[0].GetProperty("balanceId").ValueKind);
        Assert.Equal(JsonValueKind.Null, rows[0].GetProperty("revision").ValueKind);
        Assert.Equal("0", rows[0].GetProperty("balance").GetString());
        Assert.Equal("店名", rows[0].GetProperty("memo").GetString());
        Assert.Equal(Existing, rows[1].GetProperty("balanceId").GetGuid());
        Assert.Equal("-9223372036854775808", rows[1].GetProperty("valuationAmount").GetString());
        Assert.Equal(Revision, rows[1].GetProperty("revision").GetGuid());
        Assert.Equal(JsonValueKind.Null, rows[2].GetProperty("balance").ValueKind);
        Assert.Equal(JsonValueKind.Null, rows[2].GetProperty("valuationAmount").ValueKind);
    }

    [Theory]
    [InlineData(409, "revision_conflict", "balances[1].revision", true)]
    [InlineData(409, "duplicate_balance", "balances[0]", true)]
    [InlineData(409, "duplicate_balance", "balances[1]", true)]
    [InlineData(409, "duplicate_balance", "balances[2]", false)]
    [InlineData(409, "revision_conflict", "balances[0].revision", false)]
    [InlineData(409, "revision_conflict", null, false)]
    [InlineData(409, "duplicate_balance", "balances[01]", false)]
    [InlineData(409, "duplicate_balance", "balances[3]", false)]
    [InlineData(429, "duplicate_balance", "balances[0]", false)]
    [InlineData(429, "request_conflict", null, false)]
    [InlineData(422, "request_conflict", null, true)]
    [InlineData(503, "store_unavailable", null, true)]
    public async Task ConflictReferencesTheActualFixedRequest(int status, string code, string? field, bool definite)
    {
        var request = BalanceWriteRequest.Create(Ledger, [Add(), Update(), new(Guid.NewGuid(), Day, Guid.NewGuid(), null, null, null, Guid.NewGuid())]);
        using var f = new Fixture(_ =>
        {
            var problem = new Dictionary<string, object?>
            {
                ["type"] = $"https://github.com/k-o-a-b-c/monetail/blob/main/docs/specs/api/common/errors.md#{code}",
                ["title"] = "対象", ["detail"] = "説明", ["status"] = status
            };
            if (field is not null) problem["field"] = field;
            return new((HttpStatusCode)status) { Content = JsonContent.Create(problem, mediaType: new("application/problem+json")) };
        });
        if (definite)
        {
            var error = await Assert.ThrowsAsync<BalanceRequestException>(() => f.Api.WriteBalancesAsync(request));
            Assert.Equal((HttpStatusCode)status, error.StatusCode);
            Assert.Equal(code, error.Code);
            Assert.Equal(field, error.Field);
        }
        else
            Assert.Equal(BalanceWriteFailureKind.InvalidResponse, (await Assert.ThrowsAsync<BalanceWriteUncertainException>(() => f.Api.WriteBalancesAsync(request))).Kind);
        Assert.Single(f.Requests);
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.NotFound)]
    public async Task WriteDenialConfirmsLedgerOnceWithoutRepeatingPatch(HttpStatusCode status)
    {
        HttpStatusCode? observed = null;
        var reads = 0;
        using var f = new Fixture(req =>
        {
            if (req.Method == HttpMethod.Patch)
                return status == HttpStatusCode.Forbidden ? ForbiddenProblemResponse.Create() : LedgerClientTests.IndividualFailure(status);
            if (++reads == 2) Assert.Equal(status, observed);
            return Json(new { ledgerId = Ledger, name = "家計簿", role = reads == 1 ? "Admin" : "Viewer", myPersonId = (Guid?)null, revision = Revision });
        });
        await f.Api.OpenLedgerAsync(Ledger);
        var request = BalanceWriteRequest.Create(Ledger, [Update()]);
        var denial = await Assert.ThrowsAsync<BalanceRequestException>(() => f.Api.WriteBalancesAsync(request, onDenial: value => observed = value));
        Assert.Equal(status, denial.StatusCode);
        Assert.Equal(2, reads);
        Assert.Equal(3, f.Requests.Count);
        Assert.Equal(Monetail.Domain.Ledgers.LedgerRole.Viewer, f.Api.LedgerPermissions(Ledger)?.CurrentRole);
    }

    [Theory]
    [InlineData("balances[0].valuationAmount")]
    [InlineData("balances[0].paymentMethodId")]
    public async Task ReturnsInvalidInputFieldForMasterReevaluation(string field)
    {
        using var f = new Fixture(_ => new(HttpStatusCode.BadRequest)
        {
            Content = JsonContent.Create(new { type = "https://github.com/k-o-a-b-c/monetail/blob/main/docs/specs/api/common/errors.md#invalid_input",
                status = 400, title = "入力", detail = "不整合", errors = new Dictionary<string, string[]> { [field] = ["不整合"] } }, mediaType: new("application/problem+json"))
        });
        var error = await Assert.ThrowsAsync<BalanceRequestException>(() => f.Api.WriteBalancesAsync(BalanceWriteRequest.Create(Ledger, [Update()])));
        Assert.Equal("invalid_input", error.Code);
        Assert.Equal(field, error.Field);
        Assert.Single(f.Requests);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DateAndEstimateCannotBeNarrowedAfterFixedResponseLimit(bool estimates)
    {
        using var f = new Fixture(_ =>
        {
            var content = new ByteArrayContent([]);
            content.Headers.ContentType = new("application/json");
            content.Headers.ContentLength = 16 * 1024 * 1024 + 1;
            return new(HttpStatusCode.OK) { Content = content };
        });
        var error = await Assert.ThrowsAsync<ApiConnectionException>(() =>
            estimates ? (Task)f.Api.GetBalanceEstimatesAsync(Ledger, Day) : f.Api.GetBalancesByDateAsync(Ledger, Day));
        Assert.Equal(ResponseSizeFailure.FixedResponse, error.SizeFailure);
        Assert.Single(f.Requests);
    }

    [Fact]
    public async Task OversizedPatchNeverSendsAndUnexpectedSuccessIsNotAdopted()
    {
        var big = BalanceWriteRequest.Create(Ledger, Enumerable.Repeat(Add() with { Memo = new string('界', 100) }, 300).ToArray());
        using var f = new Fixture(_ => new(HttpStatusCode.NoContent) { Content = new ByteArrayContent([1]) });
        Assert.True(big.BodyByteCount > BusinessWriteSize.MaximumBytes);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, (await Assert.ThrowsAsync<BalanceRequestException>(() => f.Api.WriteBalancesAsync(big))).StatusCode);
        Assert.Empty(f.Requests);
        var error = await Assert.ThrowsAsync<BalanceWriteUncertainException>(() => f.Api.WriteBalancesAsync(BalanceWriteRequest.Create(Ledger, [Add()])));
        Assert.Equal(BalanceWriteFailureKind.InvalidResponse, error.Kind);
    }
}
