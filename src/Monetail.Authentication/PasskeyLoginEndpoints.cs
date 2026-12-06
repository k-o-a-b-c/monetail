using System.Text.Json;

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
        login.MapPost("/options", async (HttpContext http, PasskeyLoginService service) =>
        {
            var request = await AuthJson.ReadAsync<LoginRequest>(http);
            return (await service.BeginAsync(request.TimeZone, http)).ToResponse(FailureMessage);
        });
        login.MapPost("/verify", async Task<IResult> (HttpContext http, PasskeyChallenges<LoginChallenge> challenges, PasskeyLoginService service) =>
        {
            var attempt = await AuthJson.ReadVerificationAsync(http, challenges);
            if (attempt is not { } verification) return AuthProblems.Create(400, FailureMessage);
            return (await service.CompleteAsync(verification.Entry, verification.CredentialJson, http, http.RequestAborted))
                .ToResponse(FailureMessage);
        });
        group.MapGet("/me", (HttpContext http) =>
        {
            var current = (CurrentSession)http.Items[typeof(CurrentSession)]!;
            return Results.Ok(new
            {
                authUserId = AuthAccountId.ForApi(current.Session.AuthUserId), displayName = current.DisplayName,
                isGlobalAdmin = http.User.IsInRole("Admin"),
                expiresAtUtc = current.Session.ExpiresAtUtc,
                verifiedAtUtc = current.Session.VerifiedAtUtc
            });
        }).RequireAuthorization().AddAuthRequestFilter();
        group.MapPost("/logout", async (HttpContext http, PasskeyLoginService service) =>
        {
            await service.LogoutAsync(http, http.RequestAborted);
            return Results.NoContent();
        }).RequireAuthorization().AddAuthRequestFilter();
    }

    private const string FailureMessage = "ログインできませんでした。パスキーでの操作をやり直してください。";

    private sealed record LoginRequest(string? TimeZone);
}
