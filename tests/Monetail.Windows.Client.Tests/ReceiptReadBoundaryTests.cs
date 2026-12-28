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
    [InlineData("list", null)] [InlineData("list", "null")] [InlineData("list", "\"false\"")] [InlineData("list", "0")]
    [InlineData("detail", null)] [InlineData("detail", "null")] [InlineData("detail", "\"false\"")] [InlineData("detail", "0")]
    public async Task ReceiptResponseRequiresAProvisionalBoolean(string operation, string? json)
    {
        var payload = JsonSerializer.SerializeToNode(operation == "list" ? Page() : Detail(),
            new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
        var receipt = operation == "list" ? payload["receipts"]![0]!.AsObject() : payload.AsObject();
        if (json is null)
            receipt.Remove("isProvisional");
        else
            receipt["isProvisional"] = JsonNode.Parse(json);
        using var f = new Fixture(_ => Json(payload));

        await Assert.ThrowsAsync<ApiConnectionException>(() => Read(f, operation));
        Assert.Single(f.Requests);
    }

    [Fact]
    public async Task ReceiptDetailMatchesUppercaseJsonIdsByValue()
    {
        var payload = JsonSerializer.SerializeToNode(Detail())!;
        payload["receiptId"] = Receipt.ToString("D").ToUpperInvariant();
        payload["groups"]![0]!["details"]![1]!["personIds"]![0] = Owner.ToString("D").ToUpperInvariant();
        using var fixture = new Fixture(_ => Json(payload));
        var result = await fixture.Api.GetReceiptAsync(Ledger, Receipt);
        Assert.Equal(Receipt, result.ReceiptId);
        Assert.Equal(Owner, Assert.Single(result.Groups[0].Details[1].PersonIds));
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task ValidHundredRowsExceeding64KiBAreReadWithAndWithoutContentLength(bool chunked)
    {
        var rows = Enumerable.Range(0, 100).Select(_ => Summary(Guid.NewGuid()) with { ShopName = new string('店', 100), ShopLocation = new string('地', 100), Memo = new string('記', 1000) }).ToArray();
        var bytes = JsonSerializer.SerializeToUtf8Bytes(Page(rows), new JsonSerializerOptions(JsonSerializerDefaults.Web)); Assert.True(bytes.Length > 65536);
        using var f = new Fixture(_ =>
        {
            HttpContent content = chunked ? new StreamContent(new ChunkStream(bytes)) : new ByteArrayContent(bytes);
            content.Headers.ContentType = new("application/json");
            return new(HttpStatusCode.OK) { Content = content };
        });
        var result = await f.Api.ListReceiptsAsync(Ledger, new("all")); Assert.Equal(100, result.Receipts.Length);
        Assert.Equal(rows.Select(r => r.ReceiptId), result.Receipts.Select(r => r.ReceiptId)); Assert.Equal(rows[99].Memo, result.Receipts[99].Memo); Assert.Single(f.Requests);
    }

    [Fact]
    public async Task LargeDetailDoesNotIntroduceAMemoOrChildCountLimit()
    {
        var payload = JsonSerializer.SerializeToNode(Detail())!; payload["memo"] = new string('記', 100000);
        var line = payload["groups"]![0]!["details"]![0]!.DeepClone(); var details = new JsonArray();
        for (var i = 0; i < 150; i++) { var copy = line.DeepClone(); copy["detailId"] = Guid.NewGuid(); details.Add(copy); }
        payload["groups"]![0]!["details"] = details;
        using var f = new Fixture(_ => Json(payload)); var result = await f.Api.GetReceiptAsync(Ledger, Receipt);
        Assert.Equal(100000, result.Memo!.Length); Assert.Equal(150, result.Groups[0].Details.Length);
    }

    [Theory]
    [InlineData("list")] [InlineData("suggestions")]
    public async Task CountsOverContractLimitAreRejectedRatherThanTruncated(string kind)
    {
        using var f = new Fixture(_ => Json(kind == "list" ? Page(Enumerable.Range(0, 101).Select(_ => Summary(Guid.NewGuid())).ToArray()) :
            (object)new { suggestions = Enumerable.Range(0, 101).Select(i => i.ToString()).ToArray(), hasMore = true }));
        await Assert.ThrowsAsync<ApiConnectionException>(() => Read(f, kind)); Assert.Single(f.Requests);
    }

    [Theory]
    [InlineData("list")] [InlineData("detail")] [InlineData("suggestions")] [InlineData("autofill")]
    public async Task EmptyResultsAndNullableCompletionRemainTyped(string operation)
    {
        var detail = JsonSerializer.SerializeToNode(Detail())!; detail["groups"] = new JsonArray();
        using var f = new Fixture(_ => Json(operation switch {
            "list" => Page([]), "detail" => detail, "suggestions" => new { suggestions = Array.Empty<string>(), hasMore = false },
            _ => new { shopLocation = (string?)null, paymentMethodId = (Guid?)null, taxInclusionMode = (string?)null, taxRoundingMode = (string?)null }
        }));
        switch (operation) {
            case "list": var page = await f.Api.ListReceiptsAsync(Ledger, new("all")); Assert.Empty(page.Receipts); Assert.Null(page.NextCursor); break;
            case "detail": Assert.Empty((await f.Api.GetReceiptAsync(Ledger, Receipt)).Groups); break;
            case "suggestions": Assert.Empty((await f.Api.GetReceiptSuggestionsAsync(Ledger, new(ReceiptSuggestionKind.ShopName))).Suggestions); break;
            default: Assert.Equal(new(null, null, null, null), await f.Api.GetReceiptAutofillAsync(Ledger, new("店舗"))); break;
        }
    }

    [Theory]
    [InlineData("list", "missing")] [InlineData("list", "nullRows")] [InlineData("list", "duplicateId")] [InlineData("list", "offset")]
    [InlineData("list", "fractional")] [InlineData("list", "uuidN")] [InlineData("list", "duplicateProperty")]
    [InlineData("detail", "missing")] [InlineData("detail", "missingNull")] [InlineData("detail", "nullGroup")] [InlineData("detail", "nullLine")]
    [InlineData("detail", "paddedUuid")] [InlineData("detail", "uuidNumber")]
    [InlineData("detail", "wrongReceipt")] [InlineData("detail", "duplicatePerson")] [InlineData("detail", "decimalNumber")]
    [InlineData("detail", "decimalPrecision")] [InlineData("detail", "decimalWhitespace")] [InlineData("detail", "fractionalQuantity")]
    [InlineData("detail", "taxMode")] [InlineData("detail", "rounding")] [InlineData("detail", "wrongCase")] [InlineData("detail", "period")] [InlineData("detail", "occurrence")]
    [InlineData("detail", "expense")]
    [InlineData("suggestions", "missing")] [InlineData("suggestions", "nullName")] [InlineData("suggestions", "duplicateName")] [InlineData("suggestions", "hasMoreString")]
    [InlineData("autofill", "missing")] [InlineData("autofill", "emptyId")] [InlineData("autofill", "taxMode")] [InlineData("autofill", "legacyTaxMode")]
    [InlineData("suggestions", "empty")] [InlineData("suggestions", "blank")] [InlineData("suggestions", "inconsistentMore")]
    [InlineData("autofill", "period")] [InlineData("autofill", "missingTax")]
    [InlineData("autofill", "emptyLocation")] [InlineData("autofill", "longLocation")]
    public async Task InvalidJsonOrWireTypesDoNotBecomeUsableData(string operation, string error)
    {
        JsonNode payload = JsonSerializer.SerializeToNode(operation switch {
            "list" => Page(), "detail" => Detail(), "suggestions" => new { suggestions = new[] { "候補" }, hasMore = false },
            _ => new { shopLocation = (string?)null, paymentMethodId = (Guid?)Payment, taxInclusionMode = "Inclusive", taxRoundingMode = "Floor" }
        }, new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
        if (error == "missing") payload.AsObject().Remove(operation switch { "list" => "nextCursor", "detail" => "revision", "suggestions" => "hasMore", _ => "paymentMethodId" });
        else if (operation == "list") switch (error) {
            case "nullRows": payload["receipts"] = null; break;
            case "duplicateId": payload["receipts"]!.AsArray().Add(payload["receipts"]![0]!.DeepClone()); break;
            case "offset": payload["receipts"]![0]!["transactionAt"] = "2026-11-10T23:59:59Z"; break;
            case "fractional": payload["receipts"]![0]!["totalAmount"] = 1.5; break;
            case "uuidN": payload["receipts"]![0]!["receiptId"] = Receipt.ToString("N"); break;
        }
        else if (operation == "detail") {
            var line = payload["groups"]![0]!["details"]![0]!;
            switch (error) {
                case "missingNull": payload.AsObject().Remove("shopLocation"); break;
                case "nullGroup": payload["groups"]![0] = null; break;
                case "nullLine": payload["groups"]![0]!["details"]![0] = null; break;
                case "paddedUuid": line["detailId"] = $" {Guid.NewGuid():D} "; break;
                case "uuidNumber": line["detailId"] = 42; break;
                case "wrongReceipt": payload["receiptId"] = Guid.NewGuid(); break;
                case "duplicatePerson": line["personIds"] = new JsonArray(Owner.ToString(), Owner.ToString()); break;
                case "decimalNumber": line["taxRate"] = 0; break;
                case "decimalPrecision": line["discountRate"] = "0.12345678901234567890123456789"; break;
                case "decimalWhitespace": line["discountRate"] = " 1 "; break;
                case "fractionalQuantity": line["quantity"] = 1.5; break;
                case "taxMode": payload["taxInclusionMode"] = 1; break;
                case "rounding": payload["taxRoundingMode"] = "half_up"; break;
                case "wrongCase": payload["taxRoundingMode"] = "floor"; break;
                case "period": payload["recurrenceInterval"] = 1; break;
                case "expense":
                    line["expenseType"] = "Unknown";
                    break;
                case "occurrence": line["occurrenceType"] = "Unknown"; break;
            }
        }
        else if (operation == "suggestions") switch (error) {
            case "empty": payload["suggestions"]![0] = ""; break;
            case "blank": payload["suggestions"]![0] = "　\t"; break;
            case "inconsistentMore": payload["hasMore"] = true; break;
            case "nullName": payload["suggestions"]![0] = null; break;
            case "duplicateName": payload["suggestions"]!.AsArray().Add("候補"); break;
            case "hasMoreString": payload["hasMore"] = "false"; break;
        }
        else switch (error) {
            case "emptyLocation": payload["shopLocation"] = ""; break;
            case "longLocation": payload["shopLocation"] = new string('地', 101); break;
            case "emptyId": payload["paymentMethodId"] = Guid.Empty; break;
            case "taxMode": payload["taxInclusionMode"] = "0"; break;
            case "legacyTaxMode": payload["taxInclusionMode"] = 0; break;
            case "period": payload["taxRoundingMode"] = null; break;
            case "missingTax": payload.AsObject().Remove("taxRoundingMode"); break;
        }
        var text = payload.ToJsonString(); if (error == "duplicateProperty") text = text.Insert(1, "\"nextCursor\":null,");
        using var f = new Fixture(_ => new(HttpStatusCode.OK) { Content = new StringContent(text, Encoding.UTF8, "application/json") });
        await Assert.ThrowsAsync<ApiConnectionException>(() => Read(f, operation)); Assert.Single(f.Requests); Assert.NotNull(f.Store.Current);
    }

    [Theory]
    [InlineData("list", false)]
    [InlineData("detail", true)]
    public async Task RecordExtensionsAreIgnoredAtEveryLevel(string operation, bool compressed)
    {
        var node = JsonSerializer.SerializeToNode(operation == "list" ? Page() : Detail(), BusinessResponseJson.Options)!;
        node["extra"] = "新項目";
        if (operation == "list")
            node["receipts"]![0]!["extra"] = "新項目";
        else
        {
            node["groups"]![0]!["extra"] = "新項目";
            node["groups"]![0]!["details"]![0]!["extra"] = new JsonArray("値");
        }
        using var f = new Fixture(request =>
        {
            Assert.Equal(new[] { "zstd", "identity" }, request.Headers.AcceptEncoding.Select(item => item.Value));
            return HistoryResponse(HttpStatusCode.OK, Encoding.UTF8.GetBytes(node.ToJsonString()), "application/json", compressed);
        });
        await Read(f, operation);
        Assert.Single(f.Requests);
    }

    [Theory]
    [InlineData("list", "duplicate")]
    [InlineData("detail", "surrogate")]
    [InlineData("detail", "bom")]
    [InlineData("detail", "status")]
    [InlineData("list", "media")]
    [InlineData("detail", "media")]
    public async Task BadRecordEnvelopeIsNotAdopted(string operation, string defect)
    {
        var json = JsonSerializer.Serialize(operation == "list" ? Page() : Detail(), BusinessResponseJson.Options);
        if (defect == "duplicate")
            json = json.Insert(1, "\"extra\":[{\"k\":0,\"k\":0}],");
        if (defect == "surrogate")
            json = json.Replace("\"detailId\":", "\"extra\":[\"\\uD800\"],\"detailId\":", StringComparison.Ordinal);
        byte[] bytes = Encoding.UTF8.GetBytes(json);
        if (defect == "bom")
            bytes = [0xef, 0xbb, 0xbf, .. bytes];
        using var f = new Fixture(_ => HistoryResponse(defect == "status" ? HttpStatusCode.Accepted : HttpStatusCode.OK,
            bytes, defect == "media" ? "text/plain" : "application/json"));
        await Assert.ThrowsAsync<ApiConnectionException>(() => Read(f, operation));
        Assert.Single(f.Requests);
    }

    private static Task Read(Fixture f, string operation, CancellationToken token = default) => operation switch {
        "list" => f.Api.ListReceiptsAsync(Ledger, new("all"), token), "detail" => f.Api.GetReceiptAsync(Ledger, Receipt, token),
        "suggestions" => f.Api.GetReceiptSuggestionsAsync(Ledger, new(ReceiptSuggestionKind.ShopName), token), _ => f.Api.GetReceiptAutofillAsync(Ledger, new("店舗"), token)
    };
    internal sealed class ChunkStream(byte[] bytes, int failAfter = int.MaxValue) : Stream
    {
        private readonly MemoryStream inner = new(bytes);
        public override bool CanRead => true; public override bool CanSeek => false; public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException(); public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override int Read(byte[] buffer, int offset, int count) => inner.Read(buffer, offset, Math.Min(count, 257));
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token = default)
        {
            if (inner.Position >= failAfter) throw new IOException("synthetic-body-failure");
            return inner.ReadAsync(buffer[..Math.Min(buffer.Length, 257)], token);
        }
        protected override void Dispose(bool disposing) { if (disposing) inner.Dispose(); base.Dispose(disposing); }
        public override void Flush() => throw new NotSupportedException(); public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException(); public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
