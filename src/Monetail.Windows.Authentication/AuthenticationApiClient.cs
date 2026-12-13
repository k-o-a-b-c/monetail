using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Monetail.Windows.Authentication;

/// <summary>固定HTTPS接続先へ認証プロトコルの要求を送る。</summary>
internal sealed class AuthenticationApiClient(ApiEndpoint endpoint, HttpClient http, string clientId,
    TimeProvider? timeProvider = null)
{
    private const int MaximumResponseBytes = 65_536;
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);
    private readonly TimeProvider time = timeProvider ?? TimeProvider.System;

    public async Task CheckConnectionAsync(CancellationToken cancellationToken = default)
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
            ["redirect_uri"] = redirectUri.AbsoluteUri, ["client_id"] = clientId
        }, null, cancellationToken);

    public Task<TokenSet> RefreshAsync(string refreshToken, CancellationToken cancellationToken = default) =>
        ExchangeAsync(new Dictionary<string, string>
        {
            ["grant_type"] = "refresh_token", ["refresh_token"] = refreshToken, ["client_id"] = clientId
        }, refreshToken, cancellationToken);

    public async Task LogoutAsync(string accessToken, CancellationToken cancellationToken = default) =>
        await SendAsync(HttpMethod.Post, "auth/logout", accessToken, null, false, cancellationToken);

    private async Task<TokenSet> ExchangeAsync(Dictionary<string, string> form, string? usedRefreshToken,
        CancellationToken cancellationToken)
    {
        // 応答到着時刻を起点にしてサーバーの期限を過大評価しないよう、送信前に記録する。
        var requestedAt = time.GetUtcNow();
        var response = await SendAsync(HttpMethod.Post, "connect/token", null, form, true, cancellationToken);
        // DOMで未知の値を含む重複キーとUTF-8を検証し、既知項目は標準デシリアライズで読む。
        using var document = Parse(response, tokenExchange: true);
        TokenResponse tokens;
        string? refresh;
        try
        {
            tokens = document.RootElement.Deserialize<TokenResponse>() ?? throw new ApiConnectionException();
            refresh = tokens.RefreshToken.ValueKind == JsonValueKind.String ? tokens.RefreshToken.GetString() : null;
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException)
        {
            throw new ApiConnectionException();
        }
        if (!string.Equals(tokens.TokenType, "Bearer", StringComparison.OrdinalIgnoreCase) ||
            tokens.AccessToken is not { } accessToken || !IsBearerToken(accessToken) ||
            tokens.ExpiresIn is <= 0 or > 900)
            throw new ApiConnectionException();

        if (tokens.RefreshToken.ValueKind != JsonValueKind.Undefined &&
            (string.IsNullOrWhiteSpace(refresh) || refresh.Any(c => c is < ' ' or > '~')))
            throw new ApiConnectionException();
        if (usedRefreshToken is not null && (refresh is null || string.Equals(refresh, usedRefreshToken, StringComparison.Ordinal)))
            throw new ApiConnectionException();
        return new TokenSet(accessToken, refresh, requestedAt.AddSeconds(tokens.ExpiresIn));
    }

    private static bool IsBearerToken(string value)
    {
        var unpadded = value.AsSpan().TrimEnd('=');
        const string alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789-._~+/";
        return !unpadded.IsEmpty && unpadded.IndexOfAnyExcept(alphabet) < 0;
    }

    private async Task<byte[]> SendAsync(HttpMethod method, string path, string? bearer,
        Dictionary<string, string>? form, bool tokenExchange, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(AuthenticationConnection.ConnectionTimeout);
        try
        {
            using var request = new HttpRequestMessage(method, endpoint.Resolve(path));
            if (bearer is not null)
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
            if (form is not null)
                request.Content = new FormUrlEncodedContent(form);

            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            if (response.StatusCode == HttpStatusCode.Unauthorized && bearer is not null)
                throw new AuthenticationRejectedException();
            if ((int)response.StatusCode is >= 300 and < 400)
                throw new ApiConnectionException();
            if (response.IsSuccessStatusCode && (!tokenExchange || response.StatusCode == HttpStatusCode.OK))
                return await ReadBoundedAsync(response.Content, timeout.Token);
            if (response.IsSuccessStatusCode)
                throw new ApiConnectionException();
            var bytes = await ReadBoundedAsync(response.Content, timeout.Token);
            if (tokenExchange && response.StatusCode == HttpStatusCode.BadRequest)
            {
                using var error = Parse(bytes, tokenExchange: true);
                if (String(error.RootElement, "error") == "invalid_grant")
                    throw new AuthenticationRejectedException();
            }
            throw new ApiConnectionException();
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new ApiConnectionException();
        }
        catch (Exception error) when (error is HttpRequestException or IOException or FormatException)
        {
            throw new ApiConnectionException();
        }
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

    private sealed record TokenResponse(
        [property: JsonPropertyName("token_type")] string? TokenType,
        [property: JsonPropertyName("access_token")] string? AccessToken,
        [property: JsonPropertyName("expires_in")] int ExpiresIn,
        [property: JsonPropertyName("refresh_token")] JsonElement RefreshToken)
    {
        public override string ToString() => nameof(TokenResponse);
    }
}
