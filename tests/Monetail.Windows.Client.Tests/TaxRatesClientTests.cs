using Monetail.Windows.Authentication;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using Monetail.Windows.Client;
using Monetail.Windows.Client.Ledgers;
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
        cache.GetTaxRatesAsync(async (read, ct) => new(read, await load(ct), null), default);

    [Fact]
    public async Task AllPeriodsAndNullableRatesAreKeptAndSharedAcrossLedgers()
    {
        using var f = new Fixture(_ => Json(new { rates = new[] { Row("ReducedNewspaper", rate: "8"), Row(rate: null), Row("ReducedFood", rate: "8"), Row(from: "2099-01-01", rate: "0"), Row("Exempt", rate: null) } }));
        var first = await f.Api.ListTaxRatesAsync(f.Ledger); var second = await f.Api.ListTaxRatesAsync(Guid.NewGuid());
        Assert.Same(first, second); Assert.Equal(5, first.Rates.Count); Assert.Single(f.Requests);
        Assert.Equal(new[] { "ReducedNewspaper", "Standard", "ReducedFood", "Standard", "Exempt" }, first.Rates.Select(r => r.TaxCategoryCode));
        Assert.Null(first.Rates[1].Rate); Assert.Equal(0m, first.Rates[3].Rate); Assert.Equal(new DateOnly(1, 1, 1), first.Rates[0].ValidFrom);
        Assert.EndsWith("/tax-rates", f.Requests[0].Path); Assert.DoesNotContain('?', f.Requests[0].Path);
    }
    [Theory]
    [InlineData("1989-03-30", false)] [InlineData("1989-03-31", true)] [InlineData("1989-04-01", true)] [InlineData("1989-04-02", false)]
    public void PeriodBothEndsAreInclusive(string day, bool expected) => Assert.Equal(expected,
        new TaxRateInfo("Standard", new(1989, 3, 31), new(1989, 4, 1), null).IsValidOn(DateOnly.Parse(day)));
    [Fact]
    public async Task EmptyHistoryIsCachedAndHasNoFallbackRates()
    {
        using var f = new Fixture(_ => Json(new { rates = Array.Empty<object>() }));
        Assert.Empty((await f.Api.ListTaxRatesAsync(f.Ledger)).Rates); Assert.Empty((await f.Api.ListTaxRatesAsync(f.Ledger)).Rates); Assert.Single(f.Requests);
        Assert.True(new TaxRateInfo("Standard", new(2000, 1, 1), null, 0).IsValidOn(DateOnly.MaxValue));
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
    [InlineData("{\"rates\":[],\"extra\":1}")]
    public async Task InvalidResponseNeverEntersCache(string json)
    {
        using var f = new Fixture(_ => Raw(json)); await Assert.ThrowsAsync<ApiConnectionException>(() => f.Api.ListTaxRatesAsync(f.Ledger)); Assert.Null(f.Api.Masters.CurrentTaxRates); Assert.Single(f.Requests);
    }
    [Fact]
    public async Task AllHistoryLargerThan64KiBUsesStreamingAndRemainsExact()
    {
        using var f = new Fixture(_ => Json(new { rates = Enumerable.Range(0, 1500).Select(i => Row(from: new DateOnly(1, 1, 1).AddDays(i).ToString("yyyy-MM-dd"), rate: "0.1234567890123456789012345678")).ToArray() }));
        var result = await f.Api.ListTaxRatesAsync(f.Ledger); Assert.Equal(1500, result.Rates.Count); Assert.Equal(0.1234567890123456789012345678m, result.Rates[0].Rate);
    }
    [Theory]
    [InlineData(400)] [InlineData(403)] [InlineData(404)] [InlineData(429)] [InlineData(503)]
    public async Task BusinessErrorIsTypedAndNotRetriedOrCached(int status)
    {
        using var f = new Fixture(_ => status == 403 ? new HttpResponseMessage(HttpStatusCode.Forbidden) : status == 400 ? InputProblemResponse.Create() : status == 503 ? StoreProblemResponse.Create() : status == 404 ? LedgerClientTests.IndividualFailure(HttpStatusCode.NotFound) : new((HttpStatusCode)status) { Content = JsonContent.Create(new { code = "store_unavailable", message = "private SQL", field = (string?)null, latest = (object?)null, permissions = new { currentRole = (string?)null, myPersonId = (Guid?)null } }) });
        var error = await Assert.ThrowsAsync<TaxRateRequestException>(() => f.Api.ListTaxRatesAsync(f.Ledger)); Assert.Equal((HttpStatusCode)status, error.StatusCode);
        Assert.DoesNotContain("SQL", error.Message); Assert.Single(f.Requests); Assert.Null(f.Api.Masters.CurrentTaxRates);
    }
    [Fact]
    public async Task RefreshRetriesTheSameReadAndKeepsTheSuccessfulCache()
    {
        using var f = new Fixture(request => request.RequestUri!.AbsolutePath == "/connect/token"
            ? Json(new { access_token = "new", refresh_token = "rotated", token_type = "Bearer", expires_in = 600 })
            : request.Headers.Authorization?.Parameter == "old" ? new(HttpStatusCode.Unauthorized) : Json(new { rates = new[] { Row() } }));
        await f.Api.ListTaxRatesAsync(f.Ledger); await f.Api.ListTaxRatesAsync(f.Ledger); Assert.Equal(3, f.Requests.Count); Assert.Equal(f.Requests[0].Path, f.Requests[2].Path); Assert.Equal("new", f.Store.Current!.AccessToken);
    }
    [Fact]
    public async Task CacheHitDoesNotReadAuthenticationAndDetectionByNextOperationClearsIt()
    {
        using var f = new Fixture(_ => Json(new { rates = new[] { Row() } }));
        var cached = await f.Api.ListTaxRatesAsync(f.Ledger);
        var loads = f.Store.Loads;
        f.Store.Current = new("other", "other-refresh", DateTimeOffset.UtcNow.AddMinutes(10));

        Assert.Same(cached, await f.Api.ListTaxRatesAsync(Guid.NewGuid()));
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
        await Assert.ThrowsAsync<AuthenticationContextChangedException>(() => f.Api.ListTaxRatesAsync(f.Ledger)); Assert.Null(f.Api.Masters.CurrentTaxRates);
    }
    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task LogoutAndAcceptedLoginDiscardCache(bool relogin)
    {
        using var f = new Fixture(request => request.RequestUri!.AbsolutePath == "/auth/me" ? Json(new { authUserId = Guid.NewGuid(), displayName = "テスト", expiresAtUtc = DateTimeOffset.UtcNow.AddDays(1), verifiedAtUtc = DateTimeOffset.UtcNow })
            : request.RequestUri.AbsolutePath == "/auth/logout" ? new(HttpStatusCode.NoContent) : Json(new { rates = new[] { Row() } }));
        await f.Api.ListTaxRatesAsync(f.Ledger);
        if (relogin)
            await f.Session.AcceptLoginAsync(await f.Session.BeginLoginAsync(), new("another", "r2", DateTimeOffset.UtcNow.AddMinutes(10)));
        else
            await f.Session.LogoutAsync();
        Assert.Null(f.Api.Masters.CurrentTaxRates);
        if (relogin) { await f.Api.ListTaxRatesAsync(f.Ledger); Assert.Equal(2, f.Requests.Count(r => r.Path.EndsWith("/tax-rates"))); }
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
        var oldLedger = Guid.NewGuid();
        using var f = new Fixture(async (request, token) =>
        {
            if (request.RequestUri!.AbsolutePath.Contains(oldLedger.ToString("D"), StringComparison.Ordinal))
            {
                using var registration = token.Register(() => canceled.TrySetResult());
                return await pending.Task;
            }

            return Json(new { rates = new[] { Row(rate: "8") } });
        });

        var old = f.Api.ListTaxRatesAsync(oldLedger);
        f.Api.ClearLedgerMasters();
        await canceled.Task.WaitAsync(TestContext.Current.CancellationToken);
        pending.SetResult(Json(new { rates = new[] { Row(rate: "10") } }));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => old);

        var current = await f.Api.ListTaxRatesAsync(f.Ledger);
        Assert.Equal(8m, Assert.Single(current.Rates).Rate);
        Assert.Equal(2, f.Requests.Count);
        var loads = f.Store.Loads;
        f.Api.ClearLedgerMasters();
        Assert.Same(current, await f.Api.ListTaxRatesAsync(Guid.NewGuid()));
        Assert.Equal(loads, f.Store.Loads);
        Assert.Equal(2, f.Requests.Count);
    }

    [Fact]
    public async Task DisposingTheBusinessClientRejectsPendingHistoryWhileTheSessionRemainsActive()
    {
        var responded = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var f = new Fixture((_, _) => responded.Task);
        var token = TestContext.Current.CancellationToken;
        var old = f.Api.ListTaxRatesAsync(f.Ledger, token);
        Assert.Single(f.Requests);

        f.Api.Dispose();
        responded.SetResult(Json(new { rates = new[] { Row() } }));

        await Assert.ThrowsAsync<AuthenticationContextChangedException>(() => old);
        await Assert.ThrowsAsync<AuthenticationContextChangedException>(() => f.Api.ListTaxRatesAsync(f.Ledger, token));
        Assert.Null(f.Api.Masters.CurrentTaxRates);
        Assert.True(f.Session.HasSavedAuthentication());
        Assert.Single(f.Requests);
    }

    [Fact]
    public async Task CancellationAndTransportFailureDoNotCacheOrAutomaticallyRetry()
    {
        using var cancel = new CancellationTokenSource(); cancel.Cancel();
        using var f = new Fixture(_ => throw new HttpRequestException("synthetic"));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => f.Api.ListTaxRatesAsync(f.Ledger, cancel.Token)); Assert.Empty(f.Requests);
        await Assert.ThrowsAsync<ApiConnectionException>(() => f.Api.ListTaxRatesAsync(f.Ledger)); Assert.Single(f.Requests); Assert.Null(f.Api.Masters.CurrentTaxRates);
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
        var cached = await f.Api.ListTaxRatesAsync(f.Ledger); await Assert.ThrowsAsync<ApiConnectionException>(() => f.Session.LogoutAsync());
        Assert.NotNull(f.Store.Current); Assert.Same(cached, f.Api.Masters.CurrentTaxRates);
    }
    [Fact]
    public async Task RevokedAuthenticationClearsCacheAndDoesNotReuseItAfterRestore()
    {
        using var f = new Fixture(request => request.RequestUri!.AbsolutePath == "/connect/token" ? new(HttpStatusCode.BadRequest) { Content = JsonContent.Create(new { error = "invalid_grant" }) }
            : request.RequestUri.AbsolutePath == "/auth/me" ? new(HttpStatusCode.Unauthorized) : Json(new { rates = new[] { Row() } }));
        await f.Api.ListTaxRatesAsync(f.Ledger); Assert.Null(await f.Session.RestoreAsync()); Assert.Null(f.Api.Masters.CurrentTaxRates); Assert.Null(f.Store.Current);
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
