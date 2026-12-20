using System.Text.Json.Serialization;

namespace Monetail.Authentication;

/// <summary>登録リンクによるパスキー登録のHTTP受付と標準画面を提供する。</summary>
internal static class PasskeyEnrollmentEndpoints
{
    private const string DisplayNameFields = """
        <label for="display-name">表示名</label>
        <input id="display-name" type="text" required autocomplete="nickname" aria-describedby="name-error">
        <p id="name-error" role="alert"></p>
        """;

    /// <summary>標準の招待・自己登録・緊急復旧画面と共通スクリプトを登録する。</summary>
    internal static void MapDefaultPasskeyEnrollmentPages(this WebApplication app)
    {
        var group = app.MapGroup("/auth").AllowAnonymous();
        group.MapGet("/enroll", (AuthApplication application) => RegistrationPage(application, "invitation"));
        group.MapGet("/recover", (AuthApplication application) => RegistrationPage(application, "recovery"));
        group.MapGet("/register", IResult (RegistrationSettings settings, AuthApplication application) => settings.Mode == RegistrationMode.Public
            ? RegistrationPage(application, "public")
            : Results.StatusCode(403));
        group.MapGet("/enroll.js", () => Results.Content(PasskeyWeb.ReadPage("Enrollment.js"), "text/javascript; charset=utf-8"));
    }

    private static IResult RegistrationPage(AuthApplication application, string mode)
    {
        var recovery = mode == "recovery";
        var html = PasskeyWeb.ReadPage("Enrollment.html", application)
            .Replace("{{RegistrationMode}}", mode, StringComparison.Ordinal)
            .Replace("{{RegistrationHeading}}", recovery ? "パスキーの再登録" : "新規登録", StringComparison.Ordinal)
            .Replace("<!-- display-name-fields -->", recovery ? "" : DisplayNameFields, StringComparison.Ordinal);
        return Results.Content(html, "text/html; charset=utf-8");
    }

    /// <summary>招待登録のPOST経路を未認証で公開し、CSRF検証を付ける。</summary>
    internal static void MapPasskeyEnrollment(this WebApplication app)
    {
        var group = app.MapGroup("/auth").AllowAnonymous();
        var enrollment = group.MapGroup("/enrollment").AllowBrowser().AddAuthRequestFilter()
            .WithMetadata(new AuthenticationAttemptLimit(), new RequiresSignedOutBrowser(), new AuthJsonBody());
        enrollment.MapPost("/options", async (HttpContext http, PasskeyEnrollmentService service, PasskeyChallenges<EnrollmentChallenge> challenges) =>
        {
            var request = await AuthJson.ReadAsync<EnrollmentRequest>(http);
            return challenges.Issue(http, await service.BeginAsync(request.Token, request.DisplayName, http, http.RequestAborted), FailureMessage);
        });
        enrollment.MapPost("/verify", async Task<IResult> (HttpContext http, PasskeyChallenges<EnrollmentChallenge> challenges, PasskeyEnrollmentService service) =>
        {
            var attempt = await AuthJson.ReadVerificationAsync(http, challenges);
            if (attempt is not { } verification) return AuthProblems.Create(400, FailureMessage);
            return (await service.CompleteAsync(verification.Entry, verification.CredentialJson, http, http.RequestAborted))
                .ToResponse(FailureMessage);
        });
    }

    private const string FailureMessage = "登録を完了できませんでした。招待リンクを確認し、必要なら発行者へ連絡してください。";

    private sealed record EnrollmentRequest([property: JsonRequired] string Token, string? DisplayName);
}
