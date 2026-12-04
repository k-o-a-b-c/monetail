using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.ResponseCompression;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Xunit;
using static Monetail.Api.Tests.AuthDatabaseFixture;

namespace Monetail.Api.Tests;

public partial class DesktopOAuthTests
{
    [Fact]
    public async Task EqualAcceptEncodingWeightsUseKnownSizeWithoutBufferingUnknownSize()
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var browser = app.Client();
        await app.LoginAsync(browser);
        using var native = Native(app);
        await IssueAsync(app, browser, native);
        var ids = new List<string>();
        for (var index = 0; index < 6; index++)
        {
            using var created = await native.PostAsJsonAsync("/ledgers", new { name = "a", requestId = Guid.NewGuid() });
            Assert.Equal(HttpStatusCode.Created, created.StatusCode);
            var ledger = await created.Content.ReadFromJsonAsync<JsonElement>();
            ids.Add(ledger.GetProperty("ledgerId").GetString()!);
        }

        var originalSize = (await native.GetByteArrayAsync("/ledgers")).Length;
        foreach (var (size, length, encoding) in new (int Size, long? Length, string Encoding)[]
        {
            (1023, 1023, ""),
            (1024, 1024, "zstd"),
            (1023, null, "zstd")
        })
        {
            var padding = size - originalSize;
            foreach (var id in ids)
            {
                var extra = Math.Min(padding, 99);
                var name = new string('a', 1 + extra);
                app.Database.Execute($"UPDATE ledgers SET name='{name}' WHERE id='{DbUuid(id)}'");
                padding -= extra;
            }
            Assert.Equal(0, padding);
            var expected = await native.GetByteArrayAsync("/ledgers");
            Assert.Equal(size, expected.Length);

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
            Assert.Equal(encoding, result.Response.Headers.ContentEncoding.ToString());
            await using var output = new MemoryStream();
            await using var body = result.Response.Body;
            if (encoding == "zstd")
            {
                await using var decoded = new ZstandardStream(body, new ZstandardDecompressionOptions { MaxWindowLog2 = 23 });
                await decoded.CopyToAsync(output);
            }
            else
            {
                Assert.Equal((long)size, result.Response.ContentLength);
                await body.CopyToAsync(output);
            }
            Assert.Equal(expected, output.ToArray());
        }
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
            [("POST", "/ledgers/{ledgerId}/receipts")] = "NoSuccess",
            [("PUT", "/ledgers/{ledgerId}/receipts/{receiptId}")] = "NoSuccess",
            [("DELETE", "/ledgers/{ledgerId}/receipts/{receiptId}")] = "NoSuccess",
            [("POST", "/ledgers/{ledgerId}/transfers")] = "NoSuccess",
            [("PUT", "/ledgers/{ledgerId}/transfers/{transferId}")] = "NoSuccess",
            [("DELETE", "/ledgers/{ledgerId}/transfers/{transferId}")] = "NoSuccess",
        };
        var classified = 0;
        foreach (var endpoint in endpoints)
        {
            var route = new PathString("/" + endpoint.RoutePattern.RawText!.Trim('/'));
            var policy = endpoint.Metadata.LastOrDefault(item => item.GetType().FullName == "Monetail.Api.Http.BusinessBodyPolicy");
            if (!route.StartsWithSegments("/ledgers") && !route.StartsWithSegments("/ledger-invitations"))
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
