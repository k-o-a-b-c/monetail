using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Monetail.Authentication;
using Monetail.Api.Persistence;
using Xunit;

namespace Monetail.Api.Tests;

public sealed class EnrollmentLinkTests
{
    [Theory]
    [InlineData("InvitationOnly", false)]
    [InlineData("Public", true)]
    public async Task ModeControlsPublicPageAndEntryButAlwaysAllowsInvitations(string mode, bool isPublic)
    {
        await using var app = await LoginTestApp.CreateAsync();
        await using var factory = app.NewFactory().WithWebHostBuilder(builder => builder.UseSetting("Registration:Mode", mode));
        using var client = app.Client(factory);
        using var login = await client.GetAsync("/auth/login");
        var loginHtml = await login.Content.ReadAsStringAsync();
        Assert.Contains("ログイン状態を確認中…", loginHtml);
        if (isPublic)
            Assert.Matches("<a[^>]*id=\"registration-link\"[^>]*\\bhidden\\b[^>]*>", loginHtml);
        else
            Assert.DoesNotContain("id=\"registration-link\"", loginHtml);
        using var register = await client.GetAsync("/auth/register");
        Assert.Equal(isPublic ? HttpStatusCode.OK : HttpStatusCode.Forbidden, register.StatusCode);
        using var invitation = await client.GetAsync("/auth/enroll");
        Assert.Equal(HttpStatusCode.OK, invitation.StatusCode);
        var html = await invitation.Content.ReadAsStringAsync();
        Assert.DoesNotContain("id=\"code\"", html);
        Assert.Contains("id=\"display-name\"", html);
        Assert.Contains("id=\"login\"", html);
        Assert.Equal("no-store", invitation.Headers.CacheControl!.ToString());
        using var recovery = await client.GetAsync("/auth/recover");
        Assert.Equal(HttpStatusCode.OK, recovery.StatusCode);
        var recoveryHtml = await recovery.Content.ReadAsStringAsync();
        Assert.Contains("パスキーの再登録", recoveryHtml);
        Assert.DoesNotContain("id=\"display-name\"", recoveryHtml);
        Assert.Equal("no-store", recovery.Headers.CacheControl!.ToString());
        await app.LoginAsync(client);
        var issued = await CreateAsync(client);
        using var enrollee = app.Client(factory);
        await LoginTestApp.CsrfAsync(enrollee);
        using var options = await enrollee.PostAsJsonAsync("/auth/enrollment/options", new
            { token = issued.GetProperty("enrollmentUrl").GetString()!.EnrollmentToken(), displayName = "name" });
        Assert.Equal(HttpStatusCode.OK, options.StatusCode);
        using var registered = await enrollee.PostAsJsonAsync("/auth/enrollment/verify", new
            { credential = PasskeyEnrollmentTests.Credential(await options.Content.ReadFromJsonAsync<JsonElement>()) });
        Assert.Equal(HttpStatusCode.NoContent, registered.StatusCode);
    }

    [Theory]
    [InlineData("https://another.example.test")]
    [InlineData("invalid")]
    public async Task WebInvitationsUseTheOriginFixedAtStartup(string changedOrigin)
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var admin = app.Client();
        await app.LoginWithCsrfAsync(admin);
        var configuration = app.Factory.Services.GetRequiredService<IConfiguration>();
        var original = configuration["Passkeys:Origin"];
        try
        {
            configuration["Passkeys:Origin"] = changedOrigin;
            var created = await CreateAsync(admin);
            var url = created.GetProperty("enrollmentUrl").GetString()!;
            Assert.Equal(LoginTestApp.Origin, new Uri(url).GetLeftPart(UriPartial.Authority));

            var account = created.GetProperty("authUserId").GetString();
            using var reissued = await admin.PostAsync($"/admin/accounts/{account}/enrollment-invitation", null);
            Assert.Equal(HttpStatusCode.OK, reissued.StatusCode);
            var data = await reissued.Content.ReadFromJsonAsync<JsonElement>();
            url = data.GetProperty("enrollmentUrl").GetString()!;
            Assert.Equal(LoginTestApp.Origin, new Uri(url).GetLeftPart(UriPartial.Authority));
        }
        finally
        {
            configuration["Passkeys:Origin"] = original;
        }
    }

    [Fact]
    public async Task AccountAndHouseholdInvitationTokensAreNotInterchangeable()
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var owner = app.Client();
        await app.LoginWithCsrfAsync(owner);
        var accountInvite = await CreateAsync(owner);
        var accountToken = accountInvite.GetProperty("enrollmentUrl").GetString()!.EnrollmentToken();
        using var ledger = await owner.PostBusinessAsync("/ledgers", new { requestId = Guid.NewGuid(), name = "招待の用途" });
        Assert.Equal(HttpStatusCode.Created, ledger.StatusCode);
        var id = (await ledger.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("ledgerId").GetGuid();
        using var householdInvite = await owner.PostBusinessAsync($"/ledgers/{id}/invitations", new { requestId = Guid.NewGuid() });
        Assert.Equal(HttpStatusCode.Created, householdInvite.StatusCode);
        var householdToken = (await householdInvite.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("url").GetString()!.EnrollmentToken();

        using var enrollee = app.Client();
        await LoginTestApp.CsrfAsync(enrollee);
        var before = app.Database.Snapshot();
        using var wrongPurpose = await enrollee.PostAsJsonAsync("/auth/enrollment/options", new { token = householdToken, displayName = "名前" });
        Assert.Equal(HttpStatusCode.BadRequest, wrongPurpose.StatusCode);
        foreach (var operation in new[] { "preview", "accept" })
        {
            using var invalid = await owner.PostBusinessAsync("/ledger-invitations/" + operation, new { token = accountToken });
            Assert.Equal(HttpStatusCode.NotFound, invalid.StatusCode);
            var problem = await invalid.Content.ReadFromJsonAsync<JsonElement>();
            Assert.EndsWith("#invitation_invalid", problem.GetProperty("type").GetString());
            Assert.DoesNotContain(accountToken, problem.GetRawText());
        }
        Assert.Equal(before, app.Database.Snapshot());
        using var valid = await enrollee.PostAsJsonAsync("/auth/enrollment/options", new { token = accountToken, displayName = "名前" });
        Assert.Equal(HttpStatusCode.OK, valid.StatusCode);
    }

    [Fact]
    public async Task OpeningLinkDoesNotConsumeItAndOldCodeDtoOrEndpointIsNotAccepted()
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var admin = app.Client();
        await app.LoginAsync(admin);
        var target = await CreateAsync(admin);
        var token = target.GetProperty("enrollmentUrl").GetString()!.EnrollmentToken();
        Assert.StartsWith(LoginTestApp.Origin + "/auth/enroll#token=", target.GetProperty("enrollmentUrl").GetString());
        var before = app.Database.Snapshot(app.Database.Tables());
        using var client = app.Client();
        using var page = await client.GetAsync(target.GetProperty("enrollmentUrl").GetString());
        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        Assert.Equal(before, app.Database.Snapshot(app.Database.Tables()));
        await LoginTestApp.CsrfAsync(client);
        using var old = await client.PostAsJsonAsync("/auth/enrollment/options", new { code = token, displayName = "name" });
        Assert.Equal(HttpStatusCode.BadRequest, old.StatusCode);
        using var legacy = await admin.PostAsJsonAsync($"/admin/accounts/{target.GetProperty("authUserId").GetString()}/enrollment-code", new { });
        Assert.Equal(HttpStatusCode.NotFound, legacy.StatusCode);
        Assert.Equal(before, app.Database.Snapshot(app.Database.Tables()));
    }

    [Fact]
    public async Task CancellationIsIdempotentAndInvalidatesAlreadyIssuedChallenge()
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var admin = app.Client();
        await app.LoginAsync(admin);
        var target = await CreateAsync(admin);
        var id = target.GetProperty("authUserId").GetString()!.ToUpperInvariant();
        using var client = app.Client();
        await LoginTestApp.CsrfAsync(client);
        using var begun = await client.PostAsJsonAsync("/auth/enrollment/options", new { token = target.GetProperty("enrollmentUrl").GetString()!.EnrollmentToken(), displayName = "name" });
        var options = await begun.Content.ReadFromJsonAsync<JsonElement>();
        await LoginTestApp.CsrfAsync(admin);
        using var cancelled = await admin.DeleteAsync($"/admin/accounts/{id}/enrollment-invitation");
        Assert.Equal(HttpStatusCode.NoContent, cancelled.StatusCode);
        var before = app.Database.Snapshot(app.Database.Tables());
        using var again = await admin.DeleteAsync($"/admin/accounts/{id}/enrollment-invitation");
        Assert.Equal(HttpStatusCode.NoContent, again.StatusCode);
        Assert.Equal(before, app.Database.Snapshot(app.Database.Tables()));
        using var completed = await client.PostAsJsonAsync("/auth/enrollment/verify", new { credential = PasskeyEnrollmentTests.Credential(options) });
        Assert.Equal(HttpStatusCode.BadRequest, completed.StatusCode);
        Assert.Equal(0L, app.Database.Scalar($"SELECT is_enabled FROM AspNetUsers WHERE Id='{id}'"));
        var beforeMissing = app.Database.Snapshot(app.Database.Tables());
        using var missing = await admin.DeleteAsync("/admin/accounts/00000000-0000-0000-0000-000000000000/enrollment-invitation");
        Assert.Equal(HttpStatusCode.NoContent, missing.StatusCode);
        Assert.Empty(await missing.Content.ReadAsByteArrayAsync());
        Assert.Equal(beforeMissing, app.Database.Snapshot(app.Database.Tables()));
    }

    [Theory]
    [InlineData(EnrollmentCode.InvitationPurpose, true)]
    [InlineData(EnrollmentCode.InitialAdminPurpose, true)]
    [InlineData(EnrollmentCode.RecoveryPurpose, false)]
    [InlineData("unknown-purpose", false)]
    public async Task CancellationOnlyChangesNormalAndInitialAdminInvitations(string purpose, bool cancelled)
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var admin = app.Client();
        await app.LoginAsync(admin);
        var target = await app.AddAccountAsync();
        IssuedEnrollmentInvitation issued;
        await using (var scope = app.Factory.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<AuthenticationRevocationService>().RevokeAccountAsync(target.UserId);
            issued = await scope.ServiceProvider.GetRequiredService<AdminProvisioningService>().IssueRecoveryLinkAsync(target.UserId);
            var database = scope.ServiceProvider.GetRequiredService<ApiDbContext>();
            var link = await database.EnrollmentCodes.SingleAsync(row => row.AuthUserId == target.UserId);
            link.Purpose = purpose;
            await database.SaveChangesAsync();
        }
        var before = app.Database.Snapshot(app.Database.Tables());
        await LoginTestApp.CsrfAsync(admin);
        using var response = await admin.DeleteAsync($"/admin/accounts/{target.UserId}/enrollment-invitation");
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal(cancelled ? 1L : 0L, app.Database.Scalar($"SELECT COUNT(*) FROM auth_enrollment_codes WHERE auth_user_id='{target.UserId}' AND revoked_at_utc IS NOT NULL"));
        if (!cancelled) Assert.Equal(before, app.Database.Snapshot(app.Database.Tables()));
        if (purpose == EnrollmentCode.RecoveryPurpose)
        {
            using var client = app.Client();
            await LoginTestApp.CsrfAsync(client);
            using var options = await client.PostAsJsonAsync("/auth/enrollment/options", new { token = issued.Token(), displayName = "復旧" });
            Assert.Equal(HttpStatusCode.OK, options.StatusCode);
            using var verified = await client.PostAsJsonAsync("/auth/enrollment/verify", new
                { credential = PasskeyEnrollmentTests.Credential(await options.Content.ReadFromJsonAsync<JsonElement>()) });
            Assert.Equal(HttpStatusCode.NoContent, verified.StatusCode);
        }
    }

    [Theory]
    [InlineData("session")]
    [InlineData("role")]
    public async Task CancellationRollsBackWhenAdministratorChangesDuringWrite(string change)
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var admin = app.Client();
        await app.LoginAsync(admin);
        var target = await CreateAsync(admin);
        var mutation = change == "session" ? "UPDATE auth_sessions SET revoked_at_utc=created_at_utc" : "DELETE FROM AspNetUserRoles";
        app.Database.Execute($"CREATE TRIGGER change_admin AFTER UPDATE OF revoked_at_utc ON auth_enrollment_codes BEGIN {mutation}; END");
        var before = app.Database.Snapshot(app.Database.Tables());
        await LoginTestApp.CsrfAsync(admin);
        using var cancelled = await admin.DeleteAsync($"/admin/accounts/{target.GetProperty("authUserId").GetString()}/enrollment-invitation");
        Assert.Equal(HttpStatusCode.Forbidden, cancelled.StatusCode);
        Assert.Equal(before, app.Database.Snapshot(app.Database.Tables()));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CancellationRequiresCsrfAndRecentAdministrator(bool stale)
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var admin = app.Client();
        await app.LoginAsync(admin);
        var target = await CreateAsync(admin);
        await LoginTestApp.CsrfAsync(admin);
        if (stale) app.Time.Advance(TimeSpan.FromMinutes(5));
        else admin.DefaultRequestHeaders.Remove("X-CSRF-TOKEN");
        var before = app.Database.Snapshot(app.Database.Tables());
        using var cancelled = await admin.DeleteAsync($"/admin/accounts/{target.GetProperty("authUserId").GetString()}/enrollment-invitation");
        Assert.Equal(stale ? HttpStatusCode.Forbidden : HttpStatusCode.BadRequest, cancelled.StatusCode);
        Assert.Equal(before, app.Database.Snapshot(app.Database.Tables()));
    }

    [Fact]
    public async Task GeneralInvitationExpiresAtSevenDaysIncludingAfterRestart()
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var admin = app.Client();
        await app.LoginAsync(admin);
        var target = await CreateAsync(admin);
        Assert.Equal(app.Time.GetUtcNow().AddDays(7), target.GetProperty("expiresAtUtc").GetDateTimeOffset());
        app.Time.Advance(TimeSpan.FromDays(7));
        await using var factory = app.NewFactory();
        using var client = app.Client(factory);
        await LoginTestApp.CsrfAsync(client);
        using var expired = await client.PostAsJsonAsync("/auth/enrollment/options", new { token = target.GetProperty("enrollmentUrl").GetString()!.EnrollmentToken(), displayName = "name" });
        Assert.Equal(HttpStatusCode.BadRequest, expired.StatusCode);
    }

    [Fact]
    public async Task ReinitializationPreservesPendingConsumedAndRevokedLinksAccountsAndKeys()
    {
        await using var app = await LoginTestApp.CreateAsync();
        app.Database.Execute($"INSERT INTO auth_enrollment_codes(code_hash,auth_user_id,purpose,created_at_utc,expires_at_utc,consumed_at_utc) VALUES(X'01','{app.UserId}','passkey-invitation','2026-01-01','2027-01-01','2026-02-01'); INSERT INTO auth_enrollment_codes(code_hash,auth_user_id,purpose,created_at_utc,expires_at_utc,revoked_at_utc) VALUES(X'02','{app.UserId}','passkey-recovery','2026-01-01','2027-01-01','2026-03-01')");
        var before = app.Database.Snapshot(app.Database.Tables());
        await app.Database.InitializeAsync();
        Assert.Equal(before,app.Database.Snapshot(app.Database.Tables()));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CliRecoveryPreservesDisplayNameAndRefusesMissingName(bool missingName)
    {
        await using var app = await LoginTestApp.CreateAsync();
        // 過去の招待消費記録では、欠落した保存表示名を補完しない。
        if (missingName) app.Database.Execute("UPDATE AspNetUsers SET display_name=NULL; UPDATE auth_enrollment_codes SET consumed_at_utc=created_at_utc");
        IssuedEnrollmentInvitation issued;
        await using (var scope = app.Factory.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<AuthenticationRevocationService>().RevokeAccountAsync(app.UserId, emergencyRecovery: true);
            var provisioning = scope.ServiceProvider.GetRequiredService<AdminProvisioningService>();
            if (missingName)
            {
                var before = app.Database.Snapshot(app.Database.Tables());
                await Assert.ThrowsAsync<InvalidOperationException>(() => provisioning.IssueRecoveryLinkAsync(app.UserId));
                Assert.Equal(before, app.Database.Snapshot(app.Database.Tables()));
                return;
            }
            issued = await provisioning.IssueRecoveryLinkAsync(app.UserId);
        }
        using var client = app.Client();
        await LoginTestApp.CsrfAsync(client);
        using var options = await client.PostAsJsonAsync("/auth/enrollment/options", new { token = issued.Token(), displayName = "書き換え要求" });
        Assert.Equal(HttpStatusCode.OK, options.StatusCode);
        using var verified = await client.PostAsJsonAsync("/auth/enrollment/verify", new
            { credential = PasskeyEnrollmentTests.Credential(await options.Content.ReadFromJsonAsync<JsonElement>()) });
        Assert.Equal(HttpStatusCode.NoContent, verified.StatusCode);
        Assert.Equal("同じ名前", app.Database.Scalar("SELECT display_name FROM AspNetUsers"));
        Assert.Equal(app.UserId, app.Database.Scalar("SELECT Id FROM AspNetUsers"));
        Assert.Equal(1L, app.Database.Scalar("SELECT COUNT(*) FROM AspNetUserRoles"));
        Assert.Equal(0L, app.Database.Scalar("SELECT COUNT(*) FROM auth_sessions"));
    }

    private static async Task<JsonElement> CreateAsync(HttpClient admin)
    {
        await LoginTestApp.CsrfAsync(admin);
        using var response = await AdminAccountCreationTests.CreateAsync(admin, Guid.NewGuid());
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }
}
