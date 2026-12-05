using Microsoft.Extensions.Options;
using OpenIddict.Server;

namespace Monetail.Authentication;

public static class AuthHttpBoundary
{
    public const int RequestLimit = 64 * 1024;

    public static bool IsEncoded(HttpRequest request)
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
            await http.RequestServices.GetRequiredService<AuthRequestFilter>().CheckAsync(http, encoded) is { } failure)
        {
            await failure.ExecuteAsync(http);
            return;
        }
        if (encoded)
        {
            RejectEncoding(http.Response);
            return;
        }
        await next(http);
    }

    private static void RejectEncoding(HttpResponse response)
    {
        response.Headers.AcceptEncoding = "identity";
        response.StatusCode = StatusCodes.Status415UnsupportedMediaType;
    }
}
