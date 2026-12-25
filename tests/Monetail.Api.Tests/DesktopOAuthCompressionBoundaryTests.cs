using System.IO.Compression;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.ResponseCompression;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Xunit;

namespace Monetail.Api.Tests;

public partial class DesktopOAuthTests
{
    [Fact]
    public async Task StandardResponseCompressionWritesKnownAndUnknownLengthJson()
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var browser = app.Client();
        await app.LoginAsync(browser);
        using var native = Native(app);
        await IssueAsync(app, browser, native);
        var expected = await native.GetByteArrayAsync("/ledgers");
        foreach (var length in new long?[] { expected.Length, null })
        {
            var result = await app.Factory.Server.SendAsync(http =>
            {
                http.Request.Method = "GET";
                http.Request.Scheme = "https";
                http.Request.Host = new HostString("monetail.example.test");
                http.Request.Path = "/ledgers";
                http.Request.Headers.Authorization = native.DefaultRequestHeaders.Authorization!.ToString();
                http.Request.Headers.AcceptEncoding = "zstd, identity";
                http.Response.ContentLength = length;
            });
            Assert.Equal(200, result.Response.StatusCode);
            Assert.Equal("zstd", result.Response.Headers.ContentEncoding.ToString());
            Assert.Null(result.Response.ContentLength);
            await using var output = new MemoryStream();
            await using var body = result.Response.Body;
            await using var decoded = new ZstandardStream(body, new ZstandardDecompressionOptions { MaxWindowLog2 = 23 });
            await decoded.CopyToAsync(output);
            Assert.Equal(expected, output.ToArray());
        }
    }

    [Fact]
    public async Task BusinessCompressionProviderAllowsOnlyJsonAndProblemJson()
    {
        await using var app = await LoginTestApp.CreateAsync();
        var provider = app.Factory.Services.GetRequiredService<IResponseCompressionProvider>();
        var http = new DefaultHttpContext();
        http.Request.Scheme = "https";
        http.Request.Headers.AcceptEncoding = "zstd";
        foreach (var type in new[] { "application/json; charset=utf-8", "application/problem+json" })
        {
            http.Response.ContentType = type;
            Assert.True(provider.ShouldCompressResponse(http));
            Assert.Equal("zstd", provider.GetCompressionProvider(http)?.EncodingName);
        }
        http.Response.ContentType = "text/html";
        Assert.False(provider.ShouldCompressResponse(http));
    }

    [Fact]
    public async Task BusinessRoutesHaveCompressionMetadataWithExplicitExceptions()
    {
        await using var app = await LoginTestApp.CreateAsync();
        var endpoints = app.Factory.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>();
        var exceptions = new Dictionary<(string Method, string Path), string>
        {
            [("POST", "/ledgers/open-last")] = "NoRequest",
            [("POST", "/ledgers/{id:guid}/open")] = "NoRequest",
            [("GET", "/ledgers/{ledgerId:guid}/invitations")] = "Secret",
            [("POST", "/ledgers/{ledgerId:guid}/invitations")] = "Secret",
            [("DELETE", "/ledgers/{ledgerId:guid}/invitations/{invitationId:guid}")] = "NoRequest, Secret",
            [("POST", "/ledger-invitations/preview")] = "Secret",
            [("POST", "/ledger-invitations/accept")] = "Secret",
        };
        var classified = 0;
        foreach (var endpoint in endpoints)
        {
            var route = new PathString("/" + endpoint.RoutePattern.RawText!.Trim('/'));
            var policy = endpoint.Metadata.LastOrDefault(item => item.GetType().FullName == "Monetail.Api.Http.BusinessBodyPolicy");
            if (!route.StartsWithSegments("/ledgers") && !route.StartsWithSegments("/ledger-invitations") &&
                route != new PathString("/tax-rates"))
            {
                Assert.Null(policy);
                continue;
            }

            Assert.True(policy is not null, $"Missing compression metadata: {endpoint.DisplayName}");
            var body = policy.GetType().GetProperty("Body")!.GetValue(policy)?.ToString();
            var methods = endpoint.Metadata.GetRequiredMetadata<IHttpMethodMetadata>().HttpMethods;
            foreach (var method in methods)
            {
                Assert.Equal(exceptions.Remove((method, route.Value!), out var expected) ? expected : "Json", body);
                classified++;
            }
        }
        Assert.Empty(exceptions);
        Assert.True(classified > 0);
    }

    [Fact]
    public async Task ConfiguredResponseZstdStreamStaysWithinEightMiBForLargeOutput()
    {
        await using var app = await LoginTestApp.CreateAsync();
        var options = app.Factory.Services.GetRequiredService<IOptions<ZstandardCompressionProviderOptions>>();
        var provider = new ZstandardCompressionProvider(options);
        const int windowLimit = 8 * 1024 * 1024;
        var chunk = new byte[8192];
        Array.Fill(chunk, (byte)'a');
        await using var wire = new MemoryStream();
        await using (var encoder = provider.CreateStream(wire))
        {
            for (var offset = 0; offset <= windowLimit; offset += chunk.Length)
                await encoder.WriteAsync(chunk);
        }

        var frame = wire.ToArray();
        Assert.Equal(0, frame[4] & 0x20);
        var windowBase = 1L << (10 + (frame[5] >> 3));
        var windowSize = windowBase + windowBase / 8 * (frame[5] & 7);
        Assert.InRange(windowSize, 1, windowLimit);

        using var input = new MemoryStream(frame);
        await using var decoder = new ZstandardStream(input, new ZstandardDecompressionOptions { MaxWindowLog2 = 23 });
        var total = 0;
        int count;
        while ((count = await decoder.ReadAsync(chunk)) != 0)
        {
            Assert.True(chunk.AsSpan(0, count).IndexOfAnyExcept((byte)'a') < 0);
            total += count;
        }
        Assert.Equal(windowLimit + chunk.Length, total);
    }
}
