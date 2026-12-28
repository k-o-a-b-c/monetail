using Monetail.Domain.Ledgers;
using System.Net;
using System.Text;
using System.IO.Compression;
using Monetail.Windows.Client.Ledgers;
using Monetail.Windows.Client.Transport;
using Xunit;

namespace Monetail.Windows.Client.Tests;

public sealed partial class TransfersClientTests
{
    [Theory]
    [InlineData("legacy")] [InlineData("wrongStatus")] [InlineData("wrongType")]
    [InlineData("missingTitle")] [InlineData("permissions")] [InlineData("field")]
    [InlineData("latest")] [InlineData("errors")] [InlineData("duplicate")]
    [InlineData("unicode")] [InlineData("malformed")] [InlineData("wrongMedia")] [InlineData("wrongHttp")]
    public async Task InvalidForbiddenPreservesOriginalRequest(string variant)
    {
        using var f = new TransferWriteFixture((_, _) => Task.FromResult(ForbiddenProblemResponse.Invalid(variant)));
        var request = TransferRequest(TransferWriteOperation.Update);
        var failure = await Assert.ThrowsAsync<TransferWriteUncertainException>(() => TransferWrite(f, request));
        Assert.Equal(TransferWriteFailureKind.InvalidResponse, failure.Kind);
        var first = Assert.Single(f.Requests);
        Assert.NotNull(f.Store.Current);
        await Assert.ThrowsAsync<TransferWriteUncertainException>(() => TransferWrite(f, request));
        Assert.Equal(2, f.Requests.Count);
        Assert.Equal(first, f.Requests[1]);
    }

    [Theory]
    [InlineData("legacy", 409)] [InlineData("missing-title", 409)] [InlineData("null-detail", 409)] [InlineData("status", 409)]
    [InlineData("latest", 409)] [InlineData("null-latest", 409)] [InlineData("wrong-type", 409)]
    [InlineData("field", 409)] [InlineData("errors", 409)] [InlineData("permissions", 409)]
    [InlineData("type-duplicate", 409)] [InlineData("unknown-duplicate", 409)] [InlineData("extension-duplicate", 409)]
    [InlineData("unicode", 409)] [InlineData("key-unicode", 409)] [InlineData("utf8", 409)] [InlineData("bom", 409)]
    [InlineData("trailing", 409)] [InlineData("media", 409)] [InlineData("charset", 409)]
    [InlineData("", 400)] [InlineData("", 403)] [InlineData("", 404)] [InlineData("", 422)] [InlineData("", 429)] [InlineData("", 503)]
    public async Task InvalidRevisionEnvelopeKeepsOriginalRequest(string variant, int status)
    {
        var payload = RecordRevisionResponse.Body();
        using var f = new TransferWriteFixture((_, _) => Task.FromResult(RecordRevisionResponse.Create(payload, status, variant)));
        var request = TransferRequest(TransferWriteOperation.Update);
        var error = await Assert.ThrowsAsync<TransferWriteUncertainException>(() => TransferWrite(f, request));
        Assert.Equal(TransferWriteFailureKind.InvalidResponse, error.Kind);
        var first = Assert.Single(f.Requests);
        await Assert.ThrowsAsync<TransferWriteUncertainException>(() => TransferWrite(f, request));
        Assert.Equal(first, f.Requests[1]);
    }

    [Fact]
    public async Task RevisionProblemIsNotDefinedOnCreateOrDetail()
    {
        var payload = RecordRevisionResponse.Body();
        using var f = new TransferWriteFixture((_, _) => Task.FromResult(RecordRevisionResponse.Create(payload)));
        var request = TransferRequest(TransferWriteOperation.Create);
        await Assert.ThrowsAsync<TransferWriteUncertainException>(() => TransferWrite(f, request));
        await Assert.ThrowsAsync<Monetail.Windows.Authentication.ApiConnectionException>(() => f.Api.GetTransferAsync(Ledger, Transfer));
    }

    [Theory]
    [InlineData("fromPaymentMethodId")]
    [InlineData("toPaymentMethodId")]
    public async Task UpdateReadsMasterChangeForOnlyItsOwnFields(string field)
    {
        using var f = new TransferWriteFixture((_, _) => Task.FromResult(MasterChangedResponse.Create(field)));
        var error = await Assert.ThrowsAsync<TransferRequestException>(() => TransferWrite(f, TransferRequest(TransferWriteOperation.Update)));
        Assert.Equal("master_changed", error.Code); Assert.Equal(field, error.Field); Assert.Single(f.Requests);
    }

    [Theory]
    [InlineData(TransferWriteOperation.Create, "fromPaymentMethodId")]
    [InlineData(TransferWriteOperation.Delete, "fromPaymentMethodId")]
    [InlineData(TransferWriteOperation.Update, "groups[0].categoryId")]
    [InlineData(TransferWriteOperation.Update, "paymentMethodId")]
    [InlineData(TransferWriteOperation.Update, "name")]
    public async Task InapplicableMasterChangePreservesOriginalRequest(TransferWriteOperation operation, string field)
    {
        using var f = new TransferWriteFixture((_, _) => Task.FromResult(MasterChangedResponse.Create(field)));
        var request = TransferRequest(operation);
        await Assert.ThrowsAsync<TransferWriteUncertainException>(() => TransferWrite(f, request));
        var first = Assert.Single(f.Requests);
        await Assert.ThrowsAsync<TransferWriteUncertainException>(() => TransferWrite(f, request));
        Assert.Equal(first, f.Requests[1]);
    }

    [Theory]
    [MemberData(nameof(MasterChangedResponse.InvalidCases), MemberType = typeof(MasterChangedResponse))]
    public async Task MalformedMasterChangeIsNotAConfirmedRefusal(string variant, int status)
    {
        using var f = new TransferWriteFixture((_, _) => Task.FromResult(MasterChangedResponse.Create("fromPaymentMethodId", variant, status)));
        var request = TransferRequest(TransferWriteOperation.Update);
        var failure = await Assert.ThrowsAsync<TransferWriteUncertainException>(() => TransferWrite(f, request));
        Assert.Equal(TransferWriteFailureKind.InvalidResponse, failure.Kind);
        Assert.Single(f.Requests); Assert.NotNull(f.Store.Current);
    }

    [Theory]
    [InlineData(TransferWriteOperation.Create, "empty")] [InlineData(TransferWriteOperation.Update, "legacy")]
    [InlineData(TransferWriteOperation.Update, "master_changed")]
    [InlineData(TransferWriteOperation.Create, "malformed429")]
    [InlineData(TransferWriteOperation.Create, "cursor")]
    [InlineData(TransferWriteOperation.Create, "cursor429")]
    public async Task UnconfirmedInputDoesNotRetryOrChangeTheOriginalRequest(TransferWriteOperation operation, string variant)
    {
        using var f = new TransferWriteFixture((_, _) => Task.FromResult(variant switch
        {
            "empty" => new HttpResponseMessage(HttpStatusCode.BadRequest),
            "cursor" => CursorProblemResponse.Create(),
            "cursor429" => CursorProblemResponse.Create(status: 429),
            "malformed429" => InputProblemResponse.MalformedRateLimit(),
            _ => Json(new { code = "invalid_input", reason = variant == "master_changed" ? variant : null, field = "name" }, HttpStatusCode.BadRequest)
        }));
        var request = TransferRequest(operation);
        var failure = await Assert.ThrowsAsync<TransferWriteUncertainException>(() => TransferWrite(f, request));
        Assert.Equal(TransferWriteFailureKind.InvalidResponse, failure.Kind);
        var first = Assert.Single(f.Requests);
        Assert.Equal($"\"{request.RequestId:D}\"", first.Key);
        Assert.NotNull(f.Store.Current);
        // 明示再試行にも同じ要求ID・本文・対象・認証を使う。
        await Assert.ThrowsAsync<TransferWriteUncertainException>(() => TransferWrite(f, request));
        Assert.Equal(2, f.Requests.Count);
        Assert.Equal(first, f.Requests[1]);
    }

    [Theory]
    [InlineData("empty")] [InlineData("html")] [InlineData("oldPermissions")]
    [InlineData("wrongStatus")] [InlineData("wrongMedia")] [InlineData("permissions")]
    [InlineData("403")] [InlineData("429")] [InlineData("invitationInvalid")]
    public async Task MalformedNotFoundPreservesOriginalRequest(string variant)
    {
        using var f = new TransferWriteFixture((_, _) => Task.FromResult(LedgerClientTests.InvalidNotFound(variant)));
        var request = TransferRequest(TransferWriteOperation.Update);
        var failure = await Assert.ThrowsAsync<TransferWriteUncertainException>(() => TransferWrite(f, request));
        Assert.Equal(TransferWriteFailureKind.InvalidResponse, failure.Kind);
        var first = Assert.Single(f.Requests);
        Assert.NotNull(f.Store.Current);
        await Assert.ThrowsAsync<TransferWriteUncertainException>(() => TransferWrite(f, request));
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
    public async Task TransferWriteDoesNotRecognizeMasterConflictProblem(int status, string code, string variant)
    {
        using var f = new TransferWriteFixture((_, _) => Task.FromResult(MasterConflictProblemResponse.CreateAtStatus(code, variant, status)));
        var request = TransferRequest(TransferWriteOperation.Create);
        var error = await Assert.ThrowsAsync<TransferWriteUncertainException>(() => TransferWrite(f, request));
        Assert.Equal(TransferWriteFailureKind.InvalidResponse, error.Kind);
        Assert.Single(f.Requests);
        Assert.NotNull(f.Store.Current);
    }

    [Theory]
    [InlineData(403, false)] [InlineData(404, false)] [InlineData(429, false)]
    [InlineData(404, true)]
    public async Task TransferWriteBoundaryDenialUsesExpectedResponse(int status, bool validNotFound)
    {
        using var f = new TransferWriteFixture((_, _) => Task.FromResult(validNotFound
            ? LedgerClientTests.IndividualFailure(HttpStatusCode.NotFound) : new HttpResponseMessage((HttpStatusCode)status)));
        var request = TransferRequest(TransferWriteOperation.Create);
        if (status == 404 && !validNotFound)
        {
            var failure = await Assert.ThrowsAsync<TransferWriteUncertainException>(() => TransferWrite(f, request));
            Assert.Equal(TransferWriteFailureKind.InvalidResponse, failure.Kind);
            var first = Assert.Single(f.Requests);
            await Assert.ThrowsAsync<TransferWriteUncertainException>(() => TransferWrite(f, request));
            Assert.Equal(2, f.Requests.Count);
            Assert.Equal(first, f.Requests[1]);
        }
        else
        {
            var error = await Assert.ThrowsAsync<TransferRequestException>(() => TransferWrite(f, request));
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
    [InlineData(false)] [InlineData(true)]
    public async Task TransferWriteLocationAcceptsCanonicalResourceAndSameOriginAbsoluteUrl(bool absolute)
    {
        var path = $"/ledgers/{Ledger:D}/transfers/{CreatedTransfer:D}".ToUpperInvariant().Replace("/LEDGERS/", "/ledgers/").Replace("/TRANSFERS/", "/transfers/");
        using var f = new TransferWriteFixture((_, _) => Task.FromResult(TransferWritten(TransferWriteOperation.Create, (absolute ? "https://synthetic-transfer-write.example" : "") + path)));
        var result = await f.Api.CreateTransferAsync(Ledger, TransferRequest(TransferWriteOperation.Create)); Assert.Equal(CreatedTransfer, result.TransferId);
        Assert.Single(typeof(TransferCreatedInfo).GetProperties()); Assert.Single(f.Requests);
    }

    [Theory]
    [InlineData("missing")] [InlineData("empty")] [InlineData("duplicate")] [InlineData("foreign-ledger")] [InlineData("empty-id")]
    [InlineData("id-n")] [InlineData("ledger-n")] [InlineData("query")] [InlineData("fragment")] [InlineData("trailing-slash")]
    [InlineData("relative")] [InlineData("foreign-origin")] [InlineData("http")] [InlineData("user-info")] [InlineData("scheme-relative")]
    [InlineData("escaped-id")] [InlineData("backslash")] [InlineData("dot-path")] [InlineData("wrong-resource")] [InlineData("port")]
    public async Task TransferWriteMalformedLocationLeavesResultUncertainWithoutFollowingUrl(string invalid)
    {
        var path = $"/ledgers/{Ledger:D}/transfers/{CreatedTransfer:D}";
        var location = invalid switch {
            "empty" => "", "foreign-ledger" => path.Replace(Ledger.ToString("D"), Guid.NewGuid().ToString("D")),
            "empty-id" => path.Replace(CreatedTransfer.ToString("D"), Guid.Empty.ToString("D")), "id-n" => path.Replace(CreatedTransfer.ToString("D"), CreatedTransfer.ToString("N")),
            "ledger-n" => path.Replace(Ledger.ToString("D"), Ledger.ToString("N")), "query" => path + "?other=1", "fragment" => path + "#section",
            "trailing-slash" => path + "/", "relative" => path[1..], "foreign-origin" => "https://foreign.example" + path,
            "http" => "http://synthetic-transfer-write.example" + path, "user-info" => "https://user@synthetic-transfer-write.example" + path,
            "scheme-relative" => "//synthetic-transfer-write.example" + path, "escaped-id" => path.Replace("/transfers/", "/transfers/%20"),
            "backslash" => path.Replace('/', '\\'), "dot-path" => "https://synthetic-transfer-write.example/x/.." + path,
            "wrong-resource" => path.Replace("/transfers/", "/receipts/"), "port" => "https://synthetic-transfer-write.example:8443" + path, _ => path
        };
        using var f = new TransferWriteFixture((_, _) => {
            var response = new HttpResponseMessage(HttpStatusCode.Created);
            if (invalid != "missing") response.Headers.TryAddWithoutValidation("Location", invalid == "duplicate" ? [path, path] : new[] { location });
            return Task.FromResult(response);
        });
        var request = TransferRequest(TransferWriteOperation.Create); var error = await Assert.ThrowsAsync<TransferWriteUncertainException>(() => f.Api.CreateTransferAsync(Ledger, request));
        Assert.Equal(TransferWriteFailureKind.InvalidResponse, error.Kind); Assert.Null(request.TransferId); Assert.Single(f.Requests); Assert.NotNull(f.Store.Current);
    }

    [Theory]
    [InlineData(TransferWriteOperation.Create, 200)] [InlineData(TransferWriteOperation.Create, 204)] [InlineData(TransferWriteOperation.Update, 201)]
    [InlineData(TransferWriteOperation.Delete, 200)] [InlineData(TransferWriteOperation.Update, 302)] [InlineData(TransferWriteOperation.Delete, 500)]
    public async Task TransferWriteWrongStatusCannotBecomeSuccessfulSave(TransferWriteOperation operation, int status)
    {
        using var f = new TransferWriteFixture((_, _) => Task.FromResult(new HttpResponseMessage((HttpStatusCode)status)));
        var error = await Assert.ThrowsAsync<TransferWriteUncertainException>(() => TransferWrite(f, TransferRequest(operation)));
        Assert.Equal(TransferWriteFailureKind.InvalidResponse, error.Kind); Assert.Single(f.Requests);
    }

    [Theory]
    [InlineData(TransferWriteOperation.Create)] [InlineData(TransferWriteOperation.Update)] [InlineData(TransferWriteOperation.Delete)]
    public async Task TransferWriteNonemptySuccessBodyDoesNotSupplyIdsOrRevision(TransferWriteOperation operation)
    {
        foreach (var text in new[] { " ", "{}", "{\"transferId\":\"" + CreatedTransfer.ToString("D") + "\",\"revision\":\"" + Revision.ToString("D") + "\"}" })
        {
            using var f = new TransferWriteFixture((_, _) => { var response = TransferWritten(operation); response.Content = new StringContent(text); return Task.FromResult(response); });
            var error = await Assert.ThrowsAsync<TransferWriteUncertainException>(() => TransferWrite(f, TransferRequest(operation)));
            Assert.Equal(TransferWriteFailureKind.InvalidResponse, error.Kind); Assert.Single(f.Requests);
        }
    }

    [Theory]
    [InlineData(TransferWriteOperation.Update)] [InlineData(TransferWriteOperation.Delete)]
    public async Task TransferWriteRevisionConflictDoesNotChangeTheRequest(TransferWriteOperation operation)
    {
        using var f = new TransferWriteFixture((_, _) => Task.FromResult(RecordRevisionResponse.Create(RecordRevisionResponse.Body())));
        var request = TransferRequest(operation); var error = await Assert.ThrowsAsync<TransferRequestException>(() => TransferWrite(f, request));
        Assert.Equal(HttpStatusCode.Conflict, error.StatusCode); Assert.Equal("revision_conflict", error.Code); Assert.Null(error.Field);
        Assert.Equal(Revision, request.Revision); Assert.DoesNotContain("SQL", error.Message); Assert.Single(f.Requests);
    }

    [Theory]
    [InlineData(TransferWriteOperation.Create)] [InlineData(TransferWriteOperation.Update)] [InlineData(TransferWriteOperation.Delete)]
    public async Task TransferWriteRequestConflictIsConfirmedWithoutLatest(TransferWriteOperation operation)
    {
        using var f = new TransferWriteFixture((_, _) => Task.FromResult(RequestConflictResponse.Create()));
        var request = TransferRequest(operation); var error = await Assert.ThrowsAsync<TransferRequestException>(() => TransferWrite(f, request));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, error.StatusCode);
        Assert.Equal("request_conflict", error.Code); Assert.DoesNotContain("SQL", error.Message);
        Assert.Equal(Revision, operation == TransferWriteOperation.Create ? Revision : request.Revision); Assert.Single(f.Requests);
    }

    [Theory]
    [InlineData("old")]
    [InlineData("latest")]
    [InlineData("wrong-status")]
    [InlineData("wrong-type")]
    [InlineData("permissions")]
    [InlineData("errors")]
    public async Task TransferWriteMalformedRequestConflictRetainsOriginalRequest(string kind)
    {
        var calls = 0;
        using var f = new TransferWriteFixture((_, _) => Task.FromResult(++calls > 1 ? new HttpResponseMessage(HttpStatusCode.NoContent) : kind == "old"
            ? Json(new { code = "request_conflict", latest = (object?)null }, HttpStatusCode.Conflict)
            : RequestConflictResponse.Create(new StringContent(kind switch
            {
                "latest" => RequestConflictResponse.Body[..^1] + ",\"latest\":null}",
                "permissions" => RequestConflictResponse.Body[..^1] + ",\"permissions\":null}",
                "errors" => RequestConflictResponse.Body[..^1] + ",\"errors\":{}}",
                "wrong-status" => RequestConflictResponse.Body.Replace("422", "409"),
                _ => RequestConflictResponse.Body.Replace("#request_conflict", "#invalid_input")
            }))));
        var request = TransferRequest(TransferWriteOperation.Delete);
        var error = await Assert.ThrowsAsync<TransferWriteUncertainException>(() => TransferWrite(f, request));
        Assert.Equal(TransferWriteFailureKind.InvalidResponse, error.Kind);
        Assert.Single(f.Requests);
        await TransferWrite(f, request);
        Assert.Equal(2, f.Requests.Count);
        Assert.Equal(f.Requests[0], f.Requests[1]);
    }

    [Theory]
    [InlineData("utf-8", false)]
    [InlineData("utf-16", true)]
    public async Task RequestConflictValidatesEveryCharsetParameter(string extra, bool malformed)
    {
        using var f = new TransferWriteFixture((_, _) =>
        {
            var response = RequestConflictResponse.Create();
            response.Content.Headers.ContentType!.CharSet = "utf-8";
            response.Content.Headers.ContentType.Parameters.Add(new("charset", extra));
            return Task.FromResult(response);
        });
        var request = TransferRequest(TransferWriteOperation.Delete);
        if (malformed)
            await Assert.ThrowsAsync<TransferWriteUncertainException>(() => TransferWrite(f, request));
        else
            Assert.Equal("request_conflict", (await Assert.ThrowsAsync<TransferRequestException>(() => TransferWrite(f, request))).Code);
        Assert.Single(f.Requests);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task HeaderValidationProblemRequiresValidResponseBeforeConfirmingRejection(bool malformed)
    {
        var body = """{"type":"https://github.com/k-o-a-b-c/monetail/blob/main/docs/specs/api/common/errors.md#invalid_input","title":"入力不正","status":400,"detail":"要求IDが不正です。","errors":{"Idempotency-Key":["invalid"]}}""";
        if (malformed) body = body.Replace("""["invalid"]""", """[]""");
        using var f = new TransferWriteFixture((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadRequest)
        {
            Content = new StringContent(body, Encoding.UTF8, "application/problem+json")
        }));
        var request = TransferRequest(TransferWriteOperation.Create);
        if (malformed)
        {
            var error = await Assert.ThrowsAsync<TransferWriteUncertainException>(() => TransferWrite(f, request));
            Assert.Equal(TransferWriteFailureKind.InvalidResponse, error.Kind);
        }
        else
        {
            var error = await Assert.ThrowsAsync<TransferRequestException>(() => TransferWrite(f, request));
            Assert.Equal("invalid_input", error.Code);
            Assert.Equal("Idempotency-Key", error.Field);
        }
        Assert.Single(f.Requests);
    }

    [Theory]
    [InlineData(400, "invalid_input")] [InlineData(403, "forbidden")] [InlineData(404, "not_found")] [InlineData(429, "rate_limited")] [InlineData(503, "store_unavailable")]
    public async Task TransferWriteConfirmedErrorsKeepFieldButNoPrivateLatest(int status, string code)
    {
        using var f = new TransferWriteFixture((_, _) => Task.FromResult(status == 403 ? ForbiddenProblemResponse.Create() : status == 400 ? InputProblemResponse.Create("amount") : status == 503 ? StoreProblemResponse.Create() : status == 404 ? LedgerClientTests.IndividualFailure(HttpStatusCode.NotFound) : Json(new { code, message = "非公開SQL", field = "amount", latest = "非公開", permissions = new { currentRole = "Viewer", myPersonId = Owner } }, (HttpStatusCode)status)));
        var error = await Assert.ThrowsAsync<TransferRequestException>(() => f.Api.UpdateTransferAsync(Ledger, TransferRequest(TransferWriteOperation.Update)));
        Assert.Equal((HttpStatusCode)status, error.StatusCode); Assert.Equal(code, error.Code); Assert.Equal(status is 503 or 404 or 403 ? null : "amount", error.Field); Assert.DoesNotContain("SQL", error.Message);
        Assert.Single(f.Requests); Assert.NotNull(f.Store.Current);
    }

    [Theory]
    [InlineData(TransferWriteOperation.Create, false)]
    [InlineData(TransferWriteOperation.Update, true)]
    [InlineData(TransferWriteOperation.Delete, true)]
    public async Task TransferWriteNegotiatesAndReadsBusinessErrorsBeyond64KiB(TransferWriteOperation operation, bool zstd)
    {
        using var f = new TransferWriteFixture((http, _) =>
        {
            Assert.Equal(new[] { "zstd", "identity" }, http.Headers.AcceptEncoding.Select(value => value.Value));
            Assert.Empty(http.Content?.Headers.ContentEncoding.AsEnumerable() ?? []);
            return Task.FromResult(ForbiddenProblemResponse.Create(TransferProblemContent(ForbiddenProblemResponse.Body, 65537, zstd)));
        });
        var error = await Assert.ThrowsAsync<TransferRequestException>(() => TransferWrite(f, TransferRequest(operation)));
        Assert.Equal("forbidden", error.Code);
        Assert.Single(f.Requests);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task TransferWriteBoundsReceivedAndDecodedProblemBodies(bool zstd, bool over)
    {
        var calls = 0;
        var request = TransferRequest(TransferWriteOperation.Update);
        using var f = new TransferWriteFixture((_, _) => Task.FromResult(++calls == 1
            ? RecordRevisionResponse.WithContent(TransferProblemContent(RecordRevisionResponse.Body().ToJsonString(),
                16 * 1024 * 1024 + (over ? 1 : 0), zstd))
            : TransferWritten(request.Operation)));
        if (over)
        {
            var error = await Assert.ThrowsAsync<TransferWriteUncertainException>(() => TransferWrite(f, request));
            Assert.Equal(TransferWriteFailureKind.InvalidResponse, error.Kind);
            var first = Assert.Single(f.Requests);
            await TransferWrite(f, request);
            Assert.Equal(2, f.Requests.Count);
            Assert.Equal(first, f.Requests[1]);
        }
        else
        {
            var conflict = await Assert.ThrowsAsync<TransferRequestException>(() => TransferWrite(f, request));
            Assert.Equal("revision_conflict", conflict.Code);
            Assert.Single(f.Requests);
        }
    }

    private static HttpContent TransferProblemContent(string problem, int length, bool zstd)
    {
        var bytes = new byte[length];
        Array.Fill(bytes, (byte)' ');
        Encoding.UTF8.GetBytes(problem).CopyTo(bytes, 0);
        if (zstd)
        {
            using var output = new MemoryStream();
            using (var compressor = new ZstandardStream(output, CompressionLevel.Fastest, leaveOpen: true))
                compressor.Write(bytes);
            bytes = output.ToArray();
        }
        var content = new StreamContent(new ChunkStream(bytes, chunkSize: 8192));
        if (zstd)
            content.Headers.ContentEncoding.Add("zstd");
        return content;
    }

    [Theory]
    [InlineData(TransferWriteOperation.Create, "declared-body")]
    [InlineData(TransferWriteOperation.Update, "coded-empty")]
    [InlineData(TransferWriteOperation.Delete, "short-problem")]
    [InlineData(TransferWriteOperation.Create, "broken-zstd")]
    [InlineData(TransferWriteOperation.Update, "wrong-coding")]
    public async Task InvalidTransferWriteFramingKeepsTheExactRequestForExplicitRetry(TransferWriteOperation operation, string kind)
    {
        var calls = 0;
        using var f = new TransferWriteFixture((_, _) =>
        {
            if (++calls != 1)
                return Task.FromResult(TransferWritten(operation));
            if (kind is "declared-body" or "coded-empty")
            {
                var response = TransferWritten(operation);
                response.Content = new ByteArrayContent([]);
                if (kind == "declared-body")
                    response.Content.Headers.ContentLength = 1;
                else
                    response.Content.Headers.ContentEncoding.Add("zstd");
                return Task.FromResult(response);
            }
            var problem = ForbiddenProblemResponse.Create();
            if (kind == "short-problem")
                problem.Content.Headers.ContentLength = problem.Content.Headers.ContentLength!.Value + 1;
            else
                problem.Content.Headers.ContentEncoding.Add(kind == "broken-zstd" ? "zstd" : "gzip");
            return Task.FromResult(problem);
        });
        var request = TransferRequest(operation);
        var error = await Assert.ThrowsAsync<TransferWriteUncertainException>(() => TransferWrite(f, request));
        Assert.Equal(TransferWriteFailureKind.InvalidResponse, error.Kind);
        var sent = Assert.Single(f.Requests);
        await TransferWrite(f, request);
        Assert.Equal(2, f.Requests.Count);
        Assert.Equal(sent, f.Requests[1]);
    }

    [Fact]
    public async Task TransferWritePostCannotExposeRevisionConflictAndMalformedJsonIsUncertain()
    {
        foreach (var text in new[] { RecordRevisionResponse.Body().ToJsonString(), "{", "[]", "null", "{\"code\":\"request_conflict\",\"code\":\"request_conflict\",\"latest\":null}" })
        {
            using var f = new TransferWriteFixture((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.Conflict) { Content = new StringContent(text) }));
            Assert.Equal(TransferWriteFailureKind.InvalidResponse, (await Assert.ThrowsAsync<TransferWriteUncertainException>(() => f.Api.CreateTransferAsync(Ledger, TransferRequest(TransferWriteOperation.Create)))).Kind);
        }
    }

    [Theory]
    [InlineData("empty")]
    [InlineData("proxy")]
    [InlineData("old")]
    [InlineData("auth")]
    [InlineData("status")]
    [InlineData("detail")]
    [InlineData("field")]
    [InlineData("latest")]
    [InlineData("errors")]
    [InlineData("permissions")]
    [InlineData("duplicate")]
    [InlineData("unknown-unicode")]
    [InlineData("bom")]
    [InlineData("utf8")]
    [InlineData("media")]
    [InlineData("charset")]
    public async Task InvalidStoreProblemDoesNotConfirmWriteOrReplaceRetry(string kind)
    {
        var body = StoreProblemResponse.Body;
        var bytes = Encoding.UTF8.GetBytes(kind switch
        {
            "empty" => "",
            "proxy" => "<html>503</html>",
            "old" => """{"code":"store_unavailable","message":"old"}""",
            "auth" => body.Replace("https://github.com/k-o-a-b-c/monetail/blob/main/docs/specs/api/common/errors.md#store_unavailable", "about:blank"),
            "status" => body.Replace("\"status\":503", "\"status\":500"),
            "detail" => body.Replace("\"detail\":", "\"missing\":"),
            "field" or "latest" or "errors" or "permissions" => body[..^1] + ",\"" + kind + "\":null}",
            "duplicate" => body[..^1] + ",\"status\":503}",
            "unknown-unicode" => body.Replace("未知の項目", "\\uD800"),
            "bom" => "\uFEFF" + body,
            _ => body
        });
        if (kind == "utf8")
            bytes[Array.IndexOf(bytes, (byte)'S')] = 0xff;
        var sends = 0;
        using var f = new TransferWriteFixture((_, _) =>
        {
            if (++sends != 1)
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NoContent));
            var response = new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) { Content = new ByteArrayContent(bytes) };
            response.Content.Headers.ContentType = System.Net.Http.Headers.MediaTypeHeaderValue.Parse(kind switch
            {
                "media" or "proxy" => "text/html",
                "charset" => "application/problem+json; charset=utf-16",
                _ => "application/problem+json"
            });
            return Task.FromResult(response);
        });
        var request = TransferRequest(TransferWriteOperation.Update);
        var error = await Assert.ThrowsAsync<TransferWriteUncertainException>(() => TransferWrite(f, request));
        Assert.Equal(TransferWriteFailureKind.InvalidResponse, error.Kind);
        Assert.Single(f.Requests);
        Assert.NotNull(f.Store.Current);

        await TransferWrite(f, request);
        Assert.Equal(2, f.Requests.Count);
        Assert.Equal(f.Requests[0], f.Requests[1]);
    }

}
