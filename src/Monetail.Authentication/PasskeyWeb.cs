using System.Text.Encodings.Web;
using System.Text.Json;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Antiforgery;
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
    /// <summary>パスキー検証・セッション認証・CSRF・既知プロキシ・試行回数制限を登録する。</summary>
    public static void AddAuthenticationWeb(this IServiceCollection services, PasskeySettings settings,
        RegistrationSettings registration, DesktopOAuthSettings oauth, AuthApplication application)
    {
        services.AddSingleton(application);
        services.AddSingleton(settings);
        services.AddSingleton(registration);
        services.AddScoped<AuthRequestFilter>();
        services.AddScoped<AdminAccountService>();
        services.AddScoped<AdminAccountProvisioningService>();
        services.AddSingleton<EnrollmentChallenges>();
        services.AddScoped<PasskeyEnrollmentService>();
        services.AddSingleton<SelfRegistrationChallenges>();
        services.AddSingleton<SelfRegistrationAttemptLimiter>();
        services.AddScoped<SelfRegistrationService>();
        services.AddSingleton<LoginChallenges>();
        services.AddScoped<PasskeyLoginService>();
        services.AddSingleton<ReauthenticationChallenges>();
        services.AddScoped<PasskeyReauthenticationService>();
        services.AddSingleton<PasskeyAdditionChallenges>();
        services.AddSingleton<AuthenticationAttemptLimiter>();
        services.AddScoped<PasskeyManagementService>();
        services.AddScoped<IAuthorizationHandler, RecentPasskeyHandler>();
        services.AddScoped<SessionCookieEvents>();
        services.AddScoped<SessionValidator>();
        services.AddAuthentication(application.RequestScheme)
            .AddPolicyScheme(application.RequestScheme, null, options => options.ForwardDefaultSelector = http =>
                !string.IsNullOrEmpty(http.Request.Headers.Authorization)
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
            .AddPolicy(RecentPasskeyRequirement.PolicyName, policy => policy.AddAuthenticationSchemes(application.RequestScheme)
                .RequireAuthenticatedUser().AddRequirements(new RecentPasskeyRequirement()));
        services.AddScoped<IPasskeyHandler<AuthUser>, PasskeyHandler<AuthUser>>();
        services.AddDataProtection().SetApplicationName(application.DataProtectionName)
            .PersistKeysToFileSystem(new DirectoryInfo(settings.DataProtectionKeysPath));
        services.AddAntiforgery(options =>
        {
            options.HeaderName = "X-CSRF-TOKEN";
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
        services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            // IP枠はOAuthの早期応答も数えられる共通処理で確認する。ここでは同じ要求を重ねて数えない。
            options.AddPolicy("passkey-authentication", _ => RateLimitPartition.GetNoLimiter("authentication-counted"));
        });
        services.AddDesktopOAuth(oauth, settings, application);
    }

    /// <summary>認証・管理・追加保護経路のHTTPS境界と、保護APIの既定認証を構成する。</summary>
    public static void MapAuthenticationWeb(this WebApplication app, params string[] additionalProtectedPaths)
    {
        var settings = app.Services.GetRequiredService<PasskeySettings>();
        var application = app.Services.GetRequiredService<AuthApplication>();
        bool IsProtected(PathString path) => path.StartsWithSegments("/auth") || path.StartsWithSegments("/admin") ||
            DesktopOAuth.IsPath(path) || additionalProtectedPaths.Any(prefix => path.StartsWithSegments(prefix));
        app.UseForwardedHeaders();
        app.Use(async (http, next) =>
        {
            if (IsProtected(http.Request.Path))
            {
                http.Response.Headers.CacheControl = "no-store";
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
                    // Cookie要求のOriginは従来どおり先に確認し、Bearer候補だけを認証後の判定へ回す。
                    if (http.Request.Path != "/connect/token" &&
                        string.IsNullOrEmpty(http.Request.Headers.Authorization) &&
                        http.Request.Headers.Origin != settings.Origin.GetLeftPart(UriPartial.Authority))
                    {
                        http.Response.StatusCode = 403;
                        return;
                    }
                    if (!AuthHttpBoundary.IsEncoded(http.Request))
                    {
                        if (http.Request.ContentLength > AuthHttpBoundary.RequestLimit)
                        {
                            http.Response.StatusCode = StatusCodes.Status413PayloadTooLarge;
                            return;
                        }
                        var size = http.Features.Get<IHttpMaxRequestBodySizeFeature>();
                        if (size is { IsReadOnly: false }) size.MaxRequestBodySize = AuthHttpBoundary.RequestLimit;
                    }
                }
            }
            await next(http);
        });
        app.UseRouting();
        app.Use((http, next) => http.RequestServices.GetRequiredService<AuthenticationAttemptLimiter>().InvokeAsync(http, next));
        app.Use(SelfRegistrationEndpoints.Boundary);
        // OAuth標準処理が早期終了する要求も、認証API共通のIP枠と保存先の検証を通す。
        app.UseWhen(http => DesktopOAuth.IsPath(http.Request.Path), branch =>
        {
            branch.Use(DesktopOAuth.StoreBoundary);
            branch.Use(AuthHttpBoundary.RejectEncodedOAuthAsync);
        });
        app.UseAuthentication();
        app.Use(async (http, next) =>
        {
            var protectedPath = IsProtected(http.Request.Path);
            var write = HttpMethods.IsPost(http.Request.Method) || HttpMethods.IsDelete(http.Request.Method) ||
                HttpMethods.IsPut(http.Request.Method) || HttpMethods.IsPatch(http.Request.Method);
            if (protectedPath && write && http.Request.Path != "/connect/token" &&
                (PasskeyEnrollmentEndpoints.IsEndpoint(http) || http.User.Identity?.AuthenticationType != application.BearerScheme) &&
                http.Request.Headers.Origin != settings.Origin.GetLeftPart(UriPartial.Authority))
            {
                http.Response.StatusCode = 403;
                return;
            }
            await next(http);
        });
        // Cookie／Bearerを検証してから、確定したアカウント単位の回数制限を判定する。
        app.UseRateLimiter();
        app.Use(async (http, next) =>
        {
            if (http.GetEndpoint()?.Metadata.GetMetadata<Microsoft.AspNetCore.Authorization.IAllowAnonymous>() is null &&
                http.Items.TryGetValue(SessionCookieEvents.FailureKey, out var failure))
            {
                http.Response.StatusCode = (int)failure!;
                return;
            }
            await next(http);
        });
        app.UseAuthorization();
        app.Use(AuthHttpBoundary.RejectEncodedAuthAsync);
        app.MapGet("/auth/csrf", (HttpContext http, IAntiforgery csrf) =>
            Results.Ok(new { token = csrf.GetAndStoreTokens(http).RequestToken })).AllowAnonymous();
        app.MapPasskeyEnrollment();
        app.MapSelfRegistration();
        app.MapPasskeyLogin();
        app.MapPasskeyReauthentication();
        app.MapPasskeyManagement();
        app.MapAdminAccounts();
        app.MapDesktopOAuth();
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
