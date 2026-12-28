using System.Net;
using System.Text;
using Monetail.Windows.Client.Ledgers;
using Monetail.Windows.Client.Transport;
using Xunit;

namespace Monetail.Windows.Client.Tests;

public sealed partial class ReceiptsClientTests
{
    [Theory]
    [InlineData(ReceiptWriteOperation.Create)]
    [InlineData(ReceiptWriteOperation.Update)]
    public async Task ReceiptSendsExactly65536Utf8BytesButRejectsOneMoreBeforeRefresh(ReceiptWriteOperation operation)
    {
        const int limit = 65_536;
        const string memo = "金額😀\"\\";
        var snapshot = Snapshot();
        var group = snapshot.Groups[0];
        var row = group.Details[0];
        ReceiptSnapshot Input(Guid[] people, string padding) => snapshot with
        {
            Memo = memo + padding,
            Groups = [group with { Details = [row with { PersonIds = people }] }]
        };
        using var f = new WriteFixture((_, _) => Task.FromResult(Written(operation)));

        // 基準の実送信本文から、UUID（カンマ＋引用符込み39バイト）とASCIIの余りを足す。
        await Write(f, WriteRequest(operation, Input([Owner], "")));
        var baseline = Encoding.UTF8.GetByteCount(Assert.Single(f.Requests).Body);
        var remaining = limit - baseline;
        var people = Enumerable.Range(0, 1 + remaining / 39).Select(_ => Guid.NewGuid()).ToArray();
        var padding = new string('x', remaining % 39);
        await Write(f, WriteRequest(operation, Input(people, padding)));
        Assert.Equal(limit, Encoding.UTF8.GetByteCount(f.Requests[1].Body));

        f.Requests.Clear();
        f.Store.Current = new("expired", "refresh", DateTimeOffset.UtcNow.AddMinutes(-1));
        var error = await Assert.ThrowsAsync<ReceiptRequestException>(() => Write(f, WriteRequest(operation, Input(people, padding + "x"))));
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, error.StatusCode);
        Assert.Empty(f.Requests);
        Assert.Equal("refresh", f.Store.Current!.RefreshToken);
    }

    [Theory]
    [InlineData(ReceiptWriteOperation.Create, 413)]
    [InlineData(ReceiptWriteOperation.Update, 413)]
    [InlineData(ReceiptWriteOperation.Create, 415)]
    [InlineData(ReceiptWriteOperation.Update, 415)]
    public async Task ReceiptWriteReturnsATypedBoundaryRefusal(ReceiptWriteOperation operation, int status)
    {
        using var f = new WriteFixture((_, _) => Task.FromResult(new HttpResponseMessage((HttpStatusCode)status)
        {
            Content = new StringContent("<html>boundary</html>", Encoding.UTF8, "text/html")
        }));
        var error = await Assert.ThrowsAsync<ReceiptRequestException>(() => Write(f, WriteRequest(operation)));
        Assert.Equal((HttpStatusCode)status, error.StatusCode);
        Assert.Single(f.Requests);
    }
}

public sealed partial class TransfersClientTests
{
    [Theory]
    [InlineData(TransferWriteOperation.Create, 413)]
    [InlineData(TransferWriteOperation.Update, 413)]
    [InlineData(TransferWriteOperation.Create, 415)]
    [InlineData(TransferWriteOperation.Update, 415)]
    public async Task TransferWriteReturnsATypedBoundaryRefusal(TransferWriteOperation operation, int status)
    {
        using var f = new TransferWriteFixture((_, _) => Task.FromResult(new HttpResponseMessage((HttpStatusCode)status)));
        var error = await Assert.ThrowsAsync<TransferRequestException>(() => TransferWrite(f, TransferRequest(operation)));
        Assert.Equal((HttpStatusCode)status, error.StatusCode);
        Assert.Single(f.Requests);
    }

    [Theory]
    [InlineData(413, "")]
    [InlineData(415, """{"extra":{"x":1,"x":2}}""")]
    public async Task TransferBoundaryWithInvalidDeclaredJsonKeepsOriginalRequest(int status, string invalid)
    {
        var calls = 0;
        using var f = new TransferWriteFixture((_, _) => Task.FromResult(++calls == 1
            ? new HttpResponseMessage((HttpStatusCode)status) { Content = new StringContent(invalid, Encoding.UTF8, "application/json") }
            : TransferWritten(TransferWriteOperation.Update)));
        var request = TransferRequest(TransferWriteOperation.Update);
        var error = await Assert.ThrowsAsync<TransferWriteUncertainException>(() => TransferWrite(f, request));
        Assert.Equal(TransferWriteFailureKind.InvalidResponse, error.Kind);
        var first = Assert.Single(f.Requests);
        await TransferWrite(f, request);
        Assert.Equal(first, f.Requests[1]);
    }
}
