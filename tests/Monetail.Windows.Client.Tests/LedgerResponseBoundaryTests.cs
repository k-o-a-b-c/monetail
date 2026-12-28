using System.IO.Compression;
using System.Net;
using System.Text;
using System.Text.Json;
using Monetail.Windows.Authentication;
using Monetail.Windows.Client.Ledgers;
using Monetail.Windows.Client.Transport;
using Xunit;

namespace Monetail.Windows.Client.Tests;

public sealed partial class LedgerClientTests
{
    private const int MaximumLedgerResponse = 16 * 1024 * 1024;

    [Theory]
    [InlineData("application/problem+json")]
    [InlineData("application/json")]
    public async Task EmptyDeclaredJson429DoesNotConfirmCreationRejection(string media)
    {
        var keys = new List<string>();
        using var fixture = new Fixture(request =>
        {
            keys.Add(Assert.Single(request.Headers.GetValues("Idempotency-Key")));
            if (keys.Count > 1)
                return Json(new LedgerList([First], OrderRevision));

            var response = new HttpResponseMessage(HttpStatusCode.TooManyRequests) { Content = new ByteArrayContent([]) };
            response.Content.Headers.ContentType = new(media);
            return response;
        });

        var draft = new LedgerCreationDraft("再確認する家計簿");
        await Assert.ThrowsAsync<ApiConnectionException>(() => fixture.Api.CreateLedgerAsync(draft));
        Assert.Single(keys);
        Assert.Equal(First, Assert.Single((await fixture.Api.CreateLedgerAsync(draft, replay: true)).Ledgers));
        Assert.Equal(2, keys.Count);
        Assert.Equal(keys[0], keys[1]);
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("duplicate")]
    [InlineData("wrong-origin")]
    [InlineData("wrong-path")]
    [InlineData("noncanonical-path")]
    [InlineData("not-uuid")]
    [InlineData("empty-uuid")]
    [InlineData("not-in-list")]
    [InlineData("created-empty")]
    [InlineData("replay-empty")]
    public async Task AbnormalCreationSuccessKeepsTheSameRequestForExplicitReplay(string defect)
    {
        var requests = new List<(string Key, string Body)>();
        using var fixture = new Fixture(async request =>
        {
            requests.Add((Assert.Single(request.Headers.GetValues("Idempotency-Key")), await request.Content!.ReadAsStringAsync()));
            if (requests.Count > 1)
                return Json(new LedgerList([First], OrderRevision));

            var empty = defect is "created-empty" or "replay-empty";
            var response = Json(new LedgerList(empty ? [] : [First], OrderRevision));
            if (defect == "replay-empty")
                return response;
            response.StatusCode = HttpStatusCode.Created;
            var path = $"/ledgers/{First.LedgerId:D}";
            string[] locations = defect switch
            {
                "missing" => [],
                "duplicate" => [path, path],
                "wrong-origin" => ["https://other.example" + path],
                "wrong-path" => [$"/people/{First.LedgerId:D}"],
                "noncanonical-path" => ["/ledgers/../.." + path],
                "not-uuid" => ["/ledgers/wrong"],
                "empty-uuid" => [$"/ledgers/{Guid.Empty:D}"],
                "not-in-list" => [$"/ledgers/{Second.LedgerId:D}"],
                _ => [path]
            };
            if (locations.Length != 0)
                Assert.True(response.Headers.TryAddWithoutValidation("Location", locations));
            return response;
        });

        var draft = new LedgerCreationDraft("保持する家計簿");
        await Assert.ThrowsAsync<ApiConnectionException>(() => fixture.Api.CreateLedgerAsync(draft, replay: defect == "replay-empty"));
        Assert.Single(requests);
        var replayed = await fixture.Api.CreateLedgerAsync(draft, replay: true);
        Assert.Equal(First, Assert.Single(replayed.Ledgers));
        Assert.Equal(requests[0], requests[1]);
        Assert.Equal($"\"{draft.RequestId:D}\"", requests[1].Key);
        using var sent = JsonDocument.Parse(requests[1].Body);
        Assert.Equal(draft.Name, sent.RootElement.GetProperty("name").GetString());
    }

    [Theory]
    [InlineData("missing-media")]
    [InlineData("wrong-media")]
    [InlineData("wrong-charset")]
    [InlineData("unknown-string")]
    [InlineData("unknown-key")]
    [InlineData("invalid-utf8")]
    [InlineData("invalid-name")]
    public async Task MalformedLedgerJsonIsRejectedForGetCreationAndReplay(string defect)
    {
        var writes = new List<(string Key, string Body)>();
        var row = First with { Name = "ledger" };
        var json = JsonSerializer.Serialize(new { ledgers = new[] { row }, orderRevision = OrderRevision, extra = new { values = new[] { "~" } } },
            BusinessResponseJson.Options);
        using var fixture = new Fixture(async request =>
        {
            var status = HttpStatusCode.OK;
            if (request.Method == HttpMethod.Post)
            {
                writes.Add((Assert.Single(request.Headers.GetValues("Idempotency-Key")), await request.Content!.ReadAsStringAsync()));
                if (writes.Count == 1)
                    status = HttpStatusCode.Created;
            }
            var fault = writes.Count < 3 ? defect : "";
            var payload = fault switch
            {
                "unknown-string" => json.Replace("\"~\"", "\"\\uD800\""),
                "unknown-key" => json.Replace("\"values\"", "\"\\uD800\""),
                "invalid-name" => json.Replace("\"ledger\"", "\"\\uD800\""),
                _ => json
            };
            var bytes = Encoding.UTF8.GetBytes(payload);
            if (fault == "invalid-utf8")
                bytes[Array.IndexOf(bytes, (byte)'~')] = 0xff;
            var response = LedgerBody(bytes, status, null);
            response.Content.Headers.ContentType = fault switch
            {
                "missing-media" => null,
                "wrong-media" => new("text/html"),
                "wrong-charset" => new("application/json") { CharSet = "utf-16" },
                _ => new("application/json") { CharSet = "UTF-8" }
            };
            if (status == HttpStatusCode.Created)
                response.Headers.Location = new($"/ledgers/{row.LedgerId:D}", UriKind.Relative);
            return response;
        });

        var draft = new LedgerCreationDraft("ledger");
        await Assert.ThrowsAsync<ApiConnectionException>(() => fixture.Api.ListLedgersAsync());
        await Assert.ThrowsAsync<ApiConnectionException>(() => fixture.Api.CreateLedgerAsync(draft));
        Assert.Single(writes);
        await Assert.ThrowsAsync<ApiConnectionException>(() => fixture.Api.CreateLedgerAsync(draft, replay: true));
        Assert.Equal(2, writes.Count);
        var list = await fixture.Api.CreateLedgerAsync(draft, replay: true);
        Assert.Equal(row, Assert.Single(list.Ledgers));
        Assert.Equal(OrderRevision, list.OrderRevision);
        Assert.Equal(3, writes.Count);
        Assert.Equal(writes[0], writes[1]);
        Assert.Equal(writes[0], writes[2]);
        Assert.Equal($"\"{draft.RequestId:D}\"", writes[0].Key);
        using var sent = JsonDocument.Parse(writes[0].Body);
        Assert.Equal(draft.Name, sent.RootElement.GetProperty("name").GetString());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CreationUsesTheLocationIdEvenWhenItIsNotTheFirstRow(bool absolute)
    {
        using var fixture = new Fixture(_ =>
        {
            var response = Json(new LedgerList([First, Second], OrderRevision));
            response.StatusCode = HttpStatusCode.Created;
            var path = $"/ledgers/{Second.LedgerId:D}";
            response.Headers.Location = new(absolute ? "https://synthetic-api.example" + path : path, UriKind.RelativeOrAbsolute);
            return response;
        });

        var result = await fixture.Api.CreateLedgerAsync(new("家計簿"));
        Assert.Equal([First, Second], result.Ledgers);
        Assert.Equal(OrderRevision, result.OrderRevision);
        Assert.Equal((HttpMethod.Post, "/ledgers"), Assert.Single(fixture.Requests));
    }

    [Fact]
    public async Task MembershipListLargerThanThePreviousCapIsRead()
    {
        var ledgers = Enumerable.Range(0, 600).Select(_ => First with { LedgerId = Guid.NewGuid() }).ToArray();
        using var fixture = new Fixture(request =>
        {
            Assert.Equal("zstd, identity", request.Headers.AcceptEncoding.ToString());
            var bytes = JsonSerializer.SerializeToUtf8Bytes(new LedgerList(ledgers, OrderRevision), BusinessResponseJson.Options);
            Assert.True(bytes.Length > 65_536);
            return LedgerBody(bytes, HttpStatusCode.OK, "identity");
        });

        Assert.Equal(ledgers, (await fixture.Api.ListLedgersAsync()).Ledgers);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task ExactDecodedLimitIsAcceptedAndOneMoreByteIsRejected(bool compressed, bool knownLength)
    {
        var attempts = 0;
        using var fixture = new Fixture(request =>
        {
            Assert.Equal("zstd, identity", request.Headers.AcceptEncoding.ToString());
            var bytes = PaddedLedgerBody(MaximumLedgerResponse + attempts++);
            return LedgerBody(compressed ? CompressLedgerBody(bytes) : bytes, HttpStatusCode.OK,
                compressed ? "zstd" : null, knownLength);
        });

        Assert.Equal(First, Assert.Single((await fixture.Api.ListLedgersAsync()).Ledgers));
        await Assert.ThrowsAsync<ApiConnectionException>(() => fixture.Api.ListLedgersAsync());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExactCompressedWireLimitIsAcceptedAndOneMoreByteIsRejected(bool knownLength)
    {
        var attempts = 0;
        using var fixture = new Fixture(_ =>
            LedgerBody(RawZstdLedgerBody(MaximumLedgerResponse + attempts++), HttpStatusCode.OK, "zstd", knownLength));

        Assert.Equal(First, Assert.Single((await fixture.Api.ListLedgersAsync()).Ledgers));
        await Assert.ThrowsAsync<ApiConnectionException>(() => fixture.Api.ListLedgersAsync());
    }

    [Theory]
    [InlineData("plain", false)]
    [InlineData("plain", true)]
    [InlineData("truncated-zstd", false)]
    [InlineData("corrupt-zstd", false)]
    [InlineData("trailing-zstd", false)]
    public async Task IncompleteOrInvalidResponseCannotCompleteCreation(string defect, bool knownLength)
    {
        using var fixture = new Fixture(_ =>
        {
            var bytes = PaddedLedgerBody(2048);
            if (defect == "plain")
            {
                var response = new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = knownLength
                        ? new StreamContent(new MemoryStream(bytes[..^1]))
                        : new StreamContent(new ReceiptsClientTests.ChunkStream(bytes, failAfter: 300))
                };
                response.Content.Headers.ContentType = new("application/json");
                if (knownLength)
                    response.Content.Headers.ContentLength = bytes.Length;
                return response;
            }

            var zstd = CompressLedgerBody(bytes);
            zstd = defect switch
            {
                "truncated-zstd" => zstd[..^1],
                "corrupt-zstd" => [1, 2, 3, 4],
                _ => [.. zstd, 42]
            };
            return LedgerBody(zstd, HttpStatusCode.OK, "zstd");
        });

        await Assert.ThrowsAsync<ApiConnectionException>(() => fixture.Api.CreateLedgerAsync(new("作成"), replay: true));
        Assert.Single(fixture.Requests);
    }

    [Theory]
    [InlineData("gzip")]
    [InlineData("zstd, identity")]
    public async Task UnsupportedOrMultipleContentEncodingsAreRejected(string coding)
    {
        using var fixture = new Fixture(_ =>
        {
            var response = LedgerBody(PaddedLedgerBody(512), HttpStatusCode.OK, null);
            Assert.True(response.Content.Headers.TryAddWithoutValidation("Content-Encoding", coding));
            return response;
        });

        await Assert.ThrowsAsync<ApiConnectionException>(() => fixture.Api.ListLedgersAsync());
    }

    [Fact]
    public async Task CreationResponseBodyUsesTheRequestTimeout()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(25));
        using var fixture = new Fixture(_ =>
        {
            var content = new StreamContent(new StalledLedgerBody());
            content.Headers.ContentType = new("application/json");
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
        });
        await Assert.ThrowsAsync<ApiConnectionException>(() => fixture.Api.CreateLedgerAsync(new("作成"), replay: true, token: deadline.Token));
        Assert.False(deadline.IsCancellationRequested);
        Assert.Single(fixture.Requests);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CompressedCreationErrorIsClassifiedOnlyWhenItsWholeBodyFits(bool oversized)
    {
        var bytes = new byte[MaximumLedgerResponse + (oversized ? 1 : 0)];
        bytes.AsSpan().Fill((byte)' ');
        """{"type":"https://github.com/k-o-a-b-c/monetail/blob/main/docs/specs/api/common/errors.md#store_unavailable","status":503,"title":"一時停止","detail":"再試行してください。"}"""u8.CopyTo(bytes);
        using var fixture = new Fixture(_ =>
        {
            var response = LedgerBody(CompressLedgerBody(bytes), HttpStatusCode.ServiceUnavailable, "zstd", knownLength: false);
            response.Content.Headers.ContentType = new("application/problem+json");
            return response;
        });

        var error = await Record.ExceptionAsync(() => fixture.Api.CreateLedgerAsync(new("作成")));
        if (oversized)
            Assert.IsType<ApiConnectionException>(error);
        else
            Assert.Equal(HttpStatusCode.ServiceUnavailable, Assert.IsType<LedgerRequestException>(error).StatusCode);
        Assert.Single(fixture.Requests);
    }

    private static HttpResponseMessage LedgerBody(byte[] bytes, HttpStatusCode status, string? coding, bool knownLength = true)
    {
        HttpContent content = knownLength ? new ByteArrayContent(bytes) : new StreamContent(new ReceiptsClientTests.ChunkStream(bytes));
        content.Headers.ContentType = new("application/json");
        if (coding is not null)
            content.Headers.ContentEncoding.Add(coding);
        return new(status) { Content = content };
    }

    private static byte[] PaddedLedgerBody(int size)
    {
        var bytes = new byte[size];
        bytes.AsSpan().Fill((byte)' ');
        var list = new LedgerList([First], OrderRevision);
        JsonSerializer.SerializeToUtf8Bytes(list, BusinessResponseJson.Options).CopyTo(bytes, 0);
        return bytes;
    }

    private static byte[] CompressLedgerBody(byte[] bytes)
    {
        using var output = new MemoryStream();
        using (var encoder = new ZstandardStream(output, CompressionLevel.Fastest, leaveOpen: true))
            encoder.Write(bytes);
        return output.ToArray();
    }

    private sealed class StalledLedgerBody : MemoryStream
    {
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            return 0;
        }
    }

    private static byte[] RawZstdLedgerBody(int wireSize)
    {
        // 6バイトのフレームヘッダーと128個の生ブロックを使い、展開前の長さを正確に作る。
        const int blockSize = 128 * 1024;
        const int blockCount = 128;
        var header = new byte[] { 0x28, 0xb5, 0x2f, 0xfd, 0, 0x68 }; // 内容サイズなし、8 MiBウィンドウ
        var payload = PaddedLedgerBody(wireSize - header.Length - 3 * blockCount);
        var frame = new byte[wireSize];
        header.CopyTo(frame, 0);
        var position = header.Length;
        for (var offset = 0; offset < payload.Length; offset += blockSize)
        {
            var count = Math.Min(blockSize, payload.Length - offset);
            var blockHeader = (count << 3) | (offset + count == payload.Length ? 1 : 0);
            frame[position++] = (byte)blockHeader;
            frame[position++] = (byte)(blockHeader >> 8);
            frame[position++] = (byte)(blockHeader >> 16);
            payload.AsSpan(offset, count).CopyTo(frame.AsSpan(position));
            position += count;
        }
        Assert.Equal(wireSize, position);
        return frame;
    }
}
