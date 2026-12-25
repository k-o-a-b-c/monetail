using Monetail.Domain.Ledgers;
using Monetail.Windows.Authentication;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Monetail.Windows.Client.Ledgers;
using Monetail.Windows.Client.Transport;
using Xunit;

namespace Monetail.Windows.Client.Tests;

public sealed partial class ReceiptsClientTests
{
    [Theory]
    [InlineData("legacy")] [InlineData("wrongStatus")] [InlineData("wrongType")]
    [InlineData("missingTitle")] [InlineData("permissions")] [InlineData("field")]
    [InlineData("latest")] [InlineData("errors")] [InlineData("duplicate")]
    [InlineData("unicode")] [InlineData("malformed")] [InlineData("wrongMedia")] [InlineData("wrongHttp")]
    public async Task InvalidForbiddenPreservesOriginalRequest(string variant)
    {
        using var f = new WriteFixture((_, _) => Task.FromResult(ForbiddenProblemResponse.Invalid(variant)));
        var request = WriteRequest(ReceiptWriteOperation.Update);
        var failure = await Assert.ThrowsAsync<ReceiptWriteUncertainException>(() => Write(f, request));
        Assert.Equal(ReceiptWriteFailureKind.InvalidResponse, failure.Kind);
        var first = Assert.Single(f.Requests);
        Assert.NotNull(f.Store.Current);
        await Assert.ThrowsAsync<ReceiptWriteUncertainException>(() => Write(f, request));
        Assert.Equal(2, f.Requests.Count);
        Assert.Equal(first, f.Requests[1]);
    }

    [Theory]
    [InlineData("paymentMethodId")]
    [InlineData("groups[0].categoryId")]
    [InlineData("groups[0].details[1].taxRate")]
    [InlineData("groups[0].details[0].expenseType")]
    [InlineData("groups[0].details[1].personIds[0]")]
    public async Task UpdateReadsMasterChangeForOnlyItsOwnFields(string field)
    {
        using var f = new WriteFixture((_, _) => Task.FromResult(MasterChangedResponse.Create(field)));
        var error = await Assert.ThrowsAsync<ReceiptRequestException>(() => Write(f, WriteRequest(ReceiptWriteOperation.Update)));
        Assert.Equal("master_changed", error.Code); Assert.Equal(field, error.Field); Assert.Single(f.Requests);
    }

    [Theory]
    [InlineData(ReceiptWriteOperation.Create, "paymentMethodId")]
    [InlineData(ReceiptWriteOperation.Delete, "paymentMethodId")]
    [InlineData(ReceiptWriteOperation.Update, "fromPaymentMethodId")]
    [InlineData(ReceiptWriteOperation.Update, "groups[00].categoryId")]
    [InlineData(ReceiptWriteOperation.Update, "groups[1].categoryId")]
    [InlineData(ReceiptWriteOperation.Update, "groups[0].details[0].personIds[0]")]
    [InlineData(ReceiptWriteOperation.Update, "groups[0].details[2].expenseType")]
    [InlineData(ReceiptWriteOperation.Update, "name")]
    public async Task InapplicableMasterChangePreservesOriginalRequest(ReceiptWriteOperation operation, string field)
    {
        using var f = new WriteFixture((_, _) => Task.FromResult(MasterChangedResponse.Create(field)));
        var request = WriteRequest(operation);
        await Assert.ThrowsAsync<ReceiptWriteUncertainException>(() => Write(f, request));
        var first = Assert.Single(f.Requests);
        await Assert.ThrowsAsync<ReceiptWriteUncertainException>(() => Write(f, request));
        Assert.Equal(first, f.Requests[1]);
    }

    [Theory]
    [MemberData(nameof(MasterChangedResponse.InvalidCases), MemberType = typeof(MasterChangedResponse))]
    public async Task MalformedMasterChangeIsNotAConfirmedRefusal(string variant, int status)
    {
        using var f = new WriteFixture((_, _) => Task.FromResult(MasterChangedResponse.Create("paymentMethodId", variant, status)));
        var request = WriteRequest(ReceiptWriteOperation.Update);
        var failure = await Assert.ThrowsAsync<ReceiptWriteUncertainException>(() => Write(f, request));
        Assert.Equal(ReceiptWriteFailureKind.InvalidResponse, failure.Kind);
        Assert.Single(f.Requests); Assert.NotNull(f.Store.Current);
    }

    [Theory]
    [InlineData(ReceiptWriteOperation.Create, "empty")] [InlineData(ReceiptWriteOperation.Update, "legacy")]
    [InlineData(ReceiptWriteOperation.Update, "master_changed")]
    [InlineData(ReceiptWriteOperation.Create, "master_changed")] [InlineData(ReceiptWriteOperation.Delete, "master_changed")]
    [InlineData(ReceiptWriteOperation.Create, "malformed429")]
    [InlineData(ReceiptWriteOperation.Create, "cursor")]
    [InlineData(ReceiptWriteOperation.Create, "cursor429")]
    public async Task UnconfirmedInputDoesNotRetryOrChangeTheOriginalRequest(ReceiptWriteOperation operation, string variant)
    {
        using var f = new WriteFixture((_, _) => Task.FromResult(variant switch
        {
            "empty" => new HttpResponseMessage(HttpStatusCode.BadRequest),
            "cursor" => CursorProblemResponse.Create(),
            "cursor429" => CursorProblemResponse.Create(status: 429),
            "malformed429" => InputProblemResponse.MalformedRateLimit(),
            _ => Json(new { code = "invalid_input", reason = variant == "master_changed" ? variant : null, field = "name" }, HttpStatusCode.BadRequest)
        }));
        var request = WriteRequest(operation);
        var failure = await Assert.ThrowsAsync<ReceiptWriteUncertainException>(() => Write(f, request));
        Assert.Equal(ReceiptWriteFailureKind.InvalidResponse, failure.Kind);
        var first = Assert.Single(f.Requests);
        Assert.Equal($"\"{request.RequestId:D}\"", first.Key);
        Assert.NotNull(f.Store.Current);
        // 明示再試行にも同じ要求ID・本文・対象・認証を使う。
        await Assert.ThrowsAsync<ReceiptWriteUncertainException>(() => Write(f, request));
        Assert.Equal(2, f.Requests.Count);
        Assert.Equal(first, f.Requests[1]);
    }

    [Theory]
    [InlineData("empty")] [InlineData("html")] [InlineData("oldPermissions")]
    [InlineData("wrongStatus")] [InlineData("wrongMedia")] [InlineData("permissions")]
    [InlineData("403")] [InlineData("429")] [InlineData("invitationInvalid")]
    public async Task MalformedNotFoundPreservesOriginalRequest(string variant)
    {
        using var f = new WriteFixture((_, _) => Task.FromResult(LedgerClientTests.InvalidNotFound(variant)));
        var request = WriteRequest(ReceiptWriteOperation.Update);
        var failure = await Assert.ThrowsAsync<ReceiptWriteUncertainException>(() => Write(f, request));
        Assert.Equal(ReceiptWriteFailureKind.InvalidResponse, failure.Kind);
        var first = Assert.Single(f.Requests);
        Assert.NotNull(f.Store.Current);
        await Assert.ThrowsAsync<ReceiptWriteUncertainException>(() => Write(f, request));
        Assert.Equal(2, f.Requests.Count);
        Assert.Equal(first, f.Requests[1]);
    }

    [Theory]
    [InlineData(409, "duplicate_name", "valid")] [InlineData(409, "created_result_deleted", "valid")]
    [InlineData(409, "duplicate_name", "old")] [InlineData(409, "created_result_deleted", "old")]
    [InlineData(409, "referenced", "valid")] [InlineData(409, "period_conflict", "valid")]
    [InlineData(409, "category_income_expense_conflict", "valid")]
    [InlineData(409, "category_income_expense_conflict", "old")]
    [InlineData(409, "referenced", "old")] [InlineData(409, "period_conflict", "old")]
    [MemberData(nameof(MasterConflictProblemResponse.BoundaryMismatchCases), MemberType = typeof(MasterConflictProblemResponse))]
    public async Task ReceiptWriteDoesNotRecognizeMasterConflictProblem(int status, string code, string variant)
    {
        using var f = new WriteFixture((_, _) => Task.FromResult(MasterConflictProblemResponse.CreateAtStatus(code, variant, status)));
        var request = WriteRequest(ReceiptWriteOperation.Create);
        var error = await Assert.ThrowsAsync<ReceiptWriteUncertainException>(() => Write(f, request));
        Assert.Equal(ReceiptWriteFailureKind.InvalidResponse, error.Kind);
        Assert.Single(f.Requests);
        Assert.NotNull(f.Store.Current);
    }

    [Theory]
    [InlineData(403, false)] [InlineData(404, false)] [InlineData(429, false)]
    [InlineData(404, true)]
    public async Task ReceiptWriteBoundaryDenialUsesExpectedResponse(int status, bool validNotFound)
    {
        using var f = new WriteFixture((_, _) => Task.FromResult(validNotFound
            ? LedgerClientTests.IndividualFailure(HttpStatusCode.NotFound) : new HttpResponseMessage((HttpStatusCode)status)));
        var request = WriteRequest(ReceiptWriteOperation.Create);
        if (status == 404 && !validNotFound)
        {
            var failure = await Assert.ThrowsAsync<ReceiptWriteUncertainException>(() => Write(f, request));
            Assert.Equal(ReceiptWriteFailureKind.InvalidResponse, failure.Kind);
            var first = Assert.Single(f.Requests);
            await Assert.ThrowsAsync<ReceiptWriteUncertainException>(() => Write(f, request));
            Assert.Equal(2, f.Requests.Count);
            Assert.Equal(first, f.Requests[1]);
        }
        else
        {
            var error = await Assert.ThrowsAsync<ReceiptRequestException>(() => Write(f, request));
            Assert.Equal((HttpStatusCode)status, error.StatusCode);
            if (validNotFound)
            {
                Assert.Equal("not_found", error.Code);

            }
            Assert.Single(f.Requests);
        }
        Assert.NotNull(f.Store.Current);
    }

    [Theory]
    [InlineData(ReceiptWriteOperation.Update, false)] [InlineData(ReceiptWriteOperation.Update, true)]
    [InlineData(ReceiptWriteOperation.Delete, false)] [InlineData(ReceiptWriteOperation.Delete, true)]
    public async Task LargeConflictIsStreamedAndValidatedLikeDetailWithoutChangingInputs(ReceiptWriteOperation operation, bool chunked)
    {
        var latest = JsonSerializer.SerializeToNode(Detail())!.AsObject(); latest["memo"] = new string('あ', 70000);
        var bytes = Encoding.UTF8.GetBytes(RecordRevisionResponse.Body(latest).ToJsonString()); Assert.True(bytes.Length > 65536);
        using var f = new WriteFixture((_, _) => Task.FromResult(RecordRevisionResponse.WithContent(chunked ? new StreamContent(new ChunkStream(bytes)) : new ByteArrayContent(bytes))));
        var input = Snapshot(); var request = WriteRequest(operation, input);
        var error = await Assert.ThrowsAsync<ReceiptRequestException>(() => Write(f, request));
        Assert.Equal("revision_conflict", error.Code); Assert.Equal(Receipt, error.LatestReceipt!.ReceiptId); Assert.Equal(70000, error.LatestReceipt.Memo!.Length);
        Assert.Equal(12.50m, error.LatestReceipt.Groups[0].Details[0].DiscountRate); Assert.Null(error.LatestReceipt.Groups[0].Details[0].TaxRate); Assert.Equal(0m, error.LatestReceipt.Groups[0].Details[1].TaxRate);
        Assert.Null(input.Memo); Assert.Null(input.Groups[0].GroupId); Assert.Single(f.Requests); Assert.NotNull(f.Store.Current);
    }

    [Theory]
    [InlineData("missing-latest")] [InlineData("null-latest")] [InlineData("other-receipt")] [InlineData("missing-null-field")]
    [InlineData("offset-time")] [InlineData("bad-guid")] [InlineData("numeric-decimal")] [InlineData("decimal-precision")]
    [InlineData("duplicate-detail")] [InlineData("null-people")] [InlineData("null-known-property")] [InlineData("unknown-code")]
    [InlineData("input-type")] [InlineData("problem-media")]
    public async Task MalformedConflictCannotBecomeAdoptableLatest(string invalid)
    {
        var latest = JsonSerializer.SerializeToNode(Detail())!.AsObject(); var payload = RecordRevisionResponse.Body(latest);
        var row = latest["groups"]![0]!["details"]![0]!;
        switch (invalid)
        {
            case "missing-latest": payload.Remove("latest"); break;
            case "null-latest": payload["latest"] = null; break;
            case "other-receipt": latest["receiptId"] = Guid.NewGuid().ToString("D"); break;
            case "missing-null-field": latest.Remove("shopLocation"); break;
            case "offset-time": latest["transactionAt"] = "2026-11-10T23:59:59Z"; break;
            case "bad-guid": latest["revision"] = Guid.NewGuid().ToString("N"); break;
            case "numeric-decimal": row["discountRate"] = 12.5; break;
            case "decimal-precision": row["discountRate"] = "0.123456789012345678901234567891"; break;
            case "duplicate-detail": latest["groups"]![0]!["details"]![1]!["detailId"] = row["detailId"]!.DeepClone(); break;
            case "null-people": row["personIds"] = null; break;
            case "null-known-property": latest["shopName"] = null; break;
            case "unknown-code": payload["type"] = "about:blank"; break;
            case "input-type": payload["type"] = InputProblemResponse.Type; break;
        }
        using var f = new WriteFixture((_, _) =>
        {
            var response = RecordRevisionResponse.Create(payload);
            if (invalid == "problem-media")
                response.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/json");
            return Task.FromResult(response);
        });
        var error = await Assert.ThrowsAsync<ReceiptWriteUncertainException>(() => Write(f, WriteRequest(ReceiptWriteOperation.Update)));
        Assert.Equal(ReceiptWriteFailureKind.InvalidResponse, error.Kind); Assert.Single(f.Requests); Assert.DoesNotContain("latest", error.Message);
    }

    [Theory]
    [InlineData(400, "invalid_input")]
    [InlineData(403, "forbidden")] [InlineData(404, "not_found")]
    [InlineData(429, "rate_limited")] [InlineData(503, "store_unavailable")]
    public async Task ConfirmedErrorsKeepFieldWithoutBusinessRetries(int status, string code)
    {
        using var f = new WriteFixture((_, _) => Task.FromResult(status == 403 ? ForbiddenProblemResponse.Create() : status == 400 ? InputProblemResponse.Create("groups[0].details[1].taxRate") : status == 503 ? StoreProblemResponse.Create() : status == 404 ? LedgerClientTests.IndividualFailure(HttpStatusCode.NotFound) : Json(new {
            code, field = "groups[0].details[1].taxRate", message = "非公開SQL", latest = "読んではいけない", permissions = new { currentRole = "Viewer", myPersonId = Owner }
        }, (HttpStatusCode)status)));
        var request = WriteRequest(ReceiptWriteOperation.Update);
        var error = await Assert.ThrowsAsync<ReceiptRequestException>(() => Write(f, request));
        Assert.Equal((HttpStatusCode)status, error.StatusCode); Assert.Equal(code, error.Code); Assert.Null(error.LatestReceipt);
        if (status != 409) Assert.Equal(status is 503 or 404 or 403 ? null : "groups[0].details[1].taxRate", error.Field);
        Assert.Single(f.Requests); Assert.NotNull(f.Store.Current); Assert.DoesNotContain("SQL", error.Message);
        var corrected = WriteRequest(ReceiptWriteOperation.Update); Assert.NotEqual(request.RequestId, corrected.RequestId);
    }

    [Theory]
    [InlineData(ReceiptWriteOperation.Create, 200)] [InlineData(ReceiptWriteOperation.Update, 201)] [InlineData(ReceiptWriteOperation.Delete, 200)]
    [InlineData(ReceiptWriteOperation.Create, 302)] [InlineData(ReceiptWriteOperation.Update, 500)]
    public async Task WrongStatusIsNotReportedAsSuccessfulSave(ReceiptWriteOperation operation, int status)
    {
        using var f = new WriteFixture((_, _) => Task.FromResult(new HttpResponseMessage((HttpStatusCode)status)));
        var error = await Assert.ThrowsAsync<ReceiptWriteUncertainException>(() => Write(f, WriteRequest(operation))); Assert.Equal(ReceiptWriteFailureKind.InvalidResponse, error.Kind); Assert.Single(f.Requests);
    }
    [Theory]
    [InlineData(ReceiptWriteOperation.Create)] [InlineData(ReceiptWriteOperation.Update)] [InlineData(ReceiptWriteOperation.Delete)]
    public async Task UnexpectedSuccessBodyDoesNotSupplyInventedIdOrRevision(ReceiptWriteOperation operation)
    {
        using var f = new WriteFixture((_, _) => Task.FromResult(Json(new { receiptId = Receipt, revision = Owner }, operation == ReceiptWriteOperation.Create ? HttpStatusCode.Created : HttpStatusCode.NoContent)));
        var error = await Assert.ThrowsAsync<ReceiptWriteUncertainException>(() => Write(f, WriteRequest(operation))); Assert.Equal(ReceiptWriteFailureKind.InvalidResponse, error.Kind);
    }
    [Theory]
    [InlineData(400)] [InlineData(403)] [InlineData(503)]
    public async Task OtherWriteErrorsKeepTheExistingResponseLimit(int status)
    {
        using var f = new WriteFixture((_, _) => Task.FromResult(new HttpResponseMessage((HttpStatusCode)status) { Content = new StreamContent(new ChunkStream(new byte[65537])) }));
        var error = await Assert.ThrowsAsync<ReceiptWriteUncertainException>(() => Write(f, WriteRequest(ReceiptWriteOperation.Update))); Assert.Equal(ReceiptWriteFailureKind.InvalidResponse, error.Kind); Assert.Single(f.Requests);
    }

    [Theory]
    [InlineData("timeout", ReceiptWriteFailureKind.Timeout)] [InlineData("network", ReceiptWriteFailureKind.Connection)] [InlineData("stream", ReceiptWriteFailureKind.Connection)]
    public async Task UnknownOutcomePreservesRequestAndTokensWithoutRetry(string failure, ReceiptWriteFailureKind expected)
    {
        using var f = new WriteFixture((_, _) => failure switch {
            "timeout" => throw new TaskCanceledException(), "network" => throw new HttpRequestException(),
            _ => Task.FromResult(RecordRevisionResponse.WithContent(new StreamContent(new ChunkStream(Encoding.UTF8.GetBytes("{\"type\":\"revision_conflict\",\"latest\":" + new string(' ', 10000)), failAfter: 257))))
        });
        var request = WriteRequest(ReceiptWriteOperation.Update); var error = await Assert.ThrowsAsync<ReceiptWriteUncertainException>(() => Write(f, request));
        Assert.Equal(expected, error.Kind); Assert.Single(f.Requests); Assert.NotNull(f.Store.Current); Assert.Equal(Owner, request.Revision);
    }
    [Fact]
    public async Task CallerCancellationBeforeAndDuringWriteIsPropagatedAndDoesNotAutoRetry()
    {
        using var source = new CancellationTokenSource(); using var f = new WriteFixture(async (_, ct) => { source.Cancel(); await Task.Delay(Timeout.Infinite, ct); return Written(ReceiptWriteOperation.Delete); });
        var request = WriteRequest(ReceiptWriteOperation.Delete);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Write(f, request, source.Token)); Assert.Single(f.Requests); Assert.NotNull(f.Store.Current);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Write(f, request, source.Token)); Assert.Single(f.Requests);
    }
    [Fact]
    public async Task RejectedRefreshIsStillAuthenticationFailureAndAccountChangeCannotReplayWrite()
    {
        using (var f = new WriteFixture((request, _) => Task.FromResult(request.RequestUri!.AbsolutePath == "/connect/token" ? Json(new { error = "invalid_grant" }, HttpStatusCode.BadRequest) : new(HttpStatusCode.Unauthorized))))
        { await Assert.ThrowsAsync<AuthenticationRejectedException>(() => Write(f, WriteRequest(ReceiptWriteOperation.Delete))); Assert.Null(f.Store.Current); Assert.Equal(2, f.Requests.Count); }
        WriteFixture? fixture = null;
        using var changed = new WriteFixture((request, _) => {
            if (request.RequestUri!.AbsolutePath == "/connect/token") { fixture!.Store.Current = new("other", "other-refresh", DateTimeOffset.UtcNow.AddMinutes(5)); return Task.FromResult(RefreshedTokens()); }
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized));
        }); fixture = changed;
        await Assert.ThrowsAsync<AuthenticationContextChangedException>(() => Write(changed, WriteRequest(ReceiptWriteOperation.Update)));
        Assert.Equal(2, changed.Requests.Count); Assert.Equal("other", changed.Store.Current!.AccessToken);
    }
}
