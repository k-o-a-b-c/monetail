using Monetail.Windows.Authentication;
using System.Net;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using Monetail.Windows.Client.Ledgers;
using Monetail.Windows.Client.Transport;
using Xunit;

namespace Monetail.Windows.Client.Tests;

public sealed partial class TransfersClientTests
{
    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task TransferHundredValidRowsOver64KiBAreStreamedWithAndWithoutLength(bool chunked)
    {
        var rows = Enumerable.Range(0, 100).Select(_ => Summary(Guid.NewGuid()) with { Name = new string('名', 100), Memo = new string('記', 100) }).ToArray();
        var bytes = JsonSerializer.SerializeToUtf8Bytes(Page(rows, "opaque-cursor"), Web); Assert.True(bytes.Length > 65536);
        using var f = new Fixture(_ =>
        {
            HttpContent content = chunked ? new StreamContent(new ChunkStream(bytes)) : new ByteArrayContent(bytes);
            content.Headers.ContentType = new("application/json");
            return new(HttpStatusCode.OK) { Content = content };
        });
        var result = await f.Api.ListTransfersAsync(Ledger, new("all")); Assert.Equal(rows, result.Transfers); Assert.Equal("opaque-cursor", result.NextCursor); Assert.Single(f.Requests);
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task TransferDetailAcceptsValidJsonOver64KiBWithAndWithoutLength(bool chunked)
    {
        var bytes = Encoding.UTF8.GetBytes(new string(' ', 70000) + JsonSerializer.Serialize(Detail(), Web));
        using var f = new Fixture(request =>
        {
            Assert.Equal(new[] { "zstd", "identity" }, request.Headers.AcceptEncoding.Select(value => value.Value));
            HttpContent content = chunked ? new StreamContent(new ChunkStream(bytes)) : new ByteArrayContent(bytes);
            content.Headers.ContentType = new("application/json");
            return new(HttpStatusCode.OK) { Content = content };
        });
        Assert.Equal(Detail() with { Memo = null }, await f.Api.GetTransferAsync(Ledger, Transfer)); Assert.Single(f.Requests);
    }

    [Theory]
    [InlineData("suggestions", false)] [InlineData("suggestions", true)] [InlineData("autofill", false)] [InlineData("autofill", true)]
    public async Task TransferHistoryReadsLargeValidExtensionsWithAndWithoutLength(string operation, bool chunked)
    {
        var payload = Payload(operation);
        payload["extra"] = new string('名', 24000);
        var bytes = Encoding.UTF8.GetBytes(payload.ToJsonString());
        Assert.True(bytes.Length > 65536);
        using var f = new Fixture(request =>
        {
            Assert.Equal(new[] { "zstd", "identity" }, request.Headers.AcceptEncoding.Select(value => value.Value));
            HttpContent content = chunked ? new StreamContent(new ChunkStream(bytes)) : new ByteArrayContent(bytes);
            content.Headers.ContentType = new("application/json");
            return new(HttpStatusCode.OK) { Content = content };
        });
        await Read(f, operation);
        Assert.Single(f.Requests);
        Assert.NotNull(f.Store.Current);
    }

    [Theory]
    [InlineData("list")] [InlineData("detail")] [InlineData("suggestions")] [InlineData("autofill")]
    public async Task TransferBrokenBodyStreamIsConnectionFailureWithoutRetry(string operation)
    {
        using var f = new Fixture(_ => new(HttpStatusCode.OK) { Content = new StreamContent(new ChunkStream(Encoding.UTF8.GetBytes(Payload(operation).ToJsonString()), failAfter: 1)) { Headers = { ContentType = new("application/json") } } });
        await Assert.ThrowsAsync<ApiConnectionException>(() => Read(f, operation)); Assert.Single(f.Requests); Assert.NotNull(f.Store.Current);
    }

    [Theory]
    [InlineData(201)] [InlineData(204)] [InlineData(302)]
    public async Task TransferReadRejectsUnexpectedSuccessAndRedirectStatuses(int status)
    {
        using var f = new Fixture(_ => Json(Page(), (HttpStatusCode)status)); await Assert.ThrowsAsync<ApiConnectionException>(() => f.Api.ListTransfersAsync(Ledger, new("all"))); Assert.Single(f.Requests);
    }

    [Theory]
    [InlineData("list", false, false, false)]
    [InlineData("list", true, false, false)]
    [InlineData("list", false, true, false)]
    [InlineData("list", true, true, false)]
    [InlineData("list", false, true, true)]
    [InlineData("list", true, true, true)]
    [InlineData("detail", false, false, false)]
    [InlineData("reload", true, false, false)]
    [InlineData("reload", false, true, false)]
    [InlineData("detail", true, true, false)]
    [InlineData("detail", false, true, true)]
    [InlineData("suggestions", false, false, false)]
    [InlineData("suggestions", true, true, false)]
    [InlineData("suggestions", false, true, true)]
    [InlineData("autofill", true, false, false)]
    [InlineData("autofill", false, true, false)]
    [InlineData("autofill", true, true, true)]
    public async Task TransferRecordBoundsReceivedAndDecodedSuccessAndError(string operation, bool zstd, bool over, bool problem)
    {
        const int limit = 16 * 1024 * 1024;
        var bytes = new byte[limit + (over ? 1 : 0)];
        Array.Fill(bytes, (byte)' ');
        Encoding.UTF8.GetBytes(Payload(operation == "reload" ? "detail" : operation).ToJsonString()).CopyTo(bytes, 0);
        if (zstd)
        {
            using var output = new MemoryStream();
            using (var compressor = new ZstandardStream(output, CompressionLevel.Fastest, leaveOpen: true))
                compressor.Write(bytes);
            bytes = output.ToArray();
        }
        using var f = new Fixture(_ =>
        {
            // 長さが不明な本文でも受信中の上限を適用する。
            var content = new StreamContent(new ChunkStream(bytes, chunkSize: 8192));
            content.Headers.ContentType = new(problem ? "application/problem+json" : "application/json");
            if (zstd)
                content.Headers.ContentEncoding.Add("zstd");
            return new(problem ? HttpStatusCode.NotFound : HttpStatusCode.OK) { Content = content };
        });
        async Task ReadRecord()
        {
            if (operation == "list")
                Assert.Equal(Summary(), Assert.Single((await f.Api.ListTransfersAsync(Ledger, new("2026-11"))).Transfers));
            else if (operation is "suggestions" or "autofill")
                await Read(f, operation);
            else
            {
                var row = operation == "reload" ? await f.Api.ReloadTransferAsync(Ledger, Transfer) : await f.Api.GetTransferAsync(Ledger, Transfer);
                Assert.Equal(Detail() with { Memo = null }, row);
            }
        }

        if (over)
        {
            var error = await Assert.ThrowsAsync<ApiConnectionException>(ReadRecord);
            Assert.Equal(!problem && (operation is "list" or "suggestions") ? ResponseSizeFailure.SearchResult : ResponseSizeFailure.FixedResponse, error.SizeFailure);
        }
        else
            await ReadRecord();
        Assert.Single(f.Requests);
    }

    [Theory]
    [InlineData("text/plain", null)]
    [InlineData("application/json; charset=utf-16", null)]
    [InlineData("application/json", "{\"key\":1,\"key\":2}")]
    [InlineData("application/json", "\"\\ud800\"")]
    public async Task TransferRecordsRejectNonJsonMediaAndMalformedExtensions(string media, string? extension)
    {
        foreach (var operation in new[] { "list", "detail", "suggestions", "autofill" })
        {
            var body = Payload(operation).ToJsonString();
            if (extension is not null)
                body = body[..^1] + ",\"extension\":" + extension + "}";
            using var f = new Fixture(_ =>
            {
                var content = new ByteArrayContent(Encoding.UTF8.GetBytes(body));
                content.Headers.ContentType = System.Net.Http.Headers.MediaTypeHeaderValue.Parse(media);
                return new(HttpStatusCode.OK) { Content = content };
            });
            await Assert.ThrowsAsync<ApiConnectionException>(() => Read(f, operation));
            Assert.Single(f.Requests);
        }
    }

    [Theory]
    [InlineData("autofill", false)]
    [InlineData("suggestions", false)]
    [InlineData("autofill", true)]
    public async Task OnlyAutofillAcceptsAValidCompressedBusinessForbidden(string operation, bool corrupt)
    {
        using var output = new MemoryStream();
        using (var compressor = new ZstandardStream(output, CompressionLevel.Fastest, leaveOpen: true))
            compressor.Write(Encoding.UTF8.GetBytes(ForbiddenProblemResponse.Body + new string(' ', 70000)));
        using var f = new Fixture(_ =>
        {
            var content = new ByteArrayContent(corrupt ? [0x01, 0x02] : output.ToArray());
            content.Headers.ContentEncoding.Add("zstd");
            return ForbiddenProblemResponse.Create(content);
        });
        if (operation == "autofill" && !corrupt)
        {
            var error = await Assert.ThrowsAsync<TransferRequestException>(() => Read(f, operation));
            Assert.Equal(HttpStatusCode.Forbidden, error.StatusCode);
            Assert.Equal("forbidden", error.Code);
        }
        else
            await Assert.ThrowsAsync<ApiConnectionException>(() => Read(f, operation));
        Assert.Single(f.Requests);
    }

    private sealed class ChunkStream(byte[] bytes, int? failAfter = null, int chunkSize = 127) : Stream
    {
        private int position, calls;
        public override bool CanRead => true; public override bool CanSeek => false; public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException(); public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token = default)
        {
            token.ThrowIfCancellationRequested(); if (failAfter is int fail && calls++ >= fail) throw new IOException("synthetic-stream-failure");
            var count = Math.Min(chunkSize, Math.Min(buffer.Length, bytes.Length - position)); bytes.AsMemory(position, count).CopyTo(buffer); position += count; return ValueTask.FromResult(count);
        }
        public override void Flush() => throw new NotSupportedException(); public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException(); public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
