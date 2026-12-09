using System.Text.Json.Serialization;

namespace Monetail.Authentication;

/// <summary>登録画面と、登録リンクによるパスキー登録のHTTP受付を接続する。</summary>
internal static class PasskeyEnrollmentEndpoints
{
    /// <summary>登録用の経路だけを未認証で公開し、POSTにはCSRF検証を付ける。</summary>
    public static void MapPasskeyEnrollment(this WebApplication app)
    {
        var group = app.MapGroup("/auth").AllowAnonymous();
        group.MapGet("/enroll", (AuthApplication application) => Results.Content(PasskeyWeb.ReadPage("Enrollment.html", application), "text/html; charset=utf-8"));
        group.MapGet("/register", IResult (RegistrationSettings settings, AuthApplication application) => settings.Mode == RegistrationMode.Public
            ? Results.Content(PasskeyWeb.ReadPage("Enrollment.html", application).Replace("data-registration=\"invitation\"", "data-registration=\"public\""), "text/html; charset=utf-8")
            : Results.StatusCode(403));
        group.MapGet("/enroll.js", () => Results.Content(PasskeyWeb.ReadPage("Enrollment.js"), "text/javascript; charset=utf-8"));
        var enrollment = group.MapGroup("/enrollment").AllowBrowser().AddAuthRequestFilter()
            .RequireRateLimiting("passkey-authentication").WithMetadata(new RequiresSignedOutBrowser(), new AuthJsonBody());
        enrollment.MapPost("/options", async (HttpContext http, PasskeyEnrollmentService service, PasskeyChallenges<EnrollmentChallenge> challenges) =>
        {
            var (request, failure) = await AuthJson.ReadAsync<EnrollmentRequest>(http);
            if (request is null) return failure!;
            return challenges.Issue(http, await service.BeginAsync(request.Token, request.DisplayName, http, http.RequestAborted), FailureMessage);
        });
        enrollment.MapPost("/verify", async Task<IResult> (HttpContext http, PasskeyChallenges<EnrollmentChallenge> challenges, PasskeyEnrollmentService service) =>
        {
            var (attempt, failure) = await AuthJson.ReadVerificationAsync(http, challenges);
            if (attempt is not { } verification) return failure ?? AuthProblems.Create(400, FailureMessage);
            return (await service.CompleteAsync(verification.Entry, verification.CredentialJson, http, http.RequestAborted))
                .ToResponse(FailureMessage);
        });
    }

    private const string FailureMessage = "登録を完了できませんでした。招待リンクを確認し、必要なら発行者へ連絡してください。";

    private sealed record EnrollmentRequest([property: JsonRequired] string Token, string? DisplayName);
}
