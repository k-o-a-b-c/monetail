using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Identity;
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
        var ledgerId = Guid.NewGuid().ToString("N");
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
                CreatedAtUtc = DateTime.UtcNow, Revision = Guid.NewGuid().ToString("N")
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

        await using (var scope = app.Services.CreateAsyncScope())
        {
            var context = scope.ServiceProvider.GetRequiredService<AuthDbContext>();
            Assert.True(await context.Database.EnsureCreatedAsync());
            Assert.DoesNotContain(context.Model.GetEntityTypes(), type => type.GetTableName() is "ledgers" or "tax_categories");
            var invite = await scope.ServiceProvider.GetRequiredService<AdminProvisioningService>().InitializeAdminAsync();
            Assert.NotNull(invite);
        }

        await app.StartAsync();
        using var client = app.GetTestClient();
        client.BaseAddress = new Uri(LoginTestApp.Origin);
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
    }

    private sealed class StandaloneAuthDbContext(DbContextOptions<StandaloneAuthDbContext> options) : AuthDbContext(options);
}
