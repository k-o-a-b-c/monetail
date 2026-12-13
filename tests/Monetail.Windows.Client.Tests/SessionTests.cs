using Monetail.Windows.Authentication;
using System.Net;
using System.Text;
using System.Text.Json;
using Monetail.Windows.Client.Transport;
using Xunit;

namespace Monetail.Windows.Client.Tests;

public sealed class SessionTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.Parse("2026-10-29T10:00:00Z");
    private static readonly ApiEndpoint Endpoint = ApiEndpoint.Parse("https://api.example.test/");
    private static readonly Guid AccountId = Guid.Parse("a2c0bd76-85c0-4906-93e2-b4e42c990412");

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void SavedAuthenticationPresenceDoesNotValidateOrRefresh(bool exists, bool expired)
    {
        var saved = exists ? Saved(expired ? -1 : 600) : null;
        var store = new MemoryTokenStore(saved);
        using var http = Http(_ => throw new InvalidOperationException("存在判定では通信しない"));

        Assert.Equal(exists, Session(http, store).HasSavedAuthentication());
        Assert.Same(saved, store.Current);
        Assert.Equal(0, store.SaveCount);
        Assert.Equal(0, store.ClearCount);
    }

    [Fact]
    public async Task PresenceIsNotCachedAndRestoreReloadsExternalChanges()
    {
        var store = new MemoryTokenStore(Saved());
        using var http = Http(_ => throw new InvalidOperationException("削除済み認証では通信しない"));
        var session = Session(http, store);
        Assert.True(session.HasSavedAuthentication());
        store.Clear();
        Assert.False(session.HasSavedAuthentication());
        Assert.Null(await session.RestoreAsync());
        store.Save(Endpoint, Saved(-1));
        Assert.True(session.HasSavedAuthentication());
    }

    [Fact]
    public void PresenceDoesNotTurnStorageFailuresIntoMissingAuthentication()
    {
        var store = new MemoryTokenStore(Saved()) { LoadFailure = new IOException("storage") };
        using var http = Http(_ => throw new InvalidOperationException());
        Assert.Throws<IOException>(() => Session(http, store).HasSavedAuthentication());
        Assert.NotNull(store.Current);
        Assert.Equal(0, store.ClearCount);
    }

    [Fact]
    public async Task ValidSavedLoginRequiresServerConfirmationAndKeepsItsAbsoluteDeadline()
    {
        var saved = Saved();
        var store = new MemoryTokenStore(saved);
        using var http = Http(request =>
        {
            AssertBearer(request, "/auth/me", "old-access");
            return Account();
        });
        var session = Session(http, store);

        var account = await session.RestoreAsync();

        Assert.Equal(AccountId, account!.AuthUserId);
        Assert.Equal(Now.AddDays(2), account.ExpiresAtUtc);
        Assert.Same(saved, store.Current);
        Assert.Equal(0, store.SaveCount);
        Assert.Equal(0, store.ClearCount);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(30)]
    public async Task ExpiredOrNearlyExpiredAccessRefreshesAndSavesRotationBeforeMe(int remainingSeconds)
    {
        var store = new MemoryTokenStore(Saved(remainingSeconds));
        var calls = 0;
        using var http = Http(request =>
        {
            if (++calls == 1)
            {
                Assert.Equal("/connect/token", request.RequestUri!.AbsolutePath);
                return Rotated();
            }
            AssertBearer(request, "/auth/me", "new-access");
            Assert.Equal("new-refresh", store.Current!.RefreshToken);
            return Account();
        });

        var account = await Session(http, store).RestoreAsync();

        Assert.NotNull(account);
        Assert.Equal(2, calls);
        Assert.Equal(1, store.SaveCount);
        Assert.Equal(Now.AddMinutes(15), store.Current!.AccessTokenExpiresAtUtc);
    }

    [Fact]
    public async Task UnauthorizedAccessRetriesWithRefreshOnce()
    {
        var store = new MemoryTokenStore(Saved());
        var paths = new List<string>();
        using var http = Http(request =>
        {
            paths.Add(request.RequestUri!.AbsolutePath);
            if (paths.Count == 1) return new(HttpStatusCode.Unauthorized);
            if (paths.Count == 2) return Rotated();
            AssertBearer(request, "/auth/me", "new-access");
            return Account();
        });

        Assert.NotNull(await Session(http, store).RestoreAsync());

        Assert.Equal(new[] { "/auth/me", "/connect/token", "/auth/me" }, paths);
        Assert.Equal("new-refresh", store.Current!.RefreshToken);
        Assert.Equal(0, store.ClearCount);
    }

    [Fact]
    public async Task RefreshResponseWithoutReplacementIsRejectedAndPreservesSavedAuthentication()
    {
        var store = new MemoryTokenStore(Saved(-1));
        using var http = Http(request => request.RequestUri!.AbsolutePath == "/connect/token"
            ? Json(new { access_token = "new-access", token_type = "Bearer", expires_in = 900 }) : Account());

        await Assert.ThrowsAsync<ApiConnectionException>(() => Session(http, store).RestoreAsync());
        Assert.Equal(0, store.SaveCount);
        Assert.Equal(0, store.ClearCount);
        Assert.Equal("old-refresh", Assert.IsType<TokenSet>(store.Current).RefreshToken);
    }

    [Fact]
    public async Task RejectionAfterRefreshClearsLoginWithoutASecondRefresh()
    {
        var store = new MemoryTokenStore(Saved(-1));
        var calls = 0;
        using var http = Http(_ => ++calls == 1 ? Rotated() : new(HttpStatusCode.Unauthorized));

        Assert.Null(await Session(http, store).RestoreAsync());

        Assert.Equal(2, calls);
        Assert.Null(store.Current);
        Assert.Equal(1, store.ClearCount);
    }

    [Fact]
    public async Task InvalidRefreshGrantClearsLogin()
    {
        var store = new MemoryTokenStore(Saved(-1));
        using var http = Http(_ => Json(new { error = "invalid_grant" }, HttpStatusCode.BadRequest));

        Assert.Null(await Session(http, store).RestoreAsync());

        Assert.Null(store.Current);
        Assert.Equal(1, store.ClearCount);
    }

    [Fact]
    public async Task ExpiredAccessWithoutRefreshReturnsToLoginWithoutSendingAnExpiredToken()
    {
        var store = new MemoryTokenStore(new TokenSet("expired", null, Now.AddSeconds(-1)));
        using var http = Http(_ => throw new Xunit.Sdk.XunitException("通信は不要です。"));

        Assert.Null(await Session(http, store).RestoreAsync());

        Assert.Equal(1, store.ClearCount);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ServerFailureDuringMeOrRefreshPreservesSavedAuthentication(bool expired)
    {
        var saved = Saved(expired ? -1 : 300);
        var store = new MemoryTokenStore(saved);
        using var http = Http(_ => new(HttpStatusCode.ServiceUnavailable));

        await Assert.ThrowsAsync<ApiConnectionException>(() => Session(http, store).RestoreAsync());

        Assert.Same(saved, store.Current);
        Assert.Equal(0, store.ClearCount);
    }

    [Fact]
    public async Task FailureAfterSuccessfulRefreshPreservesTheRotatedToken()
    {
        var store = new MemoryTokenStore(Saved(-1));
        using var http = Http(request => request.RequestUri!.AbsolutePath == "/connect/token"
            ? Rotated() : new(HttpStatusCode.ServiceUnavailable));

        await Assert.ThrowsAsync<ApiConnectionException>(() => Session(http, store).RestoreAsync());

        Assert.Equal("new-refresh", store.Current!.RefreshToken);
        Assert.Equal(0, store.ClearCount);
    }

    [Fact]
    public async Task LostRefreshResponseLeavesTheFileAndOnlyAnExplicitRetryCanReachRejection()
    {
        var saved = Saved(-1);
        var store = new MemoryTokenStore(saved);
        var requests = 0;
        using var http = Http(request =>
        {
            Assert.Equal("/connect/token", request.RequestUri!.AbsolutePath);
            if (++requests == 1) throw new HttpRequestException("合成の応答喪失");
            return Json(new { error = "invalid_grant" }, HttpStatusCode.BadRequest);
        });
        var session = Session(http, store);

        await Assert.ThrowsAsync<ApiConnectionException>(() => session.RestoreAsync());
        Assert.Same(saved, store.Current);
        Assert.Equal(1, requests);
        Assert.Null(await session.RestoreAsync());
        Assert.Equal(2, requests);
        Assert.Equal(1, store.ClearCount);
    }

    [Theory]
    [InlineData("lost")]
    [InlineData("malformed")]
    [InlineData("save")]
    public async Task FailedRefreshStopsCallsAlreadyWaitingButAllowsAFreshRetry(string failure)
    {
        var saved = Saved(-1);
        var store = new MemoryTokenStore(saved);
        var reached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var respond = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var refreshRequests = 0;
        using var http = new HttpClient(new AsyncHandler(async (request, token) =>
        {
            if (request.RequestUri!.AbsolutePath == "/auth/me")
            {
                AssertBearer(request, "/auth/me", "new-access");
                return Account();
            }

            Assert.Equal("/connect/token", request.RequestUri.AbsolutePath);
            if (++refreshRequests != 1) return Rotated();
            reached.SetResult();
            await respond.Task.WaitAsync(token);
            if (failure == "lost") throw new HttpRequestException("合成の応答喪失");
            if (failure == "malformed") return Json(new { access_token = "incomplete" });
            store.SaveFailure = new IOException("合成の保存失敗");
            return Rotated();
        }));
        var session = Session(http, store);
        var first = session.RestoreAsync();
        await reached.Task.WaitAsync(TimeSpan.FromSeconds(10));
        var restore = session.RestoreAsync();
        var logout = session.LogoutAsync();
        var business = session.ExecuteAuthenticatedAsync<string>((_, _) => throw new InvalidOperationException("待機中の業務要求を送信しました。"));
        Assert.False(restore.IsCompleted);
        Assert.False(logout.IsCompleted);
        Assert.False(business.IsCompleted);
        respond.SetResult();

        if (failure == "save") await Assert.ThrowsAsync<IOException>(() => first);
        else await Assert.ThrowsAsync<ApiConnectionException>(() => first);
        await Assert.ThrowsAsync<ApiConnectionException>(() => restore);
        await Assert.ThrowsAsync<ApiConnectionException>(() => logout);
        await Assert.ThrowsAsync<ApiConnectionException>(() => business);
        Assert.Equal(1, refreshRequests);
        Assert.Same(saved, store.Current);
        Assert.Equal(0, store.ClearCount);

        store.SaveFailure = null;
        Assert.NotNull(await session.RestoreAsync());
        Assert.Equal(2, refreshRequests);
        Assert.Equal("new-refresh", store.Current?.RefreshToken);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task InvalidGrantClearsUnderTheExistingRefreshLease(bool logout)
    {
        var store = new TrackingTokenStore(Saved(-1));
        var invalidations = 0;
        var beforeRejection = -1;
        using var http = Http(request =>
        {
            Assert.Equal("/connect/token", request.RequestUri!.AbsolutePath);
            Assert.Equal(1, store.Acquisitions);
            beforeRejection = invalidations;
            return Json(new { error = "invalid_grant" }, HttpStatusCode.BadRequest);
        });
        var session = Session(http, store);
        session.AuthenticationInvalidated += () => invalidations++;

        if (logout) await session.LogoutAsync();
        else Assert.Null(await session.RestoreAsync());
        Assert.Equal(1, store.Acquisitions);
        Assert.Equal(1, store.ClearedAtAcquisition);
        Assert.Equal(beforeRejection + 1, invalidations);
        Assert.Null(store.Load(Endpoint));
    }

    [Fact]
    public async Task BusinessOperationDoesNotHoldTheStoreLease()
    {
        ITokenStore store = new MemoryTokenStore(Saved(-1));
        using var http = Http(_ => Rotated());
        var session = Session(http, store);

        Assert.Equal("new-access", await session.ExecuteAuthenticatedAsync((access, _) =>
        {
            using var lease = store.TryAcquire();
            Assert.NotNull(lease);
            return Task.FromResult(access);
        }));
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.Conflict)]
    public async Task LateBusinessRejectionCannotUpdateAChangedAuthenticationContext(HttpStatusCode status)
    {
        var store = new MemoryTokenStore(Saved());
        using var http = Http(_ => throw new InvalidOperationException("認証の再送は不要です。"));
        var session = Session(http, store);
        var response = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var pending = session.ExecuteAuthenticatedAsync((_, _) => response.Task);
        var other = new TokenSet("other-access", "other-refresh", Now.AddMinutes(10));
        store.Save(Endpoint, other);
        response.SetException(new TransferRequestException(status, null, null));

        await Assert.ThrowsAsync<AuthenticationContextChangedException>(() => pending);
        Assert.Same(other, store.Current);
        Assert.Equal(0, store.ClearCount);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CallbackContextChangeInvalidatesOnce(bool detectedBySession)
    {
        var saved = Saved();
        var store = new MemoryTokenStore(saved);
        using var http = Http(_ => throw new InvalidOperationException("認証の再送は不要です。"));
        var session = Session(http, store);
        var invalidations = 0;
        session.AuthenticationInvalidated += () => invalidations++;
        var other = new TokenSet("other-access", "other-refresh", Now.AddMinutes(10));
        var failure = new AuthenticationContextChangedException();

        var error = await Assert.ThrowsAsync<AuthenticationContextChangedException>(() =>
            session.ExecuteAuthenticatedAsync<string>(async (_, _) =>
            {
                await Task.Yield();
                if (detectedBySession)
                {
                    store.Save(Endpoint, other);
                    session.EnsureCurrentContext();
                }
                throw failure;
            }));

        if (!detectedBySession) Assert.Same(failure, error);
        Assert.Equal(1, invalidations);
        Assert.Same(detectedBySession ? other : saved, store.Current);
        Assert.Equal(0, store.ClearCount);
    }

    [Theory]
    [InlineData("uncertain")]
    [InlineData("connection")]
    [InlineData("cancel")]
    public async Task LateUnconfirmedOperationKeepsItsOriginalFailureAfterAContextChange(string kind)
    {
        var store = new MemoryTokenStore(Saved());
        using var http = Http(_ => throw new InvalidOperationException("認証の再送は不要です。"));
        var session = Session(http, store);
        var response = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var pending = session.ExecuteAuthenticatedAsync((_, _) => response.Task);
        var other = new TokenSet("other-access", "other-refresh", Now.AddMinutes(10));
        store.Save(Endpoint, other);
        Exception failure = kind switch
        {
            "uncertain" => new TransferWriteUncertainException(TransferWriteFailureKind.Connection),
            "connection" => new ApiConnectionException(),
            _ => new OperationCanceledException()
        };
        response.SetException(failure);

        Assert.Same(failure, await Record.ExceptionAsync(() => pending));
        Assert.Same(other, store.Current);
        Assert.Equal(0, store.ClearCount);
    }

    [Fact]
    public async Task ConcurrentCallsOnOneSessionSendOnlyOneRefresh()
    {
        var store = new MemoryTokenStore(Saved(-1));
        var reached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var respond = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var requests = 0;
        using var http = new HttpClient(new AsyncHandler(async (request, token) =>
        {
            if (request.RequestUri!.AbsolutePath == "/connect/token")
            {
                requests++;
                reached.TrySetResult();
                await respond.Task.WaitAsync(token);
                return Rotated();
            }
            AssertBearer(request, "/auth/me", "new-access");
            return Account();
        }));
        var session = Session(http, store);
        var first = session.RestoreAsync();
        await reached.Task.WaitAsync(TimeSpan.FromSeconds(10));
        var second = session.RestoreAsync();
        Assert.False(second.IsCompleted);
        respond.TrySetResult();

        Assert.NotNull(await first);
        Assert.NotNull(await second);
        Assert.Equal(1, requests);
        Assert.Equal(1, store.SaveCount);
    }

    [Fact]
    public async Task TimeoutPreservesSavedAuthentication()
    {
        var saved = Saved();
        var store = new MemoryTokenStore(saved);
        using var http = Http(_ => throw new TaskCanceledException());

        await Assert.ThrowsAsync<ApiConnectionException>(() => Session(http, store).RestoreAsync());

        Assert.Same(saved, store.Current);
        Assert.Equal(0, store.ClearCount);
    }

    [Fact]
    public async Task MissingOrUnrecoverableDpapiLoginDoesNotSendAuthentication()
    {
        var store = new MemoryTokenStore(null);
        using var http = Http(_ => throw new Xunit.Sdk.XunitException("復元できない情報は送信しません。"));

        Assert.Null(await Session(http, store).RestoreAsync());

        Assert.Equal(0, store.SaveCount);
        Assert.Equal(0, store.ClearCount);
    }

    [Fact]
    public async Task NewLoginIsSavedBeforeItsAccountCheckSoNetworkFailureCanBeRetried()
    {
        var acquired = new TokenSet("acquired-access", "acquired-refresh", Now.AddMinutes(15));
        var store = new MemoryTokenStore(null);
        using var http = Http(request =>
        {
            Assert.Same(acquired, store.Current);
            AssertBearer(request, "/auth/me", "acquired-access");
            return new(HttpStatusCode.ServiceUnavailable);
        });

        var session = Session(http, store);
        var attempt = await session.BeginLoginAsync();
        await Assert.ThrowsAsync<ApiConnectionException>(() => session.AcceptLoginAsync(attempt, acquired));

        Assert.Same(acquired, store.Current);
        Assert.Equal(0, store.ClearCount);
    }

    [Theory]
    [InlineData(HttpStatusCode.NoContent)]
    [InlineData(HttpStatusCode.Unauthorized)]
    public async Task LogoutClearsOnlyAfterServerSuccessOrDefinitiveRejection(HttpStatusCode logoutStatus)
    {
        var store = new MemoryTokenStore(Saved());
        using var http = Http(request =>
        {
            if (request.RequestUri!.AbsolutePath == "/auth/me") return Account();
            Assert.Equal(HttpMethod.Post, request.Method);
            AssertBearer(request, "/auth/logout", "old-access");
            return new(logoutStatus);
        });

        await Session(http, store).LogoutAsync();

        Assert.Null(store.Current);
        Assert.Equal(1, store.ClearCount);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task EndedSessionNeverUsesAnExternalLoginButCanAcceptAnExplicitLogin(bool logout)
    {
        var store = new MemoryTokenStore(Saved(logout ? 300 : -1));
        var requests = 0;
        using var http = Http(request =>
        {
            requests++;
            return request.RequestUri!.AbsolutePath switch
            {
                "/connect/token" => Json(new { error = "invalid_grant" }, HttpStatusCode.BadRequest),
                "/auth/logout" => new(HttpStatusCode.NoContent),
                "/auth/me" => Account(),
                _ => throw new InvalidOperationException("想定外の通信です。")
            };
        });
        var session = Session(http, store);

        if (logout) await session.LogoutAsync();
        else Assert.Null(await session.RestoreAsync());
        Assert.Null(store.Current);
        Assert.Equal(1, store.ClearCount);
        var endedRequests = requests;

        var other = new TokenSet("other-access", "other-refresh", Now.AddMinutes(10));
        store.Save(Endpoint, other);
        await Assert.ThrowsAsync<AuthenticationRejectedException>(() =>
            session.ExecuteAuthenticatedAsync((access, _) => Task.FromResult(access)));
        Assert.Null(await session.RestoreAsync());
        await session.LogoutAsync();
        Assert.Equal(endedRequests, requests);
        Assert.Same(other, store.Current);
        Assert.Equal(1, store.ClearCount);

        var acquired = ExplicitLoginTokens();
        Assert.NotNull(await session.AcceptLoginAsync(await session.BeginLoginAsync(), acquired));
        Assert.Equal(acquired.AccessToken, await session.ExecuteAuthenticatedAsync((access, _) => Task.FromResult(access)));
        Assert.Equal(endedRequests + 1, requests);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ConfirmedLogoutInvalidatesPendingLoginWithoutSavedTokens(bool alreadyLoggedOut)
    {
        var store = new MemoryTokenStore(null);
        using var http = Http(request =>
        {
            AssertBearer(request, "/auth/me", "new-access");
            return Account();
        });
        var session = Session(http, store);
        if (alreadyLoggedOut)
            await session.LogoutAsync();

        var pending = await session.BeginLoginAsync();
        await session.LogoutAsync();

        var acquired = new TokenSet("new-access", "new-refresh", Now.AddMinutes(10));
        await Assert.ThrowsAsync<AuthenticationContextChangedException>(() => session.AcceptLoginAsync(pending, acquired));
        Assert.Null(store.Current);
        Assert.NotNull(await session.AcceptLoginAsync(await session.BeginLoginAsync(), acquired));
        Assert.Same(acquired, store.Current);
    }

    [Fact]
    public async Task OperationWaitingBeforeExplicitLoginCannotUseTheNewCredentials()
    {
        var store = new MemoryTokenStore(Saved());
        using var http = Http(request => request.RequestUri!.AbsolutePath == "/auth/logout"
            ? new(HttpStatusCode.NoContent) : Account());
        var session = Session(http, store);
        await session.LogoutAsync();
        var attempt = await session.BeginLoginAsync();
        var acquired = ExplicitLoginTokens();

        Task<AuthenticatedAccount?> login;
        Task<string> queued;
        using (await ((ITokenStore)store).AcquireAsync(default))
        {
            login = session.AcceptLoginAsync(attempt, acquired);
            queued = session.ExecuteAuthenticatedAsync((access, _) => Task.FromResult(access));
            Assert.False(login.IsCompleted);
            Assert.False(queued.IsCompleted);
        }

        Assert.NotNull(await login);
        await Assert.ThrowsAsync<AuthenticationContextChangedException>(() => queued);
        Assert.Equal(acquired.AccessToken, await session.ExecuteAuthenticatedAsync((access, _) => Task.FromResult(access)));
    }

    [Fact]
    public async Task LogoutNetworkFailureKeepsLoginForRetry()
    {
        var saved = Saved();
        var store = new MemoryTokenStore(saved);
        using var http = Http(request => request.RequestUri!.AbsolutePath == "/auth/me"
            ? Account() : new(HttpStatusCode.ServiceUnavailable));

        await Assert.ThrowsAsync<ApiConnectionException>(() => Session(http, store).LogoutAsync());

        Assert.Same(saved, store.Current);
        Assert.Equal(0, store.ClearCount);
    }

    [Fact]
    public async Task TokenFileIoFailureIsNotTreatedAsRevocation()
    {
        var saved = Saved();
        var store = new MemoryTokenStore(saved) { LoadFailure = new IOException("合成読込失敗") };
        using var http = Http(_ => throw new Xunit.Sdk.XunitException("読込失敗後は通信しません。"));

        await Assert.ThrowsAsync<IOException>(() => Session(http, store).RestoreAsync());

        Assert.Same(saved, store.Current);
        Assert.Equal(0, store.ClearCount);
    }

    [Fact]
    public async Task RefreshSaveFailurePreservesExistingFileAndStopsFurtherUse()
    {
        var saved = Saved(-1);
        var store = new MemoryTokenStore(saved) { SaveFailure = new IOException("合成保存失敗") };
        var requests = 0;
        using var http = Http(request =>
        {
            requests++;
            Assert.Equal("/connect/token", request.RequestUri!.AbsolutePath);
            return Rotated();
        });

        await Assert.ThrowsAsync<IOException>(() => Session(http, store).RestoreAsync());

        Assert.Equal(1, requests);
        Assert.Same(saved, store.Current);
        Assert.Equal(0, store.ClearCount);
    }

    [Fact]
    public async Task CallerCancellationPreservesSavedAuthentication()
    {
        var saved = Saved();
        var store = new MemoryTokenStore(saved);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        using var http = Http(_ => throw new Xunit.Sdk.XunitException("キャンセル後は通信しません。"));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Session(http, store).RestoreAsync(cancellation.Token));

        Assert.Same(saved, store.Current);
        Assert.Equal(0, store.ClearCount);
    }

    private static ClientSession Session(HttpClient http, ITokenStore store) =>
        new(new AuthenticationApiClient(Endpoint, http, "monetail-windows", new FixedTime()), Endpoint, store, new FixedTime());

    private static TokenSet ExplicitLoginTokens() => new("explicit-access", "explicit-refresh", Now.AddMinutes(10));

    private static TokenSet Saved(int remainingSeconds = 300) => new("old-access", "old-refresh", Now.AddSeconds(remainingSeconds));

    private static HttpResponseMessage Account() => Json(new
    {
        authUserId = AccountId, displayName = "合成アカウント", expiresAtUtc = Now.AddDays(2), verifiedAtUtc = Now.AddHours(-1)
    });

    private static HttpResponseMessage Rotated() => Json(new
    {
        access_token = "new-access", refresh_token = "new-refresh", token_type = "Bearer", expires_in = 900
    });

    private static HttpResponseMessage Json(object value, HttpStatusCode status = HttpStatusCode.OK) => new(status)
    {
        Content = new StringContent(JsonSerializer.Serialize(value), Encoding.UTF8, "application/json")
    };

    private static void AssertBearer(HttpRequestMessage request, string path, string expected)
    {
        Assert.Equal(path, request.RequestUri!.AbsolutePath);
        Assert.Equal("Bearer", request.Headers.Authorization!.Scheme);
        Assert.Equal(expected, request.Headers.Authorization.Parameter);
    }

    private static HttpClient Http(Func<HttpRequestMessage, HttpResponseMessage> respond) => new(new StubHandler(respond));

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(respond(request));
    }

    private sealed class AsyncHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> respond)
        : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) =>
            respond(request, token);
    }

    private sealed class FixedTime : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class MemoryTokenStore(TokenSet? saved) : ITokenStore
    {
        public TokenSet? Current { get; private set; } = saved;
        public int SaveCount { get; private set; }
        public int ClearCount { get; private set; }
        public IOException? LoadFailure { get; init; }
        public IOException? SaveFailure { get; set; }
        public TokenSet? Load(ApiEndpoint endpoint)
        {
            Assert.Equal(Endpoint, endpoint);
            if (LoadFailure is not null) throw LoadFailure;
            return Current;
        }
        public void Save(ApiEndpoint endpoint, TokenSet tokens)
        {
            Assert.Equal(Endpoint, endpoint);
            if (SaveFailure is not null) throw SaveFailure;
            Current = tokens;
            SaveCount++;
        }
        public void Clear() { Current = null; ClearCount++; }
    }

    private sealed class TrackingTokenStore(TokenSet saved) : ITokenStore
    {
        private readonly ITokenStore store = new MemoryTokenStore(saved);
        public int Acquisitions { get; private set; }
        public int ClearedAtAcquisition { get; private set; }

        public ValueTask<IDisposable> AcquireAsync(CancellationToken token)
        {
            Acquisitions++;
            return store.AcquireAsync(token);
        }

        public TokenSet? Load(ApiEndpoint endpoint) => store.Load(endpoint);
        public void Save(ApiEndpoint endpoint, TokenSet tokens) => store.Save(endpoint, tokens);

        public void Clear()
        {
            using var extra = store.TryAcquire();
            Assert.Null(extra);
            ClearedAtAcquisition = Acquisitions;
            store.Clear();
        }
    }
}
