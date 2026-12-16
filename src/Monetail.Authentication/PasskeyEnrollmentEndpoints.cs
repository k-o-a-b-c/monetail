using System.Text.Json.Serialization;

namespace Monetail.Authentication;

/// <summary>登録リンクによるパスキー登録のHTTP受付と標準画面を提供する。</summary>
internal static class PasskeyEnrollmentEndpoints
{
    /// <summary>標準の招待・自己登録画面とスクリプトを登録する。</summary>
    internal static void MapDefaultPasskeyEnrollmentPages(this WebApplication app)
    {
        var group = app.MapGroup("/auth").AllowAnonymous();
        group.MapGet("/enroll", (AuthApplication application) => Results.Content(PasskeyWeb.ReadPage("Enrollment.html", application), "text/html; charset=utf-8"));
        group.MapGet("/register", IResult (RegistrationSettings settings, AuthApplication application) => settings.Mode == RegistrationMode.Public
            ? Results.Content(PasskeyWeb.ReadPage("Enrollment.html", application).Replace("data-registration=\"invitation\"", "data-registration=\"public\""), "text/html; charset=utf-8")
            : Results.StatusCode(403));
        group.MapGet("/enroll.js", () => Results.Content(PasskeyWeb.ReadPage("Enrollment.js"), "text/javascript; charset=utf-8"));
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
