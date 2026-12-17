using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Authentication;

namespace Monetail.Authentication;

/// <summary>本人のパスキー一覧・追加・名前変更・削除に必要なHTTP受付を構成する。</summary>
internal static class PasskeyManagementEndpoints
{
    private const int MaximumNameLength = 100;

    /// <summary>一覧にはログイン、追加・名前変更・削除には直近の本人確認とCSRFを要求する。</summary>
    public static void MapPasskeyManagement(this WebApplication app)
    {
        var group = app.MapGroup("/auth/passkeys").RequireBrowserSession();
        group.MapGet("", (HttpContext http, PasskeyManagementService service) => service.ListAsync(http.GetCurrentSession(), http.RequestAborted))
            .AddAuthRequestFilter();
        var writes = group.MapGroup("").RequireAuthorization(PasskeyWeb.RecentPasskeyPolicyName)
            .AddAuthRequestFilter().WithMetadata(new AuthenticationAttemptLimit());
        writes.MapPost("/options", async (HttpContext http, PasskeyManagementService service, PasskeyChallenges<PasskeyAdditionChallenge> challenges) =>
            challenges.Issue(http, await service.BeginAsync(http.GetCurrentSession(), http, http.RequestAborted), FailureMessage));
        writes.MapPost("/verify", async Task<IResult> (HttpContext http, PasskeyChallenges<PasskeyAdditionChallenge> challenges, PasskeyManagementService service) =>
        {
            var attempt = await AuthJson.ReadVerificationAsync(http, challenges);
            if (attempt is not { } verification) return AuthProblems.Create(400, FailureMessage);
            return (await service.CompleteAsync(verification.Entry, verification.CredentialJson, http.GetCurrentSession(), http, http.RequestAborted))
                .ToResponse(FailureMessage);
        })
            .WithMetadata(new AuthJsonBody());
        writes.MapPatch("/{id}", async (string id, HttpContext http, PasskeyManagementService service) =>
        {
            var request = await AuthJson.ReadAsync<RenameRequest>(http);
            if (AuthText.Normalize(request.Name) is not { Length: <= MaximumNameLength } name)
                return AuthProblems.Create(400,
                    FormattableString.Invariant($"パスキー名は1〜{MaximumNameLength}文字で入力してください。"), "name");
            return await service.RenameAsync(id, name, http.GetCurrentSession(), http.RequestAborted) switch
            {
                PasskeyRenameResult.Renamed => Results.NoContent(),
                PasskeyRenameResult.NotFound => AuthProblems.Create(404, "パスキーを確認できません。"),
                _ => Rejected()
            };
        }).WithMetadata(new AuthJsonBody());
        writes.MapDelete("/{id}", async (string id, HttpContext http, PasskeyManagementService service, AuthApplication application) =>
        {
            var result = await service.RemoveAsync(id, http.GetCurrentSession(), http.RequestAborted);
            if (result == PasskeyRemovalResult.Removed)
            {
                await http.SignOutAsync(application.CookieScheme);
                return Results.NoContent();
            }
            return result switch
            {
                PasskeyRemovalResult.NotFound => AuthProblems.Create(404, "パスキーを確認できません。"),
                PasskeyRemovalResult.LastPasskey => AuthProblems.Create(409, "最後のパスキーは削除できません。"),
                _ => Rejected()
            };
        });
    }

    private const string FailureMessage = "操作を完了できませんでした。本人確認をやり直してから操作してください。";

    private static IResult Rejected() => AuthProblems.Create(403, FailureMessage);

    private sealed record RenameRequest([property: JsonRequired] string Name);
}
