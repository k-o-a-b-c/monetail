using System.Text.Json.Serialization;

namespace Monetail.Authentication;

/// <summary>既存認証境界の内側へ、公開モード限定の匿名自己登録だけを追加する。</summary>
internal static class SelfRegistrationEndpoints
{
    /// <summary>JSONのモデル結合前にモードと開始枠を判定し、形式不正も開始試行へ含める。</summary>
    public static async Task Boundary(HttpContext http, RequestDelegate next)
    {
        var operation = http.GetEndpoint()?.Metadata.GetMetadata<RegistrationOperation>();
        if (operation is not null)
        {
            if (http.RequestServices.GetRequiredService<RegistrationSettings>().Mode != RegistrationMode.Public)
            {
                http.Response.StatusCode = StatusCodes.Status403Forbidden;
                return;
            }
            if (operation.StartsRegistration &&
                !http.RequestServices.GetRequiredService<AuthenticationAttemptLimiter>().TryAcquireSelfRegistration(http))
                return;
        }
        await next(http);
    }

    public static void MapSelfRegistration(this WebApplication app)
    {
        var group = app.MapGroup("/auth/self-registration").AllowBrowser().AddAuthRequestFilter()
            .RequireRateLimiting("passkey-authentication").WithMetadata(new RequiresSignedOutBrowser(), new AuthJsonBody());
        group.MapPost("/options", async (HttpContext http, SelfRegistrationService service, PasskeyChallenges<SelfRegistrationChallenge> challenges) =>
        {
            var (request, failure) = await AuthJson.ReadAsync<SelfRegistrationRequest>(http);
            if (request is null) return failure!;
            return challenges.Issue(http, await service.BeginAsync(request.DisplayName, http), FailureMessage);
        }).WithMetadata(new RegistrationOperation(true));
        group.MapPost("/verify", async Task<IResult> (HttpContext http, PasskeyChallenges<SelfRegistrationChallenge> challenges, SelfRegistrationService service) =>
        {
            var (attempt, failure) = await AuthJson.ReadVerificationAsync(http, challenges);
            if (attempt is not { } verification) return failure ?? AuthProblems.Create(400, FailureMessage);
            return (await service.CompleteAsync(verification.Entry, verification.CredentialJson, http, http.RequestAborted))
                .ToResponse(FailureMessage);
        })
            .WithMetadata(new RegistrationOperation(false));
    }

    private sealed record RegistrationOperation(bool StartsRegistration);
    private sealed record SelfRegistrationRequest([property: JsonRequired] string DisplayName);

    private const string FailureMessage = "登録を完了できませんでした。入力を確認し、登録操作をやり直してください。";
}
