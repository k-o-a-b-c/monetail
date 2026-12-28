using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using Monetail.Windows.Authentication;
using Monetail.Windows.Client.Ledgers;
using Monetail.Windows.Client.Transport;
using Xunit;

namespace Monetail.Windows.Client.Tests;

public sealed partial class ReceiptsClientTests
{
    private static string HistoryResponseBody(string operation) => operation == "suggestions"
        ? """{"suggestions":[" 店舗 "],"hasMore":false}"""
        : """{"shopLocation":null,"paymentMethodId":null,"taxInclusionMode":null,"taxRoundingMode":null}""";

    [Theory]
    [InlineData("suggestions", true)]
    [InlineData("autofill", false)]
    public async Task HistoryAcceptsLargeValidatedExtensionsWithoutChangingKnownFields(string operation, bool compressed)
    {
        var extension = "\"extra\":{\"items\":[{\"label\":\"" + new string('あ', 24_000) + "😀\"}]},";
        var bytes = Encoding.UTF8.GetBytes(HistoryResponseBody(operation).Insert(1, extension));
        Assert.True(bytes.Length > 65536);
        using var f = new Fixture(_ => HistoryResponse(HttpStatusCode.OK, bytes, "application/json; charset=UTF-8", compressed));
        if (operation == "suggestions")
        {
            var result = await f.Api.GetReceiptSuggestionsAsync(Ledger, new(ReceiptSuggestionKind.ShopName));
            Assert.Equal(" 店舗 ", Assert.Single(result.Suggestions));
            Assert.False(result.HasMore);
        }
        else
            Assert.Equal(new(null, null, null, null), await f.Api.GetReceiptAutofillAsync(Ledger, new("店舗")));
        Assert.Single(f.Requests);
    }

    [Theory]
    [InlineData("suggestions", "nestedDuplicate")]
    [InlineData("suggestions", "badKey")]
    [InlineData("suggestions", "duplicateUnknown")]
    [InlineData("autofill", "badString")]
    [InlineData("autofill", "invalidUtf8")]
    [InlineData("autofill", "bom")]
    public async Task InvalidUnknownContentNeverBecomesAHistoryResult(string operation, string kind)
    {
        var body = HistoryResponseBody(operation);
        byte[] bytes = kind switch
        {
            "bom" => [0xef, 0xbb, 0xbf, .. Encoding.UTF8.GetBytes(body)],
            "invalidUtf8" => [.. "{\"extra\":\""u8.ToArray(), 0xff, .. "\","u8.ToArray(), .. Encoding.UTF8.GetBytes(body[1..])],
            _ => Encoding.UTF8.GetBytes(body.Insert(1, kind switch
            {
                "nestedDuplicate" => "\"extra\":[{\"x\":1,\"x\":2}],",
                "badKey" => "\"extra\":{\"\\uD800\":1},",
                "badString" => "\"extra\":[\"\\uDC00\"],",
                _ => "\"extra\":1,\"extra\":2,"
            }))
        };
        using var f = new Fixture(_ => HistoryResponse(HttpStatusCode.OK, bytes, "application/json"));
        await Assert.ThrowsAsync<ApiConnectionException>(() => Read(f, operation));
        Assert.Single(f.Requests);
    }

    [Theory]
    [InlineData("suggestions", 201, "application/json")]
    [InlineData("autofill", 204, "application/json")]
    [InlineData("autofill", 200, null)]
    [InlineData("suggestions", 200, "application/problem+json")]
    [InlineData("autofill", 200, "application/json; charset=utf-16")]
    public async Task OnlyTheDeclaredHistorySuccessIsAccepted(string operation, int status, string? media)
    {
        using var f = new Fixture(_ => HistoryResponse((HttpStatusCode)status, Encoding.UTF8.GetBytes(HistoryResponseBody(operation)), media));
        await Assert.ThrowsAsync<ApiConnectionException>(() => Read(f, operation));
        Assert.Single(f.Requests);
    }

    [Theory]
    [InlineData("suggestions", true)]
    [InlineData("autofill", false)]
    public async Task HistoryAlsoUsesTheBusinessLimitForProblemDetails(string operation, bool oversize)
    {
        const string prefix = "https://github.com/k-o-a-b-c/monetail/blob/main/docs/specs/api/common/errors.md#";
        var problem = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new { type = prefix + "not_found", status = 404, title = "未参加", detail = new string('a', 70_000) });
        using var f = new Fixture(_ =>
        {
            var response = HistoryResponse(HttpStatusCode.NotFound, problem, "application/problem+json", compressed: true);
            if (oversize)
                response.Content.Headers.ContentLength = 16 * 1024 * 1024 + 1;
            return response;
        });
        if (oversize)
        {
            var error = await Assert.ThrowsAsync<ApiConnectionException>(() => Read(f, operation));
            Assert.Equal(ResponseSizeFailure.FixedResponse, error.SizeFailure);
        }
        else
        {
            var error = await Assert.ThrowsAsync<ReceiptRequestException>(() => Read(f, operation));
            Assert.Equal("not_found", error.Code);
        }
        Assert.Single(f.Requests);
    }

    private static HttpResponseMessage HistoryResponse(HttpStatusCode status, byte[] bytes, string? media, bool compressed = false)
    {
        if (compressed)
        {
            using var output = new MemoryStream();
            using (var zstd = new ZstandardStream(output, CompressionLevel.Fastest, leaveOpen: true))
                zstd.Write(bytes);
            bytes = output.ToArray();
        }
        var content = new ByteArrayContent(bytes);
        if (compressed)
            content.Headers.ContentEncoding.Add("zstd");
        if (media is not null)
            content.Headers.ContentType = MediaTypeHeaderValue.Parse(media);
        return new(status) { Content = content };
    }
}
