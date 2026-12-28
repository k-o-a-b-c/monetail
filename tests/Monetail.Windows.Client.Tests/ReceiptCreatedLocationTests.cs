using System.Net;
using Monetail.Windows.Authentication;
using Monetail.Windows.Client.Ledgers;
using Monetail.Windows.Client.Transport;
using Xunit;

namespace Monetail.Windows.Client.Tests;

public sealed partial class ReceiptsClientTests
{
    private static readonly Guid CreatedReceipt = Guid.CreateVersion7();

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReceiptCreateReturnsOnlyTheIdFromTheServerLocation(bool absolute)
    {
        var path = $"/ledgers/{Ledger:D}/receipts/{CreatedReceipt:D}";
        using var fixture = new WriteFixture((_, _) =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.Created);
            response.Headers.TryAddWithoutValidation("Location", absolute ? "https://synthetic-write.example" + path : path);
            return Task.FromResult(response);
        });
        var request = WriteRequest(ReceiptWriteOperation.Create);

        Assert.Equal(CreatedReceipt, await fixture.Api.CreateReceiptAsync(Ledger, request));
        Assert.Null(request.ReceiptId);
        var initial = Assert.Single(fixture.Requests);
        Assert.Equal(HttpMethod.Post, initial.Method);
        Assert.Equal(CreatedReceipt, await fixture.Api.CreateReceiptAsync(Ledger, request));
        Assert.Equal(2, fixture.Requests.Count);
        Assert.Equal(initial, fixture.Requests[1]);
    }

    [Fact]
    public async Task ReceiptCreateWithValidLocationStillRequiresCompleteEmptyBody()
    {
        using var fixture = new WriteFixture((_, _) =>
        {
            var response = Written(ReceiptWriteOperation.Create);
            response.Content = new StreamContent(new ChunkStream([], failAfter: 0));
            return Task.FromResult(response);
        });

        var request = WriteRequest(ReceiptWriteOperation.Create);
        var failure = await Assert.ThrowsAsync<ReceiptWriteUncertainException>(() => fixture.Api.CreateReceiptAsync(Ledger, request));
        Assert.Equal(ReceiptWriteFailureKind.Connection, failure.Kind);
        Assert.Single(fixture.Requests);
    }

    [Fact]
    public async Task ReceiptCreateDoesNotReturnTheNewIdAfterAuthenticationChanged()
    {
        var arrived = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var reply = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var fixture = new WriteFixture((_, _) =>
        {
            arrived.SetResult();
            return reply.Task;
        });

        var pending = fixture.Api.CreateReceiptAsync(Ledger, WriteRequest(ReceiptWriteOperation.Create));
        await arrived.Task.WaitAsync(TimeSpan.FromSeconds(5));
        fixture.Store.Current = new("other", "other-refresh", DateTimeOffset.UtcNow.AddMinutes(10));
        reply.SetResult(Written(ReceiptWriteOperation.Create));

        await Assert.ThrowsAsync<AuthenticationContextChangedException>(() => pending);
        Assert.Single(fixture.Requests);
        Assert.Equal("other", fixture.Store.Current?.AccessToken);
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("duplicate")]
    [InlineData("other-ledger")]
    [InlineData("other-resource")]
    [InlineData("other-origin")]
    [InlineData("empty-id")]
    [InlineData("short-id")]
    [InlineData("query")]
    public async Task ReceiptCreateWithInvalidLocationKeepsTheOriginalRequestForExplicitRetry(string error)
    {
        var path = $"/ledgers/{Ledger:D}/receipts/{CreatedReceipt:D}";
        var calls = 0;
        using var fixture = new WriteFixture((_, _) =>
        {
            if (++calls != 1)
                return Task.FromResult(Written(ReceiptWriteOperation.Create));

            var response = new HttpResponseMessage(HttpStatusCode.Created);
            string[] values = error switch
            {
                "missing" => [],
                "duplicate" => [path, path],
                "other-ledger" => [$"/ledgers/{Guid.NewGuid():D}/receipts/{CreatedReceipt:D}"],
                "other-resource" => [$"/ledgers/{Ledger:D}/transfers/{CreatedReceipt:D}"],
                "other-origin" => ["https://other.example" + path],
                "empty-id" => [$"/ledgers/{Ledger:D}/receipts/{Guid.Empty:D}"],
                "short-id" => [$"/ledgers/{Ledger:D}/receipts/{CreatedReceipt:N}"],
                "query" => [path + "?unexpected=1"],
                _ => throw new ArgumentOutOfRangeException(nameof(error))
            };
            if (values.Length != 0)
                response.Headers.TryAddWithoutValidation("Location", values);
            return Task.FromResult(response);
        });
        var request = WriteRequest(ReceiptWriteOperation.Create);

        var failure = await Assert.ThrowsAsync<ReceiptWriteUncertainException>(() => fixture.Api.CreateReceiptAsync(Ledger, request));
        Assert.Equal(ReceiptWriteFailureKind.InvalidResponse, failure.Kind);
        var initial = Assert.Single(fixture.Requests);
        Assert.Equal(CreatedReceipt, await fixture.Api.CreateReceiptAsync(Ledger, request));
        Assert.Equal(2, fixture.Requests.Count);
        Assert.Equal(initial, fixture.Requests[1]);
    }
}
