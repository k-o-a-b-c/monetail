using System.Security.Cryptography;

namespace Monetail.Windows.Authentication;

/// <summary>保存した認証をサーバーで確認し、必要な更新と失効時の削除を行う。</summary>
public sealed class ClientSession
{
    private readonly AuthenticationApiClient api;
    private readonly ITokenStore tokens;
    private readonly ClientSettingsStore? settings;
    private readonly TimeProvider time;
    private readonly object contextGate = new();
    // 現在の接続から外れたセッションは、明示ログインでも再利用できない。
    // セッション操作は gate → 保存先の排他 → contextGate の順。contextGate 内では await しない。
    private static readonly object Retired = new();
    private sealed class Ended;

    internal ClientSession(AuthenticationApiClient api, ApiEndpoint endpoint, ITokenStore tokens,
        TimeProvider? timeProvider = null, ClientSettingsStore? settings = null)
    {
        this.api = api;
        Endpoint = endpoint;
        this.tokens = tokens;
        this.settings = settings;
        time = timeProvider ?? TimeProvider.System;
    }

    public ApiEndpoint Endpoint { get; }

    /// <summary>キャッシュを同期的に無効化する通知。購読先から認証処理へ再入しない。</summary>
    public event Action? AuthenticationInvalidated;

    internal void Retire()
    {
        lock (contextGate)
        {
            Volatile.Write(ref sessionLifetime, Retired);
            AuthenticationInvalidated?.Invoke();
        }
    }

    private void Invalidate(long? expectedVersion = null)
    {
        lock (contextGate)
        {
            if (ReferenceEquals(sessionLifetime, Retired) ||
                (expectedVersion.HasValue && expectedVersion.Value != invalidationVersion))
                return;

            Interlocked.Increment(ref invalidationVersion);
            AuthenticationInvalidated?.Invoke();
        }
    }

    private AuthenticationContextChangedException ChangedContext()
    {
        Invalidate();
        return new AuthenticationContextChangedException();
    }
    private readonly SemaphoreSlim gate = new(1, 1);
    private TokenSet? observedTokens;
    // 終了後も新しい世代を持ち、ログアウト前に始めたログインと待機中の操作を切り離す。
    private object sessionLifetime = new();
    private long refreshFailureVersion;
    private long invalidationVersion;

    public async Task<T> ExecuteAuthenticatedAsync<T>(Func<string, CancellationToken, Task<T>> operation,
        CancellationToken cancellationToken = default)
    {
        await EnterExistingSessionAsync(cancellationToken);
        try
        {
            var current = await ReadCurrentAsync(cancellationToken);
            if (current is null)
            {
                await ClearObservedAsync(false, cancellationToken);
                throw new AuthenticationRejectedException();
            }
            return await ExecuteWithTokenAsync(current, operation, false, cancellationToken);
        }
        finally { gate.Release(); }
    }

    /// <summary>起動前に保存情報の有無を調べる。排他中の欠落・破損は復元処理に委ねる。</summary>
    public bool HasSavedAuthentication()
    {
        EnsureNotRetired();
        if (Volatile.Read(ref sessionLifetime) is Ended) return false;
        EnsureEndpoint();
        if (LoadTokens() is not null) return true;
        using var lease = tokens.TryAcquire();
        return lease is null || ReadCurrent(repair: true) is not null;
    }

    public async Task<AuthenticatedAccount?> RestoreAsync(CancellationToken cancellationToken = default)
    {
        await EnterExistingSessionAsync(cancellationToken);
        try
        {
            Invalidate();
            var current = await ReadCurrentAsync(cancellationToken);
            return current is null ? null : await ValidateAsync(current, cancellationToken);
        }
        finally { gate.Release(); }
    }

    internal sealed class LoginAttempt(object lifetime, object? stamp)
    {
        internal object Lifetime { get; } = lifetime;
        internal object? Stamp { get; } = stamp;
    }

    /// <summary>ブラウザーを開く前に、後で置換してよい保存値を確定する。</summary>
    internal async Task<BrowserOAuthLogin> BeginBrowserLoginAsync(AuthenticationApplication application, CancellationToken token)
    {
        var attempt = await BeginLoginAsync(token);
        token.ThrowIfCancellationRequested();
        return new BrowserOAuthLogin(api, Endpoint, application,
            (acquired, cancellation) => AcceptLoginAsync(attempt, acquired, cancellation));
    }

    internal async Task<LoginAttempt> BeginLoginAsync(CancellationToken cancellationToken = default)
    {
        var lifetime = Volatile.Read(ref sessionLifetime);
        using var lease = await tokens.AcquireAsync(cancellationToken);
        lock (contextGate)
        {
            EnsureEndpoint();
            if (!ReferenceEquals(lifetime, sessionLifetime))
                throw new AuthenticationContextChangedException();
            return new LoginAttempt(lifetime, tokens.ReadStamp(Endpoint));
        }
    }

    internal async Task<AuthenticatedAccount?> AcceptLoginAsync(LoginAttempt attempt, TokenSet acquired,
        CancellationToken cancellationToken = default)
    {
        await gate.WaitAsync(cancellationToken);
        try
        {
            using (await tokens.AcquireAsync(cancellationToken))
            lock (contextGate)
            {
                cancellationToken.ThrowIfCancellationRequested();
                EnsureEndpoint();
                if (!ReferenceEquals(attempt.Lifetime, sessionLifetime) || !Equals(attempt.Stamp, tokens.ReadStamp(Endpoint)))
                    throw new AuthenticationContextChangedException();

                Invalidate();
                // 認可コードは再利用できないので、本人確認より先に取得済みの値を保存する。
                tokens.Save(Endpoint, acquired);
                observedTokens = acquired;
                Volatile.Write(ref sessionLifetime, new object());
            }

            return await ValidateAsync(acquired, cancellationToken);
        }
        finally { gate.Release(); }
    }

    public async Task LogoutAsync(CancellationToken cancellationToken = default)
    {
        await EnterExistingSessionAsync(cancellationToken);
        try
        {
            lock (contextGate)
            {
                EnsureNotRetired();
                if (sessionLifetime is Ended)
                {
                    EndSession();
                    return;
                }
            }
            using var lease = await tokens.AcquireAsync(cancellationToken);
            var current = ReadCurrent(repair: true);
            if (current is null)
            {
                lock (contextGate)
                {
                    EnsureNotRetired();
                    Invalidate();
                    EndSession();
                }
                return;
            }

            string accessToken;
            try
            {
                accessToken = await ExecuteWithTokenAsync(current, async (access, token) =>
                {
                    await api.GetCurrentUserAsync(access, token);
                    return access;
                }, true, cancellationToken);
            }
            catch (AuthenticationRejectedException)
            {
                // 更新拒否と再確認後の401は同じ排他内ですでに処理した。
                return;
            }

            try { await api.LogoutAsync(accessToken, cancellationToken); }
            catch (AuthenticationRejectedException) { }
            ClearObservedLocked();
        }
        finally { gate.Release(); }
    }

    private async Task EnterExistingSessionAsync(CancellationToken token)
    {
        var lifetime = Volatile.Read(ref sessionLifetime);
        var version = Volatile.Read(ref refreshFailureVersion);
        await gate.WaitAsync(token);
        var sameSession = ReferenceEquals(lifetime, Volatile.Read(ref sessionLifetime));
        if (sameSession && !ReferenceEquals(lifetime, Retired) && version == Volatile.Read(ref refreshFailureVersion)) return;

        gate.Release();
        token.ThrowIfCancellationRequested();
        if (!sameSession || ReferenceEquals(lifetime, Retired)) throw new AuthenticationContextChangedException();
        // 更新失敗より前から待っていた操作は、旧更新トークンを再送しない。
        throw new ApiConnectionException();
    }

    private async Task<AuthenticatedAccount?> ValidateAsync(TokenSet current, CancellationToken token)
    {
        try { return await ExecuteWithTokenAsync(current, api.GetCurrentUserAsync, false, token); }
        catch (AuthenticationRejectedException) { return null; }
    }

    private async Task<T> ExecuteWithTokenAsync<T>(TokenSet current, Func<string, CancellationToken, Task<T>> operation,
        bool hasStoreLease, CancellationToken token)
    {
        var refreshed = current.AccessTokenExpiresAtUtc <= time.GetUtcNow().AddSeconds(30);
        if (refreshed) current = await RefreshAsync(current, hasStoreLease, token);
        if (!refreshed)
        {
            try { return await UseCurrentAsync(current, operation, token); }
            catch (AuthenticationRejectedException)
            {
                current = await RefreshAsync(current, hasStoreLease, token);
            }
        }
        try { return await UseCurrentAsync(current, operation, token); }
        catch (AuthenticationRejectedException)
        {
            await ClearObservedAsync(hasStoreLease, token);
            throw;
        }
    }

    private async Task<T> UseCurrentAsync<T>(TokenSet current, Func<string, CancellationToken, Task<T>> operation,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        EnsureCurrentContext();
        var version = Volatile.Read(ref invalidationVersion);
        T result;
        try { result = await operation(current.AccessToken, token); }
        catch (AuthenticationContextChangedException)
        {
            // 呼出側が検出した不一致も通知し、呼出中に通知済みなら重ねて通知しない。
            Invalidate(version);
            throw;
        }
        catch (DefiniteApiResponseException)
        {
            // 確定応答の権限・競合情報も、応答を受け取った認証にだけ適用する。
            EnsureCurrentContext();
            throw;
        }
        EnsureCurrentContext();
        return result;
    }

    private async Task<TokenSet> RefreshAsync(TokenSet current, bool hasStoreLease, CancellationToken token)
    {
        using var lease = hasStoreLease ? null : await tokens.AcquireAsync(token);
        token.ThrowIfCancellationRequested();
        EnsureCurrentContext();
        try
        {
            if (string.IsNullOrWhiteSpace(current.RefreshToken))
                throw new AuthenticationRejectedException();
            var updated = await api.RefreshAsync(current.RefreshToken, token);
            // 応答を受け取れた場合は後続の本人確認や取消より先にローテーションを保存する。
            lock (contextGate)
            {
                EnsureCurrentContext();
                tokens.Save(Endpoint, updated);
                observedTokens = updated;
            }
            return updated;
        }
        catch (AuthenticationRejectedException)
        {
            ClearObservedLocked();
            throw;
        }
        catch (Exception error) when (error is ApiConnectionException or OperationCanceledException or
            IOException or UnauthorizedAccessException or CryptographicException)
        {
            Interlocked.Increment(ref refreshFailureVersion);
            throw;
        }
    }

    private async Task<TokenSet?> ReadCurrentAsync(CancellationToken token)
    {
        var current = ReadCurrent(repair: false);
        if (current is not null || Volatile.Read(ref sessionLifetime) is Ended) return current;

        using var lease = await tokens.AcquireAsync(token);
        return ReadCurrent(repair: true);
    }

    private TokenSet? ReadCurrent(bool repair)
    {
        lock (contextGate)
        {
            EnsureNotRetired();
            if (sessionLifetime is Ended) return null;
            EnsureEndpoint();
            var current = LoadTokens(repair);
            if (current is not null) EnsureSameContext(current);
            return current;
        }
    }

    /// <summary>認証付き操作の中で、取得結果を共有状態へ反映する前に照合する。</summary>
    private void EnsureCurrentContext()
    {
        lock (contextGate)
        {
            if (sessionLifetime is Ended) throw new AuthenticationContextChangedException();
            EnsureEndpoint();
            var current = LoadTokens() ?? throw ChangedContext();
            EnsureSameContext(current);
        }
    }

    private void EnsureNotRetired()
    {
        if (ReferenceEquals(Volatile.Read(ref sessionLifetime), Retired))
            throw new AuthenticationContextChangedException();
    }

    private void EnsureEndpoint()
    {
        EnsureNotRetired();
        if (settings is not null && !Equals(Endpoint, settings.Load()))
            throw ChangedContext();
    }

    private TokenSet? LoadTokens(bool repair = false)
    {
        try { return repair ? ITokenStore.LoadAndRepair(tokens, Endpoint) : tokens.Load(Endpoint, out _); }
        catch (AuthenticationContextChangedException)
        {
            Invalidate();
            throw;
        }
    }

    private void EnsureSameContext(TokenSet current)
    {
        if (observedTokens is not null &&
            (observedTokens.AccessToken != current.AccessToken || observedTokens.RefreshToken != current.RefreshToken ||
                observedTokens.AccessTokenExpiresAtUtc != current.AccessTokenExpiresAtUtc))
            throw ChangedContext();
        observedTokens = current;
    }

    private async Task ClearObservedAsync(bool hasStoreLease, CancellationToken token)
    {
        lock (contextGate)
        {
            if (observedTokens is null)
            {
                Invalidate();
                return;
            }
        }
        using var lease = hasStoreLease ? null : await tokens.AcquireAsync(token);
        ClearObservedLocked();
    }

    private void ClearObservedLocked()
    {
        lock (contextGate)
        {
            EnsureNotRetired();
            if (observedTokens is null)
            {
                Invalidate();
                return;
            }
            EnsureEndpoint();
            var current = LoadTokens();
            if (current is not null) EnsureSameContext(current);
            Invalidate();
            if (current is not null) tokens.Clear();
            EndSession();
        }
    }

    private void EndSession()
    {
        observedTokens = null;
        Volatile.Write(ref sessionLifetime, new Ended());
    }
}
