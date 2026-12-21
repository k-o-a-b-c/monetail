using System.Data.Common;
using System.Net.Http.Json;
using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Monetail.Authentication;
using Monetail.Api.Persistence;
using Xunit;

namespace Monetail.Api.Tests;

/// <summary>独立したアカウント一覧と、認証・権限・参照時の保存保持を検証する。</summary>
public class AdminAccountTests
{
    [Fact]
    public async Task ListIncludesOnlyAccountsAndPublicStateWithoutChangingStoredData()
    {
        await using var app = await LoginTestApp.CreateAsync();
        string pendingId;
        await using (var scope = app.Factory.Services.CreateAsyncScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<AuthUser>>();
            var pending = new AuthUser { UserName = Guid.NewGuid().ToString("N"), IsEnabled = false };
            Assert.True((await users.CreateAsync(pending)).Succeeded);
            pendingId = pending.Id;
            var context = scope.ServiceProvider.GetRequiredService<ApiDbContext>();
            await context.SaveChangesAsync();
        }
        var stopped = await app.AddAccountAsync();
        app.Database.Execute($"UPDATE AspNetUsers SET is_enabled=0 WHERE Id='{stopped.UserId}'");
        using var client = app.Client();
        await app.LoginAsync(client);
        app.Time.Advance(TimeSpan.FromMinutes(6));
        client.DefaultRequestHeaders.Remove("X-CSRF-TOKEN");
        client.DefaultRequestHeaders.Remove("Origin");
        var before = app.Database.Snapshot(app.Database.Tables());
        using var response = await client.GetAsync("/admin/accounts");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.False(response.Headers.Contains("Set-Cookie"));
        Assert.Equal("no-store", response.Headers.CacheControl!.ToString());
        var list = await response.Content.ReadFromJsonAsync<JsonElement>();
        var rows = list.EnumerateArray().ToArray();
        Assert.Equal(new[] { app.UserId, pendingId, stopped.UserId }.Select(id => id.ToLowerInvariant()).Order(), rows.Select(row => row.GetProperty("authUserId").GetString()));
        AssertAccount(rows.Single(row => row.GetProperty("authUserId").GetString() == app.UserId.ToLowerInvariant()), app.UserId, true);
        AssertAccount(rows.Single(row => row.GetProperty("authUserId").GetString() == pendingId.ToLowerInvariant()), pendingId, false);
        AssertAccount(rows.Single(row => row.GetProperty("authUserId").GetString() == stopped.UserId.ToLowerInvariant()), stopped.UserId, false);
        Assert.Null(rows.Single(row => row.GetProperty("authUserId").GetString() == pendingId.ToLowerInvariant()).GetProperty("displayName").GetString());
        foreach (var row in rows)
            Assert.Equal(new[] { "adminNote", "authUserId", "displayName", "invitationExpiresAtUtc", "isEnabled", "isGlobalAdmin", "registrationStatus" }, row.EnumerateObject().Select(property => property.Name).Order().ToArray());
        Assert.Equal(before, app.Database.Snapshot(app.Database.Tables()));
    }

    [Fact]
    public async Task AnonymousAndOrdinaryAccountsCannotReadAccountList()
    {
        await using var app = await LoginTestApp.CreateAsync();
        var other = await app.AddAccountAsync();
        using var anonymous = app.Client();
        using var denied = await anonymous.GetAsync("/admin/accounts");
        Assert.Equal(HttpStatusCode.Unauthorized, denied.StatusCode);
        Assert.Empty(denied.Headers.WwwAuthenticate);
        Assert.Null(denied.Headers.Location);
        Assert.Equal("no-store", denied.Headers.CacheControl!.ToString());
        Assert.Empty(await denied.Content.ReadAsStringAsync());
        using var ordinary = app.Client();
        var options = await app.BeginAsync(ordinary);
        using var login = await app.VerifyAsync(ordinary, app.AssertionFor(options, other.UserId, other.CredentialId));
        Assert.Equal(HttpStatusCode.NoContent, login.StatusCode);
        var before = app.Database.Snapshot(app.Database.Tables());
        using var forbidden = await ordinary.GetAsync("/admin/accounts?role=Admin&userCode=1");
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
        Assert.Null(forbidden.Headers.Location);
        Assert.Empty(await forbidden.Content.ReadAsStringAsync());
        Assert.Equal(before, app.Database.Snapshot(app.Database.Tables()));
    }

    [Theory]
    [InlineData("POST", "", true)]
    [InlineData("PATCH", "/{id}/admin-note", true)]
    [InlineData("POST", "/{id}/enrollment-invitation", false)]
    [InlineData("DELETE", "/{id}/enrollment-invitation", false)]
    public async Task WritesCheckAdministratorAndFreshVerificationBeforeCsrfAndContentType(string method, string suffix, bool requiresJson)
    {
        await using var app = await LoginTestApp.CreateAsync();
        var other = await app.AddAccountAsync();
        var path = "/admin/accounts" + suffix.Replace("{id}", other.UserId, StringComparison.Ordinal);
        async Task<HttpResponseMessage> SendAsync(HttpClient target)
        {
            using var request = new HttpRequestMessage(new HttpMethod(method), path)
            {
                Content = requiresJson ? new StringContent("{}") : null
            };
            return await target.SendAsync(request);
        }

        using var anonymous = app.Client();
        using var noLogin = await SendAsync(anonymous);
        Assert.Equal(HttpStatusCode.Unauthorized, noLogin.StatusCode);

        using var ordinary = app.Client();
        var options = await app.BeginAsync(ordinary);
        using var login = await app.VerifyAsync(ordinary, app.AssertionFor(options, other.UserId, other.CredentialId));
        Assert.Equal(HttpStatusCode.NoContent, login.StatusCode);
        ordinary.DefaultRequestHeaders.Remove("X-CSRF-TOKEN");
        using var noRole = await SendAsync(ordinary);
        Assert.Equal(HttpStatusCode.Forbidden, noRole.StatusCode);

        using var admin = app.Client();
        await app.LoginAsync(admin);
        var before = app.Database.Snapshot(app.Database.Tables());
        admin.DefaultRequestHeaders.Remove("X-CSRF-TOKEN");
        using var noCsrf = await SendAsync(admin);
        Assert.Equal(HttpStatusCode.BadRequest, noCsrf.StatusCode);
        if (requiresJson)
        {
            await LoginTestApp.CsrfAsync(admin);
            using var badContentType = await SendAsync(admin);
            Assert.Equal(HttpStatusCode.UnsupportedMediaType, badContentType.StatusCode);
        }

        app.Time.Advance(TimeSpan.FromMinutes(5));
        admin.DefaultRequestHeaders.Remove("X-CSRF-TOKEN");
        using var stale = await SendAsync(admin);
        Assert.Equal(HttpStatusCode.Forbidden, stale.StatusCode);
        Assert.Equal(before, app.Database.Snapshot(app.Database.Tables()));
    }

    [Fact]
    public async Task RoleRemovalAndRestorationApplyImmediatelyToTheSameLoginCookie()
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var client = app.Client();
        await app.LoginAsync(client);
        using var allowed = await client.GetAsync("/admin/accounts");
        Assert.Equal(HttpStatusCode.OK, allowed.StatusCode);
        await using (var scope = app.Factory.Services.CreateAsyncScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<AuthUser>>();
            var user = (await users.FindByIdAsync(app.UserId))!;
            Assert.True((await users.RemoveFromRoleAsync(user, "Admin")).Succeeded);
        }
        var before = app.Database.Snapshot(app.Database.Tables());
        using var denied = await client.GetAsync("/admin/accounts");
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        Assert.False(denied.Headers.Contains("Set-Cookie"));
        Assert.Equal(before, app.Database.Snapshot(app.Database.Tables()));
        await using (var scope = app.Factory.Services.CreateAsyncScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<AuthUser>>();
            var user = (await users.FindByIdAsync(app.UserId))!;
            Assert.True((await users.AddToRoleAsync(user, "Admin")).Succeeded);
        }
        using var restored = await client.GetAsync("/admin/accounts");
        Assert.Equal(HttpStatusCode.OK, restored.StatusCode);
        Assert.False(restored.Headers.Contains("Set-Cookie"));
    }

    [Theory]
    [InlineData("disabled", HttpStatusCode.Unauthorized)]
    [InlineData("revoked", HttpStatusCode.Unauthorized)]
    [InlineData("expired", HttpStatusCode.Unauthorized)]
    [InlineData("store", HttpStatusCode.InternalServerError)]
    public async Task LiveSessionFailuresRefuseTheListWithoutWritingData(string change, HttpStatusCode expected)
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var client = app.Client();
        await app.LoginAsync(client);
        switch (change)
        {
            case "disabled": app.Database.Execute("UPDATE AspNetUsers SET is_enabled=0"); break;
            case "revoked": app.Database.Execute("UPDATE auth_sessions SET revoked_at_utc=created_at_utc"); break;
            case "expired": app.Database.Execute("UPDATE auth_sessions SET expires_at_utc=created_at_utc"); break;
            case "store": app.Database.Execute("ALTER TABLE auth_sessions RENAME TO unavailable_sessions"); break;
        }
        var before = app.Database.Snapshot(app.Database.Tables());
        using var result = await client.GetAsync("/admin/accounts");
        Assert.Equal(expected, result.StatusCode);
        Assert.Equal("no-store", result.Headers.CacheControl!.ToString());
        Assert.Null(result.Headers.Location);
        Assert.Empty(await result.Content.ReadAsStringAsync());
        Assert.Equal(before, app.Database.Snapshot(app.Database.Tables()));
    }

    [Theory]
    [InlineData("http://monetail.example.test/admin/accounts")]
    [InlineData("https://other.example.test/admin/accounts")]
    [InlineData("https://monetail.example.test:444/admin/accounts")]
    public async Task AdminRoutesRequireTheConfiguredHttpsHostAndPort(string address)
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var client = app.Client();
        await app.LoginAsync(client);
        var before = app.Database.Snapshot(app.Database.Tables());
        using var result = await client.GetAsync(address);
        Assert.Equal(HttpStatusCode.BadRequest, result.StatusCode);
        Assert.Equal("no-store", result.Headers.CacheControl!.ToString());
        Assert.Empty(await result.Content.ReadAsStringAsync());
        Assert.Equal(before, app.Database.Snapshot(app.Database.Tables()));
    }

    [Fact]
    public async Task ListQueryFailureReturnsSanitizedInternalServerErrorAndDoesNotChangeAnything()
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var owner = app.Client();
        await app.LoginAsync(owner);
        await using var failed = app.NewFactory().WithWebHostBuilder(builder => builder.ConfigureServices(services =>
            services.ConfigureDbContext<ApiDbContext>(options => options.AddInterceptors(new FailedListQuery()))));
        using var client = app.Client(failed);
        client.DefaultRequestHeaders.Add("Cookie", app.SessionCookie.Split(';')[0]);
        var before = app.Database.Snapshot(app.Database.Tables());
        using var result = await client.GetAsync("/admin/accounts");
        Assert.Equal(HttpStatusCode.InternalServerError, result.StatusCode);
        Assert.Equal("application/problem+json", result.Content.Headers.ContentType?.MediaType);
        var body = await result.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("about:blank", body.GetProperty("type").GetString());
        Assert.Equal(500, body.GetProperty("status").GetInt32());
        Assert.False(string.IsNullOrWhiteSpace(body.GetProperty("detail").GetString()));
        Assert.DoesNotContain("synthetic-sensitive-db-detail", body.GetRawText());
        Assert.False(body.TryGetProperty("message", out _));
        Assert.False(result.Headers.Contains("Set-Cookie"));
        Assert.Equal(before, app.Database.Snapshot(app.Database.Tables()));
    }

    [Fact]
    public async Task UnlinkedAccountsAreListedWithoutMatchingPeopleByName()
    {
        await using var app = await LoginTestApp.CreateAsync();
        var other = await app.AddAccountAsync();
        using var client = app.Client();
        await app.LoginAsync(client);
        var before = app.Database.Snapshot(app.Database.Tables());
        var rows = (await client.GetFromJsonAsync<JsonElement>("/admin/accounts")).EnumerateArray().ToArray();
        Assert.Equal(2, rows.Length);
        AssertAccount(rows.Single(row => row.GetProperty("authUserId").GetString() == other.UserId.ToLowerInvariant()), other.UserId, true);
        Assert.All(rows, row => Assert.False(row.TryGetProperty("userCode", out _)));
        Assert.Equal(before, app.Database.Snapshot(app.Database.Tables()));
    }

    /// <summary>アカウントの公開項目と保存済み利用可否が一致することを確認する。</summary>
    private static void AssertAccount(JsonElement account, string id, bool enabled)
    {
        Assert.Equal(new[] { "adminNote", "authUserId", "displayName", "invitationExpiresAtUtc", "isEnabled", "isGlobalAdmin", "registrationStatus" }, account.EnumerateObject().Select(property => property.Name).Order().ToArray());
        Assert.Equal(id.ToLowerInvariant(), account.GetProperty("authUserId").GetString());
        Assert.Equal(enabled, account.GetProperty("isEnabled").GetBoolean());
    }

    /// <summary>セッション検証を成功させた後で、アカウント一覧のSQLだけを失敗させる。</summary>
    private sealed class FailedListQuery : DbCommandInterceptor
    {
        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("ORDER BY", StringComparison.Ordinal) &&
                command.CommandText.Contains("AspNetUsers", StringComparison.Ordinal))
                throw new SqliteException("synthetic-sensitive-db-detail", 1);
            return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
        }
    }
}
