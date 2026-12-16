using System.Text.Encodings.Web;
using System.Text.Json;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http.Features;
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

    /// <summary>ホストの構成から認証設定を読み込み、デスクトップOAuthを含むWeb認証を登録する。</summary>
    public static void AddAuthenticationWeb(this IServiceCollection services, IConfiguration configuration, AuthApplication application) =>
        services.AddAuthenticationWeb(configuration, application, enableDesktopOAuth: true);

    /// <summary>ブラウザー専用ホストはデスクトップOAuthを登録しない構成を選べる。</summary>
    public static void AddAuthenticationWeb(this IServiceCollection services, IConfiguration configuration,
        AuthApplication application, bool enableDesktopOAuth)
    {
        var registration = RegistrationSettings.Read(configuration);
        var passkeys = PasskeySettings.Read(configuration);
        var oauth = enableDesktopOAuth ? DesktopOAuthSettings.Read(configuration) : null;
        ConfigureAuthenticationWeb(services, passkeys, registration, oauth, application);
    }

    /// <summary>検証済みの設定でWeb認証を登録する。デスクトップOAuthが無効ならCookie認証のみを公開する。</summary>
    private static void ConfigureAuthenticationWeb(IServiceCollection services, PasskeySettings settings,
        RegistrationSettings registration, DesktopOAuthSettings? oauth, AuthApplication application)
    {
        if (oauth is not null && string.IsNullOrWhiteSpace(application.OAuthScope))
            throw new InvalidOperationException("デスクトップOAuthを有効にするにはアプリのOAuthスコープを指定してください。");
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
        services.AddAuthentication(application.RequestScheme)
            .AddPolicyScheme(application.RequestScheme, null, options => options.ForwardDefaultSelector = http =>
                http.Request.Headers.ContainsKey("Authorization")
                    ? application.BearerScheme : application.CookieScheme)
            .AddCookie(application.CookieScheme, options =>
        {
            options.Cookie.Name = application.CookieName("Session");
            options.Cookie.SecurePolicy = CookieSecurePolicy.Always;
            options.Cookie.HttpOnly = true;
            options.Cookie.SameSite = SameSiteMode.Lax;
            options.Cookie.Path = "/";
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
        services.AddScoped<IPasskeyHandler<AuthUser>, PasskeyHandler<AuthUser>>();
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
            options.Cookie.Name = application.CookieName("Csrf");
            options.Cookie.SecurePolicy = CookieSecurePolicy.Always;
            options.Cookie.HttpOnly = true;
            options.Cookie.SameSite = SameSiteMode.Lax;
            options.Cookie.Path = "/";
        });
        services.Configure<IdentityPasskeyOptions>(options =>
        {
            options.ServerDomain = settings.RpId;
            options.UserVerificationRequirement = "required";
            options.ResidentKeyRequirement = "required";
            options.AttestationConveyancePreference = "none";
            options.ValidateOrigin = context => ValueTask.FromResult(!context.CrossOrigin &&
                string.Equals(context.Origin, settings.Origin.GetLeftPart(UriPartial.Authority), StringComparison.Ordinal));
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
        if (oauth is not null)
            services.AddDesktopOAuth(oauth, settings, application);
        else
            services.AddAuthentication().AddScheme<AuthenticationSchemeOptions, DisabledBearerHandler>(application.BearerScheme, _ => { });
    }

    private static void AddChallenges<T>(IServiceCollection services, AuthApplication application, string cookie) =>
        services.AddSingleton(provider => new PasskeyChallenges<T>(provider.GetRequiredService<TimeProvider>(),
            application.CookieName(cookie)));

    /// <summary>認証・管理・追加保護経路のHTTPS境界を構成し、追加経路にも既定の64 KiB上限を適用する。</summary>
    public static void MapAuthenticationWeb(this WebApplication app, params string[] additionalProtectedPaths) =>
        app.MapAuthenticationWeb(DefaultAdditionalRequestBodyLimit, additionalProtectedPaths);

    /// <summary>追加保護経路で非圧縮の書込要求に適用する本文上限をバイトで指定する。</summary>
    /// <remarks>認証・管理・OAuth経路の上限は変更しない。圧縮本文の上限はホストの展開処理が適用する。</remarks>
    public static void MapAuthenticationWeb(this WebApplication app, int additionalRequestBodyLimit,
        params string[] additionalProtectedPaths) =>
        app.MapAuthenticationWeb(mapDefaultEnrollmentPages: true, additionalRequestBodyLimit, additionalProtectedPaths);

    /// <summary>認証APIを登録し、標準の招待・自己登録画面を配信するか選択する。</summary>
    /// <remarks>標準画面を省くホストは、既存の招待URLに対応する画面を自身で登録する。</remarks>
    public static void MapAuthenticationWeb(this WebApplication app, bool mapDefaultEnrollmentPages,
        int additionalRequestBodyLimit = DefaultAdditionalRequestBodyLimit, params string[] additionalProtectedPaths) =>
        app.MapAuthenticationWeb(mapDefaultEnrollmentPages, mapDefaultAccountManagementPage: true,
            additionalRequestBodyLimit, additionalProtectedPaths);

    /// <summary>認証・管理APIと、ホストが選んだ標準の登録画面・管理画面を登録する。</summary>
    public static void MapAuthenticationWeb(this WebApplication app, bool mapDefaultEnrollmentPages,
        bool mapDefaultAccountManagementPage, int additionalRequestBodyLimit = DefaultAdditionalRequestBodyLimit,
        params string[] additionalProtectedPaths)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(additionalRequestBodyLimit);
        var settings = app.Services.GetRequiredService<PasskeySettings>();
        var desktopOAuthEnabled = app.Services.GetService<DesktopOAuthSettings>() is not null;
        bool IsDesktopOAuthPath(PathString path) => desktopOAuthEnabled && DesktopOAuth.IsPath(path);
        app.UseForwardedHeaders();
        app.UseWhen(http => settings.Matches(http.Request), branch => branch.UseHsts());
        app.Use(async (http, next) =>
        {
            var path = http.Request.Path;
            var oauthPath = IsDesktopOAuthPath(path);
            var authPath = path.StartsWithSegments("/auth") || path.StartsWithSegments("/admin") || oauthPath;
            if (authPath || additionalProtectedPaths.Any(prefix => path.StartsWithSegments(prefix)))
            {
                // 標準認証処理が応答を作った後にも、保護対象のキャッシュ契約を適用する。
                http.Response.OnStarting(static state =>
                {
                    ((HttpResponse)state).Headers.CacheControl = "no-store";
                    return Task.CompletedTask;
                }, http.Response);
                http.Response.Headers["Referrer-Policy"] = "no-referrer";
                http.Response.Headers["X-Content-Type-Options"] = "nosniff";
                http.Response.Headers["Content-Security-Policy"] = "default-src 'none'; script-src 'self'; connect-src 'self'; style-src 'unsafe-inline'; base-uri 'none'; form-action 'none'; frame-ancestors 'none'";
                http.Response.Headers["Permissions-Policy"] = "publickey-credentials-create=(self), publickey-credentials-get=(self)";
                if (!settings.Matches(http.Request))
                {
                    http.Response.StatusCode = StatusCodes.Status400BadRequest;
                    return;
                }
                if (HttpMethods.IsPost(http.Request.Method) || HttpMethods.IsDelete(http.Request.Method) ||
                    HttpMethods.IsPut(http.Request.Method) || HttpMethods.IsPatch(http.Request.Method))
                {
                    // Authorizationのある要求はCookie認証へ切り替わらない。OAuthは固有の検証を使う。
                    if (!oauthPath && !http.Request.Headers.ContainsKey("Authorization") &&
                        !(await http.RequestServices.GetRequiredService<ICsrfProtection>().ValidateAsync(http)).IsAllowed)
                    {
                        http.Response.StatusCode = StatusCodes.Status403Forbidden;
                        return;
                    }
                    if (!AuthHttpBoundary.IsEncoded(http.Request))
                    {
                        var requestLimit = authPath ? AuthHttpBoundary.RequestLimit : additionalRequestBodyLimit;
                        if (http.Request.ContentLength > requestLimit)
                        {
                            http.Response.StatusCode = StatusCodes.Status413PayloadTooLarge;
                            return;
                        }
                        var size = http.Features.Get<IHttpMaxRequestBodySizeFeature>();
                        if (size is { IsReadOnly: false }) size.MaxRequestBodySize = requestLimit;
                    }
                }
            }
            await next(http);
        });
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
            app.UseWhen(http => IsDesktopOAuthPath(http.Request.Path), branch =>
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
                http.Items.ContainsKey(SessionCookieEvents.StoreFailureKey))
            {
                http.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
                return;
            }
            await next(http);
        });
        app.UseAuthorization();
        app.Use(AuthHttpBoundary.ValidateAuthAsync);
        app.MapGet("/auth/csrf", (HttpContext http, IAntiforgery csrf) =>
            Results.Ok(new { token = csrf.GetAndStoreTokens(http).RequestToken })).AllowBrowser();
        app.MapPasskeyEnrollment();
        if (mapDefaultEnrollmentPages) app.MapDefaultPasskeyEnrollmentPages();
        app.MapSelfRegistration();
        // ログイン画面を差し替えるホストでも、登録・管理画面が使う共有スクリプトは配信する。
        app.MapGet("/auth/passkey-client.js", (AuthApplication application) => Results.Content(PasskeyWeb.ReadPage("PasskeyClient.js")
            .Replace("/* additional-return-path */ null", JsonSerializer.Serialize(application.AdditionalReturnPath), StringComparison.Ordinal), "text/javascript; charset=utf-8")).AllowAnonymous();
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
        using var stream = typeof(PasskeyWeb).Assembly.GetManifestResourceStream("Monetail.Authentication.Pages." + file)!;
        using var reader = new StreamReader(stream);
        var content = reader.ReadToEnd();
        return application is null ? content :
            content.Replace("{{ApplicationName}}", HtmlEncoder.Default.Encode(application.Name), StringComparison.Ordinal);
    }
}
