using System.Data.Common;
using System.Net.Http.Json;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Monetail.Authentication;
using Monetail.Api.Persistence;
using Xunit;

namespace Monetail.Api.Tests;

/// <summary>本人の鍵一覧・追加・削除と、最後の鍵保護・全端末失効を実際の認証経路で検証する。</summary>
public class PasskeyManagementTests(ITestOutputHelper output)
{
    [Fact]
    public async Task ListContainsOnlyOwnPublicMetadataAndDoesNotRequireRecentVerificationOrCsrf()
    {
        await using var app = await LoginTestApp.CreateAsync();
        var other = await app.AddAccountAsync();
        using var anonymous = app.Client();
        using var denied = await anonymous.GetAsync("/auth/passkeys");
        Assert.Equal(HttpStatusCode.Unauthorized, denied.StatusCode);
        using var client = app.Client();
        await app.LoginAsync(client);
        app.Time.Advance(TimeSpan.FromMinutes(6));
        client.DefaultRequestHeaders.Remove("X-CSRF-TOKEN");
        var before = app.Database.Snapshot();
        var list = await client.GetFromJsonAsync<JsonElement>("/auth/passkeys");
        var row = Assert.Single(list.EnumerateArray());
        Assert.Equal(WebEncoders.Base64UrlEncode(app.CredentialId), row.GetProperty("id").GetString());
        Assert.Equal(new[] { "createdAtUtc", "id", "name" }, row.EnumerateObject().Select(property => property.Name).Order().ToArray());
        Assert.Equal("synthetic-login-key", row.GetProperty("name").GetString());
        Assert.DoesNotContain(WebEncoders.Base64UrlEncode(other.CredentialId), list.GetRawText());
        Assert.Equal(before, app.Database.Snapshot());
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(20)]
    public async Task ListUsesIdentityAndAdditionCountsStoredKeys(int count)
    {
        await using var app = await LoginTestApp.CreateAsync();
        var other = await app.AddAccountAsync();
        if (count > 1)
            await SeedAdditionalKeysAsync(app, count - 1);

        var reads = new PasskeyReadCapture();
        await using var factory = app.NewFactory().WithWebHostBuilder(builder => builder.ConfigureServices(services =>
            services.ConfigureDbContext<ApiDbContext>(options => options.AddInterceptors(reads))));
        using var client = app.Client(factory);
        await app.LoginAsync(client);
        await LoginTestApp.CsrfAsync(client);
        if (count == 0)
            app.Database.Execute($"DELETE FROM AspNetUserPasskeys WHERE UserId='{app.UserId}'");

        await using var scope = factory.Services.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<AuthUser>>();
        var user = Assert.IsType<AuthUser>(await users.FindByIdAsync(app.UserId));
        reads.Reset();
        var baseline = await users.GetPasskeysAsync(user);
        var fullRead = Assert.Single(reads.Reads);
        // 標準ストアは、JSON全体または個別のJSONスカラーで検証用データも読み込む。
        Assert.Contains(fullRead.Columns, column =>
            column == "Data" || column.Contains("'PublicKey'", StringComparison.Ordinal));
        Assert.Equal(count, baseline.Count);

        var expected = baseline.Select(key => (Id: WebEncoders.Base64UrlEncode(key.CredentialId),
                Name: key.Name, CreatedAtUtc: key.CreatedAt.ToUniversalTime()))
            .OrderBy(key => key.CreatedAtUtc).ThenBy(key => key.Id, StringComparer.Ordinal).ToArray();

        reads.Reset();
        var list = await client.GetFromJsonAsync<JsonElement[]>("/auth/passkeys");
        Assert.NotNull(list);
        var listed = Assert.Single(reads.Reads);
        Assert.Equal(fullRead.Columns, listed.Columns);
        var actual = list.Select(key => (Id: key.GetProperty("id").GetString()!,
            Name: key.GetProperty("name").GetString(),
            CreatedAtUtc: key.GetProperty("createdAtUtc").GetDateTimeOffset())).ToArray();
        Assert.Equal(expected, actual);
        Assert.DoesNotContain(actual, key => key.Id == WebEncoders.Base64UrlEncode(other.CredentialId));

        if (count == 20)
        {
            // 認証用の値が不正でも、保存行は上限に数える。
            var target = Convert.ToHexString(app.CredentialId);
            app.Database.Execute($"UPDATE AspNetUserPasskeys SET Data=json_set(Data,'$.PublicKey',json('{{}}')) WHERE hex(CredentialId)='{target}'");
        }

        var beforeAddition = app.Database.Snapshot();
        reads.Reset();
        using var begin = await client.PostAsJsonAsync("/auth/passkeys/options", new { });
        Assert.Equal(count == 20 ? HttpStatusCode.Conflict : HttpStatusCode.OK, begin.StatusCode);
        var beginCount = Assert.Single(reads.Reads.Where(IsCount));
        Assert.Single(beginCount.Columns);

        if (count < 20)
        {
            var options = await begin.Content.ReadFromJsonAsync<JsonElement>();
            reads.Reset();
            using var verify = await VerifyAsync(client, app.Attestation(options, RandomNumberGenerator.GetBytes(32)));
            Assert.Equal(HttpStatusCode.NoContent, verify.StatusCode);
            var completeCount = Assert.Single(reads.Reads.Where(IsCount));
            Assert.Single(completeCount.Columns);
        }
        else
        {
            Assert.False(begin.Headers.Contains("Set-Cookie"));
            Assert.Equal(20L, app.Database.Scalar($"SELECT COUNT(*) FROM AspNetUserPasskeys WHERE UserId='{app.UserId}'"));
            Assert.Equal(beforeAddition, app.Database.Snapshot());
        }

        output.WriteLine($"鍵数={count}: 一覧SELECT列=[{string.Join(", ", listed.Columns)}] / 登録数SELECT列={beginCount.Columns.Length}");
    }

    [Theory]
    [InlineData("$.PublicKey", "{}", null)]
    [InlineData("$.Name", "null", null)]
    [InlineData("$.Name", "\"\"", null)]
    [InlineData("$.Name", "123", "123")]
    [InlineData("$.CreatedAt", "\"invalid-date\"", null)]
    [InlineData("$.CreatedAt", "123", null)]
    public async Task ListingUsesIdentityRestorationAndRejectsUnusableResults(string path, string storedJson, string? expectedName)
    {
        await using var app = await LoginTestApp.CreateAsync();
        await SeedAdditionalKeysAsync(app, 1);
        using var client = app.Client();
        await app.LoginAsync(client);
        var target = Convert.ToHexString(app.CredentialId);
        app.Database.Execute($"UPDATE AspNetUserPasskeys SET Data=json_set(Data,'{path}',json('{storedJson}')) WHERE hex(CredentialId)='{target}'");
        var before = app.Database.Snapshot();

        using var response = await client.GetAsync("/auth/passkeys");
        if (expectedName is null)
        {
            Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
            Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        }
        else
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var rows = await response.Content.ReadFromJsonAsync<JsonElement[]>();
            Assert.NotNull(rows);
            Assert.Equal(2, rows.Length);
            var listed = Assert.Single(rows, row => row.GetProperty("id").GetString() == WebEncoders.Base64UrlEncode(app.CredentialId));
            Assert.Equal(expectedName, listed.GetProperty("name").GetString());
        }
        Assert.Equal(before, app.Database.Snapshot());
    }

    private static bool IsCount((string Sql, string[] Columns) query) =>
        query.Sql.Contains("COUNT(", StringComparison.OrdinalIgnoreCase);

    private sealed class PasskeyReadCapture : DbCommandInterceptor
    {
        public List<(string Sql, string[] Columns)> Reads { get; } = [];

        public void Reset() => Reads.Clear();

        public override ValueTask<DbDataReader> ReaderExecutedAsync(DbCommand command, CommandExecutedEventData eventData,
            DbDataReader result, CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("\"AspNetUserPasskeys\"", StringComparison.Ordinal))
            {
                var columns = Enumerable.Range(0, result.FieldCount).Select(result.GetName).ToArray();
                Reads.Add((command.CommandText, columns));
            }
            return base.ReaderExecutedAsync(command, eventData, result, cancellationToken);
        }
    }

    [Fact]
    public async Task AdditionPreservesIdentitySessionsCodesAndBusinessAndNewKeyCanLogIn()
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var client = app.Client();
        await app.LoginAsync(client);
        var tables = app.Database.Tables().Where(table => table is not ("AspNetUsers" or "AspNetUserPasskeys")).ToArray();
        var before = app.Database.Snapshot(tables);
        var accountBefore = await AccountSnapshotAsync(app);
        var options = await BeginAsync(client);
        Assert.Equal(app.UserId, System.Text.Encoding.UTF8.GetString(WebEncoders.Base64UrlDecode(options.GetProperty("user").GetProperty("id").GetString()!)));
        Assert.Contains(options.GetProperty("excludeCredentials").EnumerateArray(), row => row.GetProperty("id").GetString() == WebEncoders.Base64UrlEncode(app.CredentialId));
        var id = RandomNumberGenerator.GetBytes(32);
        using var added = await VerifyAsync(client, app.Attestation(options, id));
        Assert.Equal(HttpStatusCode.NoContent, added.StatusCode);
        Assert.DoesNotContain(added.Headers.GetValues("Set-Cookie"), cookie => cookie.StartsWith("__Host-Monetail.Session" + "=", StringComparison.Ordinal));
        Assert.Equal(2L, app.Database.Scalar("SELECT COUNT(*) FROM AspNetUserPasskeys"));
        Assert.Equal(1L, app.Database.Scalar("SELECT is_enabled FROM AspNetUsers"));
        Assert.Equal(before, app.Database.Snapshot(tables));
        Assert.Equal(accountBefore, await AccountSnapshotAsync(app));
        using var another = app.Client();
        var login = await app.BeginAsync(another);
        using var authenticated = await app.VerifyAsync(another, app.AssertionFor(login, app.UserId, id));
        Assert.Equal(HttpStatusCode.NoContent, authenticated.StatusCode);
        using var original = await client.GetAsync("/auth/me");
        Assert.Equal(HttpStatusCode.OK, original.StatusCode);
    }

    [Theory]
    [InlineData("origin")]
    [InlineData("challenge")]
    [InlineData("rp")]
    [InlineData("uv")]
    [InlineData("cross-origin")]
    public async Task InvalidCreationDoesNotChangeAnythingAndConsumesChallenge(string corruption)
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var client = app.Client();
        await app.LoginAsync(client);
        var options = await BeginAsync(client);
        var id = RandomNumberGenerator.GetBytes(32);
        var before = app.Database.Snapshot();
        using var rejected = await VerifyAsync(client, app.Attestation(options, id, corruption));
        Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);
        using var replay = await VerifyAsync(client, app.Attestation(options, id));
        Assert.Equal(HttpStatusCode.BadRequest, replay.StatusCode);
        Assert.Equal(before, app.Database.Snapshot());
    }

    [Theory]
    [InlineData("disabled", HttpStatusCode.Unauthorized)]
    [InlineData("revoked", HttpStatusCode.Unauthorized)]
    [InlineData("expired", HttpStatusCode.Unauthorized)]
    [InlineData("stale", HttpStatusCode.Forbidden)]
    [InlineData("store", HttpStatusCode.InternalServerError)]
    public async Task PendingAdditionRechecksLiveIdentityAndSession(string change, HttpStatusCode expected)
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var client = app.Client();
        await app.LoginAsync(client);
        var options = await BeginAsync(client);
        switch (change)
        {
            case "disabled": app.Database.Execute("UPDATE AspNetUsers SET is_enabled=0"); break;
            case "revoked": app.Database.Execute("UPDATE auth_sessions SET revoked_at_utc=created_at_utc"); break;
            case "expired": app.Database.Execute("UPDATE auth_sessions SET expires_at_utc=created_at_utc"); break;
            case "stale": app.Time.Advance(TimeSpan.FromMinutes(5)); break;
            case "store": app.Database.Execute("ALTER TABLE auth_sessions RENAME TO unavailable_sessions"); break;
        }
        var before = app.Database.Snapshot();
        using var result = await VerifyAsync(client, app.Attestation(options, RandomNumberGenerator.GetBytes(32)));
        Assert.Equal(expected, result.StatusCode);
        Assert.Equal(before, app.Database.Snapshot());
    }

    [Fact]
    public async Task AdditionIsBrowserSessionAndPurposeBoundAndCannotBeReused()
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var owner = app.Client();
        using var second = app.Client();
        await app.LoginAsync(owner);
        await app.LoginAsync(second);
        var otherSession = app.SessionCookie.Split(';')[0];
        await LoginTestApp.CsrfAsync(owner);
        using var begin = await owner.PostAsJsonAsync("/auth/passkeys/options", new { });
        var options = await begin.Content.ReadFromJsonAsync<JsonElement>();
        var additionCookie = begin.Headers.GetValues("Set-Cookie").Single().Split(';')[0];
        var credential = app.Attestation(options, RandomNumberGenerator.GetBytes(32));
        await LoginTestApp.CsrfAsync(second);
        using var wrongBrowser = await VerifyAsync(second, credential);
        Assert.Equal(HttpStatusCode.BadRequest, wrongBrowser.StatusCode);
        using var anonymous = app.Client();
        anonymous.DefaultRequestHeaders.Add("Cookie", "__Host-Monetail.Enrollment=" + additionCookie.Split('=', 2)[1]);
        await LoginTestApp.CsrfAsync(anonymous);
        using var wrongPurpose = await anonymous.PostAsJsonAsync("/auth/enrollment/verify", new { credential });
        Assert.Equal(HttpStatusCode.BadRequest, wrongPurpose.StatusCode);
        using var copied = app.Client();
        copied.DefaultRequestHeaders.Add("Cookie", otherSession + "; " + additionCookie);
        await LoginTestApp.CsrfAsync(copied);
        var before = app.Database.Snapshot();
        using var wrongSession = await VerifyAsync(copied, credential);
        Assert.Equal(HttpStatusCode.BadRequest, wrongSession.StatusCode);
        using var consumed = await VerifyAsync(owner, credential);
        Assert.Equal(HttpStatusCode.BadRequest, consumed.StatusCode);
        Assert.Equal(before, app.Database.Snapshot());
    }

    [Fact]
    public async Task ReplacementAndRestartInvalidatePendingAdditions()
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var owner = app.Client();
        await app.LoginAsync(owner);
        var old = await BeginAsync(owner);
        await BeginAsync(owner);
        using var replaced = await VerifyAsync(owner, app.Attestation(old, RandomNumberGenerator.GetBytes(32)));
        Assert.Equal(HttpStatusCode.BadRequest, replaced.StatusCode);
        using var begin = await owner.PostAsJsonAsync("/auth/passkeys/options", new { });
        var options = await begin.Content.ReadFromJsonAsync<JsonElement>();
        var additionCookie = begin.Headers.GetValues("Set-Cookie").Single().Split(';')[0];
        await using var restarted = app.NewFactory();
        using var restored = app.Client(restarted);
        restored.DefaultRequestHeaders.Add("Cookie", app.SessionCookie.Split(';')[0] + "; " + additionCookie);
        await LoginTestApp.CsrfAsync(restored);
        var before = app.Database.Snapshot();
        using var lost = await VerifyAsync(restored, app.Attestation(options, RandomNumberGenerator.GetBytes(32)));
        Assert.Equal(HttpStatusCode.BadRequest, lost.StatusCode);
        Assert.Equal(before, app.Database.Snapshot());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DuplicateCredentialCannotBeAddedOrTransferredFromAnotherAccount(bool anotherAccount)
    {
        await using var app = await LoginTestApp.CreateAsync();
        var id = anotherAccount ? (await app.AddAccountAsync()).CredentialId : app.CredentialId;
        using var client = app.Client();
        await app.LoginAsync(client);
        var options = await BeginAsync(client);
        var before = app.Database.Snapshot();
        using var duplicate = await VerifyAsync(client, app.Attestation(options, id));
        Assert.Equal(HttpStatusCode.BadRequest, duplicate.StatusCode);
        Assert.Equal(before, app.Database.Snapshot());
    }

    [Theory]
    [InlineData("insert")]
    [InlineData("account")]
    [InlineData("revoked-during-save")]
    public async Task AdditionFailureRollsBackAndAllowsRetry(string failure)
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var client = app.Client();
        await app.LoginAsync(client);
        var trigger = failure switch
        {
            "insert" => "BEFORE INSERT ON AspNetUserPasskeys BEGIN SELECT RAISE(ABORT,'injected'); END",
            "account" => "BEFORE UPDATE ON AspNetUsers BEGIN SELECT RAISE(ABORT,'injected'); END",
            _ => "AFTER INSERT ON AspNetUserPasskeys BEGIN UPDATE auth_sessions SET revoked_at_utc=created_at_utc; END"
        };
        app.Database.Execute("CREATE TRIGGER fail_addition " + trigger);
        var before = app.Database.Snapshot();
        var options = await BeginAsync(client);
        var id = RandomNumberGenerator.GetBytes(32);
        using var failed = await VerifyAsync(client, app.Attestation(options, id));
        Assert.Equal(failure == "revoked-during-save" ? HttpStatusCode.Forbidden : HttpStatusCode.InternalServerError, failed.StatusCode);
        Assert.Equal(before, app.Database.Snapshot());
        app.Database.Execute("DROP TRIGGER fail_addition");
        options = await BeginAsync(client);
        using var retry = await VerifyAsync(client, app.Attestation(options, id));
        Assert.Equal(HttpStatusCode.NoContent, retry.StatusCode);
    }

    [Fact]
    public async Task SuccessfulDeletionRevokesEveryOwnSessionAndRemainingKeyCanLogIn()
    {
        await using var app = await LoginTestApp.CreateAsync();
        var other = await app.AddAccountAsync();
        using var first = app.Client();
        using var second = app.Client();
        using var unrelated = app.Client();
        await app.LoginAsync(first);
        var originalCookie = app.SessionCookie.Split(';')[0];
        var addedId = await AddAsync(app, first);
        await app.LoginAsync(second);
        var otherOptions = await app.BeginAsync(unrelated);
        using var otherLogin = await app.VerifyAsync(unrelated, app.AssertionFor(otherOptions, other.UserId, other.CredentialId));
        Assert.Equal(HttpStatusCode.NoContent, otherLogin.StatusCode);
        var tables = app.Database.Tables().Where(table => table is not ("AspNetUsers" or "AspNetUserPasskeys" or "auth_sessions")).ToArray();
        var before = app.Database.Snapshot(tables);
        await LoginTestApp.CsrfAsync(first);
        using var removed = await RemoveAsync(first, app.CredentialId);
        Assert.Equal(HttpStatusCode.NoContent, removed.StatusCode);
        Assert.Contains(removed.Headers.GetValues("Set-Cookie"), cookie => cookie.StartsWith("__Host-Monetail.Session" + "=;", StringComparison.Ordinal));
        Assert.Equal(0L, app.Database.Scalar($"SELECT COUNT(*) FROM auth_sessions WHERE auth_user_id='{app.UserId}' AND revoked_at_utc IS NULL"));
        Assert.Equal(1L, app.Database.Scalar($"SELECT COUNT(*) FROM AspNetUserPasskeys WHERE UserId='{app.UserId}'"));
        Assert.Equal(1L, app.Database.Scalar($"SELECT is_enabled FROM AspNetUsers WHERE Id='{app.UserId}'"));
        Assert.Equal(before, app.Database.Snapshot(tables));
        using var secondMe = await second.GetAsync("/auth/me");
        Assert.Equal(HttpStatusCode.Unauthorized, secondMe.StatusCode);
        using var otherMe = await unrelated.GetAsync("/auth/me");
        Assert.Equal(HttpStatusCode.OK, otherMe.StatusCode);
        using var copied = app.Client();
        copied.DefaultRequestHeaders.Add("Cookie", originalCookie);
        using var replay = await copied.GetAsync("/auth/me");
        Assert.Equal(HttpStatusCode.Unauthorized, replay.StatusCode);
        var options = await app.BeginAsync(first);
        using var deletedKey = await app.VerifyAsync(first, app.Assertion(options));
        Assert.Equal(HttpStatusCode.BadRequest, deletedKey.StatusCode);
        options = await app.BeginAsync(first);
        using var remainingKey = await app.VerifyAsync(first, app.AssertionFor(options, app.UserId, addedId));
        Assert.Equal(HttpStatusCode.NoContent, remainingKey.StatusCode);
    }

    [Fact]
    public async Task LastOtherAndMissingKeysCannotBeDeletedOrExposeOtherOwners()
    {
        await using var app = await LoginTestApp.CreateAsync();
        var other = await app.AddAccountAsync();
        using var client = app.Client();
        await app.LoginAsync(client);
        await LoginTestApp.CsrfAsync(client);
        var before = app.Database.Snapshot();
        using var last = await RemoveAsync(client, app.CredentialId);
        Assert.Equal(HttpStatusCode.Conflict, last.StatusCode);
        using var foreign = await RemoveAsync(client, other.CredentialId);
        using var missing = await RemoveAsync(client, RandomNumberGenerator.GetBytes(32));
        Assert.Equal(HttpStatusCode.NotFound, foreign.StatusCode);
        Assert.Equal(await missing.Content.ReadAsStringAsync(), await foreign.Content.ReadAsStringAsync());
        using var malformed = await client.DeleteAsync("/auth/passkeys/A");
        Assert.Equal(HttpStatusCode.NotFound, malformed.StatusCode);
        Assert.Equal(before, app.Database.Snapshot());
    }

    [Theory]
    [InlineData("AspNetUserPasskeys", "DELETE")]
    [InlineData("auth_sessions", "UPDATE")]
    public async Task DeletionFailurePreservesKeyAndAllSessionsAndCookie(string table, string operation)
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var client = app.Client();
        await app.LoginAsync(client);
        await AddAsync(app, client);
        app.Database.Execute($"CREATE TRIGGER fail_deletion BEFORE {operation} ON {table} BEGIN SELECT RAISE(ABORT,'injected'); END");
        var before = app.Database.Snapshot();
        using var failed = await RemoveAsync(client, app.CredentialId);
        Assert.Equal(HttpStatusCode.InternalServerError, failed.StatusCode);
        Assert.False(failed.Headers.Contains("Set-Cookie"));
        Assert.Equal(before, app.Database.Snapshot());
        app.Database.Execute("DROP TRIGGER fail_deletion");
        using var retry = await RemoveAsync(client, app.CredentialId);
        Assert.Equal(HttpStatusCode.NoContent, retry.StatusCode);
    }

    [Fact]
    public async Task ConcurrentDeletionsCannotRemoveBothKeys()
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var first = app.Client();
        using var second = app.Client();
        await app.LoginAsync(first);
        var addedId = await AddAsync(app, first);
        await app.LoginAsync(second);
        await LoginTestApp.CsrfAsync(second);
        var results = await Task.WhenAll(RemoveAsync(first, app.CredentialId), RemoveAsync(second, addedId));
        try
        {
            Assert.Single(results, response => response.StatusCode == HttpStatusCode.NoContent);
            // 一方が先に失効を確定した場合、もう一方は認証受付で401になる。
            Assert.Single(results, response => response.StatusCode is
                HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden or HttpStatusCode.Conflict);
            Assert.Equal(1L, app.Database.Scalar("SELECT COUNT(*) FROM AspNetUserPasskeys"));
            Assert.Equal(0L, app.Database.Scalar("SELECT COUNT(*) FROM auth_sessions WHERE revoked_at_utc IS NULL"));
        }
        finally { foreach (var response in results) response.Dispose(); }
    }

    [Theory]
    [InlineData("POST", "/options", false)]
    [InlineData("POST", "/verify", true)]
    [InlineData("PATCH", null, true)]
    [InlineData("DELETE", null, false)]
    public async Task ChangesRequireSessionFreshVerificationCsrfAndSameOrigin(string method, string? suffix, bool requiresJson)
    {
        await using var app = await LoginTestApp.CreateAsync();
        var path = "/auth/passkeys" + (suffix ?? "/" + WebEncoders.Base64UrlEncode(app.CredentialId));
        async Task<HttpResponseMessage> SendAsync(HttpClient target)
        {
            using var request = new HttpRequestMessage(new HttpMethod(method), path)
            {
                Content = new StringContent("{}")
            };
            return await target.SendAsync(request);
        }

        using var anonymous = app.Client();
        using var noLogin = await SendAsync(anonymous);
        Assert.Equal(HttpStatusCode.Unauthorized, noLogin.StatusCode);
        using var client = app.Client();
        await app.LoginAsync(client);
        var before = app.Database.Snapshot();
        using var staleCsrf = await SendAsync(client);
        Assert.Equal(HttpStatusCode.BadRequest, staleCsrf.StatusCode);
        client.DefaultRequestHeaders.Remove("X-CSRF-TOKEN");
        using var missingCsrf = await SendAsync(client);
        Assert.Equal(HttpStatusCode.BadRequest, missingCsrf.StatusCode);
        await LoginTestApp.CsrfAsync(client);
        if (requiresJson)
        {
            using var unsupportedMedia = await SendAsync(client);
            Assert.Equal(HttpStatusCode.UnsupportedMediaType, unsupportedMedia.StatusCode);
            if (method == "PATCH")
                Assert.Equal("application/json", Assert.Single(unsupportedMedia.Headers.GetValues("Accept-Patch")));
        }
        client.DefaultRequestHeaders.Remove("Origin");
        client.DefaultRequestHeaders.Add("Origin", "https://other.example.test");
        using var wrongOrigin = await SendAsync(client);
        Assert.Equal(HttpStatusCode.Forbidden, wrongOrigin.StatusCode);
        client.DefaultRequestHeaders.Remove("Origin");
        client.DefaultRequestHeaders.Add("Origin", LoginTestApp.Origin);
        app.Time.Advance(TimeSpan.FromMinutes(5));
        client.DefaultRequestHeaders.Remove("X-CSRF-TOKEN");
        using var oldVerification = await SendAsync(client);
        Assert.Equal(HttpStatusCode.Forbidden, oldVerification.StatusCode);
        Assert.Equal(before, app.Database.Snapshot());
    }

    [Fact]
    public async Task ConcurrentAdditionCanConsumeTheSameChallengeOnlyOnce()
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var client = app.Client();
        await app.LoginAsync(client);
        var options = await BeginAsync(client);
        var credential = app.Attestation(options, RandomNumberGenerator.GetBytes(32));
        var results = await Task.WhenAll(VerifyAsync(client, credential), VerifyAsync(client, credential));
        try
        {
            Assert.Single(results, response => response.StatusCode == HttpStatusCode.NoContent);
            Assert.Single(results, response => response.StatusCode == HttpStatusCode.BadRequest);
            Assert.Equal(2L, app.Database.Scalar("SELECT COUNT(*) FROM AspNetUserPasskeys"));
        }
        finally { foreach (var response in results) response.Dispose(); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task VerificationOrSessionExpiryDuringAttestationRollsBackAddedKey(bool sessionExpires)
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var client = app.Client();
        await app.LoginAsync(client);
        var me = await client.GetFromJsonAsync<JsonElement>("/auth/me");
        var expiry = me.GetProperty("expiresAtUtc").GetDateTimeOffset();
        if (sessionExpires)
        {
            app.Time.Set(expiry.AddMinutes(-1));
            await LoginTestApp.CsrfAsync(client);
            using var begin = await client.PostAsJsonAsync("/auth/reauthentication/options", new { });
            var options = await begin.Content.ReadFromJsonAsync<JsonElement>();
            using var verify = await client.PostAsJsonAsync("/auth/reauthentication/verify", new { credential = app.Assertion(options) });
            Assert.Equal(HttpStatusCode.NoContent, verify.StatusCode);
        }
        else app.Time.Advance(TimeSpan.FromMinutes(4.5));
        await using var delayed = app.NewFactory().WithWebHostBuilder(builder => builder.ConfigureServices(services =>
        {
            services.AddScoped<PasskeyHandler<AuthUser>>();
            services.AddScoped<IPasskeyHandler<AuthUser>>(provider => new DelayedAttestationHandler(
                provider.GetRequiredService<PasskeyHandler<AuthUser>>(), () =>
                {
                    if (sessionExpires) app.Time.Set(expiry);
                    else app.Time.Advance(TimeSpan.FromSeconds(30));
                }));
        }));
        using var current = app.Client(delayed);
        current.DefaultRequestHeaders.Add("Cookie", app.SessionCookie.Split(';')[0]);
        var addition = await BeginAsync(current);
        var before = app.Database.Snapshot();
        using var rejected = await VerifyAsync(current, app.Attestation(addition, RandomNumberGenerator.GetBytes(32)));
        Assert.Equal(HttpStatusCode.Forbidden, rejected.StatusCode);
        Assert.Equal(before, app.Database.Snapshot());
    }

    [Fact]
    public async Task AllWritesShareTheExistingAuthenticationRateLimit()
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var client = app.Client();
        await app.LoginAsync(client);
        await using var isolated = app.NewFactory();
        using var bounded = app.Client(isolated);
        bounded.DefaultRequestHeaders.Add("Cookie", app.SessionCookie.Split(';')[0]);
        await LoginTestApp.CsrfAsync(bounded);
        for (var index = 0; index < 20; index++)
        {
            var (response, expected) = (index % 4) switch
            {
                0 => (await bounded.PostAsJsonAsync("/auth/passkeys/options", new { }), HttpStatusCode.OK),
                1 => (await VerifyAsync(bounded, new { }), HttpStatusCode.BadRequest),
                2 => (await bounded.PatchAsJsonAsync("/auth/passkeys/" + WebEncoders.Base64UrlEncode(app.CredentialId),
                    new { name = "" }), HttpStatusCode.BadRequest),
                _ => (await RemoveAsync(bounded, app.CredentialId), HttpStatusCode.Conflict)
            };
            using (response)
                Assert.Equal(expected, response.StatusCode);
        }
        using var limited = await bounded.PostAsJsonAsync("/auth/login/options", new { });
        Assert.Equal(HttpStatusCode.TooManyRequests, limited.StatusCode);
    }

    [Fact]
    public async Task ParallelAdditionsRespectLimitAndTheRejectedChallengeCannotBeReused()
    {
        await using var app = await LoginTestApp.CreateAsync();
        await SeedAdditionalKeysAsync(app, 18);
        using var first = app.Client();
        using var second = app.Client();
        await app.LoginAsync(first);
        await app.LoginAsync(second);
        await LoginTestApp.CsrfAsync(first);
        await LoginTestApp.CsrfAsync(second);

        using var firstOptions = await first.PostAsync("/auth/passkeys/options", null);
        using var secondOptions = await second.PostAsync("/auth/passkeys/options", null);
        Assert.Equal(HttpStatusCode.OK, firstOptions.StatusCode);
        Assert.Equal(HttpStatusCode.OK, secondOptions.StatusCode);
        var firstKey = app.Attestation(await firstOptions.Content.ReadFromJsonAsync<JsonElement>(), RandomNumberGenerator.GetBytes(32));
        var secondKey = app.Attestation(await secondOptions.Content.ReadFromJsonAsync<JsonElement>(), RandomNumberGenerator.GetBytes(32));
        var addFirst = VerifyAsync(first, firstKey);
        var addSecond = VerifyAsync(second, secondKey);
        await Task.WhenAll(addFirst, addSecond);
        using var firstResult = await addFirst;
        using var secondResult = await addSecond;
        Assert.Equal(new[] { HttpStatusCode.NoContent, HttpStatusCode.Conflict },
            new[] { firstResult.StatusCode, secondResult.StatusCode }.Order());
        var rejectedResult = firstResult.StatusCode == HttpStatusCode.Conflict ? firstResult : secondResult;
        var rejectedProblem = await rejectedResult.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("パスキーは20個まで登録できます。", rejectedProblem.GetProperty("detail").GetString());
        Assert.Equal(20L, app.Database.Scalar("SELECT COUNT(*) FROM AspNetUserPasskeys"));
        var (rejectedClient, options, key) = firstResult.StatusCode == HttpStatusCode.Conflict
            ? (first, firstOptions, firstKey) : (second, secondOptions, secondKey);
        var before = app.Database.Snapshot();
        var oldCookie = Assert.Single(options.Headers.GetValues("Set-Cookie")).Split(';')[0];
        using var retryRequest = new HttpRequestMessage(HttpMethod.Post, "/auth/passkeys/verify")
        {
            Content = JsonContent.Create(new { credential = key })
        };
        retryRequest.Headers.Add("Cookie", oldCookie);
        using var retry = await rejectedClient.SendAsync(retryRequest);
        Assert.Equal(HttpStatusCode.BadRequest, retry.StatusCode);
        using var capped = await rejectedClient.PostAsync("/auth/passkeys/options", null);
        Assert.Equal(HttpStatusCode.Conflict, capped.StatusCode);
        var cappedProblem = await capped.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("パスキーは20個まで登録できます。", cappedProblem.GetProperty("detail").GetString());
        Assert.False(capped.Headers.Contains("Set-Cookie"));
        Assert.Equal(before, app.Database.Snapshot());

        var keys = await rejectedClient.GetFromJsonAsync<JsonElement[]>("/auth/passkeys");
        Assert.NotNull(keys);
        Assert.Equal(20, keys.Length);
        var ordered = keys.Select(row => (row.GetProperty("createdAtUtc").GetDateTimeOffset(), row.GetProperty("id").GetString()!));
        Assert.Equal(ordered.OrderBy(row => row.Item1).ThenBy(row => row.Item2, StringComparer.Ordinal), ordered);
        var original = WebEncoders.Base64UrlEncode(app.CredentialId);
        using var renamed = await rejectedClient.PatchAsJsonAsync("/auth/passkeys/" + original, new { name = "上限時の改名" });
        Assert.Equal(HttpStatusCode.NoContent, renamed.StatusCode);
        using var removed = await RemoveAsync(rejectedClient, app.CredentialId);
        Assert.Equal(HttpStatusCode.NoContent, removed.StatusCode);
        Assert.Equal(19L, app.Database.Scalar("SELECT COUNT(*) FROM AspNetUserPasskeys"));
        Assert.Equal(0L, app.Database.Scalar("SELECT COUNT(*) FROM auth_sessions WHERE revoked_at_utc IS NULL"));
    }

    private static async Task SeedAdditionalKeysAsync(LoginTestApp app, int count)
    {
        await using var scope = app.Factory.Services.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<AuthUser>>();
        var user = Assert.IsType<AuthUser>(await users.FindByIdAsync(app.UserId));
        var original = Assert.Single(await users.GetPasskeysAsync(user));
        for (var index = 0; index < count; index++)
        {
            var additional = new UserPasskeyInfo(RandomNumberGenerator.GetBytes(32), original.PublicKey, original.CreatedAt,
                0, ["internal"], true, false, false, [], []) { Name = "追加テスト鍵" };
            Assert.True((await users.AddOrUpdatePasskeyAsync(user, additional)).Succeeded);
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(18)]
    public async Task PendingAdditionCannotRestoreSessionsRevokedByDeletion(int additionalKeys)
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var client = app.Client();
        await app.LoginAsync(client);
        await SeedAdditionalKeysAsync(app, additionalKeys);
        var options = await BeginAsync(client);
        var add = VerifyAsync(client, app.Attestation(options, RandomNumberGenerator.GetBytes(32)));
        var remove = RemoveAsync(client, app.CredentialId);
        await Task.WhenAll(add, remove);
        using var added = await add;
        using var removed = await remove;
        Assert.Equal(HttpStatusCode.NoContent, removed.StatusCode);
        // 削除が追加の認証受付より先に確定すれば401、受付後のセッション喪失は403。
        Assert.Contains(added.StatusCode, new[] { HttpStatusCode.NoContent, HttpStatusCode.Unauthorized, HttpStatusCode.Forbidden });
        var expected = (long)additionalKeys + (added.StatusCode == HttpStatusCode.NoContent ? 1 : 0);
        Assert.Equal(expected, app.Database.Scalar("SELECT COUNT(*) FROM AspNetUserPasskeys"));
        Assert.Equal(0L, app.Database.Scalar("SELECT COUNT(*) FROM auth_sessions WHERE revoked_at_utc IS NULL"));
        using var me = await client.GetAsync("/auth/me");
        Assert.Equal(HttpStatusCode.Unauthorized, me.StatusCode);
    }

    /// <summary>現在の本人用の追加オプションを取得する。</summary>
    private static async Task<JsonElement> BeginAsync(HttpClient client)
    {
        await LoginTestApp.CsrfAsync(client);
        using var response = await client.PostAsJsonAsync("/auth/passkeys/options", new { });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    /// <summary>標準の登録応答を本人のパスキー追加受付へ送る。</summary>
    private static Task<HttpResponseMessage> VerifyAsync(HttpClient client, object credential) =>
        client.PostAsJsonAsync("/auth/passkeys/verify", new { credential });

    /// <summary>ログイン可能な追加パスキーを本人へ登録する。</summary>
    private static async Task<byte[]> AddAsync(LoginTestApp app, HttpClient client)
    {
        var options = await BeginAsync(client);
        var id = RandomNumberGenerator.GetBytes(32);
        using var response = await VerifyAsync(client, app.Attestation(options, id));
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        return id;
    }

    /// <summary>本人のパスキー削除受付へ識別子を送る。</summary>
    private static Task<HttpResponseMessage> RemoveAsync(HttpClient client, byte[] id) =>
        client.DeleteAsync("/auth/passkeys/" + WebEncoders.Base64UrlEncode(id));

    /// <summary>標準Identityが更新する競合検出値を除き、アカウントの全プロパティを比較する。</summary>
    private static async Task<string> AccountSnapshotAsync(LoginTestApp app)
    {
        await using var scope = app.Factory.Services.CreateAsyncScope();
        var accounts = await scope.ServiceProvider.GetRequiredService<ApiDbContext>().Users.AsNoTracking().OrderBy(user => user.Id).ToListAsync();
        foreach (var account in accounts) account.ConcurrencyStamp = null;
        return JsonSerializer.Serialize(accounts);
    }

    /// <summary>標準の登録検証を維持し、検証中にサーバー時刻が期限へ到達する状況を作る。</summary>
    private sealed class DelayedAttestationHandler(IPasskeyHandler<AuthUser> inner, Action advance) : IPasskeyHandler<AuthUser>
    {
        public Task<PasskeyCreationOptionsResult> MakeCreationOptionsAsync(PasskeyUserEntity userEntity, HttpContext http) =>
            inner.MakeCreationOptionsAsync(userEntity, http);
        public Task<PasskeyRequestOptionsResult> MakeRequestOptionsAsync(AuthUser? user, HttpContext http) =>
            inner.MakeRequestOptionsAsync(user, http);
        public Task<PasskeyAssertionResult<AuthUser>> PerformAssertionAsync(PasskeyAssertionContext context) =>
            inner.PerformAssertionAsync(context);
        public async Task<PasskeyAttestationResult> PerformAttestationAsync(PasskeyAttestationContext context)
        {
            var result = await inner.PerformAttestationAsync(context);
            advance();
            return result;
        }
    }
}
