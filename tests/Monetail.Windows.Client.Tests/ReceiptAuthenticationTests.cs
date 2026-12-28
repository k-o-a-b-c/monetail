using Monetail.Domain.Ledgers;
using Monetail.Windows.Authentication;
using System.Net;
using System.Text.Json.Nodes;
using Monetail.Windows.Client.Ledgers;
using Monetail.Windows.Client.Transport;
using Xunit;

namespace Monetail.Windows.Client.Tests;

public sealed partial class ReceiptsClientTests
{
    [Theory]
    [InlineData("list", "invalid_input")]
    [InlineData("detail", "invalid_cursor")]
    [InlineData("suggestions", "invalid_cursor")]
    public async Task LegacyInputCannotValidateReadResponses(string operation, string code)
    {
        using var f = new Fixture(_ => Json(new { code, field = "cursor" }, HttpStatusCode.BadRequest));
        await Assert.ThrowsAsync<ApiConnectionException>(() => Read(f, operation));
        Assert.Single(f.Requests);
        Assert.NotNull(f.Store.Current);
    }

    [Theory]
    [InlineData("first")]
    [InlineData("month")]
    [InlineData("detail")]
    [InlineData("suggestions")]
    [InlineData("autofill")]
    public async Task CursorProblemRequiresAListRequestThatActuallySentACursor(string operation)
    {
        using var f = new Fixture(_ => CursorProblemResponse.Create());
        await Assert.ThrowsAsync<ApiConnectionException>(() => operation switch
        {
            "first" => f.Api.ListReceiptsAsync(Ledger, new("all")),
            "month" => f.Api.ListReceiptsAsync(Ledger, new("2026-11")),
            _ => Read(f, operation)
        });
        Assert.Single(f.Requests);
        Assert.NotNull(f.Store.Current);
    }

    [Theory]
    [MemberData(nameof(CursorProblemResponse.InvalidCases), MemberType = typeof(CursorProblemResponse))]
    public async Task MalformedOrWrongStatusCursorResponseIsNotAConfirmedCursorFailure(string variant, int status)
    {
        using var f = new Fixture(_ => CursorProblemResponse.Create(variant, status));
        await Assert.ThrowsAsync<ApiConnectionException>(() => f.Api.ListReceiptsAsync(Ledger, new("all", cursor: "unchanged")));
        Assert.Single(f.Requests);
        Assert.NotNull(f.Store.Current);
    }

    [Fact]
    public async Task Empty503IsNotAConfirmedBusinessStoreFailure()
    {
        using var f = new Fixture(_ => new(HttpStatusCode.ServiceUnavailable));
        await Assert.ThrowsAsync<ApiConnectionException>(() => f.Api.ListReceiptsAsync(Ledger, new("all")));
        Assert.Single(f.Requests);
        Assert.NotNull(f.Store.Current);
    }

    [Theory]
    [InlineData(400, "invalid_cursor")] [InlineData(400, "invalid_input")]
    [InlineData(404, "not_found")] [InlineData(429, "rate_limited")] [InlineData(503, "store_unavailable")]
    public async Task BusinessErrorsRemainTypedAndDoNotRetryClearTokensOrExposePrivatePayload(int status, string code)
    {
        using var f = new Fixture(_ => code == "invalid_cursor" ? CursorProblemResponse.Create() : code == "invalid_input" ? InputProblemResponse.Create("cursor") : status == 503 ? StoreProblemResponse.Create() : status == 404 ? LedgerClientTests.IndividualFailure(HttpStatusCode.NotFound) : Json(new { code, field = "cursor", message = "非公開のSQLや接続情報", latest = "参照禁止", permissions = new { currentRole = "Viewer", myPersonId = Owner } }, (HttpStatusCode)status));
        var error = await Assert.ThrowsAsync<ReceiptRequestException>(() => f.Api.ListReceiptsAsync(Ledger, new("all", cursor: "unchanged")));
        Assert.Equal((HttpStatusCode)status, error.StatusCode); Assert.Equal(code, error.Code); Assert.Equal(status is 503 or 404 ? null : "cursor", error.Field);
        Assert.DoesNotContain("SQL", error.Message); Assert.Single(f.Requests); Assert.NotNull(f.Store.Current);
    }

    [Theory]
    [InlineData(400)] [InlineData(403)] [InlineData(404)] [InlineData(429)]
    public async Task ErrorBodyRetainsKnownStatus(int status)
    {
        using var f = new Fixture(_ => LedgerClientTests.IndividualFailure((HttpStatusCode)status));
        var error = await Assert.ThrowsAsync<ReceiptRequestException>(() => f.Api.ListReceiptsAsync(Ledger, new("all"))); Assert.Equal((HttpStatusCode)status, error.StatusCode); Assert.NotNull(f.Store.Current);
    }

    [Theory]
    [InlineData("list")] [InlineData("detail")] [InlineData("suggestions")] [InlineData("autofill")]
    public async Task AuthenticationRefreshKeepsTheSameReadQueryAndOnlyReplacesBearer(string operation)
    {
        using var f = new Fixture(request => request.RequestUri!.AbsolutePath == "/connect/token" ? RefreshedTokens() : request.Headers.Authorization?.Parameter == "old"
            ? new(HttpStatusCode.Unauthorized) : ReadPayload(operation));
        await Read(f, operation); Assert.Equal(3, f.Requests.Count); Assert.Equal(f.Requests[0].Uri, f.Requests[2].Uri);
        Assert.Equal("old", f.Requests[0].Bearer); Assert.Equal("updated", f.Requests[2].Bearer); Assert.Equal("rotated", f.Store.Current!.RefreshToken);
    }

    [Fact]
    public async Task RefreshPreservesEveryOpaqueListConditionAndProactiveRefreshDoesNotIssueAnExtraGet()
    {
        var query = new ReceiptListQuery("all", Owner, Payment, " ＡＢＣ+& ", "old/opaque+cursor");
        using var f = new Fixture(request => request.RequestUri!.AbsolutePath == "/connect/token" ? RefreshedTokens() : Json(Page()));
        f.Store.Current = new("old", "refresh", DateTimeOffset.UtcNow.AddSeconds(-1)); await f.Api.ListReceiptsAsync(Ledger, query);
        Assert.Equal(2, f.Requests.Count); Assert.EndsWith("/connect/token", f.Requests[0].Uri);
        Assert.Contains("cursor=" + Uri.EscapeDataString(query.Cursor!), f.Requests[1].Uri); Assert.Contains("q=" + Uri.EscapeDataString(query.Q!), f.Requests[1].Uri);
    }

    [Fact]
    public async Task AccountChangeBeforeReadIsRejectedWithoutSendingOrClearingNewLogin()
    {
        using var f = new Fixture(_ => Json(Page())); await f.Api.ListReceiptsAsync(Ledger, new("all"));
        f.Store.Current = new("another", "another-refresh", DateTimeOffset.UtcNow.AddMinutes(10));
        await Assert.ThrowsAsync<AuthenticationContextChangedException>(() => f.Api.ListReceiptsAsync(Ledger, new("all")));
        Assert.Single(f.Requests); Assert.Equal("another", f.Store.Current.AccessToken);
    }

    [Fact]
    public async Task AccountChangeDuringRefreshDoesNotReplayOldRead()
    {
        Fixture? fixture = null;
        using var f = new Fixture(request => {
            if (request.RequestUri!.AbsolutePath == "/connect/token") { fixture!.Store.Current = new("another", "another-refresh", DateTimeOffset.UtcNow.AddMinutes(10)); return RefreshedTokens(); }
            return new(HttpStatusCode.Unauthorized);
        }); fixture = f;
        await Assert.ThrowsAsync<AuthenticationContextChangedException>(() => f.Api.ListReceiptsAsync(Ledger, new("all", cursor: "original")));
        Assert.Equal(2, f.Requests.Count); Assert.Equal("another", f.Store.Current!.AccessToken);
    }

    [Fact]
    public async Task RejectedRefreshKeepsAuthenticationErrorTypedAndClearsOnlyOldContext()
    {
        using var f = new Fixture(request => request.RequestUri!.AbsolutePath == "/connect/token" ? Json(new { error = "invalid_grant" }, HttpStatusCode.BadRequest) : new(HttpStatusCode.Unauthorized));
        await Assert.ThrowsAsync<AuthenticationRejectedException>(() => f.Api.ListReceiptsAsync(Ledger, new("all"))); Assert.Null(f.Store.Current); Assert.Equal(2, f.Requests.Count);
    }

    [Theory]
    [InlineData("list")] [InlineData("detail")] [InlineData("suggestions")] [InlineData("autofill")]
    public async Task ConnectionFailureDoesNotAutoRetryOrLoseAuthentication(string operation)
    {
        using var f = new Fixture(_ => throw new HttpRequestException());
        await Assert.ThrowsAsync<ApiConnectionException>(() => Read(f, operation)); Assert.Single(f.Requests); Assert.NotNull(f.Store.Current);
    }

    [Theory]
    [InlineData("list")]
    [InlineData("detail")]
    [InlineData("suggestions")]
    [InlineData("autofill")]
    public async Task CallerCancellationDuringBodyReadIsPropagatedAndPreservesTokens(string operation)
    {
        using var cancellation = new CancellationTokenSource();
        using var f = new Fixture(_ =>
        {
            var content = new StreamContent(new CancelledStream(cancellation));
            content.Headers.ContentType = new("application/json");
            return new(HttpStatusCode.OK) { Content = content };
        });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Read(f, operation, cancellation.Token));
        Assert.Single(f.Requests);
        Assert.NotNull(f.Store.Current);
    }

    [Fact]
    public async Task PreCancelledReadDoesNotSendHttp()
    {
        using var cancellation = new CancellationTokenSource(); cancellation.Cancel(); using var f = new Fixture(_ => throw new InvalidOperationException());
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => f.Api.ListReceiptsAsync(Ledger, new("all"), cancellation.Token)); Assert.Empty(f.Requests); Assert.NotNull(f.Store.Current);
    }

    private static HttpResponseMessage ReadPayload(string operation) => Json(operation switch {
        "list" => Page(), "detail" => Detail(), "suggestions" => new { suggestions = Array.Empty<string>(), hasMore = false },
        _ => new { shopLocation = (string?)null, paymentMethodId = (Guid?)null, taxInclusionMode = "Inclusive", taxRoundingMode = "Floor" }
    });
    private static HttpResponseMessage RefreshedTokens() => Json(new { access_token = "updated", refresh_token = "rotated", token_type = "Bearer", expires_in = 900 });
    private sealed class CancelledStream(CancellationTokenSource caller) : Stream
    {
        public override bool CanRead => true; public override bool CanSeek => false; public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException(); public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token = default) { caller.Cancel(); await Task.Delay(Timeout.Infinite, token); return 0; }
        public override void Flush() => throw new NotSupportedException(); public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException(); public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
