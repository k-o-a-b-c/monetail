using System.Buffers.Text;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace Monetail.Windows.Authentication;

/// <summary>外部ブラウザーと、実行中だけ開くIPv4ループバックで認可コードを受け取る。</summary>
public sealed class BrowserOAuthLogin : IAsyncDisposable
{
    private const string CallbackPath = "/callback/";
    private const int MaximumRequestBytes = 16_384;
    private const string CloseScript = "window.close();";
    private static readonly string CloseScriptHash = Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(CloseScript)));
    private readonly AuthenticationApiClient api;
    private readonly TcpListener listener;
    private readonly string displayName;
    private readonly Func<TokenSet, CancellationToken, Task<AuthenticatedAccount?>> acceptLogin;
    private readonly string verifier = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));
    private readonly string state = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));
    private const int Started = 1;
    private const int Disposed = 2;
    private int status;

    public Uri AuthorizationUri { get; }
    private Uri RedirectUri { get; }

    internal BrowserOAuthLogin(AuthenticationApiClient api, ApiEndpoint endpoint, AuthenticationApplication application,
        Func<TokenSet, CancellationToken, Task<AuthenticatedAccount?>> acceptLogin)
    {
        this.api = api;
        this.acceptLogin = acceptLogin;
        displayName = WebUtility.HtmlEncode(application.DisplayName);
        listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Server.ExclusiveAddressUse = true;
        listener.Start();
        RedirectUri = new UriBuilder(Uri.UriSchemeHttp, IPAddress.Loopback.ToString(), ((IPEndPoint)listener.LocalEndpoint).Port,
            CallbackPath).Uri;
        var challenge = Base64Url.EncodeToString(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
        var query = new Dictionary<string, string>
        {
            ["client_id"] = application.ClientId, ["response_type"] = "code", ["response_mode"] = "query",
            ["redirect_uri"] = RedirectUri.AbsoluteUri, ["scope"] = application.ApiScope + " offline_access",
            ["code_challenge"] = challenge, ["code_challenge_method"] = "S256", ["state"] = state
        };
        AuthorizationUri = new UriBuilder(endpoint.Resolve("connect/authorize"))
        {
            Query = string.Join("&", query.Select(pair => Uri.EscapeDataString(pair.Key) + "=" + Uri.EscapeDataString(pair.Value)))
        }.Uri;
    }

    public async Task<AuthenticatedAccount?> CompleteAsync(Action? exchangeCompleted = null,
        CancellationToken cancellationToken = default)
    {
        var tokens = await ExchangeAsync(cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        exchangeCompleted?.Invoke();
        return await acceptLogin(tokens, cancellationToken);
    }

    internal async Task<TokenSet> ExchangeAsync(CancellationToken cancellationToken = default)
    {
        var previous = Interlocked.CompareExchange(ref status, Started, 0);
        ObjectDisposedException.ThrowIf(previous == Disposed, this);
        if (previous == Started) throw new InvalidOperationException("認証待ちは一度だけ開始できます。");
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            using var client = await listener.AcceptTcpClientAsync(cancellationToken);
            using var requestTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            requestTimeout.CancelAfter(TimeSpan.FromSeconds(5));
            var stream = client.GetStream();
            Dictionary<string, string>? query;
            try
            {
                query = await ReadCallbackAsync(stream, requestTimeout.Token);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested) { continue; }
            catch (IOException) { continue; }
            if (query is null || !query.TryGetValue("state", out var receivedState) || !StateMatches(receivedState) ||
                query.ContainsKey("code") == query.ContainsKey("error") ||
                (query.TryGetValue("code", out var suppliedCode) && string.IsNullOrWhiteSpace(suppliedCode)))
            {
                await ReplySafelyAsync(stream, false, false, cancellationToken);
                continue;
            }
            if (query.ContainsKey("error"))
            {
                await ReplySafelyAsync(stream, false, true, cancellationToken);
                throw new AuthenticationRejectedException();
            }
            try
            {
                var tokens = await api.ExchangeCodeAsync(query["code"], verifier, RedirectUri, cancellationToken);
                await ReplySafelyAsync(stream, true, true, cancellationToken);
                return tokens;
            }
            catch
            {
                await ReplySafelyAsync(stream, false, true, cancellationToken);
                throw;
            }
        }
    }

    private bool StateMatches(string supplied) => supplied.Length == state.Length &&
        CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(supplied), Encoding.UTF8.GetBytes(state));

    private async Task<Dictionary<string, string>?> ReadCallbackAsync(NetworkStream stream, CancellationToken cancellationToken)
    {
        // HTTPの受付はこの固定パスへのGETだけ。本文・転送・外部インターフェースは扱わない。
        var bytes = new byte[MaximumRequestBytes];
        var length = 0;
        while (length < bytes.Length)
        {
            var count = await stream.ReadAsync(bytes.AsMemory(length), cancellationToken);
            if (count == 0) return null;
            var start = Math.Max(0, length - 3);
            length += count;
            var end = bytes.AsSpan(start, length - start).IndexOf("\r\n\r\n"u8);
            if (end < 0) continue;
            var headerLength = start + end + 4;
            return headerLength < MaximumRequestBytes ? ReadCallback(Encoding.ASCII.GetString(bytes, 0, headerLength)) : null;
        }
        return null;
    }

    private Dictionary<string, string>? ReadCallback(string headers)
    {
        var lines = headers.Split("\r\n");
        var first = lines[0].Split(' ');
        if (first.Length != 3 || first[0] != "GET" || first[2] is not ("HTTP/1.1" or "HTTP/1.0") ||
            !first[1].StartsWith(CallbackPath + "?", StringComparison.Ordinal) || first[1].Contains('#')) return null;
        var hosts = lines.Skip(1).Where(line => line.StartsWith("Host:", StringComparison.OrdinalIgnoreCase)).ToArray();
        if (hosts.Length != 1 || !string.Equals(hosts[0][5..].Trim(), RedirectUri.Authority, StringComparison.OrdinalIgnoreCase)) return null;
        var query = new Dictionary<string, string>(StringComparer.Ordinal);
        try
        {
            foreach (var part in first[1][(CallbackPath.Length + 1)..].Split('&'))
            {
                var pair = part.Split('=', 2);
                if (pair.Length != 2 || !ValidEscapes(pair[0]) || !ValidEscapes(pair[1]) ||
                    !query.TryAdd(WebUtility.UrlDecode(pair[0]), WebUtility.UrlDecode(pair[1]))) return null;
            }
        }
        catch (ArgumentException) { return null; }
        return query;
    }

    private static bool ValidEscapes(string text)
    {
        for (var index = 0; index < text.Length; index++)
            if (text[index] == '%' && (index + 2 >= text.Length || !Uri.IsHexDigit(text[++index]) || !Uri.IsHexDigit(text[++index]))) return false;
        return true;
    }

    private async Task ReplySafelyAsync(NetworkStream stream, bool success, bool accepted, CancellationToken cancellationToken)
    {
        var message = success ? $"認証が完了しました。このタブを閉じて、{displayName}に戻ってください。" :
            accepted ? $"認証を完了できませんでした。{displayName}に戻って、もう一度ログインしてください。" : "この認証要求を受け付けられません。";
        var body = Encoding.UTF8.GetBytes($"<!doctype html><html lang=\"ja\"><meta charset=\"utf-8\"><title>{displayName}</title>" +
            "<p>" + message + "</p>" + (success ? "<script>" + CloseScript + "</script>" : "") + "</html>");
        var headers = Encoding.ASCII.GetBytes($"HTTP/1.1 {(accepted ? "200 OK" : "400 Bad Request")}\r\nContent-Type: text/html; charset=utf-8\r\nContent-Length: {body.Length}\r\nConnection: close\r\nCache-Control: no-store\r\nReferrer-Policy: no-referrer\r\nX-Content-Type-Options: nosniff\r\nContent-Security-Policy: default-src 'none'; script-src 'sha256-{CloseScriptHash}'; base-uri 'none'; frame-ancestors 'none'\r\n\r\n");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(2));
        try
        {
            await stream.WriteAsync(headers, timeout.Token);
            await stream.WriteAsync(body, timeout.Token);
            await stream.FlushAsync(timeout.Token);
        }
        catch (IOException) { }
        catch (OperationCanceledException) { }
        // タブ側の切断や自動終了の可否は認証成功に影響させない。
    }

    public ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref status, Disposed) != Disposed)
            listener.Stop();
        return ValueTask.CompletedTask;
    }
}
