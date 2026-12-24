using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Monetail.Windows.Client.Ledgers;
using Monetail.Windows.Client.Transport;
using Xunit;

namespace Monetail.Windows.Client.Tests;

public sealed partial class ReceiptsClientTests
{
    [Theory]
    [InlineData("legacy", 409)] [InlineData("missing-title", 409)] [InlineData("null-detail", 409)] [InlineData("status", 409)]
    [InlineData("field", 409)] [InlineData("errors", 409)] [InlineData("permissions", 409)]
    [InlineData("type-duplicate", 409)] [InlineData("unknown-duplicate", 409)] [InlineData("extension-duplicate", 409)]
    [InlineData("unicode", 409)] [InlineData("key-unicode", 409)] [InlineData("utf8", 409)] [InlineData("bom", 409)]
    [InlineData("trailing", 409)] [InlineData("media", 409)] [InlineData("charset", 409)]
    [InlineData("", 400)] [InlineData("", 403)] [InlineData("", 404)] [InlineData("", 422)] [InlineData("", 429)] [InlineData("", 503)]
    public async Task InvalidRevisionEnvelopeKeepsOriginalRequest(string variant, int status)
    {
        var payload = RecordRevisionResponse.Body(JsonSerializer.SerializeToNode(Detail()));
        using var f = new WriteFixture((_, _) => Task.FromResult(RecordRevisionResponse.Create(payload, status, variant)));
        var request = WriteRequest(ReceiptWriteOperation.Update);
        var error = await Assert.ThrowsAsync<ReceiptWriteUncertainException>(() => Write(f, request));
        Assert.Equal(ReceiptWriteFailureKind.InvalidResponse, error.Kind);
        var first = Assert.Single(f.Requests);
        await Assert.ThrowsAsync<ReceiptWriteUncertainException>(() => Write(f, request));
        Assert.Equal(first, f.Requests[1]);
    }

    [Fact]
    public async Task RevisionProblemIsNotDefinedOnCreateOrDetail()
    {
        var payload = RecordRevisionResponse.Body(JsonSerializer.SerializeToNode(Detail()));
        using var f = new WriteFixture((_, _) => Task.FromResult(RecordRevisionResponse.Create(payload)));
        var request = WriteRequest(ReceiptWriteOperation.Create);
        await Assert.ThrowsAsync<ReceiptWriteUncertainException>(() => Write(f, request));
        await Assert.ThrowsAsync<Monetail.Windows.Authentication.ApiConnectionException>(() => f.Api.GetReceiptAsync(Ledger, Receipt));
    }

    [Theory]
    [InlineData(ReceiptWriteOperation.Update)] [InlineData(ReceiptWriteOperation.Delete)]
    public async Task RevisionProblemReturnsValidatedLatestAndIgnoresOnlyUnknownExtensions(ReceiptWriteOperation operation)
    {
        var latest = JsonSerializer.SerializeToNode(Detail())!.AsObject();
        latest["other"] = 1;
        latest["groups"]![0]!["extension"] = "𠮷";
        latest["groups"]![0]!["details"]![1]!["extension"] = new JsonArray("追加");
        using var f = new WriteFixture((_, _) => Task.FromResult(RecordRevisionResponse.Create(RecordRevisionResponse.Body(latest))));
        var error = await Assert.ThrowsAsync<ReceiptRequestException>(() => Write(f, WriteRequest(operation)));
        Assert.Equal("revision_conflict", error.Code);
        Assert.Equal(HttpStatusCode.Conflict, error.StatusCode);
        Assert.Null(error.Field);
        Assert.Null(error.Permissions);
        Assert.Equal(Receipt, error.LatestReceipt!.ReceiptId);
        Assert.Equal(2, Assert.Single(error.LatestReceipt.Groups).Details.Length);
        Assert.Null(error.LatestReceipt.Groups[0].Details[0].TaxRate);
        Assert.Equal(0m, error.LatestReceipt.Groups[0].Details[1].TaxRate);
        Assert.DoesNotContain("SQL", error.ToString());
        Assert.Single(f.Requests);
    }

    [Theory]
    [InlineData(ReceiptWriteOperation.Create)] [InlineData(ReceiptWriteOperation.Update)] [InlineData(ReceiptWriteOperation.Delete)]
    public async Task RequestConflictProblemIsAConfirmedBusinessError(ReceiptWriteOperation operation)
    {
        using var f = new WriteFixture((_, _) => Task.FromResult(RequestConflictResponse.Create()));
        var request = WriteRequest(operation);
        var error = await Assert.ThrowsAsync<ReceiptRequestException>(() => Write(f, request));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, error.StatusCode); Assert.Equal("request_conflict", error.Code);
        Assert.Null(error.Field); Assert.Null(error.LatestReceipt); Assert.Null(error.Permissions);
        Assert.DoesNotContain("内部接続情報", error.ToString()); Assert.Single(f.Requests); Assert.NotNull(f.Store.Current);
    }

    [Theory]
    [InlineData("trailing")] [InlineData("unicode")] [InlineData("duplicate")] [InlineData("duplicate-value")]
    public async Task LargeChunkedLatestRejectsLateCorruptionAndRetainsKey(string variant)
    {
        var latest = JsonSerializer.SerializeToNode(Detail())!;
        latest["memo"] = new string('x', 70000);
        latest["groups"]![0]!["details"]![1]!["future"] = new JsonObject { ["inner"] = "marker" };
        var text = RecordRevisionResponse.Body(latest).ToJsonString();
        text = variant switch
        {
            "unicode" => text.Replace("marker", "\\uD800"),
            "duplicate" => text.Replace("\"future\":", "\"future\":null,\"future\":"),
            "duplicate-value" => text.Replace("\"inner\":", "\"inner\":0,\"inner\":"),
            _ => text + "]"
        };
        var bytes = System.Text.Encoding.UTF8.GetBytes(text);
        using var f = new WriteFixture((_, _) => Task.FromResult(RecordRevisionResponse.WithContent(new StreamContent(new ChunkStream(bytes)))));
        var request = WriteRequest(ReceiptWriteOperation.Delete);
        await Assert.ThrowsAsync<ReceiptWriteUncertainException>(() => Write(f, request));
        var first = Assert.Single(f.Requests);
        await Assert.ThrowsAsync<ReceiptWriteUncertainException>(() => Write(f, request));
        Assert.Equal(first, f.Requests[1]);
    }
}
