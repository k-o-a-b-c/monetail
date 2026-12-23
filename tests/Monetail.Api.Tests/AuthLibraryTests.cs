using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.AspNetCore.Mvc.Testing.Handlers;
using Microsoft.AspNetCore.TestHost;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Monetail.Api.Features.Monetail.Ledgers;
using Monetail.Api.Persistence;
using Monetail.Authentication;
using Monetail.Windows.Authentication;
using OpenIddict.Abstractions;
using OpenIddict.EntityFrameworkCore;
using Xunit;
using static OpenIddict.Abstractions.OpenIddictConstants;

namespace Monetail.Api.Tests;

public sealed class AuthLibraryTests
{
    [Fact]
    public async Task SharedPasskeyScriptKeepsEachHostsFixedReturnPath()
    {
        using var database = new AuthDatabaseFixture(createFile: false);
        const string customPath = "/return&continue";
        await using var first = CreateHost(null);
        await first.StartAsync(TestContext.Current.CancellationToken);
        using var firstClient = first.GetTestClient();
        var firstBody = await ReadScript(firstClient);
        Assert.Contains("const additionalReturnPath = null;", firstBody);

        await using var second = CreateHost(customPath);
        await second.StartAsync(TestContext.Current.CancellationToken);
        using var secondClient = second.GetTestClient();
        var secondBody = await ReadScript(secondClient);
        Assert.Contains($"const additionalReturnPath = {JsonSerializer.Serialize(customPath)};", secondBody);
        Assert.DoesNotContain(customPath, secondBody);
        Assert.Equal(firstBody, await ReadScript(firstClient));

        WebApplication CreateHost(string? returnPath)
        {
            var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Production" });
            builder.WebHost.UseApiTestSettings(database).UseTestServer();
            builder.Services.AddDbContext<AuthDbContext, StandaloneAuthDbContext>(options => options.UseSqlite(database.ConnectionString));
            builder.Services.AddAuthenticationStores();
            builder.Services.AddAuthenticationWeb(builder.Configuration,
                new AuthApplication("独立ホスト", "Standalone", "Standalone.Auth", "standalone:session", AdditionalReturnPath: returnPath),
                enableDesktopOAuth: false);
            var app = builder.Build();
            app.MapAuthenticationWeb();
            return app;
        }

        static async Task<string> ReadScript(HttpClient client)
        {
            var token = TestContext.Current.CancellationToken;
            using var response = await client.GetAsync(LoginTestApp.Origin + "/auth/passkey-client.js", token);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal("text/javascript", response.Content.Headers.ContentType?.MediaType);
            Assert.Equal("utf-8", response.Content.Headers.ContentType?.CharSet);
            Assert.True(response.Headers.CacheControl?.NoStore);
            return await response.Content.ReadAsStringAsync(token);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task StandardStoreUsesTheHostsPasskeyReadModel(bool useView)
    {
        using var database = new AuthDatabaseFixture(createFile: false);
        var services = new ServiceCollection();
        if (useView)
            services.AddDbContext<AuthDbContext, ViewKeyAuthDbContext>(options => options.UseSqlite(database.ConnectionString));
        else
            services.AddDbContext<AuthDbContext, FilteredKeyAuthDbContext>(options => options.UseSqlite(database.ConnectionString));
        services.AddAuthenticationStores();
        await using var provider = services.BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AuthDbContext>();
        var token = TestContext.Current.CancellationToken;
        await db.Database.EnsureCreatedAsync(token);
        if (useView)
        {
            await db.Database.ExecuteSqlRawAsync("""
                CREATE VIEW host_passkey_read AS
                SELECT "CredentialId", "UserId", json_set("Data", '$.Name', 'ビューの名前') AS "Data"
                FROM "AspNetUserPasskeys"
                WHERE "Data" ->> 'Name' <> '対象外'
                """, token);
        }
        var user = new AuthUser { UserName = "read-model-test", DisplayName = "合成利用者" };
        db.Users.Add(user);
        db.UserPasskeys.AddRange(MakeKey(1, "可視"), MakeKey(2, "対象外"));
        await db.SaveChangesAsync(token);
        db.ChangeTracker.Clear();

        var store = Assert.IsType<AuthUserStore>(scope.ServiceProvider.GetRequiredService<IUserStore<AuthUser>>());
        Assert.Same(db, store.Context);
        var reads = scope.ServiceProvider.GetRequiredService<PasskeyReadQueries>();
        Assert.Equal(useView ? "ビューの名前" : "可視", Assert.Single(await reads.ListAsync(user, token)).Name);
        Assert.Equal(1, await reads.CountAsync(user, token));
        Assert.True(await reads.AnyAsync(user, token));

        IdentityUserPasskey<string> MakeKey(byte id, string name) => new()
        {
            CredentialId = [id], UserId = user.Id,
            Data = new IdentityPasskeyData
            {
                Name = name, CreatedAt = DateTimeOffset.UnixEpoch, PublicKey = [],
                AttestationObject = [], ClientDataJson = []
            }
        };
    }

    private sealed class FilteredKeyAuthDbContext(DbContextOptions<FilteredKeyAuthDbContext> options) : AuthDbContext(options)
    {
        protected override void OnModelCreating(ModelBuilder builder)
        {
            base.OnModelCreating(builder);
            builder.Entity<IdentityUserPasskey<string>>().HasQueryFilter(key => key.Data.Name != "対象外");
        }
    }

    private sealed class ViewKeyAuthDbContext(DbContextOptions<ViewKeyAuthDbContext> options) : AuthDbContext(options)
    {
        protected override void OnModelCreating(ModelBuilder builder)
        {
            base.OnModelCreating(builder);
            builder.Entity<IdentityUserPasskey<string>>().ToTable("AspNetUserPasskeys").ToView("host_passkey_read");
        }
    }

    [Fact]
    public async Task ExplicitUserStoreRegistrationKeepsItsOwnPasskeyReads()
    {
        using var database = new AuthDatabaseFixture(createFile: false);
        var services = new ServiceCollection();
        services.AddDbContext<AuthDbContext, FilteredKeyAuthDbContext>(options => options.UseSqlite(database.ConnectionString));
        services.AddScoped<IUserStore<AuthUser>, CustomPasskeyStore>();
        services.AddAuthenticationStores();
        await using var provider = services.BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        Assert.IsType<CustomPasskeyStore>(scope.ServiceProvider.GetRequiredService<IUserStore<AuthUser>>());
        var reads = scope.ServiceProvider.GetRequiredService<PasskeyReadQueries>();
        var token = TestContext.Current.CancellationToken;
        var user = new AuthUser { UserName = "custom-store-test", DisplayName = "合成利用者" };

        // EF側のDBは初期化していない。直接照会せず、独自ストアの応答を採用する。
        Assert.Empty(await reads.ListAsync(user, token));
        Assert.Equal(0, await reads.CountAsync(user, token));
        Assert.False(await reads.AnyAsync(user, token));
    }

    private sealed class CustomPasskeyStore(AuthDbContext db, IdentityErrorDescriber errors)
        : UserStore<AuthUser, IdentityRole, AuthDbContext>(db, errors)
    {
        public override Task<IList<UserPasskeyInfo>> GetPasskeysAsync(AuthUser user, CancellationToken cancellationToken) =>
            Task.FromResult<IList<UserPasskeyInfo>>([]);
    }

    [Fact]
    public void CurrentSessionAccessorReturnsTheValidatedSession()
    {
        var http = new DefaultHttpContext();
        var session = new CurrentSession(new AuthSession { AuthUserId = "test-account" }, "テスト利用者");
        Assert.False(http.HasStoredCurrentSession());
        http.SetCurrentSession(session);

        Assert.True(http.HasStoredCurrentSession());

        Assert.Same(session, http.GetCurrentSession());
        Assert.True(http.TryGetCurrentSession(out var current));
        Assert.Same(session, current);
    }

    [Fact]
    public void CurrentSessionRequiresBothMatchingAccountAndMatchingHash()
    {
        var hash = new byte[32];
        var otherHash = new byte[32];
        otherHash[^1] = 1;
        var current = new CurrentSession(new AuthSession { AuthUserId = "test-account", IdHash = hash }, "テスト利用者");

        Assert.True(current.MatchesSession("test-account", new byte[32]));
        Assert.False(current.MatchesSession("other-account", hash));
        Assert.False(current.MatchesSession("test-account", otherHash));
    }

    [Fact]
    public void CurrentSessionExposesOnlyReadOnlyIdentity()
    {
        var current = new CurrentSession(new AuthSession { AuthUserId = "test-account" }, "テスト利用者");

        Assert.Equal("test-account", current.AuthUserId);
        Assert.Equal("テスト利用者", current.DisplayName);
        var properties = typeof(CurrentSession).GetProperties().OrderBy(property => property.Name).ToArray();
        Assert.Equal(new[] { nameof(CurrentSession.AuthUserId), nameof(CurrentSession.DisplayName) },
            properties.Select(property => property.Name));
        Assert.All(properties, property => Assert.False(property.CanWrite));
        Assert.Empty(typeof(CurrentSession).GetConstructors());
    }

    [Fact]
    public void AuthPersistenceModelsAreNotPartOfThePublicLibrarySurface()
    {
        Assert.False(typeof(AuthSession).IsPublic);
        Assert.Null(typeof(AuthDbContext).GetProperty(nameof(AuthDbContext.Sessions)));
        Assert.False(typeof(EnrollmentCode).IsPublic);
        Assert.Null(typeof(AuthDbContext).GetProperty(nameof(AuthDbContext.EnrollmentCodes)));
        Assert.True(typeof(IssuedEnrollmentInvitation).IsPublic);
    }

    [Fact]
    public void EnrollmentInvitationImplementationIsNotPartOfThePublicLibrarySurface()
    {
        Assert.False(typeof(EnrollmentInvitationService).IsPublic);
        Assert.Empty(typeof(AdminProvisioningService).GetConstructors());
        Assert.Empty(typeof(AuthenticationRevocationService).GetConstructors());
    }

    [Fact]
    public void AuthHttpImplementationIsNotPartOfThePublicLibrarySurface()
    {
        Assert.False(typeof(AuthRequestFilter).IsPublic);
        Assert.False(typeof(AuthHttpBoundary).IsPublic);
    }

    [Fact]
    public void WebAuthenticationRegistrationExposesOneConfigurationBasedEntryPointPerOperation()
    {
        Assert.False(typeof(RegistrationMode).IsPublic);
        Assert.False(typeof(RegistrationSettings).IsPublic);
        Assert.False(typeof(DesktopOAuthSettings).IsPublic);

        var methods = typeof(PasskeyWeb).GetMethods();
        var add = Assert.Single(methods, method => method.Name == nameof(PasskeyWeb.AddAuthenticationWeb));
        Assert.Equal(typeof(IConfiguration), add.GetParameters()[1].ParameterType);
        Assert.Equal(true, add.GetParameters()[^1].DefaultValue);
        var map = Assert.Single(methods, method => method.Name == nameof(PasskeyWeb.MapAuthenticationWeb));
        Assert.Equal(true, map.GetParameters()[1].DefaultValue);
        Assert.Equal(true, map.GetParameters()[2].DefaultValue);
        Assert.Equal(64 * 1024, map.GetParameters()[3].DefaultValue);
        Assert.Null(typeof(AuthAccountId).GetMethod(nameof(AuthAccountId.New)));
    }

    [Fact]
    public void RecentPasskeyPolicyExposesTheNameWithoutTheImplementation()
    {
        Assert.Equal("RecentPasskey", PasskeyWeb.RecentPasskeyPolicyName);
        Assert.False(typeof(RecentPasskeyRequirement).IsPublic);
        Assert.False(typeof(RecentPasskeyHandler).IsPublic);
    }

    [Fact]
    public void CurrentSessionAccessorHandlesARequestWithoutAValidatedSession()
    {
        var http = new DefaultHttpContext();

        Assert.False(http.TryGetCurrentSession(out var current));
        Assert.Null(current);
        Assert.Throws<InvalidOperationException>(() => http.GetCurrentSession());
    }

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
        SessionService sessions;
        EnrollmentInvitationService invitations;
        await using (var scope = services.CreateAsyncScope())
        {
            var provider = scope.ServiceProvider;
            context = provider.GetRequiredService<ApiDbContext>();
            Assert.Same(context, provider.GetRequiredService<AuthDbContext>());
            sessions = provider.GetRequiredService<SessionService>();
            invitations = provider.GetRequiredService<EnrollmentInvitationService>();
            Assert.Same(sessions, provider.GetRequiredService<SessionService>());
            Assert.Same(invitations, provider.GetRequiredService<EnrollmentInvitationService>());
            Assert.Same(provider.GetRequiredService<AdminProvisioningService>(),
                provider.GetRequiredService<AdminProvisioningService>());
            Assert.Same(provider.GetRequiredService<AuthenticationRevocationService>(),
                provider.GetRequiredService<AuthenticationRevocationService>());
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
        Assert.NotSame(sessions, nextScope.ServiceProvider.GetRequiredService<SessionService>());
        Assert.NotSame(invitations, nextScope.ServiceProvider.GetRequiredService<EnrollmentInvitationService>());
        Assert.Same(next, nextScope.ServiceProvider.GetRequiredService<AuthDbContext>());
        Assert.Null(await next.Users.FindAsync(user.Id));
        Assert.Null(await next.Set<Ledger>().FindAsync(ledgerId));
    }

    [Fact]
    public async Task CurrentSessionCheckUsesLatestStateInsideTheCallersTransaction()
    {
        await using var app = await LoginTestApp.CreateAsync();
        var token = TestContext.Current.CancellationToken;
        var now = app.Time.GetUtcNow();
        await using var scope = app.Factory.Services.CreateAsyncScope();
        var provider = scope.ServiceProvider;
        var context = provider.GetRequiredService<ApiDbContext>();
        var users = provider.GetRequiredService<UserManager<AuthUser>>();
        var sessions = provider.GetRequiredService<SessionService>();
        var user = new AuthUser { UserName = Guid.NewGuid().ToString("N"), IsEnabled = true, DisplayName = "確認対象" };
        Assert.True((await users.CreateAsync(user)).Succeeded);
        var issued = sessions.Create(user.Id, now, now.UtcDateTime.AddMinutes(1), now.UtcDateTime);
        await context.SaveChangesAsync(token);
        var current = new CurrentSession(issued.Session, user.DisplayName);
        Assert.True(await sessions.IsCurrentAsync(current, token));

        await using (var transaction = await context.Database.BeginTransactionAsync(token))
        {
            await context.Users.Where(row => row.Id == user.Id)
                .ExecuteUpdateAsync(update => update.SetProperty(row => row.IsEnabled, false), token);
            Assert.True(user.IsEnabled);
            Assert.False(await sessions.IsCurrentAsync(current, token));
            await transaction.RollbackAsync(token);
        }

        Assert.True(await sessions.IsCurrentAsync(current, token));
        await using (var transaction = await context.Database.BeginTransactionAsync(token))
        {
            Assert.Equal(1, await sessions.RevokeAsync(current, token));
            Assert.Null(current.Session.RevokedAtUtc);
            Assert.False(await sessions.IsCurrentAsync(current, token));
            await transaction.RollbackAsync(token);
        }

        Assert.True(await sessions.IsCurrentAsync(current, token));
        app.Time.Advance(TimeSpan.FromMinutes(1));
        Assert.False(await sessions.IsCurrentAsync(current, token));
    }

    [Theory]
    [InlineData(true, true, null, true, false)]
    [InlineData(false, true, null, true, false)]
    [InlineData(true, false, null, true, false)]
    [InlineData(true, false, "InvitationOnly", true, false)]
    [InlineData(false, false, "Public", true, false)]
    [InlineData(true, false, null, false, false)]
    [InlineData(true, false, "Public", false, false)]
    [InlineData(false, false, "Public", false, false)]
    [InlineData(true, false, null, true, true)]
    public async Task AuthenticationRunsInAHostWithItsOwnIdentityAndNoBusinessModel(bool useDefaultLoginPage,
        bool useDesktopOAuth, string? customRegistrationMode, bool useDefaultAccountManagementPage, bool customUserManager)
    {
        foreach (var library in new[] { typeof(AuthDbContext).Assembly, typeof(AuthenticationConnection).Assembly })
        {
            Assert.DoesNotContain(library.GetReferencedAssemblies(), reference =>
                reference.Name!.StartsWith("Monetail.", StringComparison.OrdinalIgnoreCase));
        }
        using var database = new AuthDatabaseFixture(createFile: false);
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Production" });
        builder.WebHost.UseApiTestSettings(database).UseTestServer();
        if (customRegistrationMode is not null)
            builder.WebHost.UseSetting("Registration:Mode", customRegistrationMode);
        if (!useDesktopOAuth)
        {
            builder.WebHost.UseSetting("DesktopOAuth:SigningCertificatePath", "")
                .UseSetting("DesktopOAuth:EncryptionCertificatePath", "");
        }
        builder.Services.AddDbContext<AuthDbContext, StandaloneAuthDbContext>(options => options.UseSqlite(database.ConnectionString));
        builder.Services.AddAuthenticationStores();
        const string firstName = "別のアプリ <設定>";
        const string secondName = "小さなアプリ <別設定>";
        const string firstPath = "/standalone-return";
        const string secondPath = "/other-return";
        var applicationName = useDefaultAccountManagementPage ? firstName : secondName;
        var returnPath = useDefaultAccountManagementPage ? firstPath : secondPath;
        var application = new AuthApplication(applicationName, "Standalone", "Standalone.Auth",
            useDesktopOAuth ? "standalone:session" : Claims.ExpiresAt, useDesktopOAuth ? "standalone-api" : "",
            AdditionalReturnPath: returnPath);
        var desktop = useDesktopOAuth
            ? new AuthenticationApplication("standalone-desktop", application.OAuthScope, application.Name, "Standalone.Desktop.Auth")
            : null;
        var cancellation = TestContext.Current.CancellationToken;
        if (useDesktopOAuth)
            builder.Services.AddAuthenticationWeb(builder.Configuration, application);
        else
            builder.Services.AddAuthenticationWeb(builder.Configuration, application, enableDesktopOAuth: false);
        if (customUserManager)
            builder.Services.AddScoped<UserManager<AuthUser>, CustomPasskeyUserManager>();
        await using var app = builder.Build();
        const int hostRequestBodyLimit = 32;
        app.MapAuthenticationWeb(mapDefaultEnrollmentPages: customRegistrationMode is null,
            mapDefaultAccountManagementPage: useDefaultAccountManagementPage,
            additionalRequestBodyLimit: hostRequestBodyLimit, additionalProtectedPaths: ["/host"]);

        if (customRegistrationMode is not null)
        {
            app.MapGet("/auth/enroll", () => "独自の招待登録画面").AllowAnonymous();
            app.MapGet("/auth/recover", () => "独自の緊急復旧画面").AllowAnonymous();
            app.MapGet("/auth/enroll.js", () => "// 独自の登録画面").AllowAnonymous();
            if (customRegistrationMode == "Public")
                app.MapGet("/auth/register", () => "独自の自己登録画面").AllowAnonymous();
        }
        app.MapGet("/host/fallback", () => Results.NoContent());
        app.MapGet("/host/anonymous", () => Results.NoContent()).AllowAnonymous();
        app.MapPost("/host/protected", () => Results.NoContent()).RequireAuthorization()
            .RequireCookieCsrfProtection(static (_, failure) =>
                Results.StatusCode(((IStatusCodeHttpResult)failure).StatusCode!.Value));
        if (useDefaultLoginPage)
        {
            app.MapDefaultPasskeyLoginPage();
        }
        else
        {
            app.MapGet("/auth/login", () => "独自ログイン画面").AllowAnonymous();
            app.MapGet("/auth/login.js", () => "// 独自ログイン画面").AllowAnonymous();
        }

        IssuedEnrollmentInvitation invite;
        await using (var scope = app.Services.CreateAsyncScope())
        {
            var context = scope.ServiceProvider.GetRequiredService<AuthDbContext>();
            Assert.True(await context.Database.EnsureCreatedAsync());
            Assert.DoesNotContain(context.Model.GetEntityTypes(), type => type.GetTableName() is "ledgers" or "tax_categories");
            if (desktop is not null)
            {
                var oauth = scope.ServiceProvider.GetRequiredService<IOpenIddictApplicationManager>();
                await oauth.CreateAsync(new OpenIddictApplicationDescriptor
                {
                    ClientId = desktop.ClientId,
                    DisplayName = desktop.DisplayName,
                    ApplicationType = ApplicationTypes.Native,
                    ClientType = ClientTypes.Public,
                    ConsentType = ConsentTypes.Implicit,
                    RedirectUris = { new Uri("http://127.0.0.1/callback/") },
                    Permissions =
                    {
                        Permissions.Endpoints.Authorization, Permissions.Endpoints.Token,
                        Permissions.GrantTypes.AuthorizationCode, Permissions.GrantTypes.RefreshToken,
                        Permissions.ResponseTypes.Code, Permissions.Prefixes.Scope + desktop.ApiScope
                    },
                    Requirements = { Requirements.Features.ProofKeyForCodeExchange }
                }, cancellation);
            }
            var provisioning = scope.ServiceProvider.GetRequiredService<AdminProvisioningService>();
            invite = Assert.IsType<IssuedEnrollmentInvitation>(await provisioning.InitializeAdminAsync());
        }

        await app.StartAsync();
        using var client = new HttpClient(new CookieContainerHandler { InnerHandler = app.GetTestServer().CreateHandler() })
        {
            BaseAddress = new Uri(LoginTestApp.Origin)
        };
        client.DefaultRequestHeaders.Add("Origin", LoginTestApp.Origin);
        using var anonymousFallback = await client.GetAsync("/host/fallback", cancellation);
        Assert.Equal(HttpStatusCode.Unauthorized, anonymousFallback.StatusCode);
        using var explicitAnonymous = await client.GetAsync("/host/anonymous", cancellation);
        Assert.Equal(HttpStatusCode.NoContent, explicitAnonymous.StatusCode);
        using var login = await client.GetAsync("/auth/login");
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        Assert.True(login.Headers.CacheControl?.NoStore);
        var html = await login.Content.ReadAsStringAsync();
        using var scriptResponse = await client.GetAsync("/auth/login.js");
        Assert.Equal(HttpStatusCode.OK, scriptResponse.StatusCode);
        Assert.True(scriptResponse.Headers.CacheControl?.NoStore);
        var loginScript = await scriptResponse.Content.ReadAsStringAsync();
        if (useDefaultLoginPage)
        {
            Assert.Equal("text/html", login.Content.Headers.ContentType?.MediaType);
            Assert.Equal("text/javascript", scriptResponse.Content.Headers.ContentType?.MediaType);
            var decoded = WebUtility.HtmlDecode(html);
            Assert.Contains(applicationName, decoded);
            Assert.DoesNotContain(useDefaultAccountManagementPage ? secondName : firstName, decoded);
            Assert.DoesNotContain(applicationName, html);
            Assert.Equal(useDefaultAccountManagementPage,
                html.Contains("id=\"account-management\" href=\"/admin/account-management\" hidden", StringComparison.Ordinal));
            Assert.Contains(FormattableString.Invariant($"data-maximum-passkeys=\"{PasskeyManagementService.MaximumPasskeys}\""), html);
            Assert.Contains("window.AuthPasskeys", loginScript);
        }
        else
        {
            Assert.Equal("独自ログイン画面", html);
            Assert.Equal("// 独自ログイン画面", loginScript);
        }
        if (customRegistrationMode is not null)
        {
            var invitation = new Uri(invite.EnrollmentUrl);
            Assert.Equal("/auth/enroll", invitation.AbsolutePath);
            using var enrollmentPage = await client.GetAsync(invitation.AbsolutePath, cancellation);
            Assert.Equal(HttpStatusCode.OK, enrollmentPage.StatusCode);
            Assert.Equal("独自の招待登録画面", await enrollmentPage.Content.ReadAsStringAsync(cancellation));
            Assert.Equal("独自の緊急復旧画面", await client.GetStringAsync("/auth/recover", cancellation));
            Assert.True(enrollmentPage.Headers.CacheControl?.NoStore);
            Assert.Equal("// 独自の登録画面", await client.GetStringAsync("/auth/enroll.js", cancellation));
            if (customRegistrationMode == "Public")
                Assert.Equal("独自の自己登録画面", await client.GetStringAsync("/auth/register", cancellation));
        }
        using var anonymousAdminList = await client.GetAsync("/admin/accounts", cancellation);
        Assert.Equal(HttpStatusCode.Unauthorized, anonymousAdminList.StatusCode);
        using var csrf = await client.GetAsync("/auth/csrf");
        Assert.Equal(HttpStatusCode.OK, csrf.StatusCode);
        Assert.Contains(csrf.Headers.GetValues("Set-Cookie"), cookie => cookie.StartsWith("__Host-Standalone.Csrf=", StringComparison.Ordinal));
        using var sharedScript = await client.GetAsync("/auth/passkey-client.js", cancellation);
        Assert.Equal(HttpStatusCode.OK, sharedScript.StatusCode);
        Assert.True(sharedScript.Headers.CacheControl?.NoStore);
        var passkeyClient = await sharedScript.Content.ReadAsStringAsync(cancellation);
        Assert.Contains(JsonSerializer.Serialize(returnPath), passkeyClient);
        Assert.DoesNotContain(JsonSerializer.Serialize(useDefaultAccountManagementPage ? secondPath : firstPath), passkeyClient);
        Assert.DoesNotContain("/ledger-invitation", passkeyClient);
        if (useDesktopOAuth)
        {
            using var discovery = await client.GetAsync("/.well-known/openid-configuration");
            Assert.Equal(HttpStatusCode.OK, discovery.StatusCode);
            Assert.Contains("standalone-api", await discovery.Content.ReadAsStringAsync());
        }

        if (customRegistrationMode is not null)
        {
            await LoginTestApp.CsrfAsync(client);
            using var options = await client.PostAsJsonAsync("/auth/self-registration/options",
                new { displayName = "独自画面の自己登録" }, cancellation);
            if (customRegistrationMode == "Public")
            {
                Assert.Equal(HttpStatusCode.OK, options.StatusCode);
                using var selfKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
                var credential = PasskeyEnrollmentTests.Credential(
                    await options.Content.ReadFromJsonAsync<JsonElement>(cancellation), id: RandomNumberGenerator.GetBytes(32),
                    publicParameters: selfKey.ExportParameters(false));
                using var verified = await client.PostAsJsonAsync("/auth/self-registration/verify",
                    new { credential }, cancellation);
                Assert.Equal(HttpStatusCode.NoContent, verified.StatusCode);
            }
            else
            {
                Assert.Equal(HttpStatusCode.Forbidden, options.StatusCode);
            }
        }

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
        using var authenticatedFallback = await client.GetAsync("/host/fallback", cancellation);
        Assert.Equal(HttpStatusCode.NoContent, authenticatedFallback.StatusCode);
        var sessionCookie = Assert.Single(signedIn.Headers.GetValues("Set-Cookie"),
            cookie => cookie.StartsWith("__Host-Standalone.Session=", StringComparison.Ordinal)).Split(';')[0];
        using var me = await client.GetAsync("/auth/me");
        Assert.Equal(HttpStatusCode.OK, me.StatusCode);
        using var identityDocument = JsonDocument.Parse(await me.Content.ReadAsByteArrayAsync(cancellation),
            new JsonDocumentOptions { AllowDuplicateProperties = false });
        var account = identityDocument.RootElement;
        Assert.Equal(invite.AuthUserId.ToLowerInvariant(), account.GetProperty("authUserId").GetString());
        Assert.Equal(displayName, account.GetProperty("displayName").GetString());
        Assert.True(account.GetProperty("isGlobalAdmin").GetBoolean());
        using var listed = await client.GetAsync("/auth/passkeys", cancellation);
        Assert.Equal(HttpStatusCode.OK, listed.StatusCode);
        var listedKey = Assert.Single((await listed.Content.ReadFromJsonAsync<JsonElement>(cancellation)).EnumerateArray());
        Assert.Equal(WebEncoders.Base64UrlEncode(credentialId), listedKey.GetProperty("id").GetString());
        await using (var scope = app.Services.CreateAsyncScope())
        {
            var manager = scope.ServiceProvider.GetRequiredService<UserManager<AuthUser>>();
            Assert.Equal(customUserManager ? typeof(CustomPasskeyUserManager) : typeof(UserManager<AuthUser>), manager.GetType());
            var user = (await manager.FindByIdAsync(invite.AuthUserId))!;
            var store = Assert.IsAssignableFrom<IUserPasskeyStore<AuthUser>>(scope.ServiceProvider.GetRequiredService<IUserStore<AuthUser>>());
            var storedKey = Assert.Single(await store.GetPasskeysAsync(user, cancellation));
            Assert.NotEqual(CustomPasskeyUserManager.DisplayName, storedKey.Name);
            Assert.Equal(customUserManager ? CustomPasskeyUserManager.DisplayName : storedKey.Name,
                listedKey.GetProperty("name").GetString());
        }
        using var adminList = await client.GetAsync("/admin/accounts", cancellation);
        Assert.Equal(HttpStatusCode.OK, adminList.StatusCode);
        var adminPageStatus = useDefaultAccountManagementPage ? HttpStatusCode.OK : HttpStatusCode.NotFound;
        using var adminPage = await client.GetAsync("/admin/account-management", cancellation);
        using var adminScript = await client.GetAsync("/admin/account-management.js", cancellation);
        Assert.Equal(adminPageStatus, adminPage.StatusCode);
        Assert.Equal(adminPageStatus, adminScript.StatusCode);
        if (useDefaultAccountManagementPage)
        {
            Assert.True(adminPage.Headers.CacheControl?.NoStore);
            Assert.True(adminScript.Headers.CacheControl?.NoStore);
            Assert.Contains(applicationName, WebUtility.HtmlDecode(await adminPage.Content.ReadAsStringAsync(cancellation)));
        }

        client.DefaultRequestHeaders.Remove("X-CSRF-TOKEN");
        using var missingCsrf = await client.PostAsync("/host/protected", null, cancellation);
        Assert.Equal(HttpStatusCode.BadRequest, missingCsrf.StatusCode);
        Assert.Empty(await missingCsrf.Content.ReadAsByteArrayAsync(cancellation));
        await LoginTestApp.CsrfAsync(client);
        using var atHostLimit = new ByteArrayContent(new byte[hostRequestBodyLimit]);
        using var withCsrf = await client.PostAsync("/host/protected", atHostLimit, cancellation);
        Assert.Equal(HttpStatusCode.NoContent, withCsrf.StatusCode);
        using var overHostLimit = new ByteArrayContent(new byte[hostRequestBodyLimit + 1]);
        using var tooLarge = await client.PostAsync("/host/protected", overHostLimit, cancellation);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, tooLarge.StatusCode);

        if (desktop is not null)
        {
            using var desktopHttp = app.GetTestClient();
            var directory = Path.Combine(Path.GetDirectoryName(database.DatabasePath)!, "Standalone.Desktop");
            await RunDesktopSessionAsync(desktop, directory, desktopHttp, client, Guid.Parse(invite.AuthUserId),
                displayName, cancellation);
        }
        else
        {
            await AssertBrowserOnlyAsync(client);
        }
        using var browserStillSignedIn = await client.GetAsync("/auth/me", cancellation);
        Assert.Equal(HttpStatusCode.OK, browserStillSignedIn.StatusCode);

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
        if (useDesktopOAuth)
            Assert.Equal("Bearer", Assert.Single(replay.Headers.WwwAuthenticate).ToString());
        else
            Assert.Empty(replay.Headers.WwwAuthenticate);
        using var passkeys = await replayClient.GetAsync("/auth/passkeys");
        Assert.Equal(HttpStatusCode.Unauthorized, passkeys.StatusCode);
        Assert.Empty(passkeys.Headers.WwwAuthenticate);
    }

    private static async Task AssertBrowserOnlyAsync(HttpClient client)
    {
        using var discovery = await client.GetAsync("/.well-known/openid-configuration");
        Assert.Equal(HttpStatusCode.NotFound, discovery.StatusCode);
        using var authorize = await client.GetAsync("/connect/authorize");
        Assert.Equal(HttpStatusCode.NotFound, authorize.StatusCode);
        using var token = await client.PostAsync("/connect/token", null);
        Assert.Equal(HttpStatusCode.NotFound, token.StatusCode);

        // 有効なCookieが送信されても、Authorization付きの要求をCookieには切り替えない。
        using var request = new HttpRequestMessage(HttpMethod.Get, "/auth/me");
        request.Headers.Authorization = new("Bearer", "not-supported");
        using var rejected = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.Unauthorized, rejected.StatusCode);
        Assert.Empty(rejected.Headers.WwwAuthenticate);
    }

    private static async Task RunDesktopSessionAsync(AuthenticationApplication application, string directory,
        HttpClient desktopHttp, HttpClient browser, Guid accountId, string displayName, CancellationToken token)
    {
        var endpoint = ApiEndpoint.Parse(browser.BaseAddress!.AbsoluteUri);
        var settings = new ClientSettingsStore(directory);
        var protection = new EphemeralDataProtectionProvider().CreateProtector(application.DataProtectionId);
        var store = new FileTokenStore(directory, new TestProtector(protection));
        using (var connection = new AuthenticationConnection(application, settings, store, desktopHttp))
        {
            await connection.ConnectAsync(endpoint, token);
            await using var login = await connection.BeginLoginAsync(token);
            var query = QueryHelpers.ParseQuery(login.AuthorizationUri.Query);
            Assert.Equal(application.ClientId, query["client_id"].ToString());
            Assert.Equal(application.ApiScope + " offline_access", query["scope"].ToString());

            // Cookieを持つブラウザーで実認可し、受け取ったリダイレクトを実ループバックへ送る。
            var cachedRequest = await ReadRedirectAsync(browser, login.AuthorizationUri, token);
            Assert.Equal(endpoint.Resolve("connect/authorize").AbsoluteUri, cachedRequest.GetLeftPart(UriPartial.Path));
            Assert.NotEmpty(QueryHelpers.ParseQuery(cachedRequest.Query)["request_uri"].ToString());
            var callback = await ReadRedirectAsync(browser, cachedRequest, token);
            var redirectUri = new Uri(query["redirect_uri"].ToString());
            Assert.Equal(redirectUri.GetLeftPart(UriPartial.Path), callback.GetLeftPart(UriPartial.Path));
            Assert.NotEmpty(QueryHelpers.ParseQuery(callback.Query)["code"].ToString());
            var signingIn = login.CompleteAsync(cancellationToken: token);
            using var loopback = new HttpClient(new HttpClientHandler { UseProxy = false });
            var html = await loopback.GetStringAsync(callback, token);
            Assert.Contains(WebUtility.HtmlEncode(application.DisplayName), html);
            var signedIn = Assert.IsType<AuthenticatedAccount>(await signingIn);
            Assert.Equal(accountId, signedIn.AuthUserId);
            Assert.Equal(displayName, signedIn.DisplayName);
        }

        // 再起動相当の復元で、実サーバーが発行した更新トークンを使わせる。
        var original = Assert.IsType<TokenSet>(store.Load(endpoint));
        using (await store.AcquireAsync(token))
            store.Save(endpoint, new TokenSet(original.AccessToken, original.RefreshToken, DateTimeOffset.UtcNow));
        using var restoredConnection = new AuthenticationConnection(application, settings, store, desktopHttp);
        Assert.True(restoredConnection.LoadSettings());
        var session = Assert.IsType<ClientSession>(restoredConnection.Session);
        Assert.Equal(accountId, (await session.RestoreAsync(token))?.AuthUserId);
        var rotated = Assert.IsType<TokenSet>(store.Load(endpoint));
        Assert.NotNull(rotated.RefreshToken);
        Assert.NotEqual(original.RefreshToken, rotated.RefreshToken);

        await session.LogoutAsync(token);
        Assert.Null(store.Load(endpoint));
        Assert.Equal(endpoint, settings.Load());
        Assert.Null(await session.RestoreAsync(token));
        using var replay = new HttpRequestMessage(HttpMethod.Get, endpoint.Resolve("auth/me"));
        replay.Headers.Authorization = new("Bearer", rotated.AccessToken);
        using var revoked = await desktopHttp.SendAsync(replay, token);
        Assert.Equal(HttpStatusCode.Unauthorized, revoked.StatusCode);
    }

    private static async Task<Uri> ReadRedirectAsync(HttpClient browser, Uri target, CancellationToken token)
    {
        using var response = await browser.GetAsync(target, token);
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        return Assert.IsAssignableFrom<Uri>(response.Headers.Location);
    }

    // DPAPIの実機検証はWindows Storageで行う。ここではLinuxでも保存・復元できるテスト鍵を使う。
    private sealed class TestProtector(Microsoft.AspNetCore.DataProtection.IDataProtector protector) : Monetail.Windows.Authentication.IDataProtector
    {
        public byte[] Protect(byte[] plaintext) => protector.Protect(plaintext);
        public byte[] Unprotect(byte[] ciphertext) => protector.Unprotect(ciphertext);
    }

    private sealed class CustomPasskeyUserManager(
        IUserStore<AuthUser> store, IOptions<IdentityOptions> options, IPasswordHasher<AuthUser> passwordHasher,
        IEnumerable<IUserValidator<AuthUser>> userValidators, IEnumerable<IPasswordValidator<AuthUser>> passwordValidators,
        ILookupNormalizer keyNormalizer, IdentityErrorDescriber errors, IServiceProvider services,
        ILogger<UserManager<AuthUser>> logger)
        : UserManager<AuthUser>(store, options, passwordHasher, userValidators, passwordValidators, keyNormalizer, errors, services, logger)
    {
        internal const string DisplayName = "カスタムの表示名";

        public override async Task<IList<UserPasskeyInfo>> GetPasskeysAsync(AuthUser user)
        {
            var passkeys = await base.GetPasskeysAsync(user);
            foreach (var passkey in passkeys)
                passkey.Name = DisplayName;
            return passkeys;
        }
    }

    private sealed class StandaloneAuthDbContext(DbContextOptions<StandaloneAuthDbContext> options) : AuthDbContext(options);
}
