using Monetail.Windows.Authentication;
using System.Net;
using System.Text.Json;
using Monetail.Windows.Client.Ledgers;
using Monetail.Windows.Client.Transport;
using Xunit;

namespace Monetail.Windows.Client.Tests;

public sealed partial class TransfersClientTests
{
    private static readonly Guid CreatedTransfer = Guid.CreateVersion7();
    private static TransferSnapshot TransferSnapshot() => new(At, " 銀行→現金 ", From, To, int.MaxValue, "");
    private static TransferWriteRequest TransferRequest(TransferWriteOperation operation, TransferSnapshot? snapshot = null) => operation switch
    {
        TransferWriteOperation.Create => TransferWriteRequest.Create(Ledger, snapshot ?? TransferSnapshot()),
        TransferWriteOperation.Update => TransferWriteRequest.Update(Ledger, Transfer, Revision, snapshot ?? TransferSnapshot()),
        _ => TransferWriteRequest.Delete(Ledger, Transfer, Revision)
    };
    private static HttpResponseMessage TransferWritten(TransferWriteOperation operation, string? location = null)
    {
        var response = new HttpResponseMessage(operation == TransferWriteOperation.Create ? HttpStatusCode.Created : HttpStatusCode.NoContent);
        if (operation == TransferWriteOperation.Create) response.Headers.TryAddWithoutValidation("Location", location ?? $"/ledgers/{Ledger:D}/transfers/{CreatedTransfer:D}");
        return response;
    }
    private static Task TransferWrite(TransferWriteFixture f, TransferWriteRequest request, CancellationToken token = default) => request.Operation switch
    {
        TransferWriteOperation.Create => f.Api.CreateTransferAsync(Ledger, request, token),
        TransferWriteOperation.Update => f.Api.UpdateTransferAsync(Ledger, request, token),
        _ => f.Api.DeleteTransferAsync(Ledger, request, token)
    };

    [Fact]
    public async Task TransferCreateUsesSevenFieldsEmptySuccessAndOnlyServerLocationId()
    {
        var snapshot = TransferSnapshot(); var request = TransferWriteRequest.Create(Ledger, snapshot);
        using var f = new TransferWriteFixture((_, _) => Task.FromResult(TransferWritten(request.Operation)));
        var result = await f.Api.CreateTransferAsync(Ledger, request); Assert.Equal(new TransferCreatedInfo(CreatedTransfer), result);
        var sent = Assert.Single(f.Requests); Assert.Equal(HttpMethod.Post, sent.Method); Assert.Equal($"/ledgers/{Ledger:D}/transfers", new Uri(sent.Uri).AbsolutePath);
        using var json = JsonDocument.Parse(sent.Body); var body = json.RootElement;
        Assert.Equal(6, body.EnumerateObject().Count());
        Assert.False(body.TryGetProperty("requestId", out _));
        Assert.Equal($"\"{request.RequestId:D}\"", sent.Key);
        Assert.Equal(4, request.RequestId.Version); Assert.Equal(0x80, request.RequestId.ToByteArray()[8] & 0xc0);
        Assert.Equal("2026-11-10T23:59:59", body.GetProperty("transactionAt").GetString());
        Assert.Equal("銀行→現金", body.GetProperty("name").GetString());
        Assert.Equal(From.ToString("D"), body.GetProperty("fromPaymentMethodId").GetString()); Assert.Equal(To.ToString("D"), body.GetProperty("toPaymentMethodId").GetString());
        Assert.Equal(int.MaxValue, body.GetProperty("amount").GetInt32()); Assert.Equal(JsonValueKind.Null, body.GetProperty("memo").ValueKind);
        Assert.Null(request.TransferId); Assert.Null(request.Revision); Assert.Equal("", snapshot.Memo); Assert.Equal("old", sent.Bearer);
        Assert.Equal("application/json", sent.MediaType);
    }

    [Theory]
    [InlineData("01234567-89AB-4DEF-8123-456789ABCDEF")]
    [InlineData("01234567-89AB-7DEF-8123-456789ABCDEF")]
    [InlineData("01234567-89AB-4DEF-0123-456789ABCDEF")]
    public async Task TransferUpdateAndDeleteUseExactTargetsRevisionAndEmpty204(string inputRevision)
    {
        var revision = Guid.Parse(inputRevision);
        foreach (var operation in new[] { TransferWriteOperation.Update, TransferWriteOperation.Delete })
        {
            var request = operation == TransferWriteOperation.Update
                ? TransferWriteRequest.Update(Ledger, Transfer, revision, TransferSnapshot())
                : TransferWriteRequest.Delete(Ledger, Transfer, revision);
            using var f = new TransferWriteFixture((_, _) => Task.FromResult(TransferWritten(operation)));
            await TransferWrite(f, request);
            var sent = Assert.Single(f.Requests);
            Assert.Equal(operation == TransferWriteOperation.Update ? HttpMethod.Put : HttpMethod.Delete, sent.Method);
            Assert.Equal($"/ledgers/{Ledger:D}/transfers/{Transfer:D}", new Uri(sent.Uri).AbsolutePath);
            if (operation == TransferWriteOperation.Delete)
            {
                Assert.Equal($"?revision={revision:D}", new Uri(sent.Uri).Query);
                Assert.Empty(sent.Body);
                Assert.Null(sent.MediaType);
                Assert.Equal($"\"{request.RequestId:D}\"", sent.Key);
                continue;
            }
            Assert.Equal($"\"{request.RequestId:D}\"", sent.Key);
            using var json = JsonDocument.Parse(sent.Body);
            var body = json.RootElement;
            Assert.Equal(7, body.EnumerateObject().Count());
            Assert.Equal(revision.ToString("D"), body.GetProperty("revision").GetString());
            Assert.False(body.TryGetProperty("requestId", out _));
            Assert.False(body.TryGetProperty("transferId", out _));
            Assert.Equal(Transfer, request.TransferId);
            Assert.Equal(revision, request.Revision);
        }
    }

    [Fact]
    public async Task DeleteValidationProblemIsDefiniteAndFieldSpecific()
    {
        using var fixture = new TransferWriteFixture((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadRequest)
        {
            Content = new StringContent("""{"type":"https://github.com/k-o-a-b-c/monetail/blob/main/docs/specs/api/common/errors.md#invalid_input","status":400,"title":"入力不正","detail":"版が不正です。","errors":{"revision":["invalid"]},"extension":{"items":[{"name":"正常"}]}}""",
                System.Text.Encoding.UTF8, "application/problem+json")
        }));
        var exception = await Assert.ThrowsAsync<TransferRequestException>(() => TransferWrite(fixture, TransferRequest(TransferWriteOperation.Delete)));
        Assert.Equal("invalid_input", exception.Code);
        Assert.Equal("revision", exception.Field);
    }

    [Theory]
    [InlineData("missing-title")]
    [InlineData("missing-detail")]
    [InlineData("null-title")]
    [InlineData("bad-detail")]
    [InlineData("empty-errors")]
    [InlineData("empty-messages")]
    [InlineData("bad-messages")]
    [InlineData("latest")]
    [InlineData("field")]
    [InlineData("duplicate")]
    [InlineData("media")]
    [InlineData("charset")]
    [InlineData("unknown-type")]
    [InlineData("null-type")]
    [InlineData("bad-message-unicode")]
    [InlineData("bad-key-unicode")]
    [InlineData("bad-extension-value")]
    [InlineData("bad-extension-key")]
    [InlineData("bad-extension-utf8")]
    public async Task InvalidDeleteValidationProblemRetainsUncertainResult(string kind)
    {
        var body = """{"type":"https://github.com/k-o-a-b-c/monetail/blob/main/docs/specs/api/common/errors.md#invalid_input","status":400,"title":"入力不正","detail":"版が不正です。","errors":{"revision":["invalid"]}}""";
        body = kind switch
        {
            "missing-title" => body.Replace("\"title\":\"入力不正\",", ""),
            "missing-detail" => body.Replace("\"detail\":\"版が不正です。\",", ""),
            "null-title" => body.Replace("\"title\":\"入力不正\"", "\"title\":null"),
            "bad-detail" => body.Replace("\"detail\":\"版が不正です。\"", "\"detail\":3"),
            "empty-errors" => body.Replace("""{"revision":["invalid"]}""", "{}"),
            "empty-messages" => body.Replace("""["invalid"]""", "[]"),
            "bad-messages" => body.Replace("""["invalid"]""", """["invalid",null]"""),
            "latest" => body[..^1] + ",\"latest\":null}",
            "field" => body[..^1] + ",\"field\":\"revision\"}",
            "duplicate" => body.Replace("""{"revision":["invalid"]}""", """{"revision":["invalid"],"revision":["duplicate"]}"""),
            "unknown-type" => body.Replace("#invalid_input", "#unknown"),
            "null-type" => body.Replace("\"https://github.com/k-o-a-b-c/monetail/blob/main/docs/specs/api/common/errors.md#invalid_input\"", "null"),
            "bad-message-unicode" => body.Replace("""["invalid"]""", """["\uD800"]"""),
            "bad-key-unicode" => body.Replace("""{"revision":["invalid"]}""", """{"\uD800":["invalid"]}"""),
            "bad-extension-value" => body[..^1] + ""","extension":{"items":[{"name":"\uD800"}]}}""",
            "bad-extension-key" => body[..^1] + ""","extension":[{"\uD800":"value"}]}""",
            "bad-extension-utf8" => body[..^1] + ""","extension":{"items":["!"]}}""",
            _ => body
        };
        using var fixture = new TransferWriteFixture((_, _) =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.BadRequest)
            {
                Content = new StringContent(body, System.Text.Encoding.UTF8,
                    kind is "media" or "unknown-type" or "null-type" ? "application/json" : "application/problem+json")
            };
            if (kind == "charset") response.Content.Headers.ContentType!.CharSet = "utf-16";
            if (kind == "bad-extension-utf8")
            {
                var bytes = System.Text.Encoding.UTF8.GetBytes(body);
                bytes[Array.IndexOf(bytes, (byte)'!')] = 0xff;
                response.Content.Dispose();
                response.Content = new ByteArrayContent(bytes);
                response.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/problem+json");
            }
            return Task.FromResult(response);
        });
        var exception = await Assert.ThrowsAsync<TransferWriteUncertainException>(() => TransferWrite(fixture, TransferRequest(TransferWriteOperation.Delete)));
        Assert.Equal(TransferWriteFailureKind.InvalidResponse, exception.Kind);
        Assert.Single(fixture.Requests);
    }

    private sealed class TransferWriteFixture : IDisposable
    {
        private readonly HttpClient http;
        public PeopleClientTests.Store Store { get; } = new();
        public List<(HttpMethod Method, string Uri, string Body, string? Bearer, string? MediaType, string? Key)> Requests { get; } = [];
        public MonetailApiClient Api { get; }
        public TransferWriteFixture(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> respond)
        {
            var endpoint = ApiEndpoint.Parse("https://synthetic-transfer-write.example");
            http = new(new Handler(async (request, token) => {
                Requests.Add((request.Method, request.RequestUri!.OriginalString, request.Content is null ? "" : await request.Content.ReadAsStringAsync(token), request.Headers.Authorization?.Parameter, request.Content?.Headers.ContentType?.MediaType, request.Headers.TryGetValues("Idempotency-Key", out var keys) ? keys.Single() : null));
                return await respond(request, token);
            }));
            Api = new(new ClientSession(new AuthenticationApiClient(endpoint, http, "monetail-windows"), endpoint, Store), http);
        }
        public void Dispose() => http.Dispose();
    }
}
