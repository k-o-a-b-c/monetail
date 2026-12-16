using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.Options;
using OpenIddict.Server;

namespace Monetail.Authentication;

internal static class AuthHttpBoundary
{
    internal const int RequestLimit = 64 * 1024;

    // ルーティングより前に、認証・管理・ホストの保護対象へ共通のHTTP境界を適用する。
    internal static async Task ValidateProtectedRequestAsync(HttpContext http, RequestDelegate next, PasskeySettings settings,
        bool desktopOAuthEnabled, int additionalRequestBodyLimit, string[] additionalProtectedPaths)
    {
        var request = http.Request;
        var path = request.Path;
        var oauthPath = desktopOAuthEnabled && DesktopOAuth.IsPath(path);
        var authPath = path.StartsWithSegments("/auth") || path.StartsWithSegments("/admin") || oauthPath;
        if (!authPath && !additionalProtectedPaths.Any(prefix => path.StartsWithSegments(prefix)))
        {
            await next(http);
            return;
        }

        // 標準認証処理が応答を作った後にも、保護対象のキャッシュ契約を適用する。
        http.Response.OnStarting(static state =>
        {
            ((HttpResponse)state).Headers.CacheControl = "no-store";
            return Task.CompletedTask;
        }, http.Response);
        http.Response.Headers["Referrer-Policy"] = "no-referrer";
        http.Response.Headers["X-Content-Type-Options"] = "nosniff";
        http.Response.Headers["Content-Security-Policy"] = "default-src 'none'; script-src 'self'; connect-src 'self'; style-src 'unsafe-inline'; base-uri 'none'; form-action 'none'; frame-ancestors 'none'";
        http.Response.Headers["Permissions-Policy"] = "publickey-credentials-create=(self), publickey-credentials-get=(self)";
        if (!settings.Matches(request))
        {
            http.Response.StatusCode = StatusCodes.Status400BadRequest;
            return;
        }

        if (IsWriteMethod(request.Method))
        {
            // Authorizationのある要求はCookie認証へ切り替わらない。OAuthは固有の検証を使う。
            if (!oauthPath && !request.Headers.ContainsKey("Authorization") &&
                !(await http.RequestServices.GetRequiredService<ICsrfProtection>().ValidateAsync(http)).IsAllowed)
            {
                http.Response.StatusCode = StatusCodes.Status403Forbidden;
                return;
            }
            if (!IsEncoded(request))
            {
                var requestLimit = authPath ? RequestLimit : additionalRequestBodyLimit;
                if (request.ContentLength > requestLimit)
                {
                    http.Response.StatusCode = StatusCodes.Status413PayloadTooLarge;
                    return;
                }
                var size = http.Features.Get<IHttpMaxRequestBodySizeFeature>();
                if (size is { IsReadOnly: false }) size.MaxRequestBodySize = requestLimit;
            }
        }
        await next(http);
    }

    internal static bool IsWriteMethod(string method) =>
        HttpMethods.IsPost(method) || HttpMethods.IsDelete(method) || HttpMethods.IsPut(method) || HttpMethods.IsPatch(method);

    internal static bool IsEncoded(HttpRequest request)
    {
        var values = request.Headers.ContentEncoding;
        return values.Count != 0 &&
            !(values.Count == 1 && string.Equals(values[0]?.Trim(' ', '\t'), "identity", StringComparison.OrdinalIgnoreCase));
    }

    // OAuthはUseAuthentication内で先に本文を読むため、認証ミドルウェアより先に拒否する。
    internal static Task RejectEncodedOAuthAsync(HttpContext http, RequestDelegate next)
    {
        if (!IsEncoded(http.Request)) return next(http);

        var oauth = http.RequestServices.GetRequiredService<IOptionsMonitor<OpenIddictServerOptions>>().CurrentValue;
        var metadata = HttpMethods.IsGet(http.Request.Method) && oauth.ConfigurationEndpointUris
            .Concat(oauth.JsonWebKeySetEndpointUris).Any(uri =>
                http.Request.Path == (uri.IsAbsoluteUri ? uri.AbsolutePath : "/" + uri.OriginalString.TrimStart('/')));
        if (http.GetEndpoint() is not RouteEndpoint && !metadata) return next(http);

        RejectEncoding(http.Response);
        return Task.CompletedTask;
    }

    internal static async Task ValidateAuthAsync(HttpContext http, RequestDelegate next)
    {
        if (http.GetEndpoint() is not RouteEndpoint endpoint ||
            !(http.Request.Path.StartsWithSegments("/auth") || http.Request.Path.StartsWithSegments("/admin")))
        {
            await next(http);
            return;
        }

        var encoded = IsEncoded(http.Request);
        if (endpoint.Metadata.Contains(typeof(AuthRequestFilter)) &&
            await http.RequestServices.GetRequiredService<AuthRequestFilter>().CheckAuthAsync(http) is { } failure)
        {
            await failure.ExecuteAsync(http);
            return;
        }
        if (encoded)
        {
            RejectEncoding(http.Response);
            return;
        }
        if (endpoint.Metadata.GetMetadata<AuthJsonBody>() is not null &&
            !(http.Request.GetTypedHeaders().ContentType is { } contentType &&
                contentType.MediaType.Equals("application/json", StringComparison.OrdinalIgnoreCase)))
        {
            if (HttpMethods.IsPatch(http.Request.Method)) http.Response.Headers["Accept-Patch"] = "application/json";
            http.Response.StatusCode = StatusCodes.Status415UnsupportedMediaType;
            return;
        }
        if (endpoint.Metadata.GetMetadata<RequiresSignedOutBrowser>() is not null)
        {
            if (http.Items.ContainsKey(SessionCookieEvents.StoreFailureKey))
            {
                http.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
                return;
            }
            if (http.Items.ContainsKey(typeof(CurrentSession)))
            {
                await AuthProblems.Create(409, "既にログインしています。ログアウトしてからやり直してください。").ExecuteAsync(http);
                return;
            }
        }
        await next(http);
    }

    private static void RejectEncoding(HttpResponse response)
    {
        response.Headers.AcceptEncoding = "identity";
        response.StatusCode = StatusCodes.Status415UnsupportedMediaType;
    }
}

internal sealed class AuthJsonBody;
internal sealed class RequiresSignedOutBrowser;
