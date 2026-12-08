using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Monetail.Windows.Client.Authentication;

namespace Monetail.Windows.Client.Transport;

/// <summary>Cookieを共有せず、固定HTTPS接続先へWindows用の認証要求を送る。</summary>
public sealed partial class MonetailApiClient(ApiEndpoint endpoint, HttpClient http, TimeProvider? timeProvider = null)
{
    public const string ClientId = "monetail-windows";
    public static readonly TimeSpan ConnectionTimeout = TimeSpan.FromSeconds(10);
    private const int MaximumResponseBytes = 65_536;
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);
    private readonly TimeProvider time = timeProvider ?? TimeProvider.System;

    public static HttpClient CreateHttpClient() => new(new HttpClientHandler
    {
        AllowAutoRedirect = false,
        UseCookies = false
    }) { Timeout = Timeout.InfiniteTimeSpan };

    public async Task CheckConnectionAsync(CancellationToken cancellationToken = default)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(ConnectionTimeout);
        try { await CheckConnectionCoreAsync(timeout.Token); }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested) { throw new ApiConnectionException(); }
    }

    private async Task CheckConnectionCoreAsync(CancellationToken cancellationToken)
    {
        var response = await SendAsync(HttpMethod.Get, ".well-known/openid-configuration", null, null, false, cancellationToken);
        using var document = Parse(response);
        var metadata = document.RootElement;
        if (!SameEndpoint(metadata, "issuer", endpoint.BaseUri) ||
            !SameEndpoint(metadata, "authorization_endpoint", endpoint.Resolve("connect/authorize")) ||
            !SameEndpoint(metadata, "token_endpoint", endpoint.Resolve("connect/token")) ||
            !Contains(metadata, "response_types_supported", "code") ||
            !Contains(metadata, "code_challenge_methods_supported", "S256"))
            throw new ApiConnectionException();
    }

    public async Task<AuthenticatedAccount> GetCurrentUserAsync(string accessToken, CancellationToken cancellationToken = default)
    {
        var response = await SendAsync(HttpMethod.Get, "auth/me", accessToken, null, false, cancellationToken);
        using var document = Parse(response);
        var json = document.RootElement;
        if (!Guid.TryParse(String(json, "authUserId"), out var id) ||
            String(json, "displayName") is not { Length: > 0 } displayName ||
            !Date(json, "expiresAtUtc", out var expires) || !Date(json, "verifiedAtUtc", out var verified))
            throw new ApiConnectionException();
        return new AuthenticatedAccount(id, displayName, expires, verified);
    }

    public Task<TokenSet> ExchangeCodeAsync(string code, string verifier, Uri redirectUri,
        CancellationToken cancellationToken = default) => ExchangeAsync(new Dictionary<string, string>
        {
            ["grant_type"] = "authorization_code", ["code"] = code, ["code_verifier"] = verifier,
            ["redirect_uri"] = redirectUri.AbsoluteUri, ["client_id"] = ClientId
        }, null, cancellationToken);

    public Task<TokenSet> RefreshAsync(string refreshToken, CancellationToken cancellationToken = default) =>
        ExchangeAsync(new Dictionary<string, string>
        {
            ["grant_type"] = "refresh_token", ["refresh_token"] = refreshToken, ["client_id"] = ClientId
        }, refreshToken, cancellationToken);

    public async Task LogoutAsync(string accessToken, CancellationToken cancellationToken = default) =>
        await SendAsync(HttpMethod.Post, "auth/logout", accessToken, null, false, cancellationToken);

    private async Task<TokenSet> ExchangeAsync(Dictionary<string, string> form, string? usedRefreshToken,
        CancellationToken cancellationToken)
    {
        // 応答到着時刻を起点にしてサーバーの期限を過大評価しないよう、送信前に記録する。
        var requestedAt = time.GetUtcNow();
        var response = await SendResponseAsync(HttpMethod.Post, "connect/token", null, form, true, cancellationToken,
            ReadBoundedAsync, successStatus: HttpStatusCode.OK);
        using var document = Parse(response, tokenExchange: true);
        try { return ReadTokens(document.RootElement, usedRefreshToken, requestedAt); }
        catch (InvalidOperationException) { throw new ApiConnectionException(); }
    }

    private static TokenSet ReadTokens(JsonElement json, string? usedRefreshToken, DateTimeOffset requestedAt)
    {
        if (!string.Equals(String(json, "token_type"), "Bearer", StringComparison.OrdinalIgnoreCase) ||
            String(json, "access_token") is not { } accessToken || !IsBearerToken(accessToken) ||
            !json.TryGetProperty("expires_in", out var lifetime) || lifetime.ValueKind != JsonValueKind.Number || !lifetime.TryGetInt32(out var seconds) || seconds <= 0 || seconds > 900)
            throw new ApiConnectionException();
        var refresh = String(json, "refresh_token");
        if (json.TryGetProperty("refresh_token", out _) &&
            (string.IsNullOrWhiteSpace(refresh) || refresh.Any(c => c is < ' ' or > '~')))
            throw new ApiConnectionException();
        if (usedRefreshToken is not null && (refresh is null || string.Equals(refresh, usedRefreshToken, StringComparison.Ordinal)))
            throw new ApiConnectionException();
        return new TokenSet(accessToken, refresh, requestedAt.AddSeconds(seconds));
    }

    private static bool IsBearerToken(string value)
    {
        var unpadded = value.AsSpan().TrimEnd('=');
        const string alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789-._~+/";
        return !unpadded.IsEmpty && unpadded.IndexOfAnyExcept(alphabet) < 0;
    }

    private Task<byte[]> SendAsync(HttpMethod method, string path, string? bearer,
        Dictionary<string, string>? form, bool tokenExchange, CancellationToken cancellationToken, HttpContent? body = null,
        Func<HttpStatusCode, byte[], Exception>? failure = null, bool includeStoreFailure = false) =>
        SendResponseAsync(method, path, bearer, form, tokenExchange, cancellationToken, ReadBoundedAsync, body, failure, includeStoreFailure);

    // 送信/認証/エラー境界は共用し、成功本文の読取方式だけを選ぶ。既存APIは引き続き64KiB以内。
    private async Task<T> SendResponseAsync<T>(HttpMethod method, string path, string? bearer,
        Dictionary<string, string>? form, bool tokenExchange, CancellationToken cancellationToken,
        Func<HttpContent, CancellationToken, Task<T>> readSuccess, HttpContent? body = null,
        Func<HttpStatusCode, byte[], Exception>? failure = null, bool includeStoreFailure = false,
        HttpStatusCode? successStatus = null, Func<HttpResponseMessage, CancellationToken, Task<Exception>>? readFailure = null,
        Func<Exception, Exception>? connectionFailure = null, Action<HttpResponseMessage>? validateSuccess = null)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(ConnectionTimeout);
        try
        {
            using var request = new HttpRequestMessage(method, ResolveRequestUri(path));
            if (bearer is not null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
            if (form is not null) request.Content = new FormUrlEncodedContent(form);
            else if (body is not null) request.Content = body;
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            if (response.StatusCode == HttpStatusCode.Unauthorized && bearer is not null) throw new AuthenticationRejectedException();
            // 方向転換先へ認証情報を持ち出さない。生成用HttpClientでは自動転送も無効にする。
            if ((int)response.StatusCode is >= 300 and < 400) throw new ApiConnectionException();
            if (response.IsSuccessStatusCode)
            {
                if (successStatus is not null && response.StatusCode != successStatus) throw new ApiConnectionException();
                validateSuccess?.Invoke(response);
                return await readSuccess(response.Content, timeout.Token);
            }
            if (readFailure is not null) throw await readFailure(response, timeout.Token);
            var bytes = await ReadBoundedAsync(response.Content, timeout.Token);
            if (failure is not null && (response.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.Forbidden or
                HttpStatusCode.NotFound or HttpStatusCode.Conflict or HttpStatusCode.TooManyRequests ||
                includeStoreFailure && response.StatusCode == HttpStatusCode.ServiceUnavailable))
                throw failure(response.StatusCode, bytes);
            if (path.StartsWith("ledgers", StringComparison.Ordinal) && response.StatusCode is
                HttpStatusCode.BadRequest or HttpStatusCode.NotFound or HttpStatusCode.Conflict or HttpStatusCode.TooManyRequests)
                throw new LedgerRequestException(response.StatusCode);
            if (tokenExchange && response.StatusCode == HttpStatusCode.BadRequest)
            {
                using var error = Parse(bytes, tokenExchange: true);
                try
                {
                    if (String(error.RootElement, "error") == "invalid_grant") throw new AuthenticationRejectedException();
                }
                catch (InvalidOperationException) { throw new ApiConnectionException(); }
            }
            throw new ApiConnectionException();
        }
        catch (OperationCanceledException error) when (!cancellationToken.IsCancellationRequested) { throw connectionFailure?.Invoke(error) ?? new ApiConnectionException(); }
        catch (HttpRequestException error) { throw connectionFailure?.Invoke(error) ?? new ApiConnectionException(); }
        catch (IOException error) { throw connectionFailure?.Invoke(error) ?? new ApiConnectionException(); }
        catch (FormatException error) { throw connectionFailure?.Invoke(error) ?? new ApiConnectionException(); }
    }

    private Uri ResolveRequestUri(string path)
    {
        if (!path.EndsWith("%20", StringComparison.Ordinal) || !path.Contains('?'))
            return endpoint.Resolve(path);

        // .NET 11のUriは国際化クエリ末尾の%20を落とす。正規化とオリジン確認の後で末尾の区切り文字だけを外す。
        var canonical = endpoint.Resolve(path + "&").AbsoluteUri;
        return new Uri(canonical[..^1], new UriCreationOptions { DangerousDisablePathAndQueryCanonicalization = true });
    }

    private static async Task<byte[]> ReadBoundedAsync(HttpContent content, CancellationToken cancellationToken)
    {
        if (content.Headers.ContentLength > MaximumResponseBytes) throw new ApiConnectionException();
        await using var source = await content.ReadAsStreamAsync(cancellationToken);
        using var destination = new MemoryStream();
        var buffer = new byte[4096];
        int count;
        while ((count = await source.ReadAsync(buffer, cancellationToken)) != 0)
        {
            if (destination.Length + count > MaximumResponseBytes) throw new ApiConnectionException();
            destination.Write(buffer, 0, count);
        }
        return destination.ToArray();
    }

    private static JsonDocument Parse(byte[] bytes, bool tokenExchange = false)
    {
        try
        {
            if (tokenExchange) StrictUtf8.GetCharCount(bytes);
            var document = JsonDocument.Parse(bytes, new JsonDocumentOptions { AllowDuplicateProperties = !tokenExchange });
            if (document.RootElement.ValueKind == JsonValueKind.Object) return document;
            document.Dispose();
        }
        catch (JsonException) { }
        catch (DecoderFallbackException) { }
        throw new ApiConnectionException();
    }

    private static string? String(JsonElement json, string name) =>
        json.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static bool Date(JsonElement json, string name, out DateTimeOffset value)
    {
        value = default;
        return json.TryGetProperty(name, out var item) && item.ValueKind == JsonValueKind.String && item.TryGetDateTimeOffset(out value);
    }

    private static bool SameEndpoint(JsonElement json, string name, Uri expected) =>
        Uri.TryCreate(String(json, name), UriKind.Absolute, out var value) &&
        value.UserInfo.Length == 0 && value.Fragment.Length == 0 && value == expected;

    private static bool Contains(JsonElement json, string name, string expected) =>
        json.TryGetProperty(name, out var values) && values.ValueKind == JsonValueKind.Array &&
        values.EnumerateArray().Any(value => value.ValueKind == JsonValueKind.String && value.GetString() == expected);
}
