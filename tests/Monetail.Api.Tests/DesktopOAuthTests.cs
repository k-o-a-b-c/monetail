using System.Data.Common;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Monetail.Api.Persistence;
using Monetail.Authentication;
using OpenIddict.Abstractions;
using Xunit;
using static Monetail.Api.Tests.AuthDatabaseFixture;

namespace Monetail.Api.Tests;

/// <summary>実パスキー署名と標準OAuth処理を通して、期限・失効・PKCEを検証する。</summary>
public partial class DesktopOAuthTests
{
    private const string Callback = "http://127.0.0.1:49152/callback/";

    [Fact]
    public async Task BrowserOnlyRoutesRejectBearerEvenWithACurrentCookieAndCsrf()
    {
        await using var app = await LoginTestApp.CreateAsync();
        await using var factory = app.NewFactory().WithWebHostBuilder(builder => builder.UseSetting("Registration:Mode", "Public"));
        using var browser = app.Client(factory);
        await app.LoginAsync(browser);
        using var native = Native(app, factory);
        await IssueAsync(app, browser, native);
        await LoginTestApp.CsrfAsync(browser);
        var before = app.Database.Snapshot(app.Database.Tables());
        var paths = new (HttpMethod Method, string Path)[]
        {
            (HttpMethod.Get, "/auth/csrf"), (HttpMethod.Get, "/auth/passkeys"),
            (HttpMethod.Post, "/auth/login/options"), (HttpMethod.Post, "/auth/login/verify"),
            (HttpMethod.Post, "/auth/enrollment/options"), (HttpMethod.Post, "/auth/enrollment/verify"),
            (HttpMethod.Post, "/auth/self-registration/options"), (HttpMethod.Post, "/auth/self-registration/verify"),
            (HttpMethod.Post, "/auth/reauthentication/options"), (HttpMethod.Post, "/auth/reauthentication/verify"),
            (HttpMethod.Post, "/auth/passkeys/options"), (HttpMethod.Post, "/auth/passkeys/verify"),
            (HttpMethod.Patch, "/auth/passkeys/key"), (HttpMethod.Delete, "/auth/passkeys/key"),
            (HttpMethod.Get, "/admin/account-management"), (HttpMethod.Get, "/admin/account-management.js"),
            (HttpMethod.Get, "/admin/accounts"), (HttpMethod.Post, "/admin/accounts"),
            (HttpMethod.Post, $"/admin/accounts/{app.UserId}/enrollment-invitation"),
            (HttpMethod.Delete, $"/admin/accounts/{app.UserId}/enrollment-invitation"), (HttpMethod.Patch, $"/admin/accounts/{app.UserId}/admin-note")
        };
        foreach (var client in new[] { native, browser })
        {
            client.DefaultRequestHeaders.Authorization = native.DefaultRequestHeaders.Authorization;
            foreach (var (method, path) in paths)
            {
                using var request = new HttpRequestMessage(method, path);
                if (method != HttpMethod.Get) request.Content = JsonContent.Create(new { });
                using var response = await client.SendAsync(request);
                Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
                Assert.Empty(response.Headers.WwwAuthenticate);
                Assert.Empty(await response.Content.ReadAsByteArrayAsync());
            }
        }
        Assert.Equal(before, app.Database.Snapshot(app.Database.Tables()));

        browser.DefaultRequestHeaders.Authorization = null;
        var empty = await SendWithEmptyAuthorizationAsync(factory, app.SessionCookie, "/auth/passkeys");
        Assert.Equal(403, empty.Response.StatusCode);
        Assert.False(empty.Response.Headers.ContainsKey("WWW-Authenticate"));
        using var session = await browser.GetAsync("/auth/me");
        Assert.Equal(HttpStatusCode.OK, session.StatusCode);
    }

    [Fact]
    public async Task EnrollmentAndSelfRegistrationStillRequireBrowserCsrf()
    {
        await using var app = await LoginTestApp.CreateAsync();
        await using var factory = app.NewFactory().WithWebHostBuilder(builder => builder.UseSetting("Registration:Mode", "Public"));
        using var admin = app.Client(factory);
        await app.LoginAsync(admin);
        await LoginTestApp.CsrfAsync(admin);
        using var issued = await AdminAccountCreationTests.CreateAsync(admin, Guid.NewGuid());
        var token = (await issued.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("enrollmentUrl").GetString()!.EnrollmentToken();
        using var browser = app.Client(factory);
        using var noCsrf = await browser.PostAsJsonAsync("/auth/self-registration/options", new { displayName = "new" });
        Assert.Equal(HttpStatusCode.BadRequest, noCsrf.StatusCode);
        await LoginTestApp.CsrfAsync(browser);
        using var valid = await browser.PostAsJsonAsync("/auth/enrollment/options", new { token, displayName = "name" });
        Assert.Equal(HttpStatusCode.OK, valid.StatusCode);
        using var self = await browser.PostAsJsonAsync("/auth/self-registration/options", new { displayName = "new" });
        Assert.Equal(HttpStatusCode.OK, self.StatusCode);
        Assert.Equal(2L, app.Database.Scalar("SELECT COUNT(*) FROM AspNetUsers"));
        Assert.DoesNotContain("auth_self_registration_completions", app.Database.Tables());
    }

    [Fact]
    public async Task BearerCanManagePeopleAndInvitationsWithoutCookieOriginOrCsrf()
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var browser = app.Client();
        await app.LoginAsync(browser);
        using var native = Native(app);
        await IssueAsync(app, browser, native);
        using var created = await native.PostAsJsonAsync("/ledgers", new { name = "Windowsの家計簿", requestId = Guid.NewGuid() });
        var ledger = await created.Content.ReadFromJsonAsync<JsonElement>();
        var id = ledger.GetProperty("ledgerId").GetString();
        using var added = await native.PostAsJsonAsync($"/ledgers/{id}/people", new { name = "本人", requestId = Guid.NewGuid() });
        Assert.Equal(HttpStatusCode.Created, added.StatusCode);
        var person = (await added.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("people")[0];
        using var edited = await native.PatchAsJsonAsync($"/ledgers/{id}/people/{person.GetProperty("personId").GetString()}",
            new { revision = person.GetProperty("revision").GetString(), name = "変更後" });
        Assert.Equal(HttpStatusCode.OK, edited.StatusCode);
        using var invitation = await native.PostAsJsonAsync($"/ledgers/{id}/invitations", new { requestId = Guid.NewGuid() });
        Assert.Equal(HttpStatusCode.Created, invitation.StatusCode);
    }

    [Fact]
    public async Task BearerOpenReturnsLedgerAndRemembersItWithoutCookieOriginOrCsrf()
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var browser = app.Client();
        await app.LoginAsync(browser);
        using var native = Native(app);
        await IssueAsync(app, browser, native);
        using var created = await native.PostAsJsonAsync("/ledgers", new { name = "Windowsの家計簿", requestId = Guid.NewGuid() });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var ledger = (await created.Content.ReadFromJsonAsync<Monetail.Api.Features.Monetail.Ledgers.LedgerResponse>())!;
        using var opened = await native.PostAsync($"/ledgers/{ledger.LedgerId}/open", null);
        Assert.Equal(HttpStatusCode.OK, opened.StatusCode);
        Assert.Equal(ledger, await opened.Content.ReadFromJsonAsync<Monetail.Api.Features.Monetail.Ledgers.LedgerResponse>());
        Assert.Equal(DbUuid(ledger.LedgerId), app.Database.Scalar("SELECT last_opened_ledger_id FROM ledger_navigation"));
        using var resumed = await native.PostAsync("/ledgers/open-last", null);
        Assert.Equal(HttpStatusCode.OK, resumed.StatusCode);
        var previous = await resumed.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(ledger.LedgerId, previous.GetProperty("ledger").GetProperty("ledgerId").GetString());
    }

    [Fact]
    public async Task DiscoveryRequiresS256AndPublishesOnlyStandardCodeFlow()
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var native = Native(app);
        var discovery = await native.GetFromJsonAsync<JsonElement>("/.well-known/openid-configuration");
        Assert.Equal(LoginTestApp.Origin + "/", discovery.GetProperty("issuer").GetString());
        Assert.Equal(new[] { "S256" }, discovery.GetProperty("code_challenge_methods_supported").EnumerateArray().Select(x => x.GetString()!).ToArray());
        Assert.Equal(new[] { "query" }, discovery.GetProperty("response_modes_supported").EnumerateArray().Select(x => x.GetString()!).ToArray());
        Assert.DoesNotContain("openid", discovery.GetProperty("scopes_supported").EnumerateArray().Select(x => x.GetString()));
        Assert.DoesNotContain("password", discovery.GetProperty("grant_types_supported").EnumerateArray().Select(x => x.GetString()));
    }

    [Fact]
    public async Task ExistingBrowserLoginIssuesIndependentNativeSessionWithSameDeadlineAndNoNewCookie()
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var browser = app.Client();
        await app.LoginAsync(browser);
        var original = await browser.GetFromJsonAsync<JsonElement>("/auth/me");
        app.Time.Advance(TimeSpan.FromDays(12));
        using var native = Native(app);
        var tokens = await IssueAsync(app, browser, native);
        Assert.Equal("Bearer", tokens.GetProperty("token_type").GetString());
        Assert.InRange(tokens.GetProperty("expires_in").GetInt32(), 899, 900);
        Assert.True(tokens.TryGetProperty("refresh_token", out _));
        using var me = await native.GetAsync("/auth/me");
        Assert.Equal(HttpStatusCode.OK, me.StatusCode);
        Assert.False(me.Headers.Contains("Set-Cookie"));
        var current = await me.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(app.UserId.ToLowerInvariant(), current.GetProperty("authUserId").GetString());
        Assert.Equal(original.GetProperty("expiresAtUtc").GetString(), current.GetProperty("expiresAtUtc").GetString());
        Assert.Equal(original.GetProperty("verifiedAtUtc").GetString(), current.GetProperty("verifiedAtUtc").GetString());
        Assert.Equal(2L, app.Database.Scalar("SELECT COUNT(*) FROM auth_sessions"));
        Assert.Equal(0L, app.Database.Scalar("SELECT COUNT(*) FROM auth_sessions WHERE revoked_at_utc IS NOT NULL"));
        using var create = await native.PostAsJsonAsync("/ledgers", new { name = "Windowsからの家計簿", requestId = Guid.NewGuid() });
        Assert.Equal(HttpStatusCode.Created, create.StatusCode);
        var list = await native.GetFromJsonAsync<JsonElement>("/ledgers");
        Assert.Single(list.EnumerateArray());
        Assert.Equal("Windowsからの家計簿", list[0].GetProperty("name").GetString());
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("plain")]
    [InlineData("redirect")]
    [InlineData("client")]
    [InlineData("scope")]
    public async Task InvalidAuthorizationRequestsDoNotCreateSessions(string change)
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var browser = app.Client();
        await app.LoginAsync(browser);
        var values = Parameters(Verifier());
        switch (change)
        {
            case "missing": values.Remove("code_challenge"); break;
            case "plain": values["code_challenge_method"] = "plain"; break;
            case "redirect": values["redirect_uri"] = "https://untrusted.example.test/callback/"; break;
            case "client": values["client_id"] = "unregistered"; break;
            case "scope": values["scope"] = "offline_access"; break;
        }
        var response = await browser.GetAsync(QueryHelpers.AddQueryString("/connect/authorize", values));
        for (var attempt = 0; attempt < 3 && response.StatusCode == HttpStatusCode.Redirect &&
             response.Headers.Location is { } next &&
             new Uri(browser.BaseAddress!, next).Host == browser.BaseAddress!.Host; attempt++)
        {
            response.Dispose();
            response = await browser.GetAsync(next);
        }
        using (response)
        {
            Assert.True(response.StatusCode == HttpStatusCode.BadRequest || response.StatusCode == HttpStatusCode.Redirect);
            Assert.Equal(1L, app.Database.Scalar("SELECT COUNT(*) FROM auth_sessions"));
            if (response.Headers.Location is { } target)
            {
                Assert.Equal("127.0.0.1", target.Host);
                var query = QueryHelpers.ParseQuery(target.Query);
                Assert.False(query.ContainsKey("code"));
                Assert.True(query.ContainsKey("error"));
            }
        }
    }

    [Fact]
    public async Task AnonymousAuthorizationReturnsToTheCachedRequestAfterLogin()
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var browser = app.Client();
        using var native = Native(app);
        var verifier = Verifier();
        using var first = await browser.GetAsync(QueryHelpers.AddQueryString("/connect/authorize", Parameters(verifier)));
        Assert.Equal(HttpStatusCode.Redirect, first.StatusCode);
        var next = first.Headers.Location!;
        if ((next.IsAbsoluteUri ? next.AbsolutePath : next.OriginalString.Split('?')[0]) != "/auth/login")
        {
            using var second = await browser.GetAsync(next);
            next = second.Headers.Location!;
        }
        Assert.Equal("/auth/login", next.IsAbsoluteUri ? next.AbsolutePath : next.OriginalString.Split('?')[0]);
        var query = QueryHelpers.ParseQuery(next.IsAbsoluteUri ? next.Query : next.OriginalString[(next.OriginalString.IndexOf('?'))..]);
        var target = query["returnUrl"].ToString();
        Assert.StartsWith("/connect/authorize?", target);
        await app.LoginAsync(browser);
        var code = await CodeFromAsync(browser, target);
        using var exchange = await ExchangeAsync(native, code, verifier);
        Assert.Equal(HttpStatusCode.OK, exchange.StatusCode);
    }

    [Fact]
    public async Task WrongVerifierAndCodeReplayAreRejectedByStandardOAuthValidation()
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var browser = app.Client();
        await app.LoginAsync(browser);
        using var native = Native(app);
        var verifier = Verifier();
        var code = await CodeFromAsync(browser, QueryHelpers.AddQueryString("/connect/authorize", Parameters(verifier)));
        using var wrong = await ExchangeAsync(native, code, Verifier());
        Assert.Equal(HttpStatusCode.BadRequest, wrong.StatusCode);
        using var correct = await ExchangeAsync(native, code, verifier);
        Assert.Equal(HttpStatusCode.OK, correct.StatusCode);
        var tokens = await correct.Content.ReadFromJsonAsync<JsonElement>();
        native.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", tokens.GetProperty("access_token").GetString());
        using var before = await native.GetAsync("/auth/me");
        Assert.Equal(HttpStatusCode.OK, before.StatusCode);
        using var otherNative = Native(app);
        var otherTokens = await IssueAsync(app, browser, otherNative);

        using var replay = await ExchangeAsync(native, code, verifier);
        Assert.Equal(HttpStatusCode.BadRequest, replay.StatusCode);
        Assert.Equal("invalid_grant", (await replay.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error").GetString());

        using var access = await native.GetAsync("/auth/me");
        Assert.Equal(HttpStatusCode.Unauthorized, access.StatusCode);
        using var refresh = await RefreshAsync(native, tokens.GetProperty("refresh_token").GetString()!);
        Assert.Equal(HttpStatusCode.BadRequest, refresh.StatusCode);
        Assert.Equal("invalid_grant", (await refresh.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error").GetString());
        using var browserAccess = await browser.GetAsync("/auth/me");
        Assert.Equal(HttpStatusCode.OK, browserAccess.StatusCode);
        using var otherAccess = await otherNative.GetAsync("/auth/me");
        Assert.Equal(HttpStatusCode.OK, otherAccess.StatusCode);
        using var otherRefresh = await RefreshAsync(otherNative, otherTokens.GetProperty("refresh_token").GetString()!);
        Assert.Equal(HttpStatusCode.OK, otherRefresh.StatusCode);
    }

    [Theory]
    [InlineData("disabled")]
    [InlineData("session")]
    [InlineData("expired")]
    public async Task RevokedOrExpiredSessionsRejectAccessAndRefreshImmediately(string change)
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var browser = app.Client();
        await app.LoginAsync(browser);
        using var native = Native(app);
        var tokens = await IssueAsync(app, browser, native);
        switch (change)
        {
            case "disabled": app.Database.Execute("UPDATE AspNetUsers SET is_enabled=0"); break;
            case "session": app.Database.Execute("UPDATE auth_sessions SET revoked_at_utc='2026-10-28'"); break;
            case "expired": app.Database.Execute("UPDATE auth_sessions SET expires_at_utc='2000-01-01'"); break;
        }
        using var read = await native.GetAsync("/ledgers");
        Assert.Equal(HttpStatusCode.Unauthorized, read.StatusCode);
        using var refresh = await RefreshAsync(native, tokens.GetProperty("refresh_token").GetString()!);
        Assert.Equal(HttpStatusCode.BadRequest, refresh.StatusCode);
    }

    [Fact]
    public async Task TokenRefreshAndServerRestartKeepTheOriginalFixedDeadline()
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var browser = app.Client();
        await app.LoginAsync(browser);
        var original = await browser.GetFromJsonAsync<JsonElement>("/auth/me");
        using var native = Native(app);
        var tokens = await IssueAsync(app, browser, native);
        app.Time.Advance(TimeSpan.FromMinutes(16));
        using var expired = await native.GetAsync("/auth/me");
        Assert.Equal(HttpStatusCode.Unauthorized, expired.StatusCode);
        await using var restarted = app.NewFactory();
        using var next = Native(app, restarted);
        using var refresh = await RefreshAsync(next, tokens.GetProperty("refresh_token").GetString()!);
        Assert.Equal(HttpStatusCode.OK, refresh.StatusCode);
        var renewed = await refresh.Content.ReadFromJsonAsync<JsonElement>();
        next.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", renewed.GetProperty("access_token").GetString());
        var current = await next.GetFromJsonAsync<JsonElement>("/auth/me");
        Assert.Equal(original.GetProperty("expiresAtUtc").GetString(), current.GetProperty("expiresAtUtc").GetString());
        Assert.Equal(original.GetProperty("verifiedAtUtc").GetString(), current.GetProperty("verifiedAtUtc").GetString());
        Assert.Equal(2L, app.Database.Scalar("SELECT COUNT(*) FROM auth_sessions"));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(30)]
    [InlineData(60)]
    public async Task RefreshTokenReuseRevokesTheAuthorizationWithoutSigningOutTheBrowser(int elapsedSeconds)
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var browser = app.Client();
        await app.LoginAsync(browser);
        using var native = Native(app);
        var issued = await IssueAsync(app, browser, native);
        using var otherNative = Native(app);
        var otherTokens = await IssueAsync(app, browser, otherNative);
        var originalRefresh = issued.GetProperty("refresh_token").GetString()!;
        using var firstRefresh = await RefreshAsync(native, originalRefresh);
        Assert.Equal(HttpStatusCode.OK, firstRefresh.StatusCode);
        var rotated = await firstRefresh.Content.ReadFromJsonAsync<JsonElement>();
        var rotatedRefresh = rotated.GetProperty("refresh_token").GetString()!;
        Assert.NotEqual(originalRefresh, rotatedRefresh);
        native.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", rotated.GetProperty("access_token").GetString());
        using var renewedAccess = await native.GetAsync("/auth/me");
        Assert.Equal(HttpStatusCode.OK, renewedAccess.StatusCode);

        app.Time.Advance(TimeSpan.FromSeconds(elapsedSeconds));
        using var replay = await RefreshAsync(native, originalRefresh);
        Assert.Equal(HttpStatusCode.BadRequest, replay.StatusCode);
        Assert.Equal("invalid_grant", (await replay.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error").GetString());
        Assert.Equal(1L, app.Database.Scalar("SELECT COUNT(*) FROM OpenIddictAuthorizations WHERE Status='revoked'"));

        using var access = await native.GetAsync("/auth/me");
        Assert.Equal(HttpStatusCode.Unauthorized, access.StatusCode);
        using var refresh = await RefreshAsync(native, rotatedRefresh);
        Assert.Equal(HttpStatusCode.BadRequest, refresh.StatusCode);
        Assert.Equal("invalid_grant", (await refresh.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error").GetString());
        using var browserAccess = await browser.GetAsync("/auth/me");
        Assert.Equal(HttpStatusCode.OK, browserAccess.StatusCode);
        using var otherAccess = await otherNative.GetAsync("/auth/me");
        Assert.Equal(HttpStatusCode.OK, otherAccess.StatusCode);
        using var otherRefresh = await RefreshAsync(otherNative, otherTokens.GetProperty("refresh_token").GetString()!);
        Assert.Equal(HttpStatusCode.OK, otherRefresh.StatusCode);

        await using var restarted = app.NewFactory();
        using var afterRestart = Native(app, restarted);
        afterRestart.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", issued.GetProperty("access_token").GetString());
        using var originalAccess = await afterRestart.GetAsync("/auth/me");
        Assert.Equal(HttpStatusCode.Unauthorized, originalAccess.StatusCode);
        afterRestart.DefaultRequestHeaders.Authorization = native.DefaultRequestHeaders.Authorization;
        using var rotatedAccess = await afterRestart.GetAsync("/auth/me");
        Assert.Equal(HttpStatusCode.Unauthorized, rotatedAccess.StatusCode);

        await IssueAsync(app, browser, native);
        using var newAccess = await native.GetAsync("/auth/me");
        Assert.Equal(HttpStatusCode.OK, newAccess.StatusCode);
    }

    [Fact]
    public async Task ConcurrentRefreshRequestsPreserveAuthorizationIsolation()
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var browser = app.Client();
        await app.LoginAsync(browser);
        using var firstClient = Native(app);
        using var secondClient = Native(app);
        using var independent = Native(app);
        var issued = await IssueAsync(app, browser, firstClient);
        var independentTokens = await IssueAsync(app, browser, independent);
        var refreshToken = issued.GetProperty("refresh_token").GetString()!;

        var responses = await Task.WhenAll(RefreshAsync(firstClient, refreshToken),
            RefreshAsync(secondClient, refreshToken));
        using var first = responses[0];
        using var second = responses[1];
        Assert.All(responses, response => Assert.True(response.StatusCode is HttpStatusCode.OK or HttpStatusCode.BadRequest));
        Assert.InRange(responses.Count(response => response.StatusCode == HttpStatusCode.OK), 0, 1);
        Assert.Contains(responses, response => response.StatusCode == HttpStatusCode.BadRequest);

        foreach (var response in responses)
        {
            var payload = await response.Content.ReadFromJsonAsync<JsonElement>();
            if (response.StatusCode == HttpStatusCode.BadRequest)
            {
                Assert.Equal("invalid_grant", payload.GetProperty("error").GetString());
                continue;
            }

            secondClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", payload.GetProperty("access_token").GetString());
            using var access = await secondClient.GetAsync("/auth/me");
            Assert.Equal(HttpStatusCode.Unauthorized, access.StatusCode);
            using var refresh = await RefreshAsync(secondClient, payload.GetProperty("refresh_token").GetString()!);
            Assert.Equal(HttpStatusCode.BadRequest, refresh.StatusCode);
            Assert.Equal("invalid_grant", (await refresh.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error").GetString());
        }

        using var originalAccess = await firstClient.GetAsync("/auth/me");
        Assert.Equal(HttpStatusCode.Unauthorized, originalAccess.StatusCode);
        using var browserAccess = await browser.GetAsync("/auth/me");
        Assert.Equal(HttpStatusCode.OK, browserAccess.StatusCode);
        using var independentAccess = await independent.GetAsync("/auth/me");
        Assert.Equal(HttpStatusCode.OK, independentAccess.StatusCode);
        using var independentRefresh = await RefreshAsync(independent, independentTokens.GetProperty("refresh_token").GetString()!);
        Assert.Equal(HttpStatusCode.OK, independentRefresh.StatusCode);
    }

    [Fact]
    public async Task UnusedRefreshResponseOverHttpsAllowsNewAuthorization()
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var browser = app.Client();
        await app.LoginAsync(browser);
        using var native = Native(app);
        var issued = await IssueAsync(app, browser, native);
        using var rsa = RSA.Create(2048);
        using var certificate = new CertificateRequest("CN=monetail.example.test", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1)
            .CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
        await using var hosting = app.NewFactory();
        hosting.UseKestrel(options => options.Listen(IPAddress.Loopback, 0, endpoint => endpoint.UseHttps(certificate)));
        var addresses = hosting.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses;

        using var direct = new HttpClient(new HttpClientHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            ServerCertificateCustomValidationCallback = (_, actual, _, _) => actual?.Thumbprint == certificate.Thumbprint
        }) { BaseAddress = new Uri(Assert.Single(addresses)) };
        direct.DefaultRequestHeaders.Host = "monetail.example.test";
        var originalRefresh = issued.GetProperty("refresh_token").GetString()!;
        // 交換自体は成功しても、Clientが新しい認証情報を採用できなかった状態を模擬する。
        using (var unused = await RefreshAsync(direct, originalRefresh))
        {
            Assert.Equal(HttpStatusCode.OK, unused.StatusCode);
        }

        using var rejected = await RefreshAsync(direct, originalRefresh);
        Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);
        Assert.Equal("invalid_grant", (await rejected.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error").GetString());
        direct.DefaultRequestHeaders.Authorization = native.DefaultRequestHeaders.Authorization;
        using var oldAccess = await direct.GetAsync("/auth/me");
        Assert.Equal(HttpStatusCode.Unauthorized, oldAccess.StatusCode);
        using var browserAccess = await browser.GetAsync("/auth/me");
        Assert.Equal(HttpStatusCode.OK, browserAccess.StatusCode);

        await IssueAsync(app, browser, direct);
        using var recovered = await direct.GetAsync("/auth/me");
        Assert.Equal(HttpStatusCode.OK, recovered.StatusCode);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task NativeLogoutRevokesOnlyItsOwnSessionAndDoesNotSignOutBrowser(bool sendCookie)
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var browser = app.Client();
        await app.LoginAsync(browser);
        using var native = Native(app);
        var tokens = await IssueAsync(app, browser, native);
        using var otherNative = Native(app);
        await IssueAsync(app, browser, otherNative);

        using var request = new HttpRequestMessage(HttpMethod.Post, "/auth/logout");
        if (sendCookie)
            request.Headers.Add("Cookie", app.SessionCookie.Split(';')[0]);
        using var logout = await native.SendAsync(request);
        Assert.Equal(HttpStatusCode.NoContent, logout.StatusCode);
        Assert.False(logout.Headers.Contains("Set-Cookie"));
        using var nativeRead = await native.GetAsync("/auth/me");
        Assert.Equal(HttpStatusCode.Unauthorized, nativeRead.StatusCode);
        using var browserRead = await browser.GetAsync("/auth/me");
        Assert.Equal(HttpStatusCode.OK, browserRead.StatusCode);
        using var refresh = await RefreshAsync(native, tokens.GetProperty("refresh_token").GetString()!);
        Assert.Equal(HttpStatusCode.BadRequest, refresh.StatusCode);
        using var otherNativeRead = await otherNative.GetAsync("/auth/me");
        Assert.Equal(HttpStatusCode.OK, otherNativeRead.StatusCode);
    }

    [Theory]
    [InlineData("GET", "/ledgers")]
    [InlineData("POST", "/auth/logout")]
    public async Task InvalidBearerNeverFallsBackToValidBrowserCookie(string method, string path)
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var browser = app.Client();
        await app.LoginWithCsrfAsync(browser);

        using var request = new HttpRequestMessage(new HttpMethod(method), path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", "invalid");
        using var rejected = await browser.SendAsync(request);
        AssertChallenge(rejected, "Bearer error=\"invalid_token\"");
        Assert.False(rejected.Headers.Contains("Set-Cookie"));
        using var accepted = await browser.GetAsync("/ledgers");
        Assert.Equal(HttpStatusCode.OK, accepted.StatusCode);
    }

    [Fact]
    public async Task DualSchemeChallengesDistinguishMissingCredentialsFromInvalidBearer()
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var anonymous = app.Client();
        using var missing = await anonymous.GetAsync("/auth/me");
        AssertChallenge(missing, "Bearer");

        using var browser = app.Client();
        await app.LoginAsync(browser);
        var empty = await SendWithEmptyAuthorizationAsync(app.Factory, app.SessionCookie, "/ledgers");
        Assert.Equal(401, empty.Response.StatusCode);
        Assert.Equal("Bearer", empty.Response.Headers.WWWAuthenticate.ToString());

        foreach (var (header, challenge) in new[]
        {
            ("Basic value", "Bearer"), ("Bearer invalid", "Bearer error=\"invalid_token\"")
        })
        {
            Assert.True(browser.DefaultRequestHeaders.TryAddWithoutValidation("Authorization", header));
            using var rejected = await browser.GetAsync("/ledgers");
            AssertChallenge(rejected, challenge);
            browser.DefaultRequestHeaders.Remove("Authorization");
        }

        using var native = Native(app);
        await IssueAsync(app, browser, native);
        app.Database.Execute("UPDATE auth_sessions SET revoked_at_utc=created_at_utc");
        using var bearer = await native.GetAsync("/auth/me");
        AssertChallenge(bearer, "Bearer error=\"invalid_token\"");
        using var cookie = await browser.GetAsync("/auth/me");
        AssertChallenge(cookie, "Bearer");
    }

    // HttpClientの既定ヘッダーでは空の値が転送されないため、サーバーの要求に空のヘッダーを与える。
    private static Task<Microsoft.AspNetCore.Http.HttpContext> SendWithEmptyAuthorizationAsync(
        WebApplicationFactory<Program> factory, string sessionCookie, string path) =>
        factory.Server.SendAsync(http =>
        {
            http.Request.Method = "GET";
            http.Request.Scheme = "https";
            http.Request.Host = new("monetail.example.test");
            http.Request.Path = path;
            http.Request.Headers.Cookie = sessionCookie.Split(';')[0];
            http.Request.Headers.Authorization = "";
        });

    private static void AssertChallenge(HttpResponseMessage response, string challenge)
    {
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal(challenge, Assert.Single(response.Headers.WwwAuthenticate).ToString());
        Assert.Null(response.Headers.Location);
    }

    [Fact]
    public async Task InvalidOAuthRequestsAndPasskeyRequestsShareOneIpQuota()
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var browser = app.Client();
        for (var index = 0; index < 20; index++)
        {
            using var invalid = await browser.GetAsync("/connect/authorize?client_id=unknown");
            Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        }
        await LoginTestApp.CsrfAsync(browser);
        using var limited = await browser.PostAsJsonAsync("/auth/login/options", new { });
        Assert.Equal(HttpStatusCode.TooManyRequests, limited.StatusCode);
        Assert.InRange(limited.Headers.RetryAfter!.Delta!.Value.TotalSeconds, 0, 60);
        using var limitedOAuth = await browser.PostAsync("/connect/token", new FormUrlEncodedContent([]));
        Assert.Equal(HttpStatusCode.TooManyRequests, limitedOAuth.StatusCode);
        Assert.InRange(limitedOAuth.Headers.RetryAfter!.Delta!.Value.TotalSeconds, 0, 60);
    }

    [Fact]
    public async Task CookieAndNativeSessionsShareTheSameAccountCreationQuota()
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var browser = app.Client();
        await app.LoginAsync(browser);
        using var native = Native(app);
        await IssueAsync(app, browser, native);
        await LoginTestApp.CsrfAsync(browser);
        for (var index = 0; index < 20; index++)
        {
            using var invalid = await browser.PostAsJsonAsync("/ledgers", new { name = "", requestId = Guid.NewGuid() });
            Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        }
        using var limited = await native.PostAsJsonAsync("/ledgers", new { name = "", requestId = Guid.NewGuid() });
        Assert.Equal(HttpStatusCode.TooManyRequests, limited.StatusCode);
        using var read = await native.GetAsync("/ledgers");
        Assert.Equal(HttpStatusCode.OK, read.StatusCode);
    }

    [Fact]
    public async Task AuthorizationCodeExpiresWithoutCreatingUsableTokens()
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var browser = app.Client();
        await app.LoginAsync(browser);
        using var native = Native(app);
        var verifier = Verifier();
        var code = await CodeFromAsync(browser, QueryHelpers.AddQueryString("/connect/authorize", Parameters(verifier)));
        app.Time.Advance(TimeSpan.FromMinutes(2));
        using var response = await ExchangeAsync(native, code, verifier);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.DoesNotContain(code, await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task CookieAndBearerLoadCurrentSessionAndEveryRoleWithOneDatabaseRead()
    {
        await using var app = await LoginTestApp.CreateAsync();
        var queries = new SessionQueryCounter();
        await using var factory = app.NewFactory().WithWebHostBuilder(builder => builder.ConfigureServices(services =>
        {
            services.ConfigureDbContext<ApiDbContext>(options => options.AddInterceptors(queries));
            services.AddSingleton<IStartupFilter, SessionClaimsProbe>();
        }));
        using var browser = app.Client(factory);
        await app.LoginAsync(browser);
        using var native = Native(app, factory);
        await IssueAsync(app, browser, native);

        await AssertSnapshotAsync("同じ名前", "Admin");

        await using var scope = app.Factory.Services.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<AuthUser>>();
        var roles = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole>>();
        var user = (await users.FindByIdAsync(app.UserId))!;
        Assert.True((await roles.CreateAsync(new IdentityRole("Auditor"))).Succeeded);
        Assert.True((await users.AddToRoleAsync(user, "Auditor")).Succeeded);
        user.DisplayName = "現在の表示名";
        Assert.True((await users.UpdateAsync(user)).Succeeded);
        await AssertSnapshotAsync("現在の表示名", "Admin", "Auditor");

        Assert.True((await users.RemoveFromRoleAsync(user, "Admin")).Succeeded);
        await AssertSnapshotAsync("現在の表示名", "Auditor");
        Assert.True((await users.RemoveFromRoleAsync(user, "Auditor")).Succeeded);
        await AssertSnapshotAsync("現在の表示名");

        foreach (var code in new[] { 5, 6 })
        {
            queries.FailureCode = code;
            foreach (var client in new[] { browser, native })
            {
                using var temporary = await client.GetAsync("/auth/me");
                Assert.Equal(HttpStatusCode.ServiceUnavailable, temporary.StatusCode);
                Assert.Empty(temporary.Headers.WwwAuthenticate);
                Assert.Null(temporary.Headers.RetryAfter);
                Assert.Equal("no-store", temporary.Headers.CacheControl!.ToString());
                Assert.Equal("no-referrer", temporary.Headers.GetValues("Referrer-Policy").Single());
                Assert.Empty(await temporary.Content.ReadAsStringAsync());
            }
            queries.FailureCode = null;
            await AssertSnapshotAsync("現在の表示名");
        }

        app.Database.Execute("DROP TABLE AspNetUserRoles");
        foreach (var client in new[] { browser, native })
        {
            using var unavailable = await client.GetAsync("/auth/me");
            Assert.Equal(HttpStatusCode.InternalServerError, unavailable.StatusCode);
            Assert.Empty(unavailable.Headers.WwwAuthenticate);
            Assert.Equal("no-store", unavailable.Headers.CacheControl!.ToString());
            Assert.Empty(await unavailable.Content.ReadAsStringAsync());
        }

        async Task AssertSnapshotAsync(string name, params string[] expectedRoles)
        {
            foreach (var client in new[] { browser, native })
            {
                queries.Reset();
                using var response = await client.GetAsync("/auth/test-session-claims");
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                var result = await response.Content.ReadFromJsonAsync<JsonElement>();
                Assert.Equal(name, result.GetProperty("displayName").GetString());
                var actualRoles = result.GetProperty("roles").EnumerateArray().Select(role => role.GetString()!).ToArray();
                Assert.Equal(expectedRoles, actualRoles);
                Assert.Equal(1, queries.Count);
            }
        }
    }

    private sealed class SessionClaimsProbe : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            next(app);
            app.UseEndpoints(endpoints =>
            {
                endpoints.MapGet("/auth/test-session-claims", (HttpContext http) => new
                {
                    displayName = http.User.Identity!.Name,
                    roles = http.User.FindAll(ClaimTypes.Role).Select(claim => claim.Value).Order(StringComparer.Ordinal).ToArray()
                }).RequireAuthorization();
            });
        };
    }

    private sealed class SessionQueryCounter : DbCommandInterceptor
    {
        public int Count { get; private set; }
        public int? FailureCode { get; set; }

        public void Reset() => Count = 0;

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken token = default)
        {
            if (command.CommandText.Contains("\"auth_sessions\"", StringComparison.Ordinal) ||
                command.CommandText.Contains("\"AspNetUserRoles\"", StringComparison.Ordinal) ||
                command.CommandText.Contains("\"AspNetRoles\"", StringComparison.Ordinal))
            {
                Count++;
                if (FailureCode is { } code)
                    throw new SqliteException("synthetic temporary session read failure", code);
            }

            return base.ReaderExecutingAsync(command, eventData, result, token);
        }
    }

    [Fact]
    public async Task LatestRolesAndOAuthTokenRevocationAreCheckedOnEveryRequest()
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var browser = app.Client();
        await app.LoginAsync(browser);
        using var native = Native(app);
        await IssueAsync(app, browser, native);
        using var before = await native.GetAsync("/auth/me");
        Assert.Equal(HttpStatusCode.OK, before.StatusCode);
        Assert.True((await before.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("isGlobalAdmin").GetBoolean());
        using var browserBefore = await browser.GetAsync("/admin/accounts");
        Assert.Equal(HttpStatusCode.OK, browserBefore.StatusCode);

        app.Database.Execute("DELETE FROM AspNetUserRoles");
        using var after = await native.GetAsync("/auth/me");
        Assert.Equal(HttpStatusCode.OK, after.StatusCode);
        Assert.False((await after.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("isGlobalAdmin").GetBoolean());
        using var browserAfter = await browser.GetAsync("/admin/accounts");
        Assert.Equal(HttpStatusCode.Forbidden, browserAfter.StatusCode);
        await using var scope = app.Factory.Services.CreateAsyncScope();
        var manager = scope.ServiceProvider.GetRequiredService<IOpenIddictTokenManager>();
        var revokedCount = 0;
        var types = new List<string?>();
        await foreach (var token in manager.FindBySubjectAsync(app.UserId))
        {
            var type = await manager.GetTypeAsync(token);
            types.Add(type);
            if (type == OpenIddictConstants.TokenTypeIdentifiers.AccessToken)
            {
                Assert.True(await manager.TryRevokeAsync(token));
                revokedCount++;
            }
        }
        Assert.True(revokedCount > 0, string.Join(",", types));
        using var revoked = await native.GetAsync("/ledgers");
        Assert.Equal(HttpStatusCode.Unauthorized, revoked.StatusCode);
    }

    [Fact]
    public async Task MissingSessionStoreReturns500WithoutRecreatingTablesOrReturningCredentials()
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var browser = app.Client();
        await app.LoginAsync(browser);
        using var native = Native(app);
        var tokens = await IssueAsync(app, browser, native);
        app.Database.Execute("DROP TABLE auth_sessions");
        using var response = await native.GetAsync("/ledgers");
        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Empty(response.Headers.WwwAuthenticate);
        Assert.Null(response.Headers.RetryAfter);
        Assert.Equal("no-store", response.Headers.CacheControl!.ToString());
        Assert.Empty(await response.Content.ReadAsStringAsync());
        Assert.DoesNotContain("auth_sessions", await response.Content.ReadAsStringAsync());
        Assert.DoesNotContain(tokens.GetProperty("access_token").GetString()!, await response.Content.ReadAsStringAsync());
        Assert.DoesNotContain("auth_sessions", app.Database.Tables());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task StructuralChecksRunBeforeListeningAndNotDuringAuthenticatedRequests(bool missingBusinessIndex)
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var browser = app.Client();
        await app.LoginAsync(browser);
        using var native = Native(app);
        await IssueAsync(app, browser, native);
        var objectName = missingBusinessIndex ? "ix_tax_rate_history_category_period" : "UserNameIndex";
        var definition = (string)app.Database.Scalar($"SELECT sql FROM sqlite_schema WHERE name='{objectName}'")!;
        app.Database.Execute($"DROP INDEX {objectName}");
        var before = app.Database.Snapshot(app.Database.Tables());
        foreach (var client in new[] { browser, native })
        {
            using var response = await client.GetAsync("/auth/me");
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.False(response.Headers.Contains("Set-Cookie"));
        }
        await using (var restarted = app.NewFactory())
        {
            var error = Assert.Throws<InvalidOperationException>(() => restarted.CreateClient());
            Assert.Contains("DB構造", error.Message);
        }
        Assert.Equal(before, app.Database.Snapshot(app.Database.Tables()));
        app.Database.Execute(definition);
        foreach (var client in new[] { browser, native })
        {
            using var recovered = await client.GetAsync("/auth/me");
            Assert.Equal(HttpStatusCode.OK, recovered.StatusCode);
        }
    }

    /// <summary>ブラウザーのCookie・Origin・CSRFを持たないWindows版相当のクライアントを作る。</summary>
    private static HttpClient Native(LoginTestApp app, WebApplicationFactory<Program>? factory = null) =>
        (factory ?? app.Factory).CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri(LoginTestApp.Origin), AllowAutoRedirect = false, HandleCookies = false
        });

    /// <summary>PKCEの秘密値を十分な乱数から生成する。</summary>
    private static string Verifier() => WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(32));

    /// <summary>公式公開クライアント・S256・ループバックの認可要求を構成する。</summary>
    private static Dictionary<string, string?> Parameters(string verifier) => new()
    {
        ["client_id"] = "monetail-windows", ["redirect_uri"] = Callback,
        ["response_type"] = "code", ["scope"] = "monetail-api offline_access",
        ["code_challenge"] = WebEncoders.Base64UrlEncode(SHA256.HashData(Encoding.ASCII.GetBytes(verifier))),
        ["code_challenge_method"] = "S256", ["state"] = "synthetic-state"
    };

    /// <summary>同じHTTPSホスト内の認可処理をたどり、ループバックへ返されたコードを取得する。</summary>
    private static async Task<string> CodeFromAsync(HttpClient browser, string target)
    {
        for (var attempt = 0; attempt < 4; attempt++)
        {
            using var response = await browser.GetAsync(target);
            Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
            var location = response.Headers.Location!;
            if (location.IsAbsoluteUri && location.Host == "127.0.0.1")
            {
                var query = QueryHelpers.ParseQuery(location.Query);
                Assert.False(query.ContainsKey("error"), query.TryGetValue("error_description", out var description) ? description.ToString() : "OAuth error");
                Assert.Equal("synthetic-state", query["state"].ToString());
                return query["code"].ToString();
            }
            target = location.ToString();
        }
        throw new InvalidOperationException("認可コードを取得できませんでした。");
    }

    /// <summary>Cookieではなく標準の認可コードとPKCEを使ってトークンを受け取る。</summary>
    private static Task<HttpResponseMessage> ExchangeAsync(HttpClient native, string code, string verifier) =>
        native.PostAsync("/connect/token", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "authorization_code", ["client_id"] = "monetail-windows",
            ["redirect_uri"] = Callback, ["code"] = code, ["code_verifier"] = verifier
        }));

    /// <summary>固定期限内で更新トークンを交換する。</summary>
    private static Task<HttpResponseMessage> RefreshAsync(HttpClient native, string refresh) =>
        native.PostAsync("/connect/token", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "refresh_token", ["client_id"] = "monetail-windows", ["refresh_token"] = refresh
        }));

    /// <summary>ブラウザー認証からWindows版相当クライアントへAPI利用権限を引き継ぐ。</summary>
    private static async Task<JsonElement> IssueAsync(LoginTestApp app, HttpClient browser, HttpClient native)
    {
        var verifier = Verifier();
        var code = await CodeFromAsync(browser, QueryHelpers.AddQueryString("/connect/authorize", Parameters(verifier)));
        using var response = await ExchangeAsync(native, code, verifier);
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        Assert.False(response.Headers.Contains("Set-Cookie"));
        var tokens = await response.Content.ReadFromJsonAsync<JsonElement>();
        native.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", tokens.GetProperty("access_token").GetString());
        return tokens;
    }
}
