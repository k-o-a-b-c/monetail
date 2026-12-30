using Monetail.Domain.Receipts;
using Monetail.Windows.Authentication;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using Monetail.Windows.Client;
using Monetail.Windows.Client.Ledgers;
using Monetail.Windows.Client.Receipts;
using Monetail.Windows.Client.Transport;
using Xunit;

namespace Monetail.Windows.Client.Tests;

public sealed class TaxRatesClientTests
{
    private static object Row(string code = "Standard", string from = "0001-01-01", string? to = null, string? rate = "0") =>
        new { taxCategoryCode = code, validFrom = from, validTo = to, rate };
    private static HttpResponseMessage Json(object value) => new(HttpStatusCode.OK) { Content = JsonContent.Create(value) };
    private static HttpResponseMessage Raw(string value) => new(HttpStatusCode.OK) { Content = new StringContent(value, Encoding.UTF8, "application/json") };
    private static Task<TaxRatesInfo> ReadTaxRates(MasterCache cache, Func<CancellationToken, Task<TaxRatesInfo>> load) =>
        cache.GetTaxRatesAsync((_, ct) => load(ct), default);

    [Fact]
    public async Task AllPeriodsAndNullableRatesAreKeptAndSharedAcrossLedgers()
    {
        using var f = new Fixture(_ => Json(new { rates = new[] { Row("ReducedNewspaper", rate: "8"), Row(rate: null), Row("ReducedFood", rate: "8"), Row(from: "2099-01-01", rate: "0"), Row("Exempt", rate: null) } }));
        var first = await f.Api.ListTaxRatesAsync();
        f.Api.ClearLedgerMasters();
        var second = await f.Api.ListTaxRatesAsync();
        Assert.Same(first, second); Assert.Equal(5, first.Rates.Count); Assert.Single(f.Requests);
        Assert.Equal(new[] { "ReducedNewspaper", "Standard", "ReducedFood", "Standard", "Exempt" }, first.Rates.Select(r => r.CategoryCode));
        Assert.Null(first.Rates[1].Rate); Assert.Equal(0m, first.Rates[3].Rate); Assert.True(first.Rates[0].Includes(DateOnly.MinValue));
        Assert.Equal("/tax-rates", f.Requests[0].Path);
    }
    [Fact]
    public async Task SwitchingTheTransactionDayUsesTheSameReceivedHistoryWithoutAnotherRequest()
    {
        var first = new DateOnly(2026, 4, 1);
        var last = first.AddDays(1);
        using var f = new Fixture(_ => Json(new { rates = new[]
        {
            Row("Standard", "2026-04-01", "2026-04-02", "0"),
            Row("ReducedFood", "2026-04-01", "2026-04-02", null),
            Row("Standard", "2026-04-03", null, "8")
        } }));
        var history = await f.Api.ListTaxRatesAsync();
        var zero = ReceiptTaxSelection.Taxed(0m);
        foreach (var date in new[] { first, last })
        {
            Assert.Equal(new[] { ReceiptTaxSelection.Exempt, zero }, ReceiptTaxRules.Candidates(history, date));
            Assert.Equal(zero, ReceiptTaxRules.Initial(history, "Standard", date));
            Assert.Equal(ReceiptTaxSelection.Exempt, ReceiptTaxRules.Initial(history, "ReducedFood", date));
        }
        var later = last.AddDays(1);
        Assert.Equal(ReceiptTaxSelection.Taxed(8m), ReceiptTaxRules.Initial(history, "Standard", later));
        Assert.Equal(ReceiptTaxValidity.NeedsReselection, ReceiptTaxRules.Check(history, later, zero));
        Assert.Equal(ReceiptTaxSelection.Unselected, ReceiptTaxRules.Initial(history, "ReducedFood", later));
        Assert.Same(history, await f.Api.ListTaxRatesAsync());
        Assert.Single(f.Requests);
    }

    [Theory]
    [InlineData("1989-03-30", false)] [InlineData("1989-03-31", true)] [InlineData("1989-04-01", true)] [InlineData("1989-04-02", false)]
    public void PeriodBothEndsAreInclusive(string day, bool expected) => Assert.Equal(expected,
        new TaxRatePeriod("Standard", new(1989, 3, 31), new(1989, 4, 1), null).Includes(DateOnly.Parse(day)));
    [Fact]
    public async Task EmptyHistoryIsCachedAndHasNoFallbackRates()
    {
        using var f = new Fixture(_ => Json(new { rates = Array.Empty<object>() }));
        Assert.Empty((await f.Api.ListTaxRatesAsync()).Rates); Assert.Empty((await f.Api.ListTaxRatesAsync()).Rates); Assert.Single(f.Requests);
        Assert.True(new TaxRatePeriod("Standard", new(2000, 1, 1), null, 0).Includes(DateOnly.MaxValue));
    }
    [Theory]
    [InlineData("{}")] [InlineData("{\"rates\":null}")] [InlineData("{\"rates\":[null]}")]
    [InlineData("{\"rates\":[{\"taxCategoryCode\":\"Other\",\"validFrom\":\"2026-01-01\",\"validTo\":null,\"rate\":\"0\"}]}")]
    [InlineData("{\"rates\":[{\"taxCategoryCode\":\"Exempt\",\"validFrom\":\"2026-01-01\",\"validTo\":null,\"rate\":\"0\"}]}")]
    [InlineData("{\"rates\":[{\"taxCategoryCode\":\"Standard\",\"validFrom\":\"2026-02-30\",\"validTo\":null,\"rate\":null}]}")]
    [InlineData("{\"rates\":[{\"taxCategoryCode\":\"Standard\",\"validFrom\":\"2026-02-01\",\"validTo\":\"2026-01-01\",\"rate\":null}]}")]
    [InlineData("{\"rates\":[{\"taxCategoryCode\":\"Standard\",\"validFrom\":\"2026-01-01\",\"validTo\":null,\"rate\":0}]}")]
    [InlineData("{\"rates\":[{\"taxCategoryCode\":\"Standard\",\"validFrom\":\"2026-01-01\",\"validTo\":null,\"rate\":\"0.1234567890123456789012345678901\"}]}")]
    [InlineData("{\"rates\":[{\"taxCategoryCode\":\"Standard\",\"validFrom\":\"2026-01-01\",\"rate\":null}]}")]
    [InlineData("""{"rates":[],"rates":[]}""")]
    [InlineData("""{"rates":[],"extra":1,"extra":2}""")]
    [InlineData("""{"rates":[],"extra":[{"x":1,"x":2}]}""")]
    [InlineData("""{"rates":[],"extra":{"bad":"\uD800"}}""")]
    [InlineData("""{"rates":[],"extra":{"\uD800":0}}""")]
    [InlineData("""{"rates":[{"taxCategoryCode":"Standard","validFrom":"0001-01-01","validTo":null,"rate":"0","extra":{"bad":"\uDC00"}}]}""")]
    public async Task InvalidResponseNeverEntersCache(string json)
    {
        using var f = new Fixture(_ => Raw(json)); await Assert.ThrowsAsync<ApiConnectionException>(() => f.Api.ListTaxRatesAsync()); Assert.Null(f.Api.Masters.CurrentTaxRates); Assert.Single(f.Requests);
    }
    [Theory]
    [InlineData(null)]
    [InlineData("text/html")]
    [InlineData("application/problem+json")]
    [InlineData("application/json; charset=iso-8859-1")]
    public async Task InvalidContentTypeDoesNotCache(string? contentType)
    {
        using var f = new Fixture(_ =>
        {
            var response = Raw("""{"rates":[]}""");
            response.Content.Headers.ContentType = contentType is null ? null : System.Net.Http.Headers.MediaTypeHeaderValue.Parse(contentType);
            return response;
        });
        await Assert.ThrowsAsync<ApiConnectionException>(() => f.Api.ListTaxRatesAsync());
        Assert.Null(f.Api.Masters.CurrentTaxRates);
        Assert.Single(f.Requests);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task BomAndInvalidUtf8InUnknownTextAreRejected(bool bom)
    {
        byte[] bytes = bom ? [0xef, 0xbb, 0xbf, .. """{"rates":[]}"""u8.ToArray()]
            : [.. "{\"rates\":[],\"extra\":\""u8.ToArray(), 0xff, .. "\"}"u8.ToArray()];
        using var f = new Fixture(_ =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) };
            response.Content.Headers.ContentType = new("application/json");
            return response;
        });
        await Assert.ThrowsAsync<ApiConnectionException>(() => f.Api.ListTaxRatesAsync());
        Assert.Null(f.Api.Masters.CurrentTaxRates);
        Assert.Single(f.Requests);
    }

    [Fact]
    public async Task ValidExtensionsAreDiscardedInTopLevelAndRows()
    {
        using var f = new Fixture(_ => Raw("""
            {"extra":{"arbitrary":[{"name":"拡張"}]},"rates":[{"taxCategoryCode":"Standard","extra":{"x":["未知"]},"validFrom":"2026-01-01","validTo":null,"rate":"0"}]}
            """));
        var history = await f.Api.ListTaxRatesAsync();
        Assert.Equal(0m, Assert.Single(history.Rates).Rate);
        Assert.Same(history, await f.Api.ListTaxRatesAsync());
        Assert.Single(f.Requests);
    }

    [Theory]
    [InlineData(HttpStatusCode.Accepted)]
    [InlineData(HttpStatusCode.NoContent)]
    public async Task UnexpectedSuccessStatusDoesNotCache(HttpStatusCode status)
    {
        using var f = new Fixture(_ => new HttpResponseMessage(status) { Content = JsonContent.Create(new { rates = Array.Empty<object>() }) });
        await Assert.ThrowsAsync<ApiConnectionException>(() => f.Api.ListTaxRatesAsync());
        Assert.Null(f.Api.Masters.CurrentTaxRates);
        Assert.Single(f.Requests);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AllHistoryLargerThan64KiBRetainsDecimalPrecision(bool chunked)
    {
        var bytes = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new
        {
            rates = Enumerable.Range(0, 1500).Select(i => Row(from: new DateOnly(1, 1, 1).AddDays(i).ToString("yyyy-MM-dd"),
                rate: "0.1234567890123456789012345678"))
        });
        using var f = new Fixture(_ =>
        {
            HttpContent content = chunked ? new StreamContent(new ReceiptsClientTests.ChunkStream(bytes)) : new ByteArrayContent(bytes);
            content.Headers.ContentType = new("application/json");
            return new(HttpStatusCode.OK) { Content = content };
        });
        var result = await f.Api.ListTaxRatesAsync();
        Assert.Equal(1500, result.Rates.Count);
        Assert.Equal(0.1234567890123456789012345678m, result.Rates[0].Rate);
    }
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExpandedBusinessSizeLimitAppliesBeforeCaching(bool oversized)
    {
        const int limit = 16 * 1024 * 1024;
        var bytes = new byte[oversized ? limit + 1 : limit];
        Array.Fill(bytes, (byte)' ');
        """{"rates":[]}"""u8.CopyTo(bytes);
        using var f = new Fixture(request =>
        {
            Assert.Equal(new[] { "zstd", "identity" }, request.Headers.AcceptEncoding.Select(item => item.Value));
            using var output = new MemoryStream();
            using (var zstd = new System.IO.Compression.ZstandardStream(output, System.IO.Compression.CompressionLevel.Fastest, leaveOpen: true))
                zstd.Write(bytes);
            var content = new ByteArrayContent(output.ToArray());
            content.Headers.ContentType = new("application/json");
            content.Headers.ContentEncoding.Add("zstd");
            return new(HttpStatusCode.OK) { Content = content };
        });
        if (oversized)
        {
            var error = await Assert.ThrowsAsync<ApiConnectionException>(() => f.Api.ListTaxRatesAsync());
            Assert.Equal(ResponseSizeFailure.FixedResponse, error.SizeFailure);
            Assert.Null(f.Api.Masters.CurrentTaxRates);
        }
        else
            Assert.Empty((await f.Api.ListTaxRatesAsync()).Rates);
        Assert.Single(f.Requests);
    }

    [Theory]
    [InlineData(400)] [InlineData(403)] [InlineData(429)] [InlineData(503)]
    public async Task BusinessErrorIsTypedAndNotRetriedOrCached(int status)
    {
        using var f = new Fixture(_ => status == 403 ? new HttpResponseMessage(HttpStatusCode.Forbidden) : status == 400 ? InputProblemResponse.Create() : status == 503 ? StoreProblemResponse.Create() : new((HttpStatusCode)status) { Content = JsonContent.Create(new { code = "store_unavailable", message = "private SQL", field = (string?)null, latest = (object?)null, permissions = new { currentRole = (string?)null, myPersonId = (Guid?)null } }) });
        var error = await Assert.ThrowsAsync<TaxRateRequestException>(() => f.Api.ListTaxRatesAsync()); Assert.Equal((HttpStatusCode)status, error.StatusCode);
        Assert.DoesNotContain("SQL", error.Message); Assert.Single(f.Requests); Assert.Null(f.Api.Masters.CurrentTaxRates);
    }
    [Fact]
    public async Task RefreshRetriesTheSameReadAndKeepsTheSuccessfulCache()
    {
        using var f = new Fixture(request => request.RequestUri!.AbsolutePath == "/connect/token"
            ? Json(new { access_token = "new", refresh_token = "rotated", token_type = "Bearer", expires_in = 600 })
            : request.Headers.Authorization?.Parameter == "old" ? new(HttpStatusCode.Unauthorized) : Json(new { rates = new[] { Row() } }));
        await f.Api.ListTaxRatesAsync(); await f.Api.ListTaxRatesAsync(); Assert.Equal(3, f.Requests.Count); Assert.Equal(f.Requests[0].Path, f.Requests[2].Path); Assert.Equal("new", f.Store.Current!.AccessToken);
    }
    [Fact]
    public async Task CacheHitDoesNotReadAuthenticationAndDetectionByNextOperationClearsIt()
    {
        using var f = new Fixture(_ => Json(new { rates = new[] { Row() } }));
        var cached = await f.Api.ListTaxRatesAsync();
        var loads = f.Store.Loads;
        f.Store.Current = new("other", "other-refresh", DateTimeOffset.UtcNow.AddMinutes(10));

        Assert.Same(cached, await f.Api.ListTaxRatesAsync());
        Assert.Equal(loads, f.Store.Loads);
        Assert.Single(f.Requests);
        await Assert.ThrowsAsync<AuthenticationContextChangedException>(() => f.Api.ListPeopleAsync(f.Ledger));
        Assert.Null(f.Api.Masters.CurrentTaxRates);
        Assert.Single(f.Requests);
        Assert.Equal("other", f.Store.Current.AccessToken);
    }
    [Fact]
    public async Task ChangedAccountDuringReadRejectsOldResultAndCache()
    {
        using var f = new Fixture((_, _) => {
            return Task.FromResult(Json(new { rates = new[] { Row() } }));
        });
        // 取得の途中で別ログインのトークンが書き込まれる状況。
        f.DuringRead = () => f.Store.Current = new("other", "r2", DateTimeOffset.UtcNow.AddMinutes(10));
        await Assert.ThrowsAsync<AuthenticationContextChangedException>(() => f.Api.ListTaxRatesAsync()); Assert.Null(f.Api.Masters.CurrentTaxRates);
    }
    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task LogoutAndAcceptedLoginDiscardCache(bool relogin)
    {
        using var f = new Fixture(request => request.RequestUri!.AbsolutePath == "/auth/me" ? Json(new { authUserId = Guid.NewGuid(), displayName = "テスト", expiresAtUtc = DateTimeOffset.UtcNow.AddDays(1), verifiedAtUtc = DateTimeOffset.UtcNow })
            : request.RequestUri.AbsolutePath == "/auth/logout" ? new(HttpStatusCode.NoContent) : Json(new { rates = new[] { Row() } }));
        await f.Api.ListTaxRatesAsync();
        if (relogin)
            await f.Session.AcceptLoginAsync(await f.Session.BeginLoginAsync(), new("another", "r2", DateTimeOffset.UtcNow.AddMinutes(10)));
        else
            await f.Session.LogoutAsync();
        Assert.Null(f.Api.Masters.CurrentTaxRates);
        if (relogin) { await f.Api.ListTaxRatesAsync(); Assert.Equal(2, f.Requests.Count(r => r.Path == "/tax-rates")); }
    }
    [Fact]
    public async Task ClearedContextRejectsAnOldPendingResultWithoutOverwritingNewCache()
    {
        var cache = new MasterCache(); var pending = new TaskCompletionSource<TaxRatesInfo>(TaskCreationOptions.RunContinuationsAsynchronously);
        var old = ReadTaxRates(cache, _ => pending.Task); cache.Clear(); var fresh = new TaxRatesInfo([]);
        Assert.Same(fresh, await ReadTaxRates(cache, _ => Task.FromResult(fresh)));
        pending.SetResult(new([new("Standard", DateOnly.MinValue, null, 10)]));
        await Assert.ThrowsAsync<AuthenticationContextChangedException>(() => old); Assert.Same(fresh, cache.CurrentTaxRates);
    }
    [Fact]
    public async Task LedgerSwitchCancelsPendingTaxReadAndDiscardsItsLateResponse()
    {
        var pending = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var canceled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var reads = 0;
        using var f = new Fixture(async (request, token) =>
        {
            Assert.Equal("/tax-rates", request.RequestUri!.AbsolutePath);
            if (Interlocked.Increment(ref reads) == 1)
            {
                using var registration = token.Register(() => canceled.TrySetResult());
                return await pending.Task;
            }

            return Json(new { rates = new[] { Row(rate: "8") } });
        });

        var old = f.Api.ListTaxRatesAsync();
        f.Api.ClearLedgerMasters();
        await canceled.Task.WaitAsync(TestContext.Current.CancellationToken);
        pending.SetResult(Json(new { rates = new[] { Row(rate: "10") } }));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => old);

        var current = await f.Api.ListTaxRatesAsync();
        Assert.Equal(8m, Assert.Single(current.Rates).Rate);
        Assert.Equal(2, f.Requests.Count);
        var loads = f.Store.Loads;
        f.Api.ClearLedgerMasters();
        Assert.Same(current, await f.Api.ListTaxRatesAsync());
        Assert.Equal(loads, f.Store.Loads);
        Assert.Equal(2, f.Requests.Count);
    }

    [Fact]
    public async Task DisposingTheBusinessClientRejectsPendingHistoryWhileTheSessionRemainsActive()
    {
        var responded = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var f = new Fixture((_, _) => responded.Task);
        var token = TestContext.Current.CancellationToken;
        var old = f.Api.ListTaxRatesAsync(token);
        Assert.Single(f.Requests);

        f.Api.Dispose();
        responded.SetResult(Json(new { rates = new[] { Row() } }));

        await Assert.ThrowsAsync<AuthenticationContextChangedException>(() => old);
        await Assert.ThrowsAsync<AuthenticationContextChangedException>(() => f.Api.ListTaxRatesAsync(token));
        Assert.Null(f.Api.Masters.CurrentTaxRates);
        Assert.True(f.Session.HasSavedAuthentication());
        Assert.Single(f.Requests);
    }

    [Fact]
    public async Task CancellationAndTransportFailureDoNotCacheOrAutomaticallyRetry()
    {
        using var cancel = new CancellationTokenSource(); cancel.Cancel();
        using var f = new Fixture(_ => throw new HttpRequestException("synthetic"));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => f.Api.ListTaxRatesAsync(cancel.Token)); Assert.Empty(f.Requests);
        await Assert.ThrowsAsync<ApiConnectionException>(() => f.Api.ListTaxRatesAsync()); Assert.Single(f.Requests); Assert.Null(f.Api.Masters.CurrentTaxRates);
    }

    [Fact]
    public async Task ConcurrentLoadsShareOneRequestAndFailedLoadsCanBeRetriedExplicitly()
    {
        var cache = new MasterCache(); var gate = new TaskCompletionSource<TaxRatesInfo>(TaskCreationOptions.RunContinuationsAsynchronously); var reads = 0;
        Task<TaxRatesInfo> Load(CancellationToken _) { reads++; return gate.Task; }
        var first = ReadTaxRates(cache, Load); var second = ReadTaxRates(cache, Load); var value = new TaxRatesInfo([]); gate.SetResult(value);
        Assert.Same(value, await first); Assert.Same(value, await second); Assert.Equal(1, reads);
        cache.Clear(); await Assert.ThrowsAsync<HttpRequestException>(() => ReadTaxRates(cache, _ => throw new HttpRequestException()));
        Assert.Null(cache.CurrentTaxRates); Assert.Same(value, await ReadTaxRates(cache, _ => Task.FromResult(value)));
    }
    [Fact]
    public async Task LogoutFailureKeepsTheExistingLoginAndCache()
    {
        using var f = new Fixture(request => request.RequestUri!.AbsolutePath == "/auth/me" ? Json(new { authUserId = Guid.NewGuid(), displayName = "テスト", expiresAtUtc = DateTimeOffset.UtcNow.AddDays(1), verifiedAtUtc = DateTimeOffset.UtcNow })
            : request.RequestUri.AbsolutePath == "/auth/logout" ? new(HttpStatusCode.ServiceUnavailable) : Json(new { rates = new[] { Row() } }));
        var cached = await f.Api.ListTaxRatesAsync(); await Assert.ThrowsAsync<ApiConnectionException>(() => f.Session.LogoutAsync());
        Assert.NotNull(f.Store.Current); Assert.Same(cached, f.Api.Masters.CurrentTaxRates);
    }
    [Fact]
    public async Task RevokedAuthenticationClearsCacheAndDoesNotReuseItAfterRestore()
    {
        using var f = new Fixture(request => request.RequestUri!.AbsolutePath == "/connect/token" ? new(HttpStatusCode.BadRequest) { Content = JsonContent.Create(new { error = "invalid_grant" }) }
            : request.RequestUri.AbsolutePath == "/auth/me" ? new(HttpStatusCode.Unauthorized) : Json(new { rates = new[] { Row() } }));
        await f.Api.ListTaxRatesAsync(); Assert.Null(await f.Session.RestoreAsync()); Assert.Null(f.Api.Masters.CurrentTaxRates); Assert.Null(f.Store.Current);
    }
    private sealed class Fixture : IDisposable
    {
        private readonly HttpClient http;
        public readonly PeopleClientTests.Store Store = new();
        public readonly List<(string Path, string? Bearer)> Requests = [];
        public MonetailApiClient Api { get; }
        public ClientSession Session { get; }
        public Guid Ledger { get; } = Guid.NewGuid();
        public Action? DuringRead;
        public Fixture(Func<HttpRequestMessage, HttpResponseMessage> respond) : this((r, _) => Task.FromResult(respond(r))) { }
        public Fixture(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> respond)
        {
            var endpoint = ApiEndpoint.Parse("https://tax-test.example");
            http = new(new Handler(async (r, ct) => { Requests.Add((r.RequestUri!.PathAndQuery, r.Headers.Authorization?.Parameter)); var response = await respond(r, ct); DuringRead?.Invoke(); return response; }));
            Session = new(new AuthenticationApiClient(endpoint, http, "monetail-windows"), endpoint, Store);
            Api = new(Session, http);
        }
        public void Dispose()
        {
            Api.Dispose();
            http.Dispose();
        }
    }
    private sealed class Handler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> action) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) => action(request, token);
    }
}
