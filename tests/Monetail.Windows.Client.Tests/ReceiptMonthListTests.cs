using System.IO.Compression;
using System.Net;
using System.Text;
using System.Text.Json;
using Monetail.Windows.Authentication;
using Monetail.Windows.Client.Ledgers;
using Monetail.Windows.Client.Transport;
using Xunit;

namespace Monetail.Windows.Client.Tests;

public sealed partial class ReceiptsClientTests
{
    [Theory]
    [InlineData(0)] [InlineData(100)] [InlineData(301)]
    public async Task MonthReadsAllMatchingRowsInOneRequest(int count)
    {
        var rows = Enumerable.Range(0, count).Select(_ => Summary(Guid.NewGuid())).ToArray();
        using var f = new Fixture(request =>
        {
            var fields = Query(request);
            Assert.Equal(4, fields.Count);
            Assert.Equal("2026-11", fields["month"]);
            Assert.Equal(Owner.ToString("D"), fields["ownerPersonId"]);
            Assert.Equal(Payment.ToString("D"), fields["paymentMethodId"]);
            Assert.Equal(" ＡＢＣ+& ", fields["q"]);
            Assert.Equal(new[] { "zstd", "identity" }, request.Headers.AcceptEncoding.Select(item => item.Value));
            return Json(Page(rows));
        });
        var result = await f.Api.ListReceiptsAsync(Ledger, new("2026-11", Owner, Payment, " ＡＢＣ+& "));
        Assert.Equal(rows, result.Receipts);
        Assert.Null(result.NextCursor);
        Assert.Single(f.Requests);
    }

    [Theory]
    [InlineData("")] [InlineData("opaque")]
    public void MonthRejectsAnyCursorBeforeSending(string cursor) =>
        Assert.Equal("cursor", Assert.Throws<ReceiptInputException>(() => new ReceiptListQuery("2026-11", cursor: cursor)).Field);

    [Theory]
    [InlineData("missing")] [InlineData("empty")] [InlineData("next")]
    public async Task MonthRequiresAnExplicitNullNextCursor(string kind)
    {
        using var f = new Fixture(_ => kind == "missing" ? Json(new { receipts = new[] { Summary() } })
            : Json(Page(cursor: kind == "empty" ? "" : "next")));
        await Assert.ThrowsAsync<ApiConnectionException>(() => f.Api.ListReceiptsAsync(Ledger, new("2026-11")));
        Assert.Single(f.Requests);
    }

    [Theory]
    [InlineData("month", "exact")] [InlineData("month", "declared-over")] [InlineData("month", "chunked-over")]
    [InlineData("month", "expanded-over")] [InlineData("month", "interrupted")] [InlineData("month", "length-mismatch")] [InlineData("month", "broken-zstd")]
    [InlineData("suggestions", "exact")] [InlineData("suggestions", "chunked-over")] [InlineData("suggestions", "expanded-over")]
    [InlineData("suggestions", "interrupted")] [InlineData("autofill", "expanded-exact")] [InlineData("autofill", "declared-over")]
    [InlineData("autofill", "broken-zstd")] [InlineData("autofill", "length-mismatch")]
    [InlineData("detail", "expanded-exact")] [InlineData("detail", "expanded-over")]
    public async Task ReceiptReadsCheckTheWholeResponseBeforeReturningValues(string operation, string mode)
    {
        const int limit = 16 * 1024 * 1024;
        var json = operation == "month" ? JsonSerializer.SerializeToUtf8Bytes(Page(), BusinessResponseJson.Options)
            : operation == "detail" ? JsonSerializer.SerializeToUtf8Bytes(Detail(), BusinessResponseJson.Options)
            : Encoding.UTF8.GetBytes(HistoryResponseBody(operation));
        var bytes = new byte[mode switch { "exact" or "expanded-exact" => limit, "interrupted" or "length-mismatch" or "broken-zstd" => 1024, _ => limit + 1 }];
        Array.Fill(bytes, (byte)' ');
        json.CopyTo(bytes, 0);
        using var f = new Fixture(request =>
        {
            Assert.Equal(new[] { "zstd", "identity" }, request.Headers.AcceptEncoding.Select(item => item.Value));
            HttpContent content;
            if (mode is "expanded-over" or "expanded-exact")
            {
                using var output = new MemoryStream();
                using (var zstd = new ZstandardStream(output, CompressionLevel.Fastest, leaveOpen: true))
                    zstd.Write(bytes);
                content = new ByteArrayContent(output.ToArray());
                content.Headers.ContentEncoding.Add("zstd");
            }
            else if (mode is "chunked-over" or "interrupted")
                content = new StreamContent(new ChunkStream(bytes, mode == "interrupted" ? 257 : int.MaxValue));
            else
                content = new ByteArrayContent(bytes);
            content.Headers.ContentType = new("application/json");
            if (mode == "broken-zstd")
                content.Headers.ContentEncoding.Add("zstd");
            if (mode == "length-mismatch")
                content.Headers.ContentLength = bytes.Length + 1;
            return new(HttpStatusCode.OK) { Content = content };
        });

        if (mode is "exact" or "expanded-exact")
        {
            if (operation == "month")
                Assert.Equal(Receipt, Assert.Single((await f.Api.ListReceiptsAsync(Ledger, new("2026-11"))).Receipts).ReceiptId);
            else if (operation == "detail")
                Assert.Equal(Receipt, (await f.Api.GetReceiptAsync(Ledger, Receipt)).ReceiptId);
            else if (operation == "suggestions")
                Assert.Equal(" 店舗 ", Assert.Single((await f.Api.GetReceiptSuggestionsAsync(Ledger, new(ReceiptSuggestionKind.ShopName))).Suggestions));
            else
                Assert.Equal(new(null, null, null, null), await f.Api.GetReceiptAutofillAsync(Ledger, new("店舗")));
        }
        else
        {
            var error = await Assert.ThrowsAsync<ApiConnectionException>(() => operation == "month"
                ? f.Api.ListReceiptsAsync(Ledger, new("2026-11")) : Read(f, operation));
            var expected = mode is "declared-over" or "chunked-over" or "expanded-over"
                ? operation is "autofill" or "detail" ? ResponseSizeFailure.FixedResponse : ResponseSizeFailure.SearchResult
                : ResponseSizeFailure.None;
            Assert.Equal(expected, error.SizeFailure);
        }
        Assert.Single(f.Requests);
    }

    [Fact]
    public async Task MonthAcceptsAValidBusinessProblemLargerThan64KiB()
    {
        var problem = new { type = "https://github.com/k-o-a-b-c/monetail/blob/main/docs/specs/api/common/errors.md#not_found",
            status = 404, title = "未参加", detail = new string('a', 66000) };
        using var f = new Fixture(_ => new(HttpStatusCode.NotFound) { Content = new StringContent(
            JsonSerializer.Serialize(problem), Encoding.UTF8, "application/problem+json") });
        var error = await Assert.ThrowsAsync<ReceiptRequestException>(() => f.Api.ListReceiptsAsync(Ledger, new("2026-11")));
        Assert.Equal("not_found", error.Code);
        Assert.Single(f.Requests);
    }
}
