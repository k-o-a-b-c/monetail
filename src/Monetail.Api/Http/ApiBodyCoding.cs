using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.RequestDecompression;
using Microsoft.AspNetCore.ResponseCompression;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Options;
using Monetail.Api.Authentication;
using Monetail.Api.Features.Monetail.Ledgers;
using OpenIddict.Server;

namespace Monetail.Api.Http;

/// <summary>本文を読む前に、操作・認証方式・圧縮形式を確認する。</summary>
internal static class ApiBodyCoding
{
    internal const int RequestLimit = 64 * 1024;

    internal static void AddApiBodyCoding(this IServiceCollection services)
    {
        services.AddScoped<BusinessResponseFormat>();
        services.AddScoped<AuthRequestFilter>();
        services.AddRequestDecompression(options =>
        {
            var zstd = options.DecompressionProviders["zstd"];
            options.DecompressionProviders.Clear();
            options.DecompressionProviders.Add("zstd", zstd);
        });
        services.AddResponseCompression(options =>
        {
            options.EnableForHttps = true;
            options.MimeTypes = ["application/json"];
            options.Providers.Add<ZstandardCompressionProvider>();
        });
        services.Configure<ZstandardCompressionProviderOptions>(options =>
        {
            // .NET 11のZstandardStreamでCompressionLevel.Fastestに対応する品質値を使う。
            options.CompressionOptions.Quality = 1;
            options.CompressionOptions.WindowLog2 = 23;
        });
        services.AddSingleton<IResponseCompressionProvider, BusinessCompressionProvider>();
    }

    internal static void UseApiBodyCoding(this WebApplication app)
    {
        app.UseResponseCompression();
        app.Use(ReceiveAsync);
    }

    internal static bool IsEncoded(HttpRequest request)
    {
        var values = request.Headers.ContentEncoding;
        return values.Count != 0 &&
            !(values.Count == 1 && string.Equals(values[0]?.Trim(' ', '\t'), "identity", StringComparison.OrdinalIgnoreCase));
    }

    // OAuthはUseAuthentication内で先に本文を読むため、保存先確認の直後に拒否する。
    internal static Task RejectEncodedOAuthAsync(HttpContext http, RequestDelegate next)
    {
        if (!IsEncoded(http.Request)) return next(http);

        var oauth = http.RequestServices.GetRequiredService<IOptionsMonitor<OpenIddictServerOptions>>().CurrentValue;
        var metadata = HttpMethods.IsGet(http.Request.Method) && oauth.ConfigurationEndpointUris
            .Concat(oauth.JsonWebKeySetEndpointUris).Any(uri =>
                http.Request.Path == (uri.IsAbsoluteUri ? uri.AbsolutePath : "/" + uri.OriginalString.TrimStart('/')));
        if (http.GetEndpoint() is not RouteEndpoint && !metadata) return next(http);

        RejectRequestEncoding(http.Response, acceptsZstd: false);
        return Task.CompletedTask;
    }

    private static void RejectRequestEncoding(HttpResponse response, bool acceptsZstd)
    {
        response.Headers.AcceptEncoding = acceptsZstd ? "zstd, identity" : "identity";
        response.StatusCode = 415;
    }

    private static async Task ReceiveAsync(HttpContext http, RequestDelegate next)
    {
        if (http.GetEndpoint() is not RouteEndpoint endpoint)
        {
            await next(http);
            return;
        }

        var request = http.Request;
        var encoded = IsEncoded(request);
        var policy = endpoint.Metadata.GetMetadata<BusinessBodyPolicy>()?.Body;
        if (policy is null && !encoded)
        {
            await next(http);
            return;
        }

        var format = http.RequestServices.GetRequiredService<BusinessResponseFormat>();
        var noRequest = policy is { } body && (HttpMethods.IsGet(request.Method) || body.HasFlag(BusinessBody.NoRequest));
        var canCompress = policy is { } supported && !supported.HasFlag(BusinessBody.Secret) &&
            http.User.Identity is { IsAuthenticated: true, AuthenticationType: DesktopTokenHandler.SchemeName } &&
            http.Items.ContainsKey(typeof(CurrentSession));
        var validAccept = policy is not { } business ||
            format.SetPreferences(request, canCompress, !business.HasFlag(BusinessBody.NoSuccess));
        if (policy is not null)
        {
            http.Response.OnStarting(() =>
            {
                if (!http.Response.Headers.GetCommaSeparatedValues("Vary").Contains("Accept-Encoding", StringComparer.OrdinalIgnoreCase))
                    http.Response.Headers.AppendCommaSeparatedValues("Vary", "Accept-Encoding");
                return Task.CompletedTask;
            });
        }

        if ((encoded || noRequest || !validAccept) && endpoint.Metadata.Contains(typeof(AuthRequestFilter)))
        {
            var auth = http.RequestServices.GetRequiredService<AuthRequestFilter>();
            if (await auth.CheckAsync(http, encoded) is { } failure)
            {
                await format.BoundaryResult(failure).ExecuteAsync(http);
                return;
            }
        }

        if (encoded)
        {
            var codings = request.Headers.ContentEncoding;
            // DELETEの現行JSON契約は維持し、要求圧縮の適用範囲だけを制限する。
            var acceptsZstd = canCompress && !noRequest && !HttpMethods.IsDelete(request.Method);
            if (!acceptsZstd || codings.Count != 1 ||
                !string.Equals(codings[0]?.Trim(' ', '\t'), "zstd", StringComparison.OrdinalIgnoreCase))
            {
                RejectRequestEncoding(http.Response, acceptsZstd);
                return;
            }

            await ReceiveZstdAsync(http, validAccept, next);
            return;
        }

        if (noRequest && await HasBodyAsync(request, http.RequestAborted))
        {
            var error = LedgerPayload.Bad("本文を送信しないでください。");
            await format.BoundaryResult(Results.BadRequest(error.Body)).ExecuteAsync(http);
            return;
        }

        if (!validAccept)
        {
            http.Response.StatusCode = 400;
            return;
        }

        await next(http);
    }

    private static async Task<bool> HasBodyAsync(HttpRequest request, CancellationToken token)
    {
        if (request.ContentLength is long length) return length != 0;
        if (request.HttpContext.Features.Get<IHttpRequestBodyDetectionFeature>() is { CanHaveBody: false }) return false;
        return await request.Body.ReadAsync(new byte[1], token) != 0;
    }

    private static async Task ReceiveZstdAsync(HttpContext http, bool validAccept, RequestDelegate next)
    {
        var request = http.Request;
        var wireBody = request.Body;
        var wireLength = request.ContentLength;
        if (wireLength > RequestLimit)
        {
            http.Response.StatusCode = 413;
            return;
        }

        var size = http.Features.Get<IHttpMaxRequestBodySizeFeature>();
        if (size is { IsReadOnly: false }) size.MaxRequestBodySize = RequestLimit;
        using var received = new MemoryStream();
        using var decoded = new MemoryStream();
        try
        {
            try
            {
                await ReadBoundedAsync(wireBody, received, http.RequestAborted);
                if (received.Length == 0 || !await TryDecodeAsync(http, received, decoded))
                {
                    http.Response.StatusCode = 400;
                    return;
                }
            }
            catch (BadHttpRequestException error)
            {
                http.Response.StatusCode = error.StatusCode;
                return;
            }

            if (!validAccept)
            {
                http.Response.StatusCode = 400;
                return;
            }

            request.Body = decoded;
            request.ContentLength = decoded.Length;
            await next(http);
        }
        finally
        {
            request.Body = wireBody;
            request.ContentLength = wireLength;
        }
    }

    private static async Task<bool> TryDecodeAsync(HttpContext http, MemoryStream received, MemoryStream decoded)
    {
        var request = http.Request;
        request.Body = received;
        request.Headers.ContentEncoding = "zstd";
        var provider = http.RequestServices.GetRequiredService<IRequestDecompressionProvider>();
        await using var stream = provider.GetDecompressionStream(http)
            ?? throw new InvalidOperationException("zstdの展開処理が構成されていません。");
        try
        {
            await ReadBoundedAsync(stream, decoded, http.RequestAborted);
            // 標準展開はseek可能な元ストリームを有効なフレームの末尾に戻す。
            return received.Position == received.Length;
        }
        catch (Exception error) when (error is InvalidDataException or IOException and not BadHttpRequestException)
        {
            // 展開元はメモリーなので、ここでのI/O例外はウィンドウ超過等の展開失敗を示す。
            return false;
        }
    }

    private static async Task ReadBoundedAsync(Stream source, MemoryStream destination, CancellationToken token)
    {
        var buffer = new byte[8192];
        while (true)
        {
            var remaining = RequestLimit - (int)destination.Length;
            var read = await source.ReadAsync(buffer.AsMemory(0, Math.Min(remaining + 1, buffer.Length)), token);
            if (read == 0) break;
            if (read > remaining) throw new BadHttpRequestException("要求の本文が上限を超えています。", 413);
            destination.Write(buffer, 0, read);
        }
        destination.Position = 0;
    }

    private sealed class BusinessCompressionProvider(IServiceProvider services, IOptions<ResponseCompressionOptions> options,
        IOptions<ZstandardCompressionProviderOptions> zstd) : ResponseCompressionProvider(services, options)
    {
        private readonly ZstandardCompressionProvider provider = new(zstd);

        public override bool ShouldCompressResponse(HttpContext context) =>
            context.Response.StatusCode is not (204 or 304) && context.Response.ContentLength != 0 &&
            context.RequestServices.GetRequiredService<BusinessResponseFormat>().Compress(context.Response.ContentLength) &&
            base.ShouldCompressResponse(context);

        public override ICompressionProvider? GetCompressionProvider(HttpContext context) =>
            context.RequestServices.GetRequiredService<BusinessResponseFormat>().Compress(context.Response.ContentLength)
                ? provider : null;
    }
}
