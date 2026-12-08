using System.Security.Cryptography;
using Monetail.Windows.Client.Transport;
using Monetail.Windows.Client.Ledgers;

namespace Monetail.Windows.Client.Authentication;

/// <summary>保存した認証をサーバーで確認し、必要な更新と失効時の削除を行う。</summary>
public sealed class ClientSession(MonetailApiClient api, ApiEndpoint endpoint, ITokenStore tokens,
    TimeProvider? timeProvider = null, ClientSettingsStore? settings = null)
{
    private readonly TimeProvider time = timeProvider ?? TimeProvider.System;
    private readonly SemaphoreSlim gate = new(1, 1);
    private TokenSet? observedTokens;
    private long refreshFailureVersion;
    public TaxRateHistoryCache TaxRates { get; } = new();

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
            TaxRates.Clear();
            throw;
        }
        finally { gate.Release(); }
    }

    /// <summary>起動前に保存情報の有無を調べる。排他中の欠落・破損は復元処理に委ねる。</summary>
    public bool HasSavedAuthentication()
    {
        EnsureEndpoint();
        if (tokens.Load(endpoint, out _) is not null) return true;
        using var lease = tokens.TryAcquire();
        return lease is null || ReadLocked() is not null;
    }

    public async Task<AuthenticatedAccount?> RestoreAsync(CancellationToken cancellationToken = default)
    {
        await EnterExistingSessionAsync(cancellationToken);
        try
        {
            TaxRates.Clear();
            var current = await ReadCurrentAsync(cancellationToken);
            return current is null ? null : await ValidateAsync(current, cancellationToken);
        }
        finally { gate.Release(); }
    }

    public sealed class LoginAttempt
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
    public async Task<LoginAttempt> BeginLoginAsync(CancellationToken cancellationToken = default)
    {
        using var lease = await tokens.AcquireAsync(cancellationToken);
        EnsureEndpoint();
        return new LoginAttempt(this, tokens.ReadStamp(endpoint));
    }

    public async Task<AuthenticatedAccount?> AcceptLoginAsync(LoginAttempt attempt, TokenSet acquired,
        CancellationToken cancellationToken = default)
    {
        await gate.WaitAsync(cancellationToken);
        try
        {
            using (await tokens.AcquireAsync(cancellationToken))
            {
                cancellationToken.ThrowIfCancellationRequested();
                EnsureEndpoint();
                if (!ReferenceEquals(attempt.Owner, this) || !Equals(attempt.Stamp, tokens.ReadStamp(endpoint)))
                    throw new AuthenticationContextChangedException();

                TaxRates.Clear();
                // 認可コードは再利用できないので、本人確認より先に取得済みの値を保存する。
                tokens.Save(endpoint, acquired);
                observedTokens = acquired;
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
            using var lease = await tokens.AcquireAsync(cancellationToken);
            var current = ReadLocked();
            if (current is null)
            {
                TaxRates.Clear();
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
        var version = Volatile.Read(ref refreshFailureVersion);
        await gate.WaitAsync(token);
        if (version == Volatile.Read(ref refreshFailureVersion)) return;

        // 更新失敗より前から待っていた操作は、旧更新トークンを再送しない。
        gate.Release();
        token.ThrowIfCancellationRequested();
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
        catch (Exception error) when (error is AuthenticationRejectedException or LedgerRequestException or
            CategoryRequestException or PeopleRequestException or PaymentMethodRequestException or ParticipantRequestException or
            ReceiptRequestException or TaxRateRequestException or TransferRequestException)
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
            EnsureCurrentContext();
            tokens.Save(endpoint, updated);
            observedTokens = updated;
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
        EnsureEndpoint();
        var current = tokens.Load(endpoint, out _);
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
        EnsureEndpoint();
        var current = tokens.Load(endpoint, out var corrupt);
        if (corrupt) tokens.Clear();
        if (current is not null) EnsureSameContext(current);
        return current;
    }

    internal void EnsureCurrentContext()
    {
        EnsureEndpoint();
        var current = tokens.Load(endpoint, out _);
        if (current is null)
        {
            TaxRates.Clear();
            throw new AuthenticationContextChangedException();
        }
        EnsureSameContext(current);
    }

    private void EnsureEndpoint()
    {
        if (settings is not null && !Equals(endpoint, settings.Load()))
        {
            TaxRates.Clear();
            throw new AuthenticationContextChangedException();
        }
    }

    private void EnsureSameContext(TokenSet current)
    {
        if (observedTokens is not null &&
            (observedTokens.AccessToken != current.AccessToken || observedTokens.RefreshToken != current.RefreshToken ||
                observedTokens.AccessTokenExpiresAtUtc != current.AccessTokenExpiresAtUtc))
        {
            TaxRates.Clear();
            throw new AuthenticationContextChangedException();
        }
        observedTokens = current;
    }

    private async Task ClearObservedAsync(CancellationToken token)
    {
        if (observedTokens is null)
        {
            TaxRates.Clear();
            return;
        }
        using var lease = await tokens.AcquireAsync(token);
        ClearObservedLocked();
    }

    private void ClearObservedLocked()
    {
        TaxRates.Clear();
        if (observedTokens is null) return;
        EnsureEndpoint();
        var current = tokens.Load(endpoint, out _);
        if (current is not null)
        {
            EnsureSameContext(current);
            tokens.Clear();
        }
        observedTokens = null;
    }
}
