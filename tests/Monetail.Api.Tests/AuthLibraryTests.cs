using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing.Handlers;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Monetail.Api.Features.Monetail.Ledgers;
using Monetail.Api.Persistence;
using Monetail.Authentication;
using OpenIddict.EntityFrameworkCore;
using Xunit;

namespace Monetail.Api.Tests;

public sealed class AuthLibraryTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AuthStoresAndBusinessUseTheSameScopedContextAndTransaction(bool httpHost)
    {
        await using var app = httpHost ? await LoginTestApp.CreateAsync() : null;
        using var database = httpHost ? null : new AuthDatabaseFixture(createFile: false);
        if (database is not null) await database.InitializeAsync();
        await using var fixtureServices = database?.CreateServices();
        var services = app?.Factory.Services ?? fixtureServices!;
        var user = new AuthUser { UserName = Guid.NewGuid().ToString("N") };
        var ledgerId = Guid.NewGuid();
        ApiDbContext context;
        await using (var scope = services.CreateAsyncScope())
        {
            var provider = scope.ServiceProvider;
            context = provider.GetRequiredService<ApiDbContext>();
            Assert.Same(context, provider.GetRequiredService<AuthDbContext>());
            var openIddict = provider.GetRequiredService<IOpenIddictEntityFrameworkCoreContext>();
            Assert.Same(context, await openIddict.GetDbContextAsync(CancellationToken.None));

            await using var transaction = await context.Database.BeginTransactionAsync();
            var users = provider.GetRequiredService<UserManager<AuthUser>>();
            Assert.True((await users.CreateAsync(user)).Succeeded);
            context.Add(new Ledger
            {
                Id = ledgerId, Name = "ロールバック対象", CreatedByAuthUserId = user.Id,
                CreatedAtUtc = DateTime.UtcNow, Revision = Guid.NewGuid()
            });
            Assert.Equal(1, await context.SaveChangesAsync());
            await transaction.RollbackAsync();
        }

        await using var nextScope = services.CreateAsyncScope();
        var next = nextScope.ServiceProvider.GetRequiredService<ApiDbContext>();
        Assert.NotSame(context, next);
        Assert.Same(next, nextScope.ServiceProvider.GetRequiredService<AuthDbContext>());
        Assert.Null(await next.Users.FindAsync(user.Id));
        Assert.Null(await next.Set<Ledger>().FindAsync(ledgerId));
    }

    [Fact]
    public async Task AuthenticationRunsInAHostWithItsOwnIdentityAndNoBusinessModel()
    {
        Assert.DoesNotContain(typeof(AuthDbContext).Assembly.GetReferencedAssemblies(), reference =>
            reference.Name is "Monetail.Api" or "Monetail.Calculations");
        using var database = new AuthDatabaseFixture(createFile: false);
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Production" });
        builder.WebHost.UseApiTestSettings(database).UseTestServer();
        builder.Services.AddDbContext<AuthDbContext, StandaloneAuthDbContext>(options => options.UseSqlite(database.ConnectionString));
        builder.Services.AddAuthenticationStores();
        const string applicationName = "別のアプリ <設定>";
        var application = new AuthApplication(applicationName, "Standalone", "Standalone.Auth",
            "standalone:session", "standalone-api");
        builder.Services.AddAuthenticationWeb(PasskeySettings.Read(builder.Configuration),
            RegistrationSettings.Read(builder.Configuration), DesktopOAuthSettings.Read(builder.Configuration), application);
        await using var app = builder.Build();
        app.MapAuthenticationWeb();

        IssuedEnrollmentInvitation invite;
        await using (var scope = app.Services.CreateAsyncScope())
        {
            var context = scope.ServiceProvider.GetRequiredService<AuthDbContext>();
            Assert.True(await context.Database.EnsureCreatedAsync());
            Assert.DoesNotContain(context.Model.GetEntityTypes(), type => type.GetTableName() is "ledgers" or "tax_categories");
            var provisioning = scope.ServiceProvider.GetRequiredService<AdminProvisioningService>();
            invite = Assert.IsType<IssuedEnrollmentInvitation>(await provisioning.InitializeAdminAsync());
        }

        await app.StartAsync();
        using var client = new HttpClient(new CookieContainerHandler { InnerHandler = app.GetTestServer().CreateHandler() })
        {
            BaseAddress = new Uri(LoginTestApp.Origin)
        };
        client.DefaultRequestHeaders.Add("Origin", LoginTestApp.Origin);
        using var login = await client.GetAsync("/auth/login");
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        var html = await login.Content.ReadAsStringAsync();
        Assert.Contains(applicationName, WebUtility.HtmlDecode(html));
        Assert.DoesNotContain("<設定>", html);
        using var csrf = await client.GetAsync("/auth/csrf");
        Assert.Equal(HttpStatusCode.OK, csrf.StatusCode);
        Assert.Contains(csrf.Headers.GetValues("Set-Cookie"), cookie => cookie.StartsWith("__Host-Standalone.Csrf=", StringComparison.Ordinal));
        var passkeyClient = await client.GetStringAsync("/auth/passkey-client.js");
        Assert.DoesNotContain("/ledger-invitation", passkeyClient);
        using var discovery = await client.GetAsync("/.well-known/openid-configuration");
        Assert.Equal(HttpStatusCode.OK, discovery.StatusCode);
        Assert.Contains("standalone-api", await discovery.Content.ReadAsStringAsync());

        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var credentialId = RandomNumberGenerator.GetBytes(32);
        const string displayName = "独立ホスト利用者";
        await LoginTestApp.CsrfAsync(client);
        using var enrollment = await client.PostAsJsonAsync("/auth/enrollment/options",
            new { token = invite.Token(), displayName });
        Assert.Equal(HttpStatusCode.OK, enrollment.StatusCode);
        var enrollmentOptions = await enrollment.Content.ReadFromJsonAsync<JsonElement>();
        var attestation = PasskeyEnrollmentTests.Credential(enrollmentOptions, id: credentialId,
            publicParameters: key.ExportParameters(false));
        using var registered = await client.PostAsJsonAsync("/auth/enrollment/verify", new { credential = attestation });
        Assert.Equal(HttpStatusCode.NoContent, registered.StatusCode);
        using var beforeLogin = await client.GetAsync("/auth/me");
        Assert.Equal(HttpStatusCode.Unauthorized, beforeLogin.StatusCode);

        await LoginTestApp.CsrfAsync(client);
        using var loginOptions = await client.PostAsJsonAsync("/auth/login/options", new { timeZone = "Asia/Tokyo" });
        Assert.Equal(HttpStatusCode.OK, loginOptions.StatusCode);
        var assertion = LoginTestApp.SignAssertion(key, await loginOptions.Content.ReadFromJsonAsync<JsonElement>(),
            invite.AuthUserId, credentialId, count: 1);
        using var signedIn = await client.PostAsJsonAsync("/auth/login/verify", new { credential = assertion });
        Assert.Equal(HttpStatusCode.NoContent, signedIn.StatusCode);
        var sessionCookie = Assert.Single(signedIn.Headers.GetValues("Set-Cookie"),
            cookie => cookie.StartsWith("__Host-Standalone.Session=", StringComparison.Ordinal)).Split(';')[0];
        using var me = await client.GetAsync("/auth/me");
        Assert.Equal(HttpStatusCode.OK, me.StatusCode);
        var account = await me.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(invite.AuthUserId.ToLowerInvariant(), account.GetProperty("authUserId").GetString());
        Assert.Equal(displayName, account.GetProperty("displayName").GetString());
        Assert.True(account.GetProperty("isGlobalAdmin").GetBoolean());

        await LoginTestApp.CsrfAsync(client);
        using var logout = await client.PostAsync("/auth/logout", null);
        Assert.Equal(HttpStatusCode.NoContent, logout.StatusCode);
        using var afterLogout = await client.GetAsync("/auth/me");
        Assert.Equal(HttpStatusCode.Unauthorized, afterLogout.StatusCode);
        using var replayClient = app.GetTestClient();
        replayClient.BaseAddress = new Uri(LoginTestApp.Origin);
        replayClient.DefaultRequestHeaders.Add("Cookie", sessionCookie);
        using var replay = await replayClient.GetAsync("/auth/me");
        Assert.Equal(HttpStatusCode.Unauthorized, replay.StatusCode);
        Assert.Equal("Bearer", Assert.Single(replay.Headers.WwwAuthenticate).ToString());
        using var passkeys = await replayClient.GetAsync("/auth/passkeys");
        Assert.Equal(HttpStatusCode.Forbidden, passkeys.StatusCode);
        Assert.Empty(passkeys.Headers.WwwAuthenticate);
    }

    private sealed class StandaloneAuthDbContext(DbContextOptions<StandaloneAuthDbContext> options) : AuthDbContext(options);
}
