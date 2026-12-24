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
            var opened = await service.OpenLastAsync(http.GetCurrentSession(), http.RequestAborted);
            return opened.Status switch
            {
                LedgerOpenStatus.Opened => Results.Ok(new { ledger = opened.Response }),
                LedgerOpenStatus.NotFound => Results.Ok(new { ledger = (LedgerResponse?)null }),
                _ => Results.Unauthorized()
            };
        }).WithMetadata(new BusinessBodyPolicy(BusinessBody.NoRequest)).RequireRateLimiting(LedgerRateLimits.ReadPolicy);
        routes.MapPost("/{id:guid}/open", async Task<IResult> (Guid id, HttpContext http, LedgerService service) =>
        {
            var opened = await service.OpenAsync(id, http.GetCurrentSession(), http.RequestAborted);
            return opened.Status switch
            {
                LedgerOpenStatus.Opened => Results.Ok(opened.Response),
                LedgerOpenStatus.NotFound => Results.NotFound(),
                _ => Results.Unauthorized()
            };
        }).WithMetadata(new BusinessBodyPolicy(BusinessBody.NoRequest)).RequireRateLimiting(LedgerRateLimits.ReadPolicy);
        routes.MapPost("", async Task<IResult> (HttpContext http, LedgerService service) =>
        {
            string? name;
            Guid key;
            const string invalid = "家計簿名は1〜100文字で入力してください。";
            try
            {
                LedgerPayload.RequireEmptyQuery(http.Request.Query);
                var input = await LedgerPayload.ReadAsync(http, "name");
                var rawName = input.Text("name");
                key = BusinessRequestId.Read(http.Request.Headers).Require();
                if (!SavedText.TryNormalize(rawName, required: true, out name))
                    return Results.BadRequest(new { message = invalid });
            }
            catch (BusinessInputError error)
            {
                return BusinessErrors.Input(error);
            }
            catch (LedgerApiFault)
            {
                return Results.BadRequest(new { message = invalid });
            }
            catch (BadHttpRequestException error)
            {
                return Results.StatusCode(error.StatusCode);
            }
            var result = await service.CreateAsync(name!, key, http.GetCurrentSession(), http.RequestAborted);
            return result.Status switch
            {
                LedgerCreationStatus.Created => Results.Created($"/ledgers/{result.Response!.LedgerId}", result.Response),
                LedgerCreationStatus.Replayed => Results.Ok(result.Response),
                LedgerCreationStatus.Conflict => BusinessErrors.RequestConflict(),
                LedgerCreationStatus.NotFound => Results.NotFound(),
                _ => Results.Unauthorized()
            };
        }).RequireRateLimiting(LedgerRateLimits.WritePolicy);
        routes.MapGet("", async Task<IResult> (HttpContext http, LedgerService service, SessionService sessions) =>
        {
            var current = http.GetCurrentSession();
            if (!await sessions.IsCurrentAsync(current, http.RequestAborted)) return Results.Unauthorized();
            var rows = await service.VisibleLedgers(current).ToArrayAsync(http.RequestAborted);
            return await sessions.IsCurrentAsync(current, http.RequestAborted) ? Results.Ok(rows) : Results.Unauthorized();
        }).RequireRateLimiting(LedgerRateLimits.ReadPolicy);
        routes.MapGet("/{id:guid}", async Task<IResult> (Guid id, HttpContext http, LedgerService service, SessionService sessions) =>
        {
            var current = http.GetCurrentSession();
            if (!await sessions.IsCurrentAsync(current, http.RequestAborted)) return Results.Unauthorized();
            var key = id;
            var row = await service.VisibleLedgers(current, key).SingleOrDefaultAsync(http.RequestAborted);
            if (!await sessions.IsCurrentAsync(current, http.RequestAborted)) return Results.Unauthorized();
            return row is null ? Results.NotFound() : Results.Ok(row);
        }).RequireRateLimiting(LedgerRateLimits.ReadPolicy);
    }

}
