using System.Text.Json;
using Microsoft.AspNetCore.Authentication;

namespace Monetail.Authentication;

/// <summary>ログイン画面・パスキー認証・本人情報・ログアウトのHTTP受付を構成する。</summary>
internal static class PasskeyLoginEndpoints
{
    /// <summary>認証開始は公開し、本人情報とログアウトには有効なセッションを要求する。</summary>
    public static void MapPasskeyLogin(this WebApplication app)
    {
        var group = app.MapGroup("/auth");
        group.MapGet("/login", (RegistrationSettings settings, AuthApplication application) => Results.Content(PasskeyWeb.ReadPage("Login.html", application)
            .Replace("<!--registration-entry-->", settings.Mode == RegistrationMode.Public
                ? "<p><a id=\"registration-link\" href=\"/auth/register\">新規登録</a></p>" : ""), "text/html; charset=utf-8")).AllowAnonymous();
        group.MapGet("/passkey-client.js", (AuthApplication application) => Results.Content(PasskeyWeb.ReadPage("PasskeyClient.js")
            .Replace("/* additional-return-path */ null", JsonSerializer.Serialize(application.AdditionalReturnPath), StringComparison.Ordinal), "text/javascript; charset=utf-8")).AllowAnonymous();
        group.MapGet("/login.js", () => Results.Content(PasskeyWeb.ReadPage("Login.js"), "text/javascript; charset=utf-8")).AllowAnonymous();
        var login = group.MapGroup("/login").AllowBrowser().AddAuthRequestFilter()
            .RequireRateLimiting("passkey-authentication").WithMetadata(new RequiresSignedOutBrowser(), new AuthJsonBody());
        login.MapPost("/options", async (HttpContext http, PasskeyLoginService service, PasskeyChallenges<LoginChallenge> challenges) =>
        {
            var (request, failure) = await AuthJson.ReadAsync<LoginRequest>(http);
            if (request is null) return failure!;
            return challenges.Issue(http, await service.BeginAsync(request.TimeZone, http), FailureMessage);
        });
        login.MapPost("/verify", async Task<IResult> (HttpContext http, PasskeyChallenges<LoginChallenge> challenges,
            PasskeyLoginService service, AuthApplication application, ILogger<PasskeyLoginService> logger) =>
        {
            var (attempt, failure) = await AuthJson.ReadVerificationAsync(http, challenges);
            if (attempt is not { } verification) return failure ?? AuthProblems.Create(400, FailureMessage);
            var (status, issued) = await service.CompleteAsync(verification.Entry, verification.CredentialJson, http, http.RequestAborted);
            if (issued is not null)
            {
                var session = issued.Session;
                await http.SignInAsync(application.CookieScheme, SessionCookieEvents.Principal(application, session.AuthUserId, issued.Id),
                    new AuthenticationProperties
                    {
                        IsPersistent = true, AllowRefresh = false,
                        IssuedUtc = session.CreatedAtUtc, ExpiresUtc = session.ExpiresAtUtc
                    });
                logger.LogInformation("ログインしました。認証ID={AuthUserId} 日時={OccurredAtUtc} 結果=成功",
                    session.AuthUserId, new DateTimeOffset(session.CreatedAtUtc));
            }
            return new PasskeyResult(status).ToResponse(FailureMessage);
        });
        group.MapGet("/me", (HttpContext http) =>
        {
            var current = http.GetCurrentSession();
            return Results.Ok(new
            {
                authUserId = AuthAccountId.ForApi(current.Session.AuthUserId), displayName = current.DisplayName,
                isGlobalAdmin = http.User.IsInRole(SessionValidator.AdminRole),
                expiresAtUtc = current.Session.ExpiresAtUtc,
                verifiedAtUtc = current.Session.VerifiedAtUtc
            });
        }).RequireAuthorization().AddAuthRequestFilter();
        group.MapPost("/logout", async (HttpContext http, SessionService sessions, AuthApplication application,
            TimeProvider time, ILogger<PasskeyLoginService> logger) =>
        {
            var current = http.GetCurrentSession();
            await sessions.RevokeAsync(current, http.RequestAborted);
            if (http.User.Identity?.AuthenticationType == application.CookieScheme)
                await http.SignOutAsync(application.CookieScheme);
            logger.LogInformation("ログアウトしました。認証ID={AuthUserId} 日時={OccurredAtUtc} 結果=成功",
                current.Session.AuthUserId, time.GetUtcNow());
            return Results.NoContent();
        }).RequireAuthorization().AddAuthRequestFilter();
    }

    private const string FailureMessage = "ログインできませんでした。パスキーでの操作をやり直してください。";

    private sealed record LoginRequest(string? TimeZone);
}
