using System.Collections.Concurrent;
using System.Text.Encodings.Web;
using System.Text.Json;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Monetail.Authentication.Accounts;

namespace Monetail.Authentication;

/// <summary>パスキー・Cookie／APIトークン認証の共通設定とHTTP境界を構成する。</summary>
public static class PasskeyWeb
{
    /// <summary>重要操作に直近のパスキー本人確認を要求する認可ポリシー名。</summary>
    public const string RecentPasskeyPolicyName = "RecentPasskey";

    private const int DefaultAdditionalRequestBodyLimit = 64 * 1024;

    private static readonly ConcurrentDictionary<string, string> EmbeddedPages = new(StringComparer.Ordinal);

    /// <summary>ホストの構成からWeb認証を登録する。ブラウザー専用ホストはデスクトップOAuthを無効にできる。</summary>
    /// <remarks>ホストの既定認証・認可、データ保護、CSRF、プロキシ等の共通設定も担当する。</remarks>
    public static void AddAuthenticationWeb(this IServiceCollection services, IConfiguration configuration,
        AuthApplication application, bool enableDesktopOAuth = true)
    {
        ArgumentNullException.ThrowIfNull(application);
        application.ValidateForWeb(enableDesktopOAuth);
        var registration = RegistrationSettings.Read(configuration);
        var passkeys = PasskeySettings.Read(configuration);
        var oauth = enableDesktopOAuth ? DesktopOAuthSettings.Read(configuration) : null;
        ConfigureAuthenticationWeb(services, passkeys, registration, oauth, application);
    }

    /// <summary>検証済みの設定でWeb認証を登録する。デスクトップOAuthが無効ならCookie認証のみを公開する。</summary>
    private static void ConfigureAuthenticationWeb(IServiceCollection services, PasskeySettings settings,
        RegistrationSettings registration, DesktopOAuthSettings? oauth, AuthApplication application)
    {
        services.AddSingleton(application);
        services.AddSingleton(settings);
        services.AddSingleton(registration);
        services.AddScoped<AuthRequestFilter>();
        services.AddScoped<AdminAccountService>();
        services.AddScoped<AdminAccountProvisioningService>();
        AddChallenges<EnrollmentChallenge>(services, application, "Enrollment");
        services.AddScoped<PasskeyEnrollmentService>();
        AddChallenges<SelfRegistrationChallenge>(services, application, "SelfRegistration");
        services.AddScoped<SelfRegistrationService>();
        AddChallenges<LoginChallenge>(services, application, "Login");
        services.AddScoped<PasskeyLoginService>();
        AddChallenges<ReauthenticationChallenge>(services, application, "Reauthentication");
        services.AddScoped<PasskeyReauthenticationService>();
        AddChallenges<PasskeyAdditionChallenge>(services, application, "PasskeyAddition");
        services.AddSingleton<AuthenticationAttemptLimiter>();
        services.AddScoped<PasskeyManagementService>();
        services.AddScoped<IAuthorizationHandler, RecentPasskeyHandler>();
        services.AddScoped<SessionCookieEvents>();
        services.AddScoped<SessionValidator>();
        ConfigureHostAuthentication(services, application);
        ConfigureHostSecurity(services, settings, application);

        services.AddScoped<IPasskeyHandler<AuthUser>, PasskeyHandler<AuthUser>>();
        services.Configure<IdentityPasskeyOptions>(options =>
        {
            options.ServerDomain = settings.RpId;
            options.UserVerificationRequirement = "required";
            options.ResidentKeyRequirement = "required";
            options.AttestationConveyancePreference = "none";
            options.ValidateOrigin = context => ValueTask.FromResult(!context.CrossOrigin &&
                string.Equals(context.Origin, settings.Origin.GetLeftPart(UriPartial.Authority), StringComparison.Ordinal));
        });
        if (oauth is not null)
            services.AddDesktopOAuth(oauth, settings, application);
        else
            services.AddAuthentication().AddScheme<AuthenticationSchemeOptions, DisabledBearerHandler>(application.BearerScheme, _ => { });
    }

    // この認証がホストの既定方式と、明示の認可指定がないルートの保護を担当する。
    private static void ConfigureHostAuthentication(IServiceCollection services, AuthApplication application)
    {
        services.AddAuthentication(application.RequestScheme)
            .AddPolicyScheme(application.RequestScheme, null, options => options.ForwardDefaultSelector = http =>
                http.Request.Headers.ContainsKey("Authorization")
                    ? application.BearerScheme : application.CookieScheme)
            .AddCookie(application.CookieScheme, options =>
        {
            ConfigureHostCookie(options.Cookie, application.CookieName("Session"));
            options.SlidingExpiration = false;
            options.EventsType = typeof(SessionCookieEvents);
        });
        services.AddOptions<CookieAuthenticationOptions>(application.CookieScheme)
            .Configure<TimeProvider>((options, time) => options.TimeProvider = time);
        services.AddAuthorizationBuilder().SetFallbackPolicy(new AuthorizationPolicyBuilder(application.RequestScheme)
            .RequireAuthenticatedUser().Build())
            .AddPolicy(AuthRequestEndpoints.CookiePolicy, policy => policy.AddAuthenticationSchemes(application.CookieScheme)
                .RequireAuthenticatedUser())
            .AddPolicy(AuthRequestEndpoints.GlobalAdminPolicy, policy => policy.AddAuthenticationSchemes(application.CookieScheme)
                .RequireAuthenticatedUser().RequireRole(SessionValidator.AdminRole))
            .AddPolicy(RecentPasskeyPolicyName, policy => policy.AddAuthenticationSchemes(application.CookieScheme)
                .RequireAuthenticatedUser().AddRequirements(new RecentPasskeyRequirement()));
    }

    // ホスト全体で同じHTTPS・転送ヘッダー・CSRF・データ保護設定を使う。
    private static void ConfigureHostSecurity(IServiceCollection services, PasskeySettings settings, AuthApplication application)
    {
        services.AddDataProtection().SetApplicationName(application.DataProtectionName)
            .PersistKeysToFileSystem(new DirectoryInfo(settings.DataProtectionKeysPath));
        services.AddHsts(options =>
        {
            options.MaxAge = TimeSpan.FromDays(365);
            // 適用するホストは固定HTTPSオリジンの照合で限定する。
            options.ExcludedHosts.Clear();
        });
        services.AddAntiforgery(options =>
        {
            options.HeaderName = "X-CSRF-TOKEN";
            options.SuppressReadingTokenFromFormBody = true;
            ConfigureHostCookie(options.Cookie, application.CookieName("Csrf"));
        });
        services.Configure<ForwardedHeadersOptions>(options =>
        {
            options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedHost | ForwardedHeaders.XForwardedProto;
            options.ForwardLimit = 1;
            options.KnownProxies.Clear();
            options.KnownIPNetworks.Clear();
            // 空の信頼リストは全プロキシの信頼を意味するため、転送処理自体を無効にする。
            if (settings.TrustedProxies.Length == 0) options.ForwardedHeaders = ForwardedHeaders.None;
            foreach (var address in settings.TrustedProxies) options.KnownProxies.Add(address);
            options.AllowedHosts = [settings.Origin.IdnHost];
        });
        // 認証共通IP枠は認証前に処理する。標準ミドルウェアはホスト側の回数制限に使う。
        services.AddRateLimiter(options => options.RejectionStatusCode = StatusCodes.Status429TooManyRequests);
    }

    private static void ConfigureHostCookie(CookieBuilder cookie, string name)
    {
        cookie.Name = name;
        cookie.SecurePolicy = CookieSecurePolicy.Always;
        cookie.HttpOnly = true;
        cookie.SameSite = SameSiteMode.Lax;
        cookie.Path = "/";
    }

    private static void AddChallenges<T>(IServiceCollection services, AuthApplication application, string cookie) =>
        services.AddSingleton(provider => new PasskeyChallenges<T>(provider.GetRequiredService<TimeProvider>(),
            application.CookieName(cookie)));

    /// <summary>認証・管理APIと、ホストが選んだ標準の登録画面・管理画面を登録する。</summary>
    /// <remarks>追加経路の本文上限は認証・管理・OAuth経路に適用しない。標準画面を省くホストは対応する画面を登録する。</remarks>
    public static void MapAuthenticationWeb(this WebApplication app, bool mapDefaultEnrollmentPages = true,
        bool mapDefaultAccountManagementPage = true, int additionalRequestBodyLimit = DefaultAdditionalRequestBodyLimit,
        params string[] additionalProtectedPaths)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(additionalRequestBodyLimit);
        var settings = app.Services.GetRequiredService<PasskeySettings>();
        var desktopOAuthEnabled = app.Services.GetService<DesktopOAuthSettings>() is not null;
        app.UseForwardedHeaders();
        app.UseWhen(http => settings.Matches(http.Request), branch => branch.UseHsts());
        app.Use((http, next) => AuthHttpBoundary.ValidateProtectedRequestAsync(http, next, settings,
            desktopOAuthEnabled, additionalRequestBodyLimit, additionalProtectedPaths));
        app.UseRouting();
        app.Use((http, next) =>
        {
            if (http.Request.Headers.ContainsKey("Authorization") && http.GetEndpoint()?.Metadata.GetMetadata<BrowserOnly>() is not null)
            {
                http.Response.StatusCode = StatusCodes.Status403Forbidden;
                return Task.CompletedTask;
            }
            return next(http);
        });
        app.Use((http, next) => http.RequestServices.GetRequiredService<AuthenticationAttemptLimiter>().InvokeAsync(http, next));
        app.Use(SelfRegistrationEndpoints.Boundary);
        // OAuth標準処理が早期終了する要求も、認証API共通のIP枠と保存先の検証を通す。
        if (desktopOAuthEnabled)
        {
            app.UseWhen(http => DesktopOAuth.IsPath(http.Request.Path), branch =>
            {
                branch.Use(DesktopOAuth.StoreBoundary);
                branch.Use(AuthHttpBoundary.RejectEncodedOAuthAsync);
            });
        }
        app.UseAuthentication();
        // Cookie／Bearerを検証してから、確定したアカウント単位の回数制限を判定する。
        app.UseRateLimiter();
        app.Use(async (http, next) =>
        {
            if (http.GetEndpoint()?.Metadata.GetMetadata<IAllowAnonymous>() is null &&
                AuthStoreFailure.GetRequestStatus(http) is { } status)
            {
                http.Response.StatusCode = status;
                return;
            }
            await next(http);
        });
        app.UseAuthorization();
        app.Use(AuthHttpBoundary.ValidateAuthAsync);
        app.MapGet("/auth/csrf", (HttpContext http, IAntiforgery csrf) =>
        {
            var token = csrf.GetAndStoreTokens(http).RequestToken;
            return http.TryGetCurrentSession(out var current)
                ? Results.Ok(new { token, authUserId = AuthAccountId.ForApi(current.Session.AuthUserId) })
                : Results.Ok(new { token });
        }).AllowBrowser();
        app.MapPasskeyEnrollment();
        if (mapDefaultEnrollmentPages) app.MapDefaultPasskeyEnrollmentPages();
        app.MapSelfRegistration();
        // 独自画面でも使う共有スクリプトは、ホスト固定の戻り先を一度だけ埋め込んで配信する。
        var returnPath = app.Services.GetRequiredService<AuthApplication>().AdditionalReturnPath;
        var clientScript = ReadPage("PasskeyClient.js")
            .Replace("/* additional-return-path */ null", JsonSerializer.Serialize(returnPath), StringComparison.Ordinal);
        app.MapGet("/auth/passkey-client.js", () => Results.Content(clientScript, "text/javascript; charset=utf-8")).AllowAnonymous();
        app.MapPasskeyLogin();
        app.MapPasskeyReauthentication();
        app.MapPasskeyManagement();
        if (mapDefaultAccountManagementPage) app.MapDefaultAccountManagementPage();
        app.MapAdminAccounts();
        if (desktopOAuthEnabled) app.MapDesktopOAuth();
    }

    /// <summary>埋込済みの認証画面・スクリプトだけを読み込む。</summary>
    internal static string ReadPage(string file, AuthApplication? application = null)
    {
        // 静的キャッシュには原文だけを置き、置換後の本文をホスト間で共有しない。
        var content = EmbeddedPages.GetOrAdd(file, static name =>
        {
            using var stream = typeof(PasskeyWeb).Assembly.GetManifestResourceStream("Monetail.Authentication.Pages." + name)!;
            using var reader = new StreamReader(stream);
            return reader.ReadToEnd();
        });
        return application is null ? content :
            content.Replace("{{ApplicationName}}", HtmlEncoder.Default.Encode(application.Name), StringComparison.Ordinal);
    }
}
