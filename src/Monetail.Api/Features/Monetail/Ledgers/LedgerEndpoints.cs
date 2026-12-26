using Microsoft.EntityFrameworkCore;
using Monetail.Authentication;
using Monetail.Api.Http;
using Monetail.Domain.Text;

namespace Monetail.Api.Features.Monetail.Ledgers;

/// <summary>家計簿の作成と、自分が参加する家計簿の参照を受け付ける。</summary>
public static class LedgerEndpoints
{
    /// <summary>ログイン・CSRF・DB準備確認を共通に要求する家計簿APIを登録する。</summary>
    public static void MapLedgers(this WebApplication app)
    {
        var routes = app.MapGroup("/ledgers").RequireAuthorization().RequireBusinessBodyProtection().AddEndpointFilter<LedgerApiFilter>();
        routes.MapPost("/open-last", async Task<IResult> (HttpContext http, LedgerService service) =>
        {
            LedgerPayload.RequireEmptyQuery(http.Request.Query);
            var opened = await service.OpenLastAsync(http.GetCurrentSession(), http.RequestAborted);
            return opened.Status switch
            {
                LedgerOpenStatus.Opened => Results.Ok(new { ledger = opened.Response }),
                LedgerOpenStatus.NotFound => Results.Ok(new { ledger = (LedgerResponse?)null }),
                _ => Results.Unauthorized()
            };
        }).WithMetadata(new BusinessBodyPolicy(BusinessBody.NoRequest)).RequireRateLimiting(LedgerRateLimits.ReadPolicy);
        routes.MapPost("/{id:guid}/open", async Task<IResult> (Guid id, HttpContext http, LedgerService service, LedgerManagementService access) =>
        {
            await RejectUnexpectedLedgerQueryAsync(id, http, access);
            var opened = await service.OpenAsync(id, http.GetCurrentSession(), http.RequestAborted);
            return opened.Status switch
            {
                LedgerOpenStatus.Opened => Results.Ok(opened.Response),
                LedgerOpenStatus.NotFound => BusinessErrors.NotFound(),
                _ => Results.Unauthorized()
            };
        }).WithMetadata(new BusinessBodyPolicy(BusinessBody.NoRequest)).RequireRateLimiting(LedgerRateLimits.ReadPolicy);
        routes.MapPost("", async Task<IResult> (HttpContext http, LedgerService service) =>
        {
            LedgerPayload.RequireEmptyQuery(http.Request.Query);
            var input = await LedgerPayload.ReadAsync(http, "name");
            var rawName = input.Text("name");
            var key = BusinessRequestId.Read(http.Request.Headers).Require();
            if (!SavedText.TryNormalize(rawName, required: true, out var name))
                throw LedgerPayload.Bad("家計簿名は1〜100文字で入力してください。", "name");
            var result = await service.CreateAsync(name!, key, http.GetCurrentSession(), http.RequestAborted);
            return result.Status switch
            {
                LedgerCreationStatus.Created => Results.Created($"/ledgers/{result.CreatedId:D}", result.Response),
                LedgerCreationStatus.Replayed => Results.Ok(result.Response),
                LedgerCreationStatus.Conflict => BusinessErrors.RequestConflict(),
                LedgerCreationStatus.NotFound => BusinessErrors.NotFound(),
                _ => Results.Unauthorized()
            };
        }).RequireRateLimiting(LedgerRateLimits.WritePolicy);
        routes.MapPatch("/{id:guid}", async Task<IResult> (Guid id, HttpContext http, LedgerService service) =>
        {
            var current = http.GetCurrentSession();
            await service.RequireAdminAsync(id, current, http.RequestAborted);
            LedgerPayload.RequireEmptyQuery(http.Request.Query);
            var input = await LedgerPayload.ReadAsync(http, "revision", "name");
            var revision = input.Uuid("revision");
            var name = input.Has("name")
                ? LedgerPayload.SavedName(input.Text("name"), "家計簿名は1〜100文字で入力してください。")
                : null;
            return Results.Ok(await service.RenameAsync(id, revision, name, current, http.RequestAborted));
        }).RequireRateLimiting(LedgerRateLimits.WritePolicy);
        routes.MapPut("/order", async Task<IResult> (HttpContext http, LedgerService service) =>
        {
            LedgerPayload.RequireEmptyQuery(http.Request.Query);
            var input = await LedgerPayload.ReadAsync(http, "revision", "ledgerIds");
            var revision = input.Uuid("revision");
            var ids = input.UuidList("ledgerIds", "家計簿の一覧を指定してください。", "家計簿の一覧を確認してください。");
            LedgerPayload.RequireDistinctIds(ids, "ledgerIds");
            return Results.Ok(await service.SaveOrderAsync(revision, ids, http.GetCurrentSession(), http.RequestAborted));
        }).RequireRateLimiting(LedgerRateLimits.WritePolicy);
        routes.MapGet("", async Task<IResult> (HttpContext http, LedgerService service, SessionService sessions) =>
        {
            var current = http.GetCurrentSession();
            if (!await sessions.IsCurrentAsync(current, http.RequestAborted)) return Results.Unauthorized();
            LedgerPayload.RequireEmptyQuery(http.Request.Query);
            var response = await service.ListAsync(current, http.RequestAborted);
            return response is null ? Results.Unauthorized() : Results.Ok(response);
        }).RequireRateLimiting(LedgerRateLimits.ReadPolicy);
        routes.MapGet("/{id:guid}", async Task<IResult> (Guid id, HttpContext http, LedgerService service, SessionService sessions, LedgerManagementService access) =>
        {
            await RejectUnexpectedLedgerQueryAsync(id, http, access);
            var current = http.GetCurrentSession();
            if (!await sessions.IsCurrentAsync(current, http.RequestAborted)) return Results.Unauthorized();
            var key = id;
            var row = await service.VisibleLedgers(current, key).SingleOrDefaultAsync(http.RequestAborted);
            if (!await sessions.IsCurrentAsync(current, http.RequestAborted)) return Results.Unauthorized();
            return row is null ? BusinessErrors.NotFound() : Results.Ok(row);
        }).RequireRateLimiting(LedgerRateLimits.ReadPolicy);
    }

    private static async Task RejectUnexpectedLedgerQueryAsync(Guid ledgerId, HttpContext http, LedgerManagementService access)
    {
        if (http.Request.Query.Count == 0)
            return;

        // 正常な要求は既存の取得処理で参加を確認する。不正な要求では参加の有無だけを確認する。
        await access.RequireLedgerParticipantAsync(ledgerId, http.GetCurrentSession(), http.RequestAborted);
        LedgerPayload.RequireEmptyQuery(http.Request.Query);
    }
}
