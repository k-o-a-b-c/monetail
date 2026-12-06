using System.Text.Json.Serialization;

namespace Monetail.Authentication.Accounts;

/// <summary>全体管理者によるアカウント一覧・新規発行・登録リンク再発行を受け付ける。</summary>
internal static class AdminAccountEndpoints
{
    /// <summary>現在のAdminロールを要求し、発行には直近の本人確認とCSRFも要求する。</summary>
    public static void MapAdminAccounts(this WebApplication app)
    {
        app.MapGet("/admin/account-management", (AuthApplication application) => Results.Content(PasskeyWeb.ReadPage("AdminAccounts.html", application), "text/html; charset=utf-8"))
            .RequireBrowserSession(AuthRequestEndpoints.GlobalAdminPolicy).AddAuthRequestFilter();
        app.MapGet("/admin/account-management.js", () => Results.Content(PasskeyWeb.ReadPage("AdminAccounts.js"), "text/javascript; charset=utf-8"))
            .RequireBrowserSession(AuthRequestEndpoints.GlobalAdminPolicy).AddAuthRequestFilter();
        app.MapPatch("/admin/accounts/{id}/admin-note", async Task<IResult> (string id, HttpContext http, AdminAccountProvisioningService service) =>
        {
            var request = await AuthJson.ReadAsync<UpdateNoteRequest>(http);
            var note = AuthText.Normalize(request.AdminNote);
            if (note?.Length > AccountAdminNote.MaxLength) return InvalidNote();
            return await service.UpdateNoteAsync(id, note, http, http.RequestAborted) switch
            {
                AccountNoteUpdateStatus.Updated => Results.NoContent(),
                AccountNoteUpdateStatus.NotFound => Results.NotFound(),
                _ => Results.StatusCode(403)
            };
        }).WithMetadata(new AuthJsonBody()).RequireBrowserSession(AuthRequestEndpoints.GlobalAdminPolicy)
            .RequireAuthorization(RecentPasskeyRequirement.PolicyName).AddAuthRequestFilter()
            .RequireRateLimiting("passkey-authentication");
        app.MapDelete("/admin/accounts/{id}/enrollment-invitation", async Task<IResult> (string id, HttpContext http, AdminAccountProvisioningService service) =>
        {
            var status = await service.CancelInvitationAsync(id, http, http.RequestAborted);
            return status switch
            {
                EnrollmentInvitationReissueStatus.Issued => Results.NoContent(),
                _ => Results.StatusCode(403)
            };
        }).RequireBrowserSession(AuthRequestEndpoints.GlobalAdminPolicy)
            .RequireAuthorization(RecentPasskeyRequirement.PolicyName).AddAuthRequestFilter()
            .RequireRateLimiting("passkey-authentication");
        app.MapGet("/admin/accounts", (HttpContext http, AdminAccountService service) => service.ListAsync(http.RequestAborted))
            .RequireBrowserSession(AuthRequestEndpoints.GlobalAdminPolicy)
            .AddAuthRequestFilter();
        app.MapPost("/admin/accounts", async Task<IResult> (HttpContext http, AdminAccountProvisioningService service) =>
        {
            var request = await AuthJson.ReadAsync<CreateAccountRequest>(http);
            var note = AuthText.Normalize(request.AdminNote);
            if (request.RequestId == Guid.Empty) return AuthProblems.Create(400, "要求IDを指定してください。");
            if (note?.Length > AccountAdminNote.MaxLength) return InvalidNote();
            var result = await service.CreateAsync(request.RequestId, http, http.RequestAborted, note);
            return result.Status switch
            {
                AccountCreationStatus.Created => Results.Json(result.Response, statusCode: 201),
                AccountCreationStatus.Replayed => Results.Ok(result.Response),
                AccountCreationStatus.RequestConflict => AuthProblems.Create(409, "この要求IDは別の発行操作で使用済みです。"),
                _ => AuthProblems.Create(403, "操作を完了できませんでした。本人確認をやり直してください。")
            };
        }).WithMetadata(new AuthJsonBody()).RequireBrowserSession(AuthRequestEndpoints.GlobalAdminPolicy)
            .RequireAuthorization(RecentPasskeyRequirement.PolicyName).AddAuthRequestFilter()
            .RequireRateLimiting("passkey-authentication");
        app.MapPost("/admin/accounts/{id}/enrollment-invitation", async Task<IResult> (string id, HttpContext http, AdminAccountProvisioningService service) =>
        {
            var result = await service.ReissueInvitationAsync(id, http, http.RequestAborted);
            return result.Status switch
            {
                EnrollmentInvitationReissueStatus.Issued => Results.Ok(result.Invitation),
                EnrollmentInvitationReissueStatus.NotFound => AuthProblems.Create(404, "対象アカウントを確認できません。"),
                EnrollmentInvitationReissueStatus.NotEligible => AuthProblems.Create(409, "利用中または状態が変わったアカウントです。未登録・パスキーなしの場合だけ再発行できます。"),
                _ => AuthProblems.Create(403, "操作を完了できませんでした。本人確認をやり直してください。")
            };
        }).RequireBrowserSession(AuthRequestEndpoints.GlobalAdminPolicy)
            .RequireAuthorization(RecentPasskeyRequirement.PolicyName).AddAuthRequestFilter()
            .RequireRateLimiting("passkey-authentication");
    }

    /// <summary>再送識別子だけを受け付け、未対応の項目の追加指定を拒否する。</summary>
    private sealed record CreateAccountRequest([property: JsonRequired] Guid RequestId, string? AdminNote = null);

    private sealed record UpdateNoteRequest([property: JsonRequired] string? AdminNote);

    private static IResult InvalidNote() => AuthProblems.Create(400, "招待先メモは100文字以内で入力してください。", "adminNote");
}
