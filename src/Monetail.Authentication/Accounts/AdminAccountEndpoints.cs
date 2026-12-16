using System.Text.Json.Serialization;

namespace Monetail.Authentication.Accounts;

/// <summary>全体管理者によるアカウント一覧・新規発行・登録リンク再発行を受け付ける。</summary>
internal static class AdminAccountEndpoints
{
    private const string IdempotencyKey = "Idempotency-Key";

    internal const string DefaultPageEndpointName = "Monetail.Authentication.DefaultAccountManagementPage";

    /// <summary>標準管理画面と画面専用スクリプトを、全体管理者だけに配信する。</summary>
    internal static void MapDefaultAccountManagementPage(this WebApplication app)
    {
        app.MapGet("/admin/account-management", (AuthApplication application) => Results.Content(PasskeyWeb.ReadPage("AdminAccounts.html", application), "text/html; charset=utf-8"))
            .WithName(DefaultPageEndpointName)
            .RequireBrowserSession(AuthRequestEndpoints.GlobalAdminPolicy).AddAuthRequestFilter();
        app.MapGet("/admin/account-management.js", () => Results.Content(PasskeyWeb.ReadPage("AdminAccounts.js"), "text/javascript; charset=utf-8"))
            .RequireBrowserSession(AuthRequestEndpoints.GlobalAdminPolicy).AddAuthRequestFilter();
    }

    /// <summary>現在のAdminロールを要求し、発行には直近の本人確認とCSRFも要求する。</summary>
    internal static void MapAdminAccounts(this WebApplication app)
    {
        app.MapPatch("/admin/accounts/{id:guid}/admin-note", async Task<IResult> (Guid id, HttpContext http, AdminAccountProvisioningService service) =>
        {
            var request = await AuthJson.ReadAsync<UpdateNoteRequest>(http);
            var note = AuthText.Normalize(request.AdminNote);
            if (note?.Length > AccountAdminNote.MaxLength) return InvalidNote();
            return await service.UpdateNoteAsync(AuthAccountId.ForStorage(id), note, http.GetCurrentSession(), http.RequestAborted) switch
            {
                AccountNoteUpdateStatus.Updated => Results.NoContent(),
                AccountNoteUpdateStatus.NotFound => Results.NotFound(),
                _ => Results.StatusCode(403)
            };
        }).WithMetadata(new AuthJsonBody()).RequireBrowserSession(AuthRequestEndpoints.GlobalAdminPolicy)
            .RequireAuthorization(PasskeyWeb.RecentPasskeyPolicyName).AddAuthRequestFilter()
            .WithMetadata(new AuthenticationAttemptLimit());
        app.MapDelete("/admin/accounts/{id:guid}/enrollment-invitation", async Task<IResult> (Guid id, HttpContext http, AdminAccountProvisioningService service) =>
        {
            var status = await service.CancelInvitationAsync(AuthAccountId.ForStorage(id), http.GetCurrentSession(), http.RequestAborted);
            return status switch
            {
                EnrollmentInvitationReissueStatus.Issued => Results.NoContent(),
                _ => Results.StatusCode(403)
            };
        }).RequireBrowserSession(AuthRequestEndpoints.GlobalAdminPolicy)
            .RequireAuthorization(PasskeyWeb.RecentPasskeyPolicyName).AddAuthRequestFilter()
            .WithMetadata(new AuthenticationAttemptLimit());
        app.MapGet("/admin/accounts", (HttpContext http, AdminAccountService service) => service.ListAsync(http.RequestAborted))
            .RequireBrowserSession(AuthRequestEndpoints.GlobalAdminPolicy)
            .AddAuthRequestFilter();
        app.MapPost("/admin/accounts", async Task<IResult> (HttpContext http, AdminAccountProvisioningService service) =>
        {
            var request = await AuthJson.ReadAsync<CreateAccountRequest>(http);
            var note = AuthText.Normalize(request.AdminNote);
            if (!TryReadRequestId(http.Request.Headers, out var requestId))
                return AuthProblems.Create(400, "有効な要求IDを1つ指定してください。", IdempotencyKey);
            if (note?.Length > AccountAdminNote.MaxLength) return InvalidNote();
            var current = http.GetCurrentSession();
            var result = await service.CreateAsync(requestId, note, current, http.RequestAborted);
            return result.Status switch
            {
                AccountCreationStatus.Created => Results.Json(result.Response, statusCode: 201),
                AccountCreationStatus.Replayed => Results.Ok(result.Response),
                AccountCreationStatus.RequestConflict => AuthProblems.Create(422, "この要求IDは別の発行操作で使用済みです。"),
                _ => AuthProblems.Create(403, "操作を完了できませんでした。本人確認をやり直してください。")
            };
        }).WithMetadata(new AuthJsonBody()).RequireBrowserSession(AuthRequestEndpoints.GlobalAdminPolicy)
            .RequireAuthorization(PasskeyWeb.RecentPasskeyPolicyName).AddAuthRequestFilter()
            .WithMetadata(new AuthenticationAttemptLimit());
        app.MapPost("/admin/accounts/{id:guid}/enrollment-invitation", async Task<IResult> (Guid id, HttpContext http, AdminAccountProvisioningService service) =>
        {
            var result = await service.ReissueInvitationAsync(AuthAccountId.ForStorage(id), http.GetCurrentSession(), http.RequestAborted);
            return result.Status switch
            {
                EnrollmentInvitationReissueStatus.Issued => Results.Ok(result.Invitation! with { AuthUserId = AuthAccountId.ForApi(result.Invitation!.AuthUserId) }),
                EnrollmentInvitationReissueStatus.NotFound => AuthProblems.Create(404, "対象アカウントを確認できません。"),
                EnrollmentInvitationReissueStatus.NotEligible => AuthProblems.Create(409, "利用中または状態が変わったアカウントです。未登録・パスキーなしの場合だけ再発行できます。"),
                _ => AuthProblems.Create(403, "操作を完了できませんでした。本人確認をやり直してください。")
            };
        }).RequireBrowserSession(AuthRequestEndpoints.GlobalAdminPolicy)
            .RequireAuthorization(PasskeyWeb.RecentPasskeyPolicyName).AddAuthRequestFilter()
            .WithMetadata(new AuthenticationAttemptLimit());

        // 制約付きルートが優先される。不正なIDはこの操作の形に限り、フォールバック認可へ渡さず404にする。
        app.MapPatch("/admin/accounts/{id}/admin-note", () => Results.NotFound()).AllowAnonymous();
        app.MapMethods("/admin/accounts/{id}/enrollment-invitation", [HttpMethods.Post, HttpMethods.Delete], () => Results.NotFound())
            .AllowAnonymous();
    }

    private static bool TryReadRequestId(IHeaderDictionary headers, out Guid id)
    {
        id = default;
        if (!headers.TryGetValue(IdempotencyKey, out var values) || values.Count != 1) return false;
        var value = values[0].AsSpan().Trim(' ');
        if (value.Length < 2 || value[0] != '"' || value[^1] != '"') return false;
        var uuid = value[1..^1];
        // Structured Fieldのエスケープが表現する引用符と逆斜線は、UUID値に含まれない。
        foreach (var c in uuid)
            if (c is < ' ' or > '~' or '"' or '\\') return false;
        return Guid.TryParse(uuid, out id) && id != Guid.Empty;
    }

    private sealed record CreateAccountRequest(string? AdminNote = null);

    private sealed record UpdateNoteRequest([property: JsonRequired] string? AdminNote);

    private static IResult InvalidNote() => AuthProblems.Create(400, "招待先メモは100文字以内で入力してください。", "adminNote");
}
