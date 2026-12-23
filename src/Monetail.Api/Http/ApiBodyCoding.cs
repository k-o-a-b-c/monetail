using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.RequestDecompression;
using Microsoft.AspNetCore.ResponseCompression;
using Microsoft.AspNetCore.Routing;
using Monetail.Authentication;
using Monetail.Api.Features.Monetail.Ledgers;

namespace Monetail.Api.Http;

/// <summary>本文を読む前に、操作・認証方式・圧縮形式を確認する。</summary>
internal static class ApiBodyCoding
{
    internal const int RequestBodyLimit = 64 * 1024;

    internal static void AddApiBodyCoding(this IServiceCollection services)
    {
        services.AddRequestDecompression(options =>
        {
            var zstd = options.DecompressionProviders["zstd"];
            options.DecompressionProviders.Clear();
            options.DecompressionProviders.Add("zstd", zstd);
        });
        services.AddResponseCompression(options =>
        {
            options.EnableForHttps = true;
            options.MimeTypes = ["application/json", "application/problem+json"];
            options.Providers.Add<ZstandardCompressionProvider>();
        });
        services.Configure<ZstandardCompressionProviderOptions>(options =>
        {
            // .NET 11のZstandardStreamでCompressionLevel.Fastestに対応する品質値を使う。
            options.CompressionOptions.Quality = 1;
            options.CompressionOptions.WindowLog2 = 23;
        });
    }

    internal static void UseApiBodyCoding(this WebApplication app)
    {
        app.UseWhen(http => CanCompress(http) && !WildcardOverridesZstdRefusal(http.Request),
            branch => branch.UseResponseCompression());
        app.Use(ReceiveAsync);
    }

    private static bool CanCompress(HttpContext http) =>
        http.GetEndpoint()?.Metadata.GetMetadata<BusinessBodyPolicy>() is { } policy &&
        !policy.Body.HasFlag(BusinessBody.Secret) &&
        http.RequestServices.GetRequiredService<AuthApplication>().IsAuthenticatedBearer(http);

    private static bool WildcardOverridesZstdRefusal(HttpRequest request)
    {
        // ASP.NET Core 11.0.1は * で明示拒否したzstdも選び得る。通常の選択は標準に任せる。
        if (!request.Headers.AcceptEncoding.Any(value => value?.Contains('*') == true)) return false;
        var encodings = request.GetTypedHeaders().AcceptEncoding;
        if (!encodings.Any(value => value.Value == "*" && value.Quality != 0)) return false;
        var explicitZstd = encodings.Where(value => value.Value.Equals("zstd", StringComparison.OrdinalIgnoreCase));
        return explicitZstd.Any() && explicitZstd.All(value => value.Quality == 0);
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

        var noRequest = policy is { } body && (HttpMethods.IsGet(request.Method) || body.HasFlag(BusinessBody.NoRequest));
        if ((encoded || noRequest) && await http.CheckCookieCsrfBeforeBodyAsync() is { } failure)
        {
            await failure.ExecuteAsync(http);
            return;
        }

        if (encoded)
        {
            var codings = request.Headers.ContentEncoding;
            // DELETEの現行JSON契約は維持し、要求圧縮の適用範囲だけを制限する。
            var acceptsZstd = !noRequest && !HttpMethods.IsDelete(request.Method) && CanCompress(http);
            if (!acceptsZstd || codings.Count != 1 ||
                !string.Equals(codings[0]?.Trim(' ', '\t'), "zstd", StringComparison.OrdinalIgnoreCase))
            {
                RejectRequestEncoding(http.Response, acceptsZstd);
                return;
            }

            await ReceiveZstdAsync(http, next);
            return;
        }

        if (noRequest && await HasBodyAsync(request, http.RequestAborted))
        {
            var error = LedgerPayload.Bad("本文を送信しないでください。");
            await Results.BadRequest(error.Body).ExecuteAsync(http);
            return;
        }

        await next(http);
    }

    private static bool IsEncoded(HttpRequest request)
    {
        var values = request.Headers.ContentEncoding;
        return values.Count != 0 &&
            !(values.Count == 1 && string.Equals(values[0]?.Trim(' ', '\t'), "identity", StringComparison.OrdinalIgnoreCase));
    }

    private static async Task<bool> HasBodyAsync(HttpRequest request, CancellationToken token)
    {
        if (request.ContentLength is long length) return length != 0;
        if (request.HttpContext.Features.Get<IHttpRequestBodyDetectionFeature>() is { CanHaveBody: false }) return false;
        return await request.Body.ReadAsync(new byte[1], token) != 0;
    }

    private static async Task ReceiveZstdAsync(HttpContext http, RequestDelegate next)
    {
        var request = http.Request;
        var wireBody = request.Body;
        var wireLength = request.ContentLength;
        if (wireLength > RequestBodyLimit)
        {
            http.Response.StatusCode = 413;
            return;
        }

        var size = http.Features.Get<IHttpMaxRequestBodySizeFeature>();
        if (size is { IsReadOnly: false }) size.MaxRequestBodySize = RequestBodyLimit;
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
            var remaining = RequestBodyLimit - (int)destination.Length;
            var read = await source.ReadAsync(buffer.AsMemory(0, Math.Min(remaining + 1, buffer.Length)), token);
            if (read == 0) break;
            if (read > remaining) throw new BadHttpRequestException("要求の本文が上限を超えています。", 413);
            destination.Write(buffer, 0, read);
        }
        destination.Position = 0;
    }
}

[Flags]
internal enum BusinessBody
{
    Json = 0,
    NoRequest = 1,
    Secret = 2,
}

internal sealed record BusinessBodyPolicy(BusinessBody Body);

internal static class BusinessAuthEndpoints
{
    /// <summary>業務本文の対象区分と、Cookie利用時のCSRF保護をルートに付ける。</summary>
    internal static TBuilder RequireBusinessBodyProtection<TBuilder>(this TBuilder builder, BusinessBody body = BusinessBody.Json)
        where TBuilder : IEndpointConventionBuilder =>
        builder.WithMetadata(new BusinessBodyPolicy(body)).RequireCookieCsrfProtection(static (_, failure) => failure);
}
