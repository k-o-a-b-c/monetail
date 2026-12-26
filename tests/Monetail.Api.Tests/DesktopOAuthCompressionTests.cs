using System.Buffers.Binary;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.AspNetCore.TestHost;
using Xunit;
using static Monetail.Api.Tests.AuthDatabaseFixture;

namespace Monetail.Api.Tests;

public partial class DesktopOAuthTests
{
    [Fact]
    public async Task BearerBusinessResponseNegotiatesEncodingWithoutChangingJson()
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var browser = app.Client();
        await app.LoginAsync(browser);
        using var native = Native(app);
        await IssueAsync(app, browser, native);
        using var created = await native.PostBusinessAsync("/ledgers", new { name = "圧縮対象", requestId = Guid.NewGuid() });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var expected = await native.GetStringAsync("/ledgers");

        foreach (var (accept, compressed) in new[]
        {
            ("", false), ("gzip", false), ("*", true), ("zstd;q=0.5", true),
            ("zstd;q=0.7, identity;q=0.2", true), ("zstd, identity", true),
            ("zstd;q=0, *;q=1", false), ("*, ZSTD;q=0", false), ("*;q=0", false), ("*;q=0, zstd;q=0.1", true),
            ("zstd;q=0.2, identity", false), ("zstd;q=1.000, ZSTD", true), ("zstd;q=1., identity;q=0.", true)
        })
        {
            using var response = await SendBodyCodingAsync(native, HttpMethod.Get, "/ledgers", accept);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal("application/json", response.Content.Headers.ContentType?.MediaType);
            Assert.Equal("utf-8", response.Content.Headers.ContentType?.CharSet);
            Assert.True(response.Headers.CacheControl?.NoStore);
            if (compressed)
            {
                Assert.Contains("Accept-Encoding", response.Headers.Vary, StringComparer.OrdinalIgnoreCase);
                Assert.Equal("zstd", Assert.Single(response.Content.Headers.ContentEncoding));
                await using var decoded = new ZstandardStream(await response.Content.ReadAsStreamAsync(), CompressionMode.Decompress);
                using var reader = new StreamReader(decoded);
                Assert.Equal(expected, await reader.ReadToEndAsync());
            }
            else
            {
                Assert.Empty(response.Content.Headers.ContentEncoding);
                Assert.Equal(expected, await response.Content.ReadAsStringAsync());
            }
        }

        foreach (var accept in new[] { "identity;q=0.1234", "zstd;q=1.1", "gzip;q=-1", "zstd;q=.2", "zstd,zstd;q=0", "identity;q=bogus" })
        {
            // JSON本文は通常のPOSTと同じ経路で送り、整形させたくないヘッダーだけを差し替える。
            using var raw = new HttpClient(app.Factory.Server.CreateHandler(http => http.Request.Headers.AcceptEncoding = accept))
            {
                BaseAddress = native.BaseAddress
            };
            raw.DefaultRequestHeaders.Authorization = native.DefaultRequestHeaders.Authorization;
            using var response = await raw.PostBusinessAsync("/ledgers", new { name = "不正ヘッダー", requestId = Guid.NewGuid() });
            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
            Assert.NotNull(response.Headers.Location);
        }
    }

    [Fact]
    public async Task BearerCanRenameLedgerWithCompressedRequestAndResponseWithoutCookieOriginOrCsrf()
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var browser = app.Client();
        await app.LoginAsync(browser);
        using var native = Native(app);
        await IssueAsync(app, browser, native);
        using var created = await native.PostBusinessAsync("/ledgers", new { name = "Windowsの家計簿", requestId = Guid.NewGuid() });
        var ledger = await created.ReadCreatedLedgerAsync();
        var path = $"/ledgers/{ledger.LedgerId:D}";
        var before = await native.GetStringAsync("/ledgers");
        var input = JsonSerializer.SerializeToUtf8Bytes(new { revision = ledger.Revision, name = "改名した家計簿" });
        using var response = await SendBodyCodingAsync(native, HttpMethod.Patch, path, "zstd", EncodedContent(Compress(input)));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("application/json", response.Content.Headers.ContentType?.MediaType);
        Assert.True(response.Headers.CacheControl?.NoStore);
        Assert.Equal("zstd", Assert.Single(response.Content.Headers.ContentEncoding));
        await using var decoded = new ZstandardStream(await response.Content.ReadAsStreamAsync(), CompressionMode.Decompress);
        using var reader = new StreamReader(decoded);
        var body = await reader.ReadToEndAsync();
        Assert.Equal(await native.GetStringAsync("/ledgers"), body);
        using var original = JsonDocument.Parse(before);
        using var saved = JsonDocument.Parse(body);
        Assert.Equal(original.RootElement.GetProperty("orderRevision").GetGuid(), saved.RootElement.GetProperty("orderRevision").GetGuid());
        var updated = saved.RootElement.GetProperty("ledgers")[0];
        Assert.Equal(ledger.LedgerId, updated.GetProperty("ledgerId").GetGuid());
        Assert.Equal("改名した家計簿", updated.GetProperty("name").GetString());
        Assert.NotEqual(ledger.Revision, updated.GetProperty("revision").GetGuid());
    }

    [Fact]
    public async Task SharedTaxRatesSupportsBearerWithoutLedgerAndIgnoresUnencodedGetBody()
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var browser = app.Client();
        await app.LoginAsync(browser);
        using var native = Native(app);
        await IssueAsync(app, browser, native);
        Assert.Equal(0L, app.Database.Scalar("SELECT count(*) FROM ledgers"));

        var expected = await browser.GetStringAsync("/tax-rates");
        using var response = await SendBodyCodingAsync(native, HttpMethod.Get, "/tax-rates", "zstd", new StringContent("unused"));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore);
        Assert.Equal("zstd", Assert.Single(response.Content.Headers.ContentEncoding));
        await using var decoded = new ZstandardStream(await response.Content.ReadAsStreamAsync(), CompressionMode.Decompress);
        using var reader = new StreamReader(decoded);
        Assert.Equal(expected, await reader.ReadToEndAsync());

        using var rejected = await SendBodyCodingAsync(native, HttpMethod.Get, "/tax-rates", null, EncodedContent(Compress("unused"u8.ToArray())));
        await AssertEmptyStatusAsync(rejected, 415);
        AssertRequestFormats(rejected, "identity");
    }

    [Fact]
    public async Task BearerZstdRequestAppliesBoth64KiBLimitsAndRejectsInvalidFrames()
    {
        const int limit = 64 * 1024;
        await using var app = await LoginTestApp.CreateAsync();
        using var browser = app.Client();
        await app.LoginAsync(browser);
        using var native = Native(app);
        await IssueAsync(app, browser, native);
        byte[] Json() => JsonSerializer.SerializeToUtf8Bytes(new { name = "小さな家計簿" });
        byte[] PaddedJson(int length)
        {
            var data = new byte[length];
            data.AsSpan().Fill((byte)' ');
            Json().CopyTo(data, 0);
            return data;
        }

        using var expandedLimit = await SendBodyCodingAsync(native, HttpMethod.Post, "/ledgers", "zstd",
            EncodedContent(Compress(PaddedJson(limit))), Guid.NewGuid());
        Assert.Equal(HttpStatusCode.Created, expandedLimit.StatusCode);
        Assert.Equal("zstd", Assert.Single(expandedLimit.Content.Headers.ContentEncoding));
        using var wireLimit = await SendBodyCodingAsync(native, HttpMethod.Post, "/ledgers", null,
            EncodedContent(PadWithSkippableFrame(Compress(Json()), limit)), Guid.NewGuid());
        Assert.Equal(HttpStatusCode.Created, wireLimit.StatusCode);

        var before = app.Database.Snapshot(app.Database.Tables());
        var compressed = Compress(Json());
        foreach (var (content, status) in new[]
        {
            (EncodedContent(Compress(PaddedJson(limit + 1))), 413),
            (EncodedContent(PadWithSkippableFrame(compressed, limit + 1)), 413),
            (EncodedContent([]), 400), (EncodedContent([1, 2, 3]), 400),
            (EncodedContent(compressed[..^1]), 400), (EncodedContent([.. compressed, 1, 2, 3, 4]), 400),
            (EncodedContent(compressed, "zstd, identity"), 415),
            (EncodedContent(new byte[limit + 1], "gzip"), 415),
            (EncodedContent(compressed, "zstd, zstd"), 415),
        })
        {
            using var response = await SendBodyCodingAsync(native, HttpMethod.Post, "/ledgers", "*;q=0", content);
            await AssertEmptyStatusAsync(response, status);
            if (status == 415) AssertRequestFormats(response, "zstd", "identity");
        }

        using var unsupportedMedia = await SendBodyCodingAsync(native, HttpMethod.Post, "/ledgers", "zstd",
            new StringContent("plain text"));
        await AssertEmptyStatusAsync(unsupportedMedia, 415);
        Assert.False(unsupportedMedia.Headers.Contains("Accept-Encoding"));

        // ストリーミングフレームのWindow_Descriptorを8 MiBと16 MiBに設定する。
        Assert.Equal(0, compressed[4] & 0x20);
        var oversizeWindow = (byte[])compressed.Clone();
        oversizeWindow[5] = 0x70;
        using var tooWide = await SendBodyCodingAsync(native, HttpMethod.Post, "/ledgers", null, EncodedContent(oversizeWindow));
        await AssertEmptyStatusAsync(tooWide, 400);
        using var bom = await SendBodyCodingAsync(native, HttpMethod.Post, "/ledgers", null,
            EncodedContent(Compress([0xEF, 0xBB, 0xBF, .. Json()])), Guid.NewGuid());
        Assert.Equal(HttpStatusCode.BadRequest, bom.StatusCode);
        Assert.Equal(before, app.Database.Snapshot(app.Database.Tables()));

        compressed[5] = 0x68;
        using var maxWindow = await SendBodyCodingAsync(native, HttpMethod.Post, "/ledgers", null, EncodedContent(compressed), Guid.NewGuid());
        Assert.Equal(HttpStatusCode.Created, maxWindow.StatusCode);
        using var identity = await SendBodyCodingAsync(native, HttpMethod.Post, "/ledgers", null, EncodedContent(Json(), "identity"), Guid.NewGuid());
        Assert.Equal(HttpStatusCode.Created, identity.StatusCode);
    }

    [Fact]
    public async Task ResponseEncodingDoesNotInterruptWritesOrChangeReplay()
    {
        await using var fixture = await RecordApiFixture.Create();
        using var native = Native(fixture.App);
        await IssueAsync(fixture.App, fixture.Client, native);
        const string noEncoding = "*;q=0";
        fixture.App.Database.Execute("DELETE FROM ledger_account_state");
        var input = new { name = "同じ要求" };
        var key = Guid.NewGuid();
        var people = $"/ledgers/{fixture.Ledger}/people";
        using var newPerson = await SendBodyCodingAsync(native, HttpMethod.Post, people, noEncoding, JsonContent.Create(input), key);
        Assert.Equal(HttpStatusCode.Created, newPerson.StatusCode);
        Assert.Empty(newPerson.Content.Headers.ContentEncoding);
        using var newLedger = await SendBodyCodingAsync(native, HttpMethod.Post, "/ledgers", noEncoding,
            JsonContent.Create(new { name = "追加" }), Guid.NewGuid());
        Assert.Equal(HttpStatusCode.Created, newLedger.StatusCode);
        var createdId = (await newLedger.ReadCreatedLedgerAsync()).LedgerId.ToString("D");
        using var open = await SendBodyCodingAsync(native, HttpMethod.Post, $"/ledgers/{fixture.Ledger}/open", noEncoding);
        Assert.Equal(HttpStatusCode.OK, open.StatusCode);
        Assert.Equal(DbUuid(fixture.Ledger), fixture.App.Database.Scalar(
            $"SELECT last_opened_ledger_id FROM ledger_account_state WHERE auth_user_id='{fixture.App.UserId}'"));
        using var list = await SendBodyCodingAsync(native, HttpMethod.Get, "/ledgers", noEncoding);
        Assert.Equal(HttpStatusCode.OK, list.StatusCode);
        Assert.Contains((await list.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("ledgers").EnumerateArray(),
            row => row.GetProperty("ledgerId").GetString() == createdId);

        var after = fixture.Snapshot();
        using var invalid = await SendBodyCodingAsync(native, HttpMethod.Post, people, noEncoding, JsonContent.Create(new { name = "" }), Guid.NewGuid());
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        InvalidInputAssertions.ReadField((await invalid.Content.ReadFromJsonAsync<JsonElement>()));
        using var plainReplay = await SendBodyCodingAsync(native, HttpMethod.Post, people, noEncoding, JsonContent.Create(input), key);
        Assert.Equal(HttpStatusCode.OK, plainReplay.StatusCode);
        Assert.Empty(plainReplay.Content.Headers.ContentEncoding);
        Assert.Equal(after, fixture.Snapshot());
        using var replay = await SendBodyCodingAsync(native, HttpMethod.Post, people, "zstd", EncodedContent(Compress(JsonSerializer.SerializeToUtf8Bytes(input))), key);
        Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
        Assert.Equal("zstd", Assert.Single(replay.Content.Headers.ContentEncoding));
        Assert.Equal(after, fixture.Snapshot());
        using var mismatch = await SendBodyCodingAsync(native, HttpMethod.Post, people, "zstd",
            JsonContent.Create(new { name = "異なる要求" }), key);
        Assert.Equal((HttpStatusCode)422, mismatch.StatusCode);
        Assert.Equal("application/problem+json", mismatch.Content.Headers.ContentType?.MediaType);
        Assert.Equal("zstd", Assert.Single(mismatch.Content.Headers.ContentEncoding));
        await using var decodedMismatch = new ZstandardStream(await mismatch.Content.ReadAsStreamAsync(), CompressionMode.Decompress);
        using var problem = await JsonDocument.ParseAsync(decodedMismatch);
        Assert.Equal("https://github.com/k-o-a-b-c/monetail/blob/main/docs/specs/api/common/errors.md#request_conflict",
            problem.RootElement.GetProperty("type").GetString());
        Assert.Equal(422, problem.RootElement.GetProperty("status").GetInt32());
        Assert.False(problem.RootElement.TryGetProperty("latest", out _));
        Assert.Equal(after, fixture.Snapshot());

        var order = await native.GetFromJsonAsync<JsonElement>($"/ledgers/{fixture.Ledger}/categories");
        var desiredOrder = new
        {
            revision = order.GetProperty("orderRevision").GetString(),
            categoryIds = order.GetProperty("categories").EnumerateArray().Reverse().Select(row => row.GetProperty("categoryId").GetString()).ToArray()
        };
        var orderRoute = $"/ledgers/{fixture.Ledger}/categories/order";
        using var reorder = await SendBodyCodingAsync(native, HttpMethod.Put, orderRoute, noEncoding, JsonContent.Create(desiredOrder));
        Assert.Equal(HttpStatusCode.OK, reorder.StatusCode);
        var ordered = await reorder.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(desiredOrder.categoryIds, ordered.GetProperty("categories").EnumerateArray().Select(row => row.GetProperty("categoryId").GetString()));

        var receipt = fixture.Input();
        var receiptKey = Guid.Parse(receipt["requestId"]!.GetValue<string>());
        receipt.Remove("requestId");
        using var saved = await SendBodyCodingAsync(native, HttpMethod.Post, fixture.Root, noEncoding,
            EncodedContent(Compress(JsonSerializer.SerializeToUtf8Bytes(receipt))), receiptKey);
        await AssertEmptyStatusAsync(saved, 201);
        Assert.NotNull(saved.Headers.Location);
        var savedSnapshot = fixture.Snapshot();
        using var savedReplay = await SendBodyCodingAsync(native, HttpMethod.Post, fixture.Root, noEncoding, JsonContent.Create(receipt), receiptKey);
        await AssertEmptyStatusAsync(savedReplay, 201);
        Assert.Equal(saved.Headers.Location, savedReplay.Headers.Location);
        Assert.Equal(savedSnapshot, fixture.Snapshot());

        var detail = await native.GetFromJsonAsync<JsonElement>(saved.Headers.Location);
        using (var stale = await SendBodyCodingAsync(native, HttpMethod.Delete,
            saved.Headers.Location!.OriginalString + "?revision=" + Guid.NewGuid().ToString("D"), "zstd", key: Guid.NewGuid()))
        {
            Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
            Assert.Equal("application/problem+json", stale.Content.Headers.ContentType?.MediaType);
            Assert.Equal("zstd", Assert.Single(stale.Content.Headers.ContentEncoding));
            await using var decoded = new ZstandardStream(await stale.Content.ReadAsStreamAsync(), CompressionMode.Decompress);
            var conflict = (await System.Text.Json.Nodes.JsonNode.ParseAsync(decoded))!.AsObject();
            RecordRevisionAssertions.Check(conflict);
            Assert.True(System.Text.Json.Nodes.JsonNode.DeepEquals(System.Text.Json.Nodes.JsonNode.Parse(detail.GetRawText()), conflict["latest"]));
            Assert.Equal(savedSnapshot, fixture.Snapshot());
        }
        var deletion = new { requestId = Guid.NewGuid(), revision = detail.GetProperty("revision").GetString() };
        using var compressedDeletion = await SendBodyCodingAsync(native, HttpMethod.Delete, saved.Headers.Location!.OriginalString, noEncoding,
            EncodedContent(Compress(JsonSerializer.SerializeToUtf8Bytes(deletion))));
        await AssertEmptyStatusAsync(compressedDeletion, 415);
        AssertRequestFormats(compressedDeletion, "identity");
        Assert.Equal(savedSnapshot, fixture.Snapshot());
        using var legacyDelete = await SendBodyCodingAsync(native, HttpMethod.Delete, saved.Headers.Location.OriginalString, noEncoding, JsonContent.Create(deletion));
        Assert.Equal(HttpStatusCode.BadRequest, legacyDelete.StatusCode);
        var invalidDelete = await legacyDelete.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(invalidDelete.GetProperty("errors").TryGetProperty("revision", out _));
        Assert.Equal(savedSnapshot, fixture.Snapshot());
        using var oversized = BusinessRequest.Create("DELETE", saved.Headers.Location.OriginalString, deletion);
        const int oversizedLength = 64 * 1024 + 1;
        oversized.Content = new ByteArrayContent(new byte[oversizedLength]);
        oversized.Content.Headers.ContentLength = oversizedLength;
        using var tooLarge = await native.SendAsync(oversized);
        await AssertEmptyStatusAsync(tooLarge, 413);
        Assert.Equal(savedSnapshot, fixture.Snapshot());
        using var deleteRequest = BusinessRequest.Create("DELETE", saved.Headers.Location.OriginalString, deletion);
        deleteRequest.Content = new StringContent("ignored, not JSON");
        using var deleted = await native.SendAsync(deleteRequest);
        await AssertEmptyStatusAsync(deleted, 204);
    }

    [Fact]
    public async Task BusinessJsonMediaRejectionsIdentifyTheReasonWithoutWriting()
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var browser = app.Client();
        await app.LoginWithCsrfAsync(browser);
        using var native = Native(app);
        await IssueAsync(app, browser, native);
        var id = Guid.NewGuid().ToString("D");
        var ledger = $"/ledgers/{id}";
        var before = app.Database.Snapshot(app.Database.Tables());
        foreach (var (method, path, media) in new[]
        {
            (HttpMethod.Post, "/ledgers", "application/problem+json"),
            (HttpMethod.Post, $"{ledger}/transfers", "text/plain"),
            (HttpMethod.Put, $"{ledger}/transfers/{id}", "text/plain"),
            (HttpMethod.Put, $"{ledger}/receipts/{id}", "application/vendor+json"),
            (HttpMethod.Patch, $"{ledger}/people/{id}", ""),
            (HttpMethod.Patch, $"{ledger}/categories/{id}", "application/problem+json"),
            (HttpMethod.Patch, $"{ledger}/payment-methods/{id}", "text/plain"),
            (HttpMethod.Patch, $"{ledger}/members/{id}", "text/json")
        })
        {
            using var payload = new ByteArrayContent(media.Length == 0 ? [] : "{}"u8.ToArray());
            if (media.Length != 0) payload.Headers.ContentType = new MediaTypeHeaderValue(media);
            using var response = await SendBodyCodingAsync(native, method, path, null, payload);
            await AssertEmptyStatusAsync(response, 415);
            Assert.False(response.Headers.Contains("Accept-Encoding"));
            if (method == HttpMethod.Patch)
                Assert.Equal("application/json", Assert.Single(response.Headers.GetValues("Accept-Patch")));
            else
                Assert.False(response.Headers.Contains("Accept-Patch"));
        }

        var patch = $"{ledger}/people/{id}";
        using var unsupported = await SendBodyCodingAsync(native, HttpMethod.Patch, patch, null, EncodedContent([1], "gzip"));
        await AssertEmptyStatusAsync(unsupported, 415);
        AssertRequestFormats(unsupported, "zstd", "identity");
        Assert.False(unsupported.Headers.Contains("Accept-Patch"));
        browser.DefaultRequestHeaders.Remove("X-CSRF-TOKEN");
        using var csrf = await SendBodyCodingAsync(browser, HttpMethod.Patch, patch, null, new StringContent("not JSON"));
        Assert.Equal(HttpStatusCode.BadRequest, csrf.StatusCode);
        Assert.False(csrf.Headers.Contains("Accept-Patch"));
        Assert.False(csrf.Headers.Contains("Accept-Encoding"));
        Assert.Equal(before, app.Database.Snapshot(app.Database.Tables()));
    }

    [Fact]
    public async Task CodingRespectsAuthorizationNoBodyAndExcludedEndpointBoundaries()
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var browser = app.Client();
        await app.LoginAsync(browser);
        await LoginTestApp.CsrfAsync(browser);
        using var native = Native(app);
        byte[] content = Compress("{}"u8.ToArray());
        using var unauthenticated = await SendBodyCodingAsync(native, HttpMethod.Get, "/ledgers", "*;q=0", EncodedContent(content));
        await AssertEmptyStatusAsync(unauthenticated, 401);
        await IssueAsync(app, browser, native);

        using var bodyless = await SendBodyCodingAsync(native, HttpMethod.Post, "/ledgers/open-last", "*;q=0", EncodedContent("{}"u8.ToArray(), "identity"));
        Assert.Equal(HttpStatusCode.OK, bodyless.StatusCode);
        Assert.Equal(JsonValueKind.Null, (await bodyless.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("ledger").ValueKind);
        using var bodylessGet = await SendBodyCodingAsync(native, HttpMethod.Get, "/ledgers", "identity", JsonContent.Create(new { }));
        Assert.Equal(HttpStatusCode.OK, bodylessGet.StatusCode);
        var bodylessList = await bodylessGet.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Empty(bodylessList.GetProperty("ledgers").EnumerateArray());
        Assert.NotEqual(Guid.Empty, bodylessList.GetProperty("orderRevision").GetGuid());
        using var encodedGet = await SendBodyCodingAsync(native, HttpMethod.Get, "/ledgers", "*;q=0", EncodedContent(content));
        await AssertEmptyStatusAsync(encodedGet, 415);
        AssertRequestFormats(encodedGet, "identity");
        using var encodedOpen = await SendBodyCodingAsync(native, HttpMethod.Post, "/ledgers/open-last", "*;q=0", EncodedContent(content));
        await AssertEmptyStatusAsync(encodedOpen, 415);
        AssertRequestFormats(encodedOpen, "identity");

        using var cookieResponse = await SendBodyCodingAsync(browser, HttpMethod.Get, "/ledgers", "zstd");
        Assert.Equal(HttpStatusCode.OK, cookieResponse.StatusCode);
        Assert.Empty(cookieResponse.Content.Headers.ContentEncoding);
        using var cookiePlain = await SendBodyCodingAsync(browser, HttpMethod.Get, "/ledgers", "identity;q=0,zstd");
        Assert.Equal(HttpStatusCode.OK, cookiePlain.StatusCode);
        Assert.Empty(cookiePlain.Content.Headers.ContentEncoding);
        Assert.Equal(await cookieResponse.Content.ReadAsStringAsync(), await cookiePlain.Content.ReadAsStringAsync());
        using var cookieEncoded = await SendBodyCodingAsync(browser, HttpMethod.Post, "/ledgers", "*;q=0", EncodedContent(content));
        await AssertEmptyStatusAsync(cookieEncoded, 415);
        AssertRequestFormats(cookieEncoded, "identity");
        browser.DefaultRequestHeaders.Remove("X-CSRF-TOKEN");
        using var csrf = await SendBodyCodingAsync(browser, HttpMethod.Post, "/ledgers", "*;q=0", EncodedContent(content));
        Assert.Equal(HttpStatusCode.BadRequest, csrf.StatusCode);
        Assert.Empty(csrf.Content.Headers.ContentEncoding);
        Assert.True((await csrf.Content.ReadFromJsonAsync<JsonElement>()).TryGetProperty("message", out _));

        var discovery = await native.GetFromJsonAsync<JsonElement>("/.well-known/openid-configuration");
        foreach (var route in new[] { "/health", "/auth/me", "/.well-known/openid-configuration", "/.well-known/oauth-authorization-server", new Uri(discovery.GetProperty("jwks_uri").GetString()!).AbsolutePath })
        {
            using var uncompressed = await SendBodyCodingAsync(native, HttpMethod.Get, route, "identity;q=0, zstd");
            Assert.Equal(HttpStatusCode.OK, uncompressed.StatusCode);
            Assert.Empty(uncompressed.Content.Headers.ContentEncoding);
            Assert.DoesNotContain("Accept-Encoding", uncompressed.Headers.Vary, StringComparer.OrdinalIgnoreCase);
            using var excluded = await SendBodyCodingAsync(native, HttpMethod.Get, route, "zstd;q=42", EncodedContent(content));
            await AssertEmptyStatusAsync(excluded, 415);
            AssertRequestFormats(excluded, "identity");
        }
        using var token = await SendBodyCodingAsync(native, HttpMethod.Post, "/connect/token", "identity;q=0", EncodedContent(content));
        await AssertEmptyStatusAsync(token, 415);
        AssertRequestFormats(token, "identity");

        using var created = await native.PostBusinessAsync("/ledgers", new { name = "招待", requestId = Guid.NewGuid() });
        var id = (await created.ReadCreatedLedgerAsync()).LedgerId.ToString("D");
        var inviteRoute = $"/ledgers/{id}/invitations";
        var invite = new { };
        var inviteKey = Guid.NewGuid();
        var before = app.Database.Snapshot(app.Database.Tables());
        using var encodedInvite = await SendBodyCodingAsync(native, HttpMethod.Post, inviteRoute, "zstd", EncodedContent(Compress(JsonSerializer.SerializeToUtf8Bytes(invite))), inviteKey);
        await AssertEmptyStatusAsync(encodedInvite, 415);
        AssertRequestFormats(encodedInvite, "identity");
        Assert.Equal(before, app.Database.Snapshot(app.Database.Tables()));
        using var acceptedInvite = await SendBodyCodingAsync(native, HttpMethod.Post, inviteRoute, "identity;q=0,zstd", JsonContent.Create(invite), inviteKey);
        Assert.Equal(HttpStatusCode.Created, acceptedInvite.StatusCode);
        Assert.Empty(acceptedInvite.Content.Headers.ContentEncoding);
    }

    [Fact]
    public async Task RoutingOriginRateLimitAndStoreFailuresTakePrecedence()
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var browser = app.Client();
        await app.LoginAsync(browser);
        using var native = Native(app);
        await IssueAsync(app, browser, native);
        var before = app.Database.Snapshot(app.Database.Tables());
        using var noRoute = await SendBodyCodingAsync(native, HttpMethod.Get, "/ledgers/missing/path", "*;q=0", EncodedContent([1]));
        await AssertEmptyStatusAsync(noRoute, 404);
        using var badMethod = await SendBodyCodingAsync(native, HttpMethod.Put, "/ledgers", "*;q=0", EncodedContent([1]));
        await AssertEmptyStatusAsync(badMethod, 405);
        Assert.Equal(new[] { "GET", "POST" }, badMethod.Content.Headers.Allow.Order(StringComparer.Ordinal));
        browser.DefaultRequestHeaders.Add("Sec-Fetch-Site", "cross-site");
        using var badOrigin = await SendBodyCodingAsync(browser, HttpMethod.Post, "/ledgers", "*;q=0", EncodedContent([1]));
        await AssertEmptyStatusAsync(badOrigin, 403);

        for (var attempt = 0; attempt < 20; attempt++)
        {
            using var malformed = await SendBodyCodingAsync(native, HttpMethod.Post, "/ledgers", "*;q=0", EncodedContent([1]));
            await AssertEmptyStatusAsync(malformed, 400);
        }
        using var limited = await SendBodyCodingAsync(native, HttpMethod.Post, "/ledgers", "*;q=0", EncodedContent([1]));
        await AssertEmptyStatusAsync(limited, 429);
        Assert.Equal(before, app.Database.Snapshot(app.Database.Tables()));

        // 稼働中に認証の読取先が失われた場合も、圧縮形式の拒否より500を優先する。
        app.Database.Execute("ALTER TABLE auth_sessions RENAME TO unavailable_sessions");
        using var unavailable = await SendBodyCodingAsync(native, HttpMethod.Get, "/ledgers", "*;q=0", EncodedContent([1]));
        await AssertEmptyStatusAsync(unavailable, 500);
        Assert.Null(unavailable.Headers.RetryAfter);
    }

    [Fact]
    public async Task BusinessErrorsKeepTheirStatusAndBodyWhenNoCodingIsAccepted()
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var browser = app.Client();
        await app.LoginAsync(browser);
        using var native = Native(app);
        await IssueAsync(app, browser, native);
        using var created = await native.PostBusinessAsync("/ledgers", new { name = "権限確認", requestId = Guid.NewGuid() });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var id = (await created.ReadCreatedLedgerAsync()).LedgerId.ToString("D");
        app.Database.Execute($"UPDATE ledger_members SET role='Viewer' WHERE ledger_id='{DbUuid(id)}'");

        var missing = Guid.NewGuid();
        var before = app.Database.Snapshot(app.Database.Tables());
        foreach (var (path, status) in new[]
        {
            ($"/ledgers/{id}/invitations", HttpStatusCode.Forbidden),
            ($"/ledgers/{missing:D}/people", HttpStatusCode.NotFound),
        })
        {
            using var normal = await SendBodyCodingAsync(native, HttpMethod.Get, path, "identity");
            Assert.Equal(status, normal.StatusCode);
            var body = await normal.Content.ReadFromJsonAsync<JsonElement>();
            if (status == HttpStatusCode.NotFound) NotFoundAssertions.AssertResponse(normal, body);
            else ForbiddenAssertions.AssertResponse(normal, body);
            using var plain = await SendBodyCodingAsync(native, HttpMethod.Get, path, "*;q=0");
            Assert.Equal(status, plain.StatusCode);
            Assert.Empty(plain.Content.Headers.ContentEncoding);
            Assert.Equal(await normal.Content.ReadAsStringAsync(), await plain.Content.ReadAsStringAsync());
        }

        var missingPeople = $"/ledgers/{missing:D}/people";
        using var plainError = await SendBodyCodingAsync(native, HttpMethod.Get, missingPeople, "identity");
        using var compressedError = await SendBodyCodingAsync(native, HttpMethod.Get, missingPeople, "zstd");
        Assert.Equal(HttpStatusCode.NotFound, compressedError.StatusCode);
        Assert.Equal(plainError.Content.Headers.ContentType, compressedError.Content.Headers.ContentType);
        Assert.Equal("zstd", Assert.Single(compressedError.Content.Headers.ContentEncoding));
        await using var decoded = new ZstandardStream(await compressedError.Content.ReadAsStreamAsync(), CompressionMode.Decompress);
        using var reader = new StreamReader(decoded);
        Assert.Equal(await plainError.Content.ReadAsStringAsync(), await reader.ReadToEndAsync());

        var detailsPath = $"/ledgers/{missing:D}";
        using var details = await SendBodyCodingAsync(native, HttpMethod.Get, detailsPath, "identity");
        using var plainDetails = await SendBodyCodingAsync(native, HttpMethod.Get, detailsPath, "*;q=0");
        Assert.Equal(HttpStatusCode.NotFound, plainDetails.StatusCode);
        Assert.Empty(plainDetails.Content.Headers.ContentEncoding);
        Assert.Equal("application/problem+json", plainDetails.Content.Headers.ContentType?.MediaType);
        Assert.Equal(await details.Content.ReadAsStringAsync(), await plainDetails.Content.ReadAsStringAsync());
        var problem = await plainDetails.Content.ReadFromJsonAsync<JsonElement>();
        NotFoundAssertions.AssertBody(problem);
        Assert.Equal(await plainError.Content.ReadAsStringAsync(), await plainDetails.Content.ReadAsStringAsync());

        using var open = await SendBodyCodingAsync(native, HttpMethod.Post, detailsPath + "/open", "*;q=0");
        Assert.Equal(HttpStatusCode.NotFound, open.StatusCode);
        Assert.Empty(open.Content.Headers.ContentEncoding);
        Assert.Equal(plainDetails.Content.Headers.ContentType, open.Content.Headers.ContentType);
        Assert.Equal(await plainDetails.Content.ReadAsStringAsync(), await open.Content.ReadAsStringAsync());

        // ルートに一致しないパスは業務404の対象外。本文なしのルーティング拒否を維持する。
        using var unmatched = await SendBodyCodingAsync(native, HttpMethod.Post, "/ledgers/not-a-guid/open", "*;q=0");
        await AssertEmptyStatusAsync(unmatched, 404);
        Assert.Equal(before, app.Database.Snapshot(app.Database.Tables()));
    }

    [Fact]
    public async Task KestrelCodingWorksOverHttpsAndTrustedForwardedHttps()
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var browser = app.Client();
        await app.LoginAsync(browser);
        using var native = Native(app);
        await IssueAsync(app, browser, native);
        using var rsa = RSA.Create(2048);
        using var certificate = new CertificateRequest("CN=monetail.example.test", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1)
            .CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));

        await using var hosting = app.NewFactory().WithWebHostBuilder(builder => builder.UseSetting("Passkeys:TrustedProxies:0", "127.0.0.1"));
        hosting.UseKestrel(options =>
        {
            options.Listen(IPAddress.Loopback, 0);
            options.Listen(IPAddress.Loopback, 0, endpoint => endpoint.UseHttps(certificate));
        });
        var addresses = hosting.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses
            .Select(address => new Uri(address)).ToArray();
        var upstream = Assert.Single(addresses, address => address.Scheme == "http");

        using var direct = new HttpClient(new HttpClientHandler
        {
            ServerCertificateCustomValidationCallback = (_, actual, _, _) => actual?.Thumbprint == certificate.Thumbprint
        }) { BaseAddress = Assert.Single(addresses, address => address.Scheme == "https") };
        direct.DefaultRequestHeaders.Host = "monetail.example.test";
        using var forwarded = new HttpClient { BaseAddress = upstream };
        forwarded.DefaultRequestHeaders.Add("X-Forwarded-For", "192.0.2.100");
        forwarded.DefaultRequestHeaders.Add("X-Forwarded-Host", "monetail.example.test");
        forwarded.DefaultRequestHeaders.Add("X-Forwarded-Proto", "https");

        foreach (var client in new[] { direct, forwarded })
        {
            client.DefaultRequestHeaders.Authorization = native.DefaultRequestHeaders.Authorization;
            using var written = await SendBodyCodingAsync(client, HttpMethod.Post, "/ledgers", "zstd",
                EncodedContent(Compress(JsonSerializer.SerializeToUtf8Bytes(new { name = "実HTTP" }))), Guid.NewGuid());
            Assert.Equal(HttpStatusCode.Created, written.StatusCode);
            Assert.Equal("zstd", Assert.Single(written.Content.Headers.ContentEncoding));

            using var chunked = new HttpRequestMessage(HttpMethod.Get, "/ledgers") { Content = JsonContent.Create(new { }) };
            chunked.Headers.TransferEncodingChunked = true;
            chunked.Headers.AcceptEncoding.ParseAdd("*;q=0");
            using var bodyless = await client.SendAsync(chunked);
            Assert.Equal(HttpStatusCode.OK, bodyless.StatusCode);
            Assert.Equal(await client.GetStringAsync("/ledgers"), await bodyless.Content.ReadAsStringAsync());

            var beforeOversized = app.Database.Snapshot(app.Database.Tables());
            using var plainLarge = new HttpRequestMessage(HttpMethod.Post, "/ledgers")
            {
                Content = JsonContent.Create(new { name = new string('x', 65537) })
            };
            plainLarge.Headers.TransferEncodingChunked = true;
            plainLarge.Headers.Add("Idempotency-Key", $"\"{Guid.NewGuid():D}\"");
            using var plainLimit = await client.SendAsync(plainLarge);
            await AssertEmptyStatusAsync(plainLimit, 413);
            Assert.Equal(beforeOversized, app.Database.Snapshot(app.Database.Tables()));

            var frame = Compress("{}"u8.ToArray());
            using var large = new HttpRequestMessage(HttpMethod.Post, "/ledgers") { Content = EncodedContent(PadWithSkippableFrame(frame, 65537)) };
            large.Headers.TransferEncodingChunked = true;
            using var limit = await client.SendAsync(large);
            await AssertEmptyStatusAsync(limit, 413);
        }

        var before = app.Database.Snapshot(app.Database.Tables());
        using var socket = new TcpClient();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await socket.ConnectAsync(upstream.Host, upstream.Port, timeout.Token);
        await using var wire = socket.GetStream();
        var partial = "POST /ledgers HTTP/1.1\r\nHost: monetail.example.test\r\nX-Forwarded-Proto: https\r\n" +
            $"Authorization: {native.DefaultRequestHeaders.Authorization}\r\n" +
            "Content-Type: application/json\r\nContent-Encoding: zstd\r\nContent-Length: 50\r\nConnection: close\r\n\r\n";
        await wire.WriteAsync(Encoding.ASCII.GetBytes(partial), timeout.Token);
        await wire.WriteAsync(Compress("{}"u8.ToArray()).AsMemory(0, 6), timeout.Token);
        socket.Client.Shutdown(SocketShutdown.Send);
        Assert.True(await ClosedOrBadRequestAsync(wire, timeout.Token), "応答なしの切断または400を期待します。");
        Assert.Equal(before, app.Database.Snapshot(app.Database.Tables()));
    }

    private static async Task<bool> ClosedOrBadRequestAsync(Stream wire, CancellationToken token)
    {
        // 応答なしの切断はEOFか接続リセット。1バイトでも届いた後の読取失敗は許容しない。
        var first = new byte[1];
        try
        {
            if (await wire.ReadAsync(first.AsMemory(), token) == 0)
                return true;
        }
        catch (IOException error) when (!token.IsCancellationRequested &&
            error.InnerException is SocketException { SocketErrorCode: SocketError.ConnectionReset })
        {
            return true;
        }
        using var reader = new StreamReader(wire, Encoding.ASCII, detectEncodingFromByteOrderMarks: false, leaveOpen: true);
        var status = (char)first[0] + await reader.ReadLineAsync(token);
        return status.StartsWith("HTTP/1.1 400 ", StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("", true)]
    [InlineData("HTTP/1.1 400 Bad Request\r\n", true)]
    [InlineData("HTTP/1.1 200 OK\r\n", false)]
    public async Task PeerCloseAcceptsOnlyNoResponseOrBadRequest(string response, bool expected)
    {
        using var stream = new MemoryStream(Encoding.ASCII.GetBytes(response));
        Assert.Equal(expected, await ClosedOrBadRequestAsync(stream, CancellationToken.None));
    }

    [Fact]
    public async Task OnlyPeerResetBeforeAnyResponseByteCountsAsClosed()
    {
        static IOException Failure(SocketError code) => new("模擬受信障害", new SocketException((int)code));
        using var empty = new InterruptedResponse([], Failure(SocketError.ConnectionReset));
        Assert.True(await ClosedOrBadRequestAsync(empty, CancellationToken.None));
        foreach (byte prefix in new byte[] { (byte)'H', 0xE3 })
        {
            using var partial = new InterruptedResponse([prefix], Failure(SocketError.ConnectionReset));
            await Assert.ThrowsAsync<IOException>(() => ClosedOrBadRequestAsync(partial, CancellationToken.None));
        }
        using var other = new InterruptedResponse([], Failure(SocketError.ConnectionAborted));
        await Assert.ThrowsAsync<IOException>(() => ClosedOrBadRequestAsync(other, CancellationToken.None));
        using var expired = new CancellationTokenSource();
        expired.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ClosedOrBadRequestAsync(empty, expired.Token));
    }

    private sealed class InterruptedResponse(byte[] prefix, Exception error) : MemoryStream(prefix)
    {
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Position == Length ? ValueTask.FromException<int>(error) : base.ReadAsync(buffer, cancellationToken);
        }
    }

    private static async Task<HttpResponseMessage> SendBodyCodingAsync(HttpClient client, HttpMethod method, string path, string? accept,
        HttpContent? content = null, Guid? key = null)
    {
        using var request = new HttpRequestMessage(method, path) { Content = content };
        if (key is Guid requestId) request.Headers.Add("Idempotency-Key", $"\"{requestId:D}\"");
        if (accept is not null) Assert.True(request.Headers.TryAddWithoutValidation("Accept-Encoding", accept));
        return await client.SendAsync(request);
    }

    private static async Task AssertEmptyStatusAsync(HttpResponseMessage response, int status)
    {
        Assert.Equal(status, (int)response.StatusCode);
        Assert.Empty(await response.Content.ReadAsByteArrayAsync());
        Assert.Empty(response.Content.Headers.ContentEncoding);
    }

    private static void AssertRequestFormats(HttpResponseMessage response, params string[] encodings) =>
        Assert.Equal(encodings, response.Headers.GetValues("Accept-Encoding")
            .SelectMany(value => value.Split(',', StringSplitOptions.TrimEntries)));

    private static HttpContent EncodedContent(byte[] bytes, string coding = "zstd")
    {
        var content = new ByteArrayContent(bytes);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        Assert.True(content.Headers.TryAddWithoutValidation("Content-Encoding", coding));
        return content;
    }

    private static byte[] Compress(byte[] bytes)
    {
        using var target = new MemoryStream();
        using (var stream = new ZstandardStream(target, CompressionLevel.Fastest, leaveOpen: true))
        {
            stream.Write(bytes);
        }
        return target.ToArray();
    }

    private static byte[] PadWithSkippableFrame(byte[] frame, int length)
    {
        var padded = new byte[length];
        frame.CopyTo(padded, 0);
        BinaryPrimitives.WriteUInt32LittleEndian(padded.AsSpan(frame.Length), 0x184D2A50);
        BinaryPrimitives.WriteUInt32LittleEndian(padded.AsSpan(frame.Length + 4), (uint)(length - frame.Length - 8));
        return padded;
    }
}
