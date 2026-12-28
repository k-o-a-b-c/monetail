using Monetail.Domain.Receipts;
using Monetail.Windows.Authentication;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Monetail.Windows.Client;
using Monetail.Windows.Client.Ledgers;
using Monetail.Windows.Client.Transport;
using Xunit;

namespace Monetail.Windows.Client.Tests;

public sealed partial class ReceiptsClientTests
{
    private static ReceiptSnapshot Snapshot() => new(At, " 店舗 ", null, Payment, TaxInclusionMode.Exclusive, TaxRoundingMode.HalfUp, null, null, null,
        [new(null, Guid.NewGuid(), null, [new(null, 7, "非課税", int.MinValue, 1, -3, 12.50m, null, ExpenseType.Excluded, OccurrenceType.Irregular, null, []),
            new(null, 2, "課税0%", int.MaxValue, 1, 0, 0m, 0m, ExpenseType.Variable, OccurrenceType.Temporary, "メモ", [Owner])])], false);
    private static ReceiptWriteRequest WriteRequest(ReceiptWriteOperation operation, ReceiptSnapshot? snapshot = null) => operation switch {
        ReceiptWriteOperation.Create => ReceiptWriteRequest.Create(Ledger, snapshot ?? Snapshot()),
        ReceiptWriteOperation.Update => ReceiptWriteRequest.Update(Ledger, Receipt, Owner, snapshot ?? Snapshot()),
        _ => ReceiptWriteRequest.Delete(Ledger, Receipt, Owner)
    };
    private static Task Write(WriteFixture fixture, ReceiptWriteRequest request, CancellationToken token = default) => request.Operation switch {
        ReceiptWriteOperation.Create => fixture.Api.CreateReceiptAsync(Ledger, request, token), ReceiptWriteOperation.Update => fixture.Api.UpdateReceiptAsync(Ledger, request, token), _ => fixture.Api.DeleteReceiptAsync(Ledger, request, token)
    };
    private static HttpResponseMessage Written(ReceiptWriteOperation operation)
    {
        var response = new HttpResponseMessage(operation == ReceiptWriteOperation.Create ? HttpStatusCode.Created : HttpStatusCode.NoContent);
        if (operation == ReceiptWriteOperation.Create)
            response.Headers.TryAddWithoutValidation("Location", $"/ledgers/{Ledger:D}/receipts/{CreatedReceipt:D}");
        return response;
    }

    [Theory]
    [InlineData(ReceiptWriteOperation.Create)] [InlineData(ReceiptWriteOperation.Update)] [InlineData(ReceiptWriteOperation.Delete)]
    public async Task WriteUsesExactContractAndAcceptsEmptySuccessWithoutInventingIds(ReceiptWriteOperation operation)
    {
        var snapshot = Snapshot(); var groupId = Guid.NewGuid(); var detailId = Guid.NewGuid();
        if (operation == ReceiptWriteOperation.Update) snapshot = snapshot with { Groups = [snapshot.Groups[0] with { GroupId = groupId, Details = [snapshot.Groups[0].Details[0] with { DetailId = detailId }, snapshot.Groups[0].Details[1]] }, snapshot.Groups[0] with { CategoryId = Guid.NewGuid() }] };
        var request = WriteRequest(operation, snapshot); using var f = new WriteFixture((_, _) => Task.FromResult(Written(operation)));
        await Write(f, request);
        var sent = Assert.Single(f.Requests);
        if (operation == ReceiptWriteOperation.Delete)
        {
            Assert.Equal(HttpMethod.Delete, sent.Method);
            Assert.Equal($"/ledgers/{Ledger:D}/receipts/{Receipt:D}?revision={Owner:D}", new Uri(sent.Uri).PathAndQuery);
            Assert.Empty(sent.Body);
            Assert.Equal($"\"{request.RequestId:D}\"", sent.Key);
            Assert.Equal("old", sent.Bearer);
            return;
        }
        Assert.Equal($"\"{request.RequestId:D}\"", sent.Key);
        using var json = JsonDocument.Parse(sent.Body);
        var body = json.RootElement;
        Assert.False(body.TryGetProperty("requestId", out _)); Assert.Equal("old", sent.Bearer);
        Assert.Equal($"/ledgers/{Ledger:D}/receipts" + (operation == ReceiptWriteOperation.Create ? "" : $"/{Receipt:D}"), new Uri(sent.Uri).AbsolutePath);
        Assert.Equal(operation switch { ReceiptWriteOperation.Create => HttpMethod.Post, ReceiptWriteOperation.Update => HttpMethod.Put, _ => HttpMethod.Delete }, sent.Method);
        Assert.Equal(operation == ReceiptWriteOperation.Create ? 11 : 12, body.EnumerateObject().Count());
        Assert.False(body.GetProperty("isProvisional").GetBoolean());
        Assert.Equal("Exclusive", body.GetProperty("taxInclusionMode").GetString());
        Assert.Equal("HalfUp", body.GetProperty("taxRoundingMode").GetString());
        Assert.Equal(operation != ReceiptWriteOperation.Create, body.TryGetProperty("revision", out var revision)); if (operation != ReceiptWriteOperation.Create) Assert.Equal(Owner, revision.GetGuid());
        Assert.False(body.TryGetProperty("receiptId", out _)); Assert.False(body.TryGetProperty("totalAmount", out _));
        if (operation == ReceiptWriteOperation.Delete) return;
        Assert.Equal("2026-11-10T23:59:59", body.GetProperty("transactionAt").GetString());
        Assert.Equal("店舗", body.GetProperty("shopName").GetString());
        Assert.Equal(" 店舗 ", snapshot.ShopName);
        foreach (var field in new[] { "shopLocation", "memo", "recurrenceInterval", "recurrenceUnit" }) Assert.Equal(JsonValueKind.Null, body.GetProperty(field).ValueKind);
        var group = body.GetProperty("groups")[0]; var row = group.GetProperty("details")[0]; var other = group.GetProperty("details")[1];
        Assert.Equal(operation == ReceiptWriteOperation.Update, group.TryGetProperty("groupId", out var gid)); Assert.Equal(operation == ReceiptWriteOperation.Update, row.TryGetProperty("detailId", out var did));
        if (operation == ReceiptWriteOperation.Update)
        {
            Assert.Equal(groupId, gid.GetGuid()); Assert.Equal(detailId, did.GetGuid());
            Assert.False(body.GetProperty("groups")[1].TryGetProperty("groupId", out _));
            Assert.False(body.GetProperty("groups")[1].GetProperty("details")[0].TryGetProperty("detailId", out _));
        }
        Assert.False(other.TryGetProperty("detailId", out _)); Assert.Equal(7, row.GetProperty("displayOrder").GetInt32()); Assert.Equal(int.MinValue, row.GetProperty("unitPrice").GetInt32());
        Assert.Equal("12.50", row.GetProperty("discountRate").GetString()); Assert.Equal(JsonValueKind.Null, row.GetProperty("taxRate").ValueKind);
        Assert.Equal("0", other.GetProperty("taxRate").GetString()); Assert.Equal(Owner.ToString("D"), other.GetProperty("personIds")[0].GetString());
    }

    [Fact]
    public async Task WriteNormalizesReceiptNamesAndLocationWithoutChangingSnapshot()
    {
        var source = Snapshot();
        var group = source.Groups[0];
        var detail = group.Details[0] with { Name = " 品\r\n名  A " };
        var snapshot = source with
        {
            ShopName = " 店\r\n舗 ",
            ShopLocation = " \u2028 ",
            Groups = [group with { Details = [detail, group.Details[1]] }]
        };
        using var f = new WriteFixture((_, _) => Task.FromResult(Written(ReceiptWriteOperation.Create)));

        await Write(f, WriteRequest(ReceiptWriteOperation.Create, snapshot));

        using var json = JsonDocument.Parse(Assert.Single(f.Requests).Body);
        var body = json.RootElement;
        Assert.Equal("店舗", body.GetProperty("shopName").GetString());
        Assert.Equal(JsonValueKind.Null, body.GetProperty("shopLocation").ValueKind);
        Assert.Equal("品名  A", body.GetProperty("groups")[0].GetProperty("details")[0].GetProperty("name").GetString());
        Assert.Equal(" 店\r\n舗 ", snapshot.ShopName);
        Assert.Equal(" 品\r\n名  A ", detail.Name);
    }

    [Fact]
    public async Task WriteNormalizesMemosAtAllLevelsWithoutChangingInput()
    {
        var baseSnapshot = Snapshot();
        var group = baseSnapshot.Groups[0];
        var snapshot = baseSnapshot with {
            Memo = "",
            Groups = [group with { Memo = "", Details = [
                group.Details[0] with { Memo = "" },
                group.Details[1] with { Memo = " " }
            ] }]
        };
        using var f = new WriteFixture((_, _) => Task.FromResult(Written(ReceiptWriteOperation.Create)));
        await Write(f, WriteRequest(ReceiptWriteOperation.Create, snapshot));
        using var json = JsonDocument.Parse(Assert.Single(f.Requests).Body);
        var body = json.RootElement;
        Assert.Equal(JsonValueKind.Null, body.GetProperty("memo").ValueKind);
        Assert.Equal(JsonValueKind.Null, body.GetProperty("groups")[0].GetProperty("memo").ValueKind);
        Assert.Equal(JsonValueKind.Null, body.GetProperty("groups")[0].GetProperty("details")[0].GetProperty("memo").ValueKind);
        Assert.Equal(JsonValueKind.Null, body.GetProperty("groups")[0].GetProperty("details")[1].GetProperty("memo").ValueKind);
        Assert.Equal(" ", snapshot.Groups[0].Details[1].Memo);
        Assert.Equal("", snapshot.Memo);
        Assert.Equal("", group.Details[0].Memo ?? "");
    }

    [Theory]
    [InlineData(ReceiptWriteOperation.Create)] [InlineData(ReceiptWriteOperation.Update)] [InlineData(ReceiptWriteOperation.Delete)]
    public async Task ManualRetryKeepsFrozenBodyAndNewOperationGetsNewRequestId(ReceiptWriteOperation operation)
    {
        var snapshot = Snapshot(); var people = new[] { Owner }; var rows = new[] { snapshot.Groups[0].Details[0] with { PersonIds = people } }; var groups = new[] { snapshot.Groups[0] with { Details = rows } };
        snapshot = snapshot with { Groups = groups }; var request = WriteRequest(operation, snapshot); var calls = 0;
        using var f = new WriteFixture((_, _) => ++calls == 1 ? throw new IOException("synthetic") : Task.FromResult(Written(operation)));
        var error = await Assert.ThrowsAsync<ReceiptWriteUncertainException>(() => Write(f, request)); Assert.Equal(ReceiptWriteFailureKind.Connection, error.Kind); Assert.Single(f.Requests);
        people[0] = Guid.NewGuid(); rows[0] = rows[0] with { Name = "変更後" }; groups[0] = groups[0] with { Memo = "変更後" };
        await Write(f, request); Assert.Equal(f.Requests[0], f.Requests[1]); Assert.NotNull(f.Store.Current);
        var next = WriteRequest(operation, snapshot);
        Assert.NotEqual(request.RequestId, next.RequestId);
        await Write(f, next);
        Assert.NotEqual(f.Requests[1].Key, f.Requests[2].Key);
    }

    [Theory]
    [InlineData(ReceiptWriteOperation.Create)] [InlineData(ReceiptWriteOperation.Update)] [InlineData(ReceiptWriteOperation.Delete)]
    public async Task AuthenticationRefreshOnlyChangesBearerAndRecreatesContent(ReceiptWriteOperation operation)
    {
        using var f = new WriteFixture((request, _) => Task.FromResult(request.RequestUri!.AbsolutePath == "/connect/token" ? RefreshedTokens() : request.Headers.Authorization?.Parameter == "old" ? new(HttpStatusCode.Unauthorized) : Written(operation)));
        var request = WriteRequest(operation); await Write(f, request);
        Assert.Equal(3, f.Requests.Count); Assert.Equal(f.Requests[0].Body, f.Requests[2].Body); Assert.Equal(f.Requests[0].Uri, f.Requests[2].Uri);
        Assert.Equal(f.Requests[0].Key, f.Requests[2].Key);
        Assert.Equal("updated", f.Requests[2].Bearer); Assert.Equal("rotated", f.Store.Current!.RefreshToken);
    }

    [Fact]
    public async Task DeleteValidationProblemIsDefiniteAndFieldSpecific()
    {
        using var fixture = new WriteFixture((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadRequest)
        {
            Content = new StringContent("""{"type":"https://github.com/k-o-a-b-c/monetail/blob/main/docs/specs/api/common/errors.md#invalid_input","status":400,"title":"入力不正","detail":"版が不正です。","errors":{"revision":["invalid"]}}""",
                System.Text.Encoding.UTF8, "application/problem+json")
        }));
        var exception = await Assert.ThrowsAsync<ReceiptRequestException>(() => Write(fixture, WriteRequest(ReceiptWriteOperation.Delete)));
        Assert.Equal("invalid_input", exception.Code);
        Assert.Equal("revision", exception.Field);
    }

    private sealed class WriteFixture : IDisposable
    {
        private readonly HttpClient http;
        public PeopleClientTests.Store Store { get; } = new();
        public List<(HttpMethod Method, string Uri, string Body, string? Bearer, string? Key)> Requests { get; } = [];
        public MonetailApiClient Api { get; }
        public WriteFixture(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> respond)
        {
            var endpoint = ApiEndpoint.Parse("https://synthetic-write.example");
            http = new(new Handler(async (request, token) => {
                Requests.Add((request.Method, request.RequestUri!.OriginalString, request.Content is null ? "" : await request.Content.ReadAsStringAsync(token), request.Headers.Authorization?.Parameter, request.Headers.TryGetValues("Idempotency-Key", out var keys) ? keys.Single() : null));
                return await respond(request, token);
            }));
            Api = new MonetailApiClient(new(new AuthenticationApiClient(endpoint, http, "monetail-windows"), endpoint, Store), http);
        }
        public void Dispose() => http.Dispose();
    }
}
