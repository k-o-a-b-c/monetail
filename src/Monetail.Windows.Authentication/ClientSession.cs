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
    private static readonly object Retired = new();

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

    private void Invalidate()
    {
        lock (contextGate)
        {
            if (!ReferenceEquals(sessionLifetime, Retired))
                AuthenticationInvalidated?.Invoke();
        }
    }
    private readonly SemaphoreSlim gate = new(1, 1);
    private TokenSet? observedTokens;
    // nullはログアウト・失効済み。明示ログインで別の印に替え、以前から待つ操作を切り離す。
    private object? sessionLifetime = new();
    private long refreshFailureVersion;

    public async Task<T> ExecuteAuthenticatedAsync<T>(Func<string, CancellationToken, Task<T>> operation,
        CancellationToken cancellationToken = default)
    {
        await EnterExistingSessionAsync(cancellationToken);
        try
        {
            var current = await ReadCurrentAsync(cancellationToken);
            if (current is null) throw new AuthenticationRejectedException();
            return await ExecuteWithTokenAsync(current, operation, false, cancellationToken);
        }
        catch (AuthenticationRejectedException)
        {
            await ClearObservedAsync(cancellationToken);
            throw;
        }
        catch (AuthenticationContextChangedException)
        {
            Invalidate();
            throw;
        }
        finally { gate.Release(); }
    }

    /// <summary>起動前に保存情報の有無を調べる。排他中の欠落・破損は復元処理に委ねる。</summary>
    public bool HasSavedAuthentication()
    {
        EnsureNotRetired();
        if (Volatile.Read(ref sessionLifetime) is null) return false;
        EnsureEndpoint();
        if (tokens.Load(Endpoint, out _) is not null) return true;
        using var lease = tokens.TryAcquire();
        return lease is null || ReadLocked() is not null;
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

    internal sealed class LoginAttempt
    {
        internal LoginAttempt(ClientSession owner, object? stamp)
        {
            Owner = owner;
            Stamp = stamp;
        }
        internal ClientSession Owner { get; }
        internal object? Stamp { get; }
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
        using var lease = await tokens.AcquireAsync(cancellationToken);
        EnsureEndpoint();
        return new LoginAttempt(this, tokens.ReadStamp(Endpoint));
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
                if (!ReferenceEquals(attempt.Owner, this) || !Equals(attempt.Stamp, tokens.ReadStamp(Endpoint)))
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
            if (sessionLifetime is null) return;
            using var lease = await tokens.AcquireAsync(cancellationToken);
            var current = ReadLocked();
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

            try
            {
                await ExecuteWithTokenAsync(current, api.GetCurrentUserAsync, true, cancellationToken);
                await api.LogoutAsync(observedTokens!.AccessToken, cancellationToken);
            }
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
        catch (AuthenticationRejectedException)
        {
            await ClearObservedAsync(token);
            return null;
        }
    }

    private async Task<T> ExecuteWithTokenAsync<T>(TokenSet current, Func<string, CancellationToken, Task<T>> operation,
        bool lockHeld, CancellationToken token)
    {
        var refreshed = current.AccessTokenExpiresAtUtc <= time.GetUtcNow().AddSeconds(30);
        if (refreshed) current = await RefreshAsync(current, lockHeld, token);
        try
        {
            return await UseCurrentAsync(current, operation, token);
        }
        catch (AuthenticationRejectedException) when (!refreshed)
        {
            current = await RefreshAsync(current, lockHeld, token);
            return await UseCurrentAsync(current, operation, token);
        }
    }

    private async Task<T> UseCurrentAsync<T>(TokenSet current, Func<string, CancellationToken, Task<T>> operation,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        EnsureCurrentContext();
        T result;
        try { result = await operation(current.AccessToken, token); }
        catch (DefiniteApiResponseException)
        {
            // 確定応答の権限・競合情報も、応答を受け取った認証にだけ適用する。
            EnsureCurrentContext();
            throw;
        }
        EnsureCurrentContext();
        return result;
    }

    private async Task<TokenSet> RefreshAsync(TokenSet current, bool lockHeld, CancellationToken token)
    {
        using var lease = lockHeld ? null : await tokens.AcquireAsync(token);
        token.ThrowIfCancellationRequested();
        EnsureCurrentContext();
        if (string.IsNullOrWhiteSpace(current.RefreshToken)) throw new AuthenticationRejectedException();
        try
        {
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
        if (sessionLifetime is null) return null;
        EnsureEndpoint();
        var current = tokens.Load(Endpoint, out _);
        if (current is not null)
        {
            EnsureSameContext(current);
            return current;
        }

        using var lease = await tokens.AcquireAsync(token);
        return ReadLocked();
    }

    private TokenSet? ReadLocked()
    {
        lock (contextGate)
        {
            EnsureNotRetired();
            if (sessionLifetime is null) return null;
            EnsureEndpoint();
            var current = tokens.Load(Endpoint, out var corrupt);
            if (corrupt) tokens.Clear();
            if (current is not null) EnsureSameContext(current);
            return current;
        }
    }

    /// <summary>認証付き操作の中で、取得結果を共有状態へ反映する前に照合する。</summary>
    public void EnsureCurrentContext()
    {
        if (sessionLifetime is null) throw new AuthenticationContextChangedException();
        EnsureEndpoint();
        var current = tokens.Load(Endpoint, out _);
        if (current is null)
        {
            Invalidate();
            throw new AuthenticationContextChangedException();
        }
        EnsureSameContext(current);
        EnsureNotRetired();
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
        {
            Invalidate();
            throw new AuthenticationContextChangedException();
        }
    }

    private void EnsureSameContext(TokenSet current)
    {
        if (observedTokens is not null &&
            (observedTokens.AccessToken != current.AccessToken || observedTokens.RefreshToken != current.RefreshToken ||
                observedTokens.AccessTokenExpiresAtUtc != current.AccessTokenExpiresAtUtc))
        {
            Invalidate();
            throw new AuthenticationContextChangedException();
        }
        observedTokens = current;
    }

    private async Task ClearObservedAsync(CancellationToken token)
    {
        if (observedTokens is null)
        {
            Invalidate();
            return;
        }
        using var lease = await tokens.AcquireAsync(token);
        ClearObservedLocked();
    }

    private void ClearObservedLocked()
    {
        lock (contextGate)
        {
            EnsureNotRetired();
            Invalidate();
            if (observedTokens is null) return;
            EnsureEndpoint();
            var current = tokens.Load(Endpoint, out _);
            if (current is not null)
            {
                EnsureSameContext(current);
                tokens.Clear();
            }
            EndSession();
        }
    }

    private void EndSession()
    {
        observedTokens = null;
        Volatile.Write(ref sessionLifetime, null);
    }
}
