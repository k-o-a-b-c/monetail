namespace Monetail.Authentication;

/// <summary>ログイン中の本人だけが使えるパスキー再確認のHTTP受付を構成する。</summary>
internal static class PasskeyReauthenticationEndpoints
{
    /// <summary>再確認の開始・検証に、既存セッション・CSRF・共通の試行回数制限を要求する。</summary>
    public static void MapPasskeyReauthentication(this WebApplication app)
    {
        var group = app.MapGroup("/auth/reauthentication").RequireBrowserSession()
            .AddAuthRequestFilter().WithMetadata(new AuthenticationAttemptLimit());
        group.MapPost("/options", async (HttpContext http, PasskeyReauthenticationService service, PasskeyChallenges<ReauthenticationChallenge> challenges) =>
            challenges.Issue(http, await service.BeginAsync(http.GetCurrentSession(), http, http.RequestAborted), FailureMessage));
        group.MapPost("/verify", async Task<IResult> (HttpContext http, PasskeyChallenges<ReauthenticationChallenge> challenges, PasskeyReauthenticationService service) =>
        {
            var attempt = await AuthJson.ReadVerificationAsync(http, challenges);
            if (attempt is not { } verification) return AuthProblems.Create(400, FailureMessage);
            return (await service.CompleteAsync(verification.Entry, verification.CredentialJson, http.GetCurrentSession(), http, http.RequestAborted))
                .ToResponse(FailureMessage);
        })
            .WithMetadata(new AuthJsonBody());
    }

    private const string FailureMessage = "本人確認を完了できませんでした。もう一度お試しください。";
}
