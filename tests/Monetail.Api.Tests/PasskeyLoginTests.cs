using System.Data.Common;
using System.Globalization;
using System.Net.Http.Json;
using System.Net;
using System.Security.Claims;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Http;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Monetail.Api.Persistence;
using Monetail.Authentication;
using Xunit;

namespace Monetail.Api.Tests;

/// <summary>実署名・Identity・SQLite・Cookieでログインと失効の境界を検証する。</summary>
public class PasskeyLoginTests
{
    [Fact]
    public async Task StandardAntiforgeryValidationBindsTheTokenToTheAccountNotItsDisplayName()
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var scope = app.Factory.Services.CreateScope();
        var services = scope.ServiceProvider;
        var csrf = services.GetRequiredService<IAntiforgery>();
        var application = services.GetRequiredService<AuthApplication>();
        var options = services.GetRequiredService<IOptions<AntiforgeryOptions>>().Value;

        DefaultHttpContext Context(string accountId)
        {
            var http = new DefaultHttpContext { RequestServices = services };
            http.Request.Scheme = "https";
            http.User = new ClaimsPrincipal(new ClaimsIdentity([
                new Claim(ClaimTypes.NameIdentifier, accountId),
                new Claim(ClaimTypes.Name, "同じ表示名")], application.CookieScheme));
            return http;
        }

        var original = AuthAccountId.ForStorage(Guid.NewGuid());
        var issued = csrf.GetTokens(Context(original));
        var calls = 0;
        async Task<object?> Check(string accountId)
        {
            var http = Context(accountId);
            http.Request.Method = HttpMethods.Post;
            http.Request.Headers.Cookie = $"{options.Cookie.Name}={issued.CookieToken}";
            http.Request.Headers[options.HeaderName!] = issued.RequestToken;
            return await services.GetRequiredService<AuthRequestFilter>().InvokeForHostAsync(
                new DefaultEndpointFilterInvocationContext(http),
                _ => { calls++; return ValueTask.FromResult<object?>(Results.NoContent()); },
                (_, failure) => failure);
        }

        var same = Assert.IsAssignableFrom<IStatusCodeHttpResult>(await Check(original));
        Assert.Equal(StatusCodes.Status204NoContent, same.StatusCode);
        Assert.Equal(1, calls);
        var other = Assert.IsAssignableFrom<IStatusCodeHttpResult>(await Check(AuthAccountId.ForStorage(Guid.NewGuid())));
        Assert.Equal(StatusCodes.Status400BadRequest, other.StatusCode);
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task CsrfReturnsTheAccountFromThisRequestOnlyForAnAuthenticatedSession()
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var client = app.Client();

        async Task<JsonElement> ReadCsrf()
        {
            using var response = await client.GetAsync("/auth/csrf");
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.True(response.Headers.CacheControl?.NoStore);
            var json = await response.Content.ReadFromJsonAsync<JsonElement>();
            Assert.False(string.IsNullOrWhiteSpace(json.GetProperty("token").GetString()));
            return json;
        }

        Assert.Equal("token", Assert.Single((await ReadCsrf()).EnumerateObject()).Name);
        await app.LoginAsync(client);
        var before = app.Database.Snapshot();
        var me = await client.GetFromJsonAsync<JsonElement>("/auth/me");
        var signedIn = await ReadCsrf();
        var expected = me.GetProperty("authUserId").GetString();
        Assert.Equal(app.UserId.ToLowerInvariant(), expected);
        Assert.Equal(expected, signedIn.GetProperty("authUserId").GetString());
        Assert.Equal(2, signedIn.EnumerateObject().Count());
        Assert.Equal(before, app.Database.Snapshot());

        client.DefaultRequestHeaders.Remove("X-CSRF-TOKEN");
        client.DefaultRequestHeaders.Add("X-CSRF-TOKEN", signedIn.GetProperty("token").GetString());
        using var logout = await client.PostAsync("/auth/logout", null);
        Assert.Equal(HttpStatusCode.NoContent, logout.StatusCode);
        Assert.Equal("token", Assert.Single((await ReadCsrf()).EnumerateObject()).Name);

        // 同じブラウザーで通常のログインをやり直す。Cookieをコピーせず、前の画面の送信用トークンだけを残す。
        var next = await app.AddAccountAsync();
        var options = await app.BeginAsync(client);
        using var login = await app.VerifyAsync(client, app.AssertionFor(options, next.UserId, next.CredentialId));
        Assert.Equal(HttpStatusCode.NoContent, login.StatusCode);
        var nextCsrf = await ReadCsrf();
        Assert.Equal(next.UserId.ToLowerInvariant(), nextCsrf.GetProperty("authUserId").GetString());
        var beforeStaleForm = app.Database.Snapshot(app.Database.Tables());
        client.DefaultRequestHeaders.Remove("X-CSRF-TOKEN");
        client.DefaultRequestHeaders.Add("X-CSRF-TOKEN", signedIn.GetProperty("token").GetString());
        using var staleLogout = await client.PostAsync("/auth/logout", null);
        Assert.Equal(HttpStatusCode.BadRequest, staleLogout.StatusCode);
        Assert.Equal(beforeStaleForm, app.Database.Snapshot(app.Database.Tables()));
        var stillSignedIn = await client.GetFromJsonAsync<JsonElement>("/auth/me");
        Assert.Equal(next.UserId.ToLowerInvariant(), stillSignedIn.GetProperty("authUserId").GetString());

        client.DefaultRequestHeaders.Remove("X-CSRF-TOKEN");
        client.DefaultRequestHeaders.Add("X-CSRF-TOKEN", nextCsrf.GetProperty("token").GetString());
        using var currentLogout = await client.PostAsync("/auth/logout", null);
        Assert.Equal(HttpStatusCode.NoContent, currentLogout.StatusCode);
    }

    [Fact]
    public async Task CorruptEnabledAccountWithoutDisplayNameCannotEstablishASession()
    {
        await using var app = await LoginTestApp.CreateAsync();
        app.Database.Execute("UPDATE AspNetUsers SET display_name=NULL");
        using var client = app.Client();
        var options = await app.BeginAsync(client);
        var before = app.Database.Snapshot();
        using var denied = await app.VerifyAsync(client, app.Assertion(options));
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        Assert.Equal(before, app.Database.Snapshot());
    }

    [Theory]
    [InlineData("9D4E482F4DFE4C83A3CD5AAF6004F0E6")]
    [InlineData("9D4E482F-4DFE-7C83-A3CD-5AAF6004F0E6")]
    [InlineData("9D4E482F-4DFE-4C83-73CD-5AAF6004F0E6")]
    public async Task InvalidStoredAccountIdCannotEstablishASession(string accountId)
    {
        await using var app = await LoginTestApp.CreateAsync();
        var account = await app.AddAccountAsync(accountId);
        using var client = app.Client();
        var options = await app.BeginAsync(client);
        var before = app.Database.Snapshot();
        using var denied = await app.VerifyAsync(client, app.AssertionFor(options, account.UserId, account.CredentialId));
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        Assert.Equal(before, app.Database.Snapshot());
    }

    [Fact]
    public async Task LoginPersistsOnlyFixedUtcStateAndDoesNotModifyMigrationHistoryOrRenewCookie()
    {
        await using var app = await LoginTestApp.CreateAsync();
        var tables = app.Database.Tables().Where(name => !name.StartsWith("AspNet") &&
            !name.StartsWith("auth_") && !name.StartsWith("__EF")).ToArray();
        var before = app.Database.Snapshot(tables);
        using var client = app.Client();
        var options = await app.BeginAsync(client);
        Assert.Equal("monetail.example.test", options.GetProperty("rpId").GetString());
        Assert.Empty(options.GetProperty("allowCredentials").EnumerateArray());
        Assert.Equal("required", options.GetProperty("userVerification").GetString());
        using var response = await app.VerifyAsync(client, app.Assertion(options, count: 1));
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        var cookie = response.Headers.GetValues("Set-Cookie").Single(value => value.StartsWith("__Host-Monetail.Session" + "=", StringComparison.Ordinal));
        Assert.Contains("secure", cookie);
        Assert.Contains("httponly", cookie);
        Assert.Contains("samesite=lax", cookie);
        Assert.Contains("path=/", cookie);
        Assert.DoesNotContain("domain=", cookie);
        var protectedValue = cookie.Split(';')[0].Split('=', 2)[1];
        var cookieOptions = app.Factory.Services.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>().Get("Monetail.Session");
        var ticket = cookieOptions.TicketDataFormat.Unprotect(Uri.UnescapeDataString(protectedValue))!;
        Assert.NotNull(ticket);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(app.Time.GetUtcNow().ToUnixTimeSeconds()), ticket.Properties.IssuedUtc);
        var expected = SessionLifetime.Calculate(app.Time.GetUtcNow(), TimeZoneInfo.FindSystemTimeZoneById("Asia/Tokyo"));
        Assert.Equal(expected, ticket.Properties.ExpiresUtc);
        Assert.False(ticket.Properties.AllowRefresh);
        Assert.False(cookieOptions.SlidingExpiration);
        Assert.DoesNotContain("Asia/Tokyo", string.Join(" ", ticket.Properties.Items.Values));
        Assert.DoesNotContain(ticket.Principal.Claims, claim => claim.Value.Contains("Asia/Tokyo", StringComparison.Ordinal));
        Assert.Equal(1L, app.Database.Scalar("SELECT COUNT(*) FROM auth_sessions"));
        Assert.Equal(0L, app.Database.Scalar("SELECT COUNT(*) FROM pragma_table_info('auth_sessions') WHERE lower(name) LIKE '%zone%'"));
        var rawId = ticket.Principal.FindFirst("monetail:session")!.Value;
        Assert.Equal(32, WebEncoders.Base64UrlDecode(rawId).Length);
        Assert.Equal(0L, app.Database.Scalar($"SELECT COUNT(*) FROM auth_sessions WHERE CAST(id_hash AS TEXT)='{rawId}'"));
        var sessionBefore = app.Database.Snapshot(["auth_sessions"]);
        app.Time.Advance(TimeSpan.FromDays(12));
        using var me = await client.GetAsync("/auth/me?timeZone=Europe/Berlin&userCode=2");
        Assert.Equal(HttpStatusCode.OK, me.StatusCode);
        Assert.False(me.Headers.Contains("Set-Cookie"));
        var person = await me.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(app.UserId.ToLowerInvariant(), person.GetProperty("authUserId").GetString());
        Assert.False(person.TryGetProperty("userCode", out _));
        Assert.Equal("同じ名前", person.GetProperty("displayName").GetString());
        Assert.Equal(expected, person.GetProperty("expiresAtUtc").GetDateTimeOffset());
        Assert.Equal(sessionBefore, app.Database.Snapshot(["auth_sessions"]));
        Assert.Equal(before, app.Database.Snapshot(tables));
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task BackupEligibilityMustMatchRegistrationWithAZeroCounter(bool registeredEligible, bool syncedDevice)
    {
        await using var app = await LoginTestApp.CreateAsync(backupEligible: registeredEligible);
        using var client = app.Client();
        var options = await app.BeginAsync(client);
        var before = app.Database.Snapshot();
        using var response = await app.VerifyAsync(client, app.Assertion(options, syncedDevice: syncedDevice));
        if (registeredEligible != syncedDevice)
        {
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            Assert.Equal(before, app.Database.Snapshot());
            return;
        }

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal(1L, app.Database.Scalar("SELECT COUNT(*) FROM auth_sessions"));
        using var me = await client.GetAsync("/auth/me");
        Assert.Equal(HttpStatusCode.OK, me.StatusCode);
    }

    [Theory]
    [MemberData(nameof(LoginTestApp.AssertionCorruptions), MemberType = typeof(LoginTestApp))]
    public async Task InvalidSignedResponseDoesNotCreateSessionAndConsumesOnlyChallenge(string corruption)
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var client = app.Client();
        var options = await app.BeginAsync(client);
        var before = app.Database.Snapshot();
        using var response = await app.VerifyAsync(client, app.Assertion(options, corruption));
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        using var replay = await app.VerifyAsync(client, app.Assertion(options));
        Assert.Equal(HttpStatusCode.BadRequest, replay.StatusCode);
        Assert.Equal(before, app.Database.Snapshot());
        await app.LoginAsync(client);
    }

    [Theory]
    [InlineData("disabled")]
    [InlineData("key-deleted")]
    [InlineData("challenge-expired")]
    public async Task PendingLoginCannotUseRevokedOrMissingAuthenticationState(string change)
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var client = app.Client();
        var options = await app.BeginAsync(client);
        switch (change)
        {
            case "disabled": app.Database.Execute("UPDATE AspNetUsers SET is_enabled=0"); break;
            case "key-deleted": app.Database.Execute("DELETE FROM AspNetUserPasskeys"); break;
            case "challenge-expired": app.Time.Advance(TimeSpan.FromMinutes(5)); break;
        }
        var before = app.Database.Snapshot();
        using var response = await app.VerifyAsync(client, app.Assertion(options));
        Assert.Equal(change == "disabled" ? HttpStatusCode.Forbidden : HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(before, app.Database.Snapshot());
    }

    [Fact]
    public async Task LoginChallengeIsBrowserBoundPurposeBoundAndConsumedAtomically()
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var owner = app.Client();
        var options = await app.BeginAsync(owner);
        using var other = app.Client();
        await LoginTestApp.CsrfAsync(other);
        using var stolen = await app.VerifyAsync(other, app.Assertion(options));
        Assert.Equal(HttpStatusCode.BadRequest, stolen.StatusCode);
        using var wrongPurpose = await owner.PostAsJsonAsync("/auth/enrollment/verify", new { credential = app.Assertion(options) });
        Assert.Equal(HttpStatusCode.BadRequest, wrongPurpose.StatusCode);
        var assertion = app.Assertion(options);
        var responses = await Task.WhenAll(app.VerifyAsync(owner, assertion), app.VerifyAsync(owner, assertion));
        try
        {
            Assert.Single(responses, response => response.StatusCode == HttpStatusCode.NoContent);
            Assert.Single(responses, response => response.StatusCode == HttpStatusCode.BadRequest);
            Assert.Equal(1L, app.Database.Scalar("SELECT COUNT(*) FROM auth_sessions"));
        }
        finally { foreach (var response in responses) response.Dispose(); }
    }

    [Fact]
    public async Task RestartKeepsCommittedSessionButRejectsPendingLogin()
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var loggedIn = app.Client();
        await app.LoginAsync(loggedIn);
        using var pending = app.Client();
        var options = await app.BeginAsync(pending);
        var challengeCookie = app.ChallengeCookie;
        await using var restarted = app.NewFactory();
        using var restored = app.Client(restarted);
        restored.DefaultRequestHeaders.Add("Cookie", app.SessionCookie.Split(';')[0]);
        using var me = await restored.GetAsync("/auth/me");
        Assert.Equal(HttpStatusCode.OK, me.StatusCode);
        using var unfinished = app.Client(restarted);
        unfinished.DefaultRequestHeaders.Add("Cookie", challengeCookie);
        await LoginTestApp.CsrfAsync(unfinished);
        using var verify = await app.VerifyAsync(unfinished, app.Assertion(options));
        Assert.Equal(HttpStatusCode.BadRequest, verify.StatusCode);
        Assert.Equal(1L, app.Database.Scalar("SELECT COUNT(*) FROM auth_sessions"));
    }

    [Fact]
    public async Task LogoutRevokesOnlyCurrentSessionAndReplayedCookieCannotBeUsed()
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var first = app.Client();
        using var second = app.Client();
        await app.LoginAsync(first);
        var oldCookie = app.SessionCookie.Split(';')[0];
        await app.LoginAsync(second);
        using var missingCsrf = await first.PostAsJsonAsync("/auth/logout", new { });
        Assert.Equal(HttpStatusCode.BadRequest, missingCsrf.StatusCode);
        await LoginTestApp.CsrfAsync(first);
        using var logout = await first.PostAsJsonAsync("/auth/logout", new { });
        Assert.Equal(HttpStatusCode.NoContent, logout.StatusCode);
        Assert.Contains(logout.Headers.GetValues("Set-Cookie"), cookie => cookie.StartsWith("__Host-Monetail.Session" + "=;", StringComparison.Ordinal));
        using var me = await first.GetAsync("/auth/me");
        Assert.Equal(HttpStatusCode.Unauthorized, me.StatusCode);
        using var otherMe = await second.GetAsync("/auth/me");
        Assert.Equal(HttpStatusCode.OK, otherMe.StatusCode);
        using var replayClient = app.Client();
        replayClient.DefaultRequestHeaders.Add("Cookie", oldCookie);
        using var replay = await replayClient.GetAsync("/auth/me");
        Assert.Equal(HttpStatusCode.Unauthorized, replay.StatusCode);
        Assert.Equal(1L, app.Database.Scalar("SELECT COUNT(*) FROM auth_sessions WHERE revoked_at_utc IS NOT NULL"));
        Assert.Equal(1L, app.Database.Scalar("SELECT COUNT(*) FROM auth_sessions WHERE revoked_at_utc IS NULL"));
    }

    [Theory]
    [InlineData("revoked", HttpStatusCode.Unauthorized)]
    [InlineData("expired", HttpStatusCode.Unauthorized)]
    [InlineData("disabled", HttpStatusCode.Unauthorized)]
    [InlineData("store", HttpStatusCode.InternalServerError)]
    public async Task EveryProtectedRequestChecksLiveDatabaseState(string change, HttpStatusCode expected)
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var client = app.Client();
        await app.LoginAsync(client);
        switch (change)
        {
            case "revoked": app.Database.Execute("UPDATE auth_sessions SET revoked_at_utc=created_at_utc"); break;
            case "expired": app.Database.Execute("UPDATE auth_sessions SET expires_at_utc=created_at_utc"); break;
            case "disabled": app.Database.Execute("UPDATE AspNetUsers SET is_enabled=0"); break;
            case "store": app.Database.Execute("ALTER TABLE auth_sessions RENAME TO inaccessible_sessions"); break;
        }
        using var response = await client.GetAsync("/auth/me");
        Assert.Equal(expected, response.StatusCode);
        Assert.Null(response.Headers.Location);
        if (change == "store")
        {
            Assert.Empty(response.Headers.WwwAuthenticate);
            Assert.Equal("no-store", response.Headers.CacheControl!.ToString());
            Assert.Empty(await response.Content.ReadAsStringAsync());
        }
    }

    [Fact]
    public async Task ExpiryIsEnforcedAtTheExactUtcBoundaryAndDoesNotSlide()
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var client = app.Client();
        await app.LoginAsync(client);
        var expiry = SessionLifetime.Calculate(app.Time.GetUtcNow(), TimeZoneInfo.FindSystemTimeZoneById("Asia/Tokyo"));
        var before = app.Database.Snapshot(["auth_sessions"]);
        app.Time.Set(expiry.AddTicks(-1));
        using var stillValid = await client.GetAsync("/auth/me");
        Assert.Equal(HttpStatusCode.OK, stillValid.StatusCode);
        Assert.False(stillValid.Headers.Contains("Set-Cookie"));
        app.Time.Set(expiry);
        using var expired = await client.GetAsync("/auth/me");
        Assert.Equal(HttpStatusCode.Unauthorized, expired.StatusCode);
        Assert.Null(expired.Headers.Location);
        Assert.Equal(before, app.Database.Snapshot(["auth_sessions"]));
    }

    [Fact]
    public async Task LoginAtSixOnTheFirstWorksOnTheSeventhButExpiresBeforeSixOnTheFifteenth()
    {
        await using var app = await LoginTestApp.CreateAsync();
        var login = new DateTimeOffset(DateTime.UtcNow.Year + 1, 1, 1, 6, 0, 0, TimeSpan.FromHours(9));
        app.Time.Set(login.ToUniversalTime());
        using var client = app.Client();
        await app.LoginAsync(client, "Asia/Tokyo");
        var me = await client.GetFromJsonAsync<JsonElement>("/auth/me");
        var expectedExpiry = new DateTimeOffset(login.Year, 1, 15, 2, 0, 0, TimeSpan.FromHours(9));
        Assert.Equal(expectedExpiry.ToUniversalTime(), me.GetProperty("expiresAtUtc").GetDateTimeOffset());
        var before = app.Database.Snapshot(["auth_sessions"]);
        app.Time.Set(login.AddDays(6).ToUniversalTime());
        using var seventh = await client.GetAsync("/auth/me");
        Assert.Equal(HttpStatusCode.OK, seventh.StatusCode);
        Assert.False(seventh.Headers.Contains("Set-Cookie"));
        app.Time.Set(login.AddDays(14).ToUniversalTime());
        using var fifteenth = await client.GetAsync("/auth/me");
        Assert.Equal(HttpStatusCode.Unauthorized, fifteenth.StatusCode);
        Assert.Equal(before, app.Database.Snapshot(["auth_sessions"]));
    }

    [Fact]
    public async Task SessionExpiryDuringDatabaseLookupRejectsTheRequest()
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var browser = app.Client();
        await app.LoginAsync(browser);
        var me = await browser.GetFromJsonAsync<JsonElement>("/auth/me");
        var expiry = me.GetProperty("expiresAtUtc").GetDateTimeOffset();

        var advance = new ExpireDuringSessionLookup(app.Time, expiry);
        await using var delayed = app.NewFactory().WithWebHostBuilder(builder => builder.ConfigureServices(services =>
            services.ConfigureDbContext<ApiDbContext>(options => options.AddInterceptors(advance))));
        using var client = app.Client(delayed);
        client.DefaultRequestHeaders.Add("Cookie", app.SessionCookie.Split(';')[0]);
        app.Time.Set(expiry.AddSeconds(-1));

        using var response = await client.GetAsync("/auth/me");

        Assert.True(advance.Reached);
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Theory]
    [InlineData("auth_sessions", "INSERT")]
    [InlineData("AspNetUserPasskeys", "UPDATE")]
    public async Task FailureRollsBackSessionAndSignatureCounterThenAllowsRetry(string table, string operation)
    {
        await using var app = await LoginTestApp.CreateAsync();
        app.Database.Execute($"CREATE TRIGGER fail_login BEFORE {operation} ON {table} BEGIN SELECT RAISE(ABORT,'injected'); END");
        var before = app.Database.Snapshot();
        using var client = app.Client();
        var options = await app.BeginAsync(client);
        using var response = await app.VerifyAsync(client, app.Assertion(options, count: 1));
        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Equal(before, app.Database.Snapshot());
        app.Database.Execute("DROP TRIGGER fail_login");
        await app.LoginAsync(client, count: 1);
    }

    [Theory]
    [InlineData("NULL")]
    [InlineData("''")]
    [InlineData("' ' || char(9)")]
    public async Task InvalidDisplayNameAtCommitRollsBackTheLogin(string displayNameSql)
    {
        await using var app = await LoginTestApp.CreateAsync();
        // 追跡済みのIdentityユーザーを読み直すだけでは、この同じトランザクション内の変更を検出できない。
        app.Database.Execute($"""
            CREATE TRIGGER change_display_name AFTER INSERT ON auth_sessions
            BEGIN UPDATE AspNetUsers SET display_name = {displayNameSql} WHERE Id = NEW.auth_user_id; END
            """);
        var before = app.Database.Snapshot();
        using var client = app.Client();
        var options = await app.BeginAsync(client);
        using var response = await app.VerifyAsync(client, app.Assertion(options, count: 1));

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.DoesNotContain(response.Headers.GetValues("Set-Cookie"), value =>
            value.StartsWith("__Host-Monetail.Session=", StringComparison.Ordinal));
        Assert.Equal(before, app.Database.Snapshot());
        app.Database.Execute("DROP TRIGGER change_display_name");
        await app.LoginAsync(client, count: 1);
    }

    [Fact]
    public async Task PublicPagesCsrfOriginLimitsDefaultProtectionAndCurrentRolesAreEnforced()
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var client = app.Client();
        foreach (var path in new[] { "/health", "/auth/login", "/auth/login.js", "/auth/enroll", "/auth/csrf" })
        {
            using var response = await client.GetAsync(path);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }
        using var anonymous = await client.GetAsync("/auth/test-default");
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        using var csrf = await client.PostAsJsonAsync("/auth/login/options", new { timeZone = "Asia/Tokyo" });
        Assert.Equal(HttpStatusCode.BadRequest, csrf.StatusCode);
        await LoginTestApp.CsrfAsync(client);
        client.DefaultRequestHeaders.Remove("Origin");
        client.DefaultRequestHeaders.Add("Origin", "https://other.example.test");
        using var origin = await client.PostAsJsonAsync("/auth/login/options", new { timeZone = "Asia/Tokyo" });
        Assert.Equal(HttpStatusCode.Forbidden, origin.StatusCode);
        client.DefaultRequestHeaders.Remove("Origin");
        client.DefaultRequestHeaders.Add("Origin", LoginTestApp.Origin);
        await app.LoginAsync(client);
        using var authorized = await client.GetAsync("/auth/test-admin");
        Assert.Equal(HttpStatusCode.OK, authorized.StatusCode);
        app.Database.Execute("DELETE FROM AspNetUserRoles");
        using var revokedRole = await client.GetAsync("/auth/test-admin");
        Assert.Equal(HttpStatusCode.Forbidden, revokedRole.StatusCode);
        using var stillLoggedIn = await client.GetAsync("/auth/test-default");
        Assert.Equal(HttpStatusCode.OK, stillLoggedIn.StatusCode);
    }

    [Theory]
    [InlineData(null, null, 200)]
    [InlineData(null, LoginTestApp.Origin, 200)]
    [InlineData(null, "https://other.example.test", 403)]
    [InlineData("same-origin", "https://other.example.test", 200)]
    [InlineData("none", null, 200)]
    [InlineData("cross-site", LoginTestApp.Origin, 403)]
    [InlineData("same-site", LoginTestApp.Origin, 403)]
    [InlineData("unknown", null, 403)]
    public async Task StandardFetchMetadataAndOriginApplyBeforePasskeyOptions(string? site, string? origin, int status)
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var client = app.Client();
        await LoginTestApp.CsrfAsync(client);
        client.DefaultRequestHeaders.Remove("Origin");
        if (site is not null) client.DefaultRequestHeaders.Add("Sec-Fetch-Site", site);
        if (origin is not null) client.DefaultRequestHeaders.Add("Origin", origin);
        var before = app.Database.Snapshot();
        using var response = await client.PostAsJsonAsync("/auth/login/options", new { });
        Assert.Equal((HttpStatusCode)status, response.StatusCode);
        if (status == 403) Assert.False(response.Headers.Contains("Set-Cookie"));
        else
        {
            client.DefaultRequestHeaders.Remove("X-CSRF-TOKEN");
            using var missingToken = await client.PostAsJsonAsync("/auth/login/options", new { });
            Assert.Equal(HttpStatusCode.BadRequest, missingToken.StatusCode);
        }
        Assert.Equal(before, app.Database.Snapshot());
    }

    [Fact]
    public async Task ForbiddenOriginAndBadCsrfDoNotConsumeLoginChallenge()
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var client = app.Client();
        var options = await app.BeginAsync(client);
        var assertion = app.Assertion(options);
        var before = app.Database.Snapshot();
        client.DefaultRequestHeaders.Add("Sec-Fetch-Site", "cross-site");
        using var forbidden = await app.VerifyAsync(client, assertion);
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
        client.DefaultRequestHeaders.Remove("Sec-Fetch-Site");
        client.DefaultRequestHeaders.Remove("X-CSRF-TOKEN");
        using var badToken = await app.VerifyAsync(client, assertion);
        Assert.Equal(HttpStatusCode.BadRequest, badToken.StatusCode);
        Assert.Equal(before, app.Database.Snapshot());
        await LoginTestApp.CsrfAsync(client);
        using var loggedIn = await app.VerifyAsync(client, assertion);
        Assert.Equal(HttpStatusCode.NoContent, loggedIn.StatusCode);
    }

    [Theory]
    [InlineData(false, true, HttpStatusCode.BadRequest)]
    [InlineData(true, true, HttpStatusCode.Forbidden)]
    [InlineData(true, false, HttpStatusCode.RequestEntityTooLarge)]
    public async Task ProtectedWriteRejectsWrongSchemeAndCrossSiteBeforeOversizedBody(
        bool https, bool crossSite, HttpStatusCode status)
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var client = app.Client();
        var path = https ? "/auth/login/options" : "http://monetail.example.test/auth/login/options";
        using var request = new HttpRequestMessage(HttpMethod.Post, path)
        {
            Content = new ByteArrayContent(new byte[64 * 1024 + 1])
        };
        if (crossSite) request.Headers.Add("Sec-Fetch-Site", "cross-site");

        using var response = await client.SendAsync(request);

        Assert.Equal(status, response.StatusCode);
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
        Assert.Equal("nosniff", Assert.Single(response.Headers.GetValues("X-Content-Type-Options")));
        Assert.Empty(await response.Content.ReadAsByteArrayAsync());
    }

    [Fact]
    public async Task SecurityHeadersCoverSuccessAndErrorsAndHstsIncludesOnlyHttpsHealth()
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var client = app.Client();
        foreach (var path in new[] { "/auth/login", "/auth/csrf", "/auth/me", "/admin/account-management",
            "/ledgers", "/ledger-invitation", "/tax-rates", "/.well-known/openid-configuration", "/connect/authorize" })
        {
            using var response = await client.GetAsync(path);
            Assert.Equal("max-age=31536000", Assert.Single(response.Headers.GetValues("Strict-Transport-Security")));
            Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
            Assert.Equal("no-referrer", Assert.Single(response.Headers.GetValues("Referrer-Policy")));
            Assert.Equal("nosniff", Assert.Single(response.Headers.GetValues("X-Content-Type-Options")));
            Assert.Contains("frame-ancestors 'none'", Assert.Single(response.Headers.GetValues("Content-Security-Policy")));
            Assert.Equal("publickey-credentials-create=(self), publickey-credentials-get=(self)",
                Assert.Single(response.Headers.GetValues("Permissions-Policy")));
        }
        using var secure = await client.GetAsync("/health");
        Assert.Equal(HttpStatusCode.OK, secure.StatusCode);
        Assert.Equal("max-age=31536000", Assert.Single(secure.Headers.GetValues("Strict-Transport-Security")));
        Assert.False(secure.Headers.Contains("Content-Security-Policy"));
        using var plaintext = await client.GetAsync("http://monetail.example.test/health");
        Assert.Equal(HttpStatusCode.OK, plaintext.StatusCode);
        Assert.False(plaintext.Headers.Contains("Strict-Transport-Security"));
    }

    [Fact]
    public async Task SeparateChallengesCannotReuseTheSameIncreasingSignatureCounter()
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var first = app.Client();
        using var second = app.Client();
        var firstOptions = await app.BeginAsync(first);
        var secondOptions = await app.BeginAsync(second);
        var responses = await Task.WhenAll(app.VerifyAsync(first, app.Assertion(firstOptions, count: 1)),
            app.VerifyAsync(second, app.Assertion(secondOptions, count: 1)));
        try
        {
            Assert.Single(responses, response => response.StatusCode == HttpStatusCode.NoContent);
            Assert.Single(responses, response => response.StatusCode == HttpStatusCode.BadRequest);
            Assert.Equal(1L, app.Database.Scalar("SELECT COUNT(*) FROM auth_sessions"));
        }
        finally { foreach (var response in responses) response.Dispose(); }
    }

    [Theory]
    [InlineData(null)]
    [InlineData("Not/A_TimeZone")]
    [InlineData("Etc/UTC")]
    public async Task NewLoginUsesItsResolvedZoneWithoutRecomputingOldSession(string? zone)
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var first = app.Client();
        await app.LoginAsync(first, "Asia/Tokyo");
        var firstExpiry = app.Database.Scalar("SELECT expires_at_utc FROM auth_sessions");
        using var second = app.Client();
        await app.LoginAsync(second, zone);
        var me = await second.GetFromJsonAsync<JsonElement>("/auth/me");
        var expected = SessionLifetime.Calculate(app.Time.GetUtcNow(), zone == "Etc/UTC" ? TimeZoneInfo.Utc : TimeZoneInfo.Local);
        Assert.Equal(expected, me.GetProperty("expiresAtUtc").GetDateTimeOffset());
        var oldMe = await first.GetFromJsonAsync<JsonElement>("/auth/me");
        Assert.Equal(SessionLifetime.Calculate(app.Time.GetUtcNow(), TimeZoneInfo.FindSystemTimeZoneById("Asia/Tokyo")),
            oldMe.GetProperty("expiresAtUtc").GetDateTimeOffset());
        Assert.Equal(firstExpiry, app.Database.Scalar("SELECT expires_at_utc FROM auth_sessions ORDER BY rowid LIMIT 1"));
    }

    [Fact]
    public async Task FailedLogoutKeepsSessionAndCookieUntilRevocationSucceeds()
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var client = app.Client();
        await app.LoginWithCsrfAsync(client);
        app.Database.Execute("CREATE TRIGGER fail_logout BEFORE UPDATE ON auth_sessions BEGIN SELECT RAISE(ABORT,'injected'); END");
        using var failed = await client.PostAsJsonAsync("/auth/logout", new { });
        Assert.Equal(HttpStatusCode.InternalServerError, failed.StatusCode);
        Assert.False(failed.Headers.Contains("Set-Cookie"));
        using var me = await client.GetAsync("/auth/me");
        Assert.Equal(HttpStatusCode.OK, me.StatusCode);
        app.Database.Execute("DROP TRIGGER fail_logout");
        using var retry = await client.PostAsJsonAsync("/auth/logout", new { });
        Assert.Equal(HttpStatusCode.NoContent, retry.StatusCode);
    }

    [Fact]
    public async Task LoginAttemptsShareTheBoundedRateLimitAndTamperedCookiesAreRejected()
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var client = app.Client();
        client.DefaultRequestHeaders.Add("Cookie", "__Host-Monetail.Session" + "=tampered");
        using var invalid = await client.GetAsync("/auth/me");
        Assert.Equal(HttpStatusCode.Unauthorized, invalid.StatusCode);
        await LoginTestApp.CsrfAsync(client);
        for (var index = 0; index < 20; index++)
        {
            using var response = await client.PostAsJsonAsync("/auth/login/options", new { timeZone = "Etc/UTC" });
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }
        using var limited = await client.PostAsJsonAsync("/auth/login/options", new { timeZone = "Etc/UTC" });
        Assert.Equal(HttpStatusCode.TooManyRequests, limited.StatusCode);
        Assert.Equal(0L, app.Database.Scalar("SELECT COUNT(*) FROM auth_sessions"));
    }

    private sealed class ExpireDuringSessionLookup(LoginTestApp.LoginTime time, DateTimeOffset expiry) : DbCommandInterceptor
    {
        public bool Reached { get; private set; }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken token = default)
        {
            if (command.CommandText.Contains("FROM \"auth_sessions\"", StringComparison.Ordinal))
            {
                Reached = true;
                time.Set(expiry);
            }
            return base.ReaderExecutingAsync(command, eventData, result, token);
        }
    }
}
