using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Monetail.Windows.Authentication;
using Monetail.Windows.Client.Ledgers;
using Monetail.Windows.Client.Transport;
using Xunit;
using Fixture = Monetail.Windows.Client.Tests.ReceiptsClientTests.Fixture;

namespace Monetail.Windows.Client.Tests;

public sealed class PaymentMemoTransportTests
{
    private static readonly Guid Ledger = Guid.NewGuid(), Method = Guid.NewGuid(), Other = Guid.NewGuid(), Revision = Guid.NewGuid();
    private static readonly DateOnly Day = new(2026, 12, 31);
    private static PaymentMemoWriteRow[] Changes() => [new(Method, Day, "　要\n確認 ", null), new(Other, null, null, Revision)];
    private static string Row => $$"""{"paymentMethodId":"{{Method}}","checkDate":null,"memo":"確認","revision":"{{Revision}}"}""";
    private static HttpResponseMessage Json(string json) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(json, Encoding.UTF8, "application/json")
    };
    private static HttpResponseMessage Problem(HttpStatusCode status, string code, string? field)
    {
        var problem = new Dictionary<string, object>
        {
            ["type"] = $"https://github.com/k-o-a-b-c/monetail/blob/main/docs/specs/api/common/errors.md#{code}",
            ["status"] = (int)status, ["title"] = "問題", ["detail"] = "説明"
        };
        if (field is not null)
            problem["field"] = field;
        return new(status) { Content = JsonContent.Create(problem, mediaType: new("application/problem+json")) };
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task GetAcceptsEmptyAndValidUnorderedRowsWithoutQuery(bool empty)
    {
        var rows = empty ? "" : $$$"""{"paymentMethodId":"{{{Other}}}","checkDate":"2027-01-31","memo":null,"revision":"{{{Revision}}}","future":{"nested":true}},{{{Row}}}""";
        using var f = new Fixture(req =>
        {
            Assert.Equal(HttpMethod.Get, req.Method);
            Assert.Equal($"/ledgers/{Ledger:D}/payment-memos", req.RequestUri!.PathAndQuery);
            Assert.Null(req.Content);
            return Json($$"""{"paymentMemos":[{{rows}}],"future":"追加"}""");
        });
        var result = await f.Api.GetPaymentMemosAsync(Ledger);
        if (empty)
            Assert.Empty(result);
        else
            Assert.Equal(new PaymentMemoInfo[] { new(Other, new DateOnly(2027, 1, 31), null, Revision), new(Method, null, "確認", Revision) }, result);
        Assert.Single(f.Requests);
    }

    [Theory]
    [InlineData("missing")] [InlineData("nullRow")] [InlineData("duplicateId")]
    [InlineData("revisionMissing")] [InlineData("badRevision")] [InlineData("zeroId")] [InlineData("date")]
    [InlineData("bothNull")] [InlineData("longMemo")] [InlineData("emptyMemo")] [InlineData("missingNullable")]
    [InlineData("duplicateKey")] [InlineData("invalidUnicode")] [InlineData("invalidJson")]
    public async Task GetRejectsInvalidListsAndPatchPreservesUnknownOutcome(string sample)
    {
        var row = sample switch
        {
            "nullRow" => "null",
            "duplicateId" => $"{Row},{Row}",
            "revisionMissing" => Row.Replace($",\"revision\":\"{Revision}\"", ""),
            "badRevision" => Row.Replace(Revision.ToString(), Guid.CreateVersion7().ToString()),
            "zeroId" => Row.Replace(Method.ToString(), Guid.Empty.ToString()),
            "date" => Row.Replace("\"checkDate\":null", "\"checkDate\":\"2026-02-29\""),
            "bothNull" => Row.Replace("\"確認\"", "null"),
            "longMemo" => Row.Replace("確認", new string('a', 101)),
            "emptyMemo" => Row.Replace("確認", ""),
            "missingNullable" => Row.Replace("\"checkDate\":null,", ""),
            "duplicateKey" => Row.Replace("\"checkDate\":null", "\"checkDate\":null,\"checkDate\":null"),
            "invalidUnicode" => Row.Replace("\"checkDate\":null", "\"checkDate\":null,\"unknown\":{\"future\":\"\\uDFFF\"}"),
            _ => Row
        };
        var json = sample switch
        {
            "missing" => "{}",
            "invalidJson" => "{",
            _ => $$"""{"paymentMemos":[{{row}}]}"""
        };
        using var f = new Fixture(_ => Json(json));
        await Assert.ThrowsAsync<ApiConnectionException>(() => f.Api.GetPaymentMemosAsync(Ledger));
        var request = PaymentMemoWriteRequest.Create(Ledger, Changes());
        var error = await Assert.ThrowsAsync<PaymentMemoWriteUncertainException>(() => f.Api.WritePaymentMemosAsync(request));
        Assert.Equal(PaymentMemoWriteFailureKind.InvalidResponse, error.Kind);
        Assert.Equal(2, f.Requests.Count);
    }

    [Fact]
    public async Task RetrySendsOriginalKeyAndBytesAndAdoptsCurrentFullListWithoutGet()
    {
        var changes = Changes();
        var request = PaymentMemoWriteRequest.Create(Ledger, changes);
        var bodies = new List<byte[]>();
        using var f = new Fixture(async (req, ct) =>
        {
            Assert.Equal(HttpMethod.Patch, req.Method);
            Assert.Equal($"/ledgers/{Ledger:D}/payment-memos", req.RequestUri!.PathAndQuery);
            Assert.Equal($"\"{request.RequestId:D}\"", Assert.Single(req.Headers.GetValues("Idempotency-Key")));
            bodies.Add(await req.Content!.ReadAsByteArrayAsync(ct));
            if (bodies.Count == 1)
                throw new HttpRequestException("保存後切断");
            return Json($$"""{"paymentMemos":[{{Row}}]}""");
        });
        var error = await Assert.ThrowsAsync<PaymentMemoWriteUncertainException>(() => f.Api.WritePaymentMemosAsync(request));
        Assert.Equal(PaymentMemoWriteFailureKind.Connection, error.Kind);
        Assert.Single(bodies);
        Array.Reverse(changes);
        changes[0] = new(Guid.NewGuid(), Day, "別の入力", null);
        Assert.Equal(new PaymentMemoInfo(Method, null, "確認", Revision), Assert.Single(await f.Api.WritePaymentMemosAsync(request)));
        Assert.Equal(2, f.Requests.Count);
        Assert.Equal(bodies[0], bodies[1]);
        Assert.Equal(bodies[0].Length, request.BodyByteCount);
        using var doc = JsonDocument.Parse(bodies[0]);
        var rows = doc.RootElement.GetProperty("paymentMemos");
        Assert.Equal(2, rows.GetArrayLength());
        Assert.Equal(4, rows[0].EnumerateObject().Count());
        Assert.Equal(Method, rows[0].GetProperty("paymentMethodId").GetGuid());
        Assert.Equal("2026-12-31", rows[0].GetProperty("checkDate").GetString());
        Assert.Equal("要確認", rows[0].GetProperty("memo").GetString());
        Assert.Equal(JsonValueKind.Null, rows[0].GetProperty("revision").ValueKind);
        Assert.Equal(Other, rows[1].GetProperty("paymentMethodId").GetGuid());
        Assert.Equal(JsonValueKind.Null, rows[1].GetProperty("checkDate").ValueKind);
        Assert.Equal(JsonValueKind.Null, rows[1].GetProperty("memo").ValueKind);
        Assert.Equal(Revision, rows[1].GetProperty("revision").GetGuid());
    }

    [Theory]
    [InlineData(409, "revision_conflict", "paymentMemos[0].revision", true)]
    [InlineData(409, "revision_conflict", "paymentMemos[1].revision", true)]
    [InlineData(409, "revision_conflict", "paymentMemos[2].revision", false)]
    [InlineData(409, "revision_conflict", "paymentMemos[01].revision", false)]
    [InlineData(409, "revision_conflict", null, false)]
    [InlineData(409, "duplicate_balance", "balances[0]", false)]
    [InlineData(429, "revision_conflict", "paymentMemos[0].revision", false)]
    [InlineData(422, "request_conflict", null, true)]
    [InlineData(503, "store_unavailable", null, true)]
    public async Task FixedRequestValidatesProblemKindAndChangedRowIndex(int status, string code, string? field, bool definite)
    {
        using var f = new Fixture(_ => Problem((HttpStatusCode)status, code, field));
        var request = PaymentMemoWriteRequest.Create(Ledger, Changes());
        if (definite)
        {
            var error = await Assert.ThrowsAsync<PaymentMemoRequestException>(() => f.Api.WritePaymentMemosAsync(request));
            Assert.Equal(((HttpStatusCode)status, code, field), (error.StatusCode, error.Code, error.Field));
        }
        else
            Assert.Equal(PaymentMemoWriteFailureKind.InvalidResponse,
                (await Assert.ThrowsAsync<PaymentMemoWriteUncertainException>(() => f.Api.WritePaymentMemosAsync(request))).Kind);
        Assert.Single(f.Requests);
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.NotFound)]
    public async Task WriteDenialIsObservedBeforePermissionConfirmation(HttpStatusCode status)
    {
        HttpStatusCode? observed = null;
        var reads = 0;
        using var f = new Fixture(req =>
        {
            if (req.Method == HttpMethod.Patch)
                return status == HttpStatusCode.Forbidden ? ForbiddenProblemResponse.Create() : LedgerClientTests.IndividualFailure(status);
            if (++reads == 2)
                Assert.Equal(status, observed);
            return new(HttpStatusCode.OK) { Content = JsonContent.Create(new { ledgerId = Ledger, name = "家計簿", role = reads == 1 ? "Admin" : "Viewer", myPersonId = (Guid?)null, revision = Revision }) };
        });
        await f.Api.OpenLedgerAsync(Ledger);
        var denial = await Assert.ThrowsAsync<PaymentMemoRequestException>(() =>
            f.Api.WritePaymentMemosAsync(PaymentMemoWriteRequest.Create(Ledger, Changes()), onDenial: value => observed = value));
        Assert.Equal(status, denial.StatusCode);
        Assert.Equal(3, f.Requests.Count);
        Assert.Equal(Monetail.Domain.Ledgers.LedgerRole.Viewer, f.Api.LedgerPermissions(Ledger)?.CurrentRole);
    }

    [Fact]
    public async Task SizeLimitsDistinguishLocalRejectionFromUncertainWriteResponse()
    {
        using var f = new Fixture(_ =>
        {
            var content = new ByteArrayContent([]);
            content.Headers.ContentType = new("application/json");
            content.Headers.ContentLength = 16 * 1024 * 1024 + 1;
            return new(HttpStatusCode.OK) { Content = content };
        });
        var largeChanges = Enumerable.Range(0, 300)
            .Select(_ => new PaymentMemoWriteRow(Guid.NewGuid(), null, new string('界', 100), null)).ToArray();
        var large = PaymentMemoWriteRequest.Create(Ledger, largeChanges);
        Assert.True(large.BodyByteCount > BusinessWriteSize.MaximumBytes);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge,
            (await Assert.ThrowsAsync<PaymentMemoRequestException>(() => f.Api.WritePaymentMemosAsync(large))).StatusCode);
        Assert.Empty(f.Requests);
        Assert.Equal(ResponseSizeFailure.FixedResponse,
            (await Assert.ThrowsAsync<ApiConnectionException>(() => f.Api.GetPaymentMemosAsync(Ledger))).SizeFailure);
        var sent = PaymentMemoWriteRequest.Create(Ledger, Changes());
        Assert.Equal(PaymentMemoWriteFailureKind.InvalidResponse,
            (await Assert.ThrowsAsync<PaymentMemoWriteUncertainException>(() => f.Api.WritePaymentMemosAsync(sent))).Kind);
        Assert.Equal(2, f.Requests.Count);
    }
}
