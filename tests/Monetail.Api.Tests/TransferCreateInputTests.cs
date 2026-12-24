using System.Net.Http.Json;
using System.Text;
using System.Text.Json.Nodes;
using Xunit;
using static Monetail.Api.Tests.RecordApiTestData;

namespace Monetail.Api.Tests;

public sealed partial class TransferCreateApiTests
{
    [Theory]
    [InlineData("amount", "0")] [InlineData("amount", "-1")] [InlineData("amount", "2147483648")]
    [InlineData("amount", "1.0")] [InlineData("amount", "1e1")] [InlineData("amount", "\"1\"")] [InlineData("amount", "null")] [InlineData("amount", "true")]
    [InlineData("name", "null")] [InlineData("name", "5")] [InlineData("name", "[]")]
    [InlineData("memo", "false")] [InlineData("memo", "{}")]
    [InlineData("transactionAt", "null")] [InlineData("transactionAt", "123")]
    [InlineData("transactionAt", "\"2026-11-10T12:34:56Z\"")] [InlineData("transactionAt", "\"2026-11-10T12:34:56+09:00\"")]
    [InlineData("transactionAt", "\"2026-11-10T12:34:56.001\"")] [InlineData("transactionAt", "\"2026-02-29T00:00:00\"")]
    [InlineData("transactionAt", "\"2026-11-10 12:34:56\"")]
    [InlineData("requestId", "null")] [InlineData("requestId", "\"00000000-0000-0000-0000-000000000000\"")]
    [InlineData("fromPaymentMethodId", "null")] [InlineData("fromPaymentMethodId", "\"bad\"")]
    [InlineData("toPaymentMethodId", "[]")] [InlineData("toPaymentMethodId", "\"00000000-0000-0000-0000-000000000000\"")]
    public async Task TransferCreateRejectsInvalidScalarValuesAndTypes(string field, string raw)
    {
        await using var f = await RecordApiFixture.Create(); var input = TransferInput(f); input[field] = JsonNode.Parse(raw); var before = f.Snapshot();
        var error = await TransferCreateError(f, input, 400);
        if (field == "requestId")
            Assert.NotNull(error["errors"]?["Idempotency-Key"]);
        else
        {
            Assert.Equal("invalid_input", error["code"]!.GetValue<string>());
            Assert.Equal(field, error["field"]!.GetValue<string>());
        }
        Assert.Equal(before, f.Snapshot());
    }

    [Theory]
    [InlineData("requestId")] [InlineData("transactionAt")] [InlineData("name")] [InlineData("fromPaymentMethodId")] [InlineData("toPaymentMethodId")] [InlineData("amount")] [InlineData("memo")]
    public async Task TransferCreateRequiresEveryDeclaredPropertyIncludingNullableMemo(string field)
    {
        await using var f = await RecordApiFixture.Create(); var input = TransferInput(f); input.Remove(field); var before = f.Snapshot();
        var error = await TransferCreateError(f, input, 400);
        if (field == "requestId")
            Assert.NotNull(error["errors"]?["Idempotency-Key"]);
        else
        {
            Assert.Equal("invalid_input", error["code"]!.GetValue<string>());
            Assert.Equal(field, error["field"]!.GetValue<string>());
        }
        Assert.Equal(before, f.Snapshot());
    }

    [Theory]
    [InlineData("extra")] [InlineData("duplicate")] [InlineData("array")] [InlineData("malformed")]
    public async Task TransferCreateStrictJsonRejectsUnknownDuplicateAndMalformedBodies(string kind)
    {
        await using var f = await RecordApiFixture.Create(); var input = TransferInput(f);
        f.Client.DefaultRequestHeaders.Add("Idempotency-Key", $"\"{input["requestId"]!.GetValue<string>()}\"");
        input.Remove("requestId");
        var text = input.ToJsonString();
        text = kind switch { "extra" => text[..^1] + ",\"revision\":null}", "duplicate" => text[..^1] + ",\"name\":\"duplicate\"}", "array" => "[]", "malformed" => "{bad", _ => text };
        using var content = new StringContent(text, Encoding.UTF8, "application/json");
        var before = f.Snapshot();
        using var response = await f.Client.PostAsync(TransferRoot(f), content); Assert.Equal(400, (int)response.StatusCode);
        var error = (await response.Content.ReadFromJsonAsync<JsonObject>())!; Assert.Equal("invalid_input", error["code"]!.GetValue<string>()); Assert.Equal(before, f.Snapshot());
    }

    [Fact]
    public async Task TransferJsonRejectsInvalidEncodingAndAcceptsAnEscapedSurrogatePair()
    {
        await using var f = await RecordApiFixture.Create();
        var input = TransferInput(f);
        input["name"] = "NAME_MARKER";
        f.Client.DefaultRequestHeaders.Add("Idempotency-Key", $"\"{input["requestId"]!.GetValue<string>()}\"");
        input.Remove("requestId");
        var json = input.ToJsonString();
        var bytes = Encoding.UTF8.GetBytes(json);
        var before = f.Snapshot();
        var invalid = new (byte[] Body, string? Charset)[]
        {
            ([0xEF, 0xBB, 0xBF, .. bytes], null),
            (bytes, "utf-16"),
            (Encoding.UTF8.GetBytes(json.Replace("NAME_MARKER", "\\uD800")), null),
            (Encoding.UTF8.GetBytes(json.Replace("NAME_MARKER", "\\uDC00")), null)
        };
        foreach (var (body, charset) in invalid)
        {
            using var content = new ByteArrayContent(body);
            content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/json") { CharSet = charset };
            using var response = await f.Client.PostAsync(TransferRoot(f), content);
            Assert.Equal(400, (int)response.StatusCode);
            var error = await response.Content.ReadFromJsonAsync<JsonObject>();
            Assert.Equal("invalid_input", error?["code"]?.GetValue<string>());
            Assert.Null(error?["field"]);
            Assert.Equal(before, f.Snapshot());
        }

        using var accepted = await f.Client.PostAsync(TransferRoot(f),
            new StringContent(json.Replace("NAME_MARKER", "ASCII日本語\\uD83D\\uDE00"), Encoding.UTF8, "application/json"));
        Assert.Equal(201, (int)accepted.StatusCode);
        var detail = await ReadTransfer(f.Client, accepted.Headers.Location!.OriginalString);
        Assert.Equal("ASCII日本語😀", detail["name"]!.GetValue<string>());
    }

    [Fact]
    public async Task TransferCreateRejectsSamePaymentOnBothSides()
    {
        await using var f = await RecordApiFixture.Create(); var input = TransferInput(f); input["toPaymentMethodId"] = input["fromPaymentMethodId"]!.GetValue<string>(); var before = f.Snapshot();
        Assert.Equal("toPaymentMethodId", (await TransferCreateError(f, input, 400))["field"]!.GetValue<string>()); Assert.Equal(before, f.Snapshot());
    }
}
