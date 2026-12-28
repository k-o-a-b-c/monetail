using Microsoft.AspNetCore.DataProtection;
using Monetail.Api.Features.Monetail.Ledgers;
using Monetail.Api.Http;
using Monetail.Authentication;

namespace Monetail.Api.Features.Monetail.Balances;

public static class BalanceEndpoints
{
    public static void Map(WebApplication app)
    {
        var routes = app.MapGroup("/ledgers/{ledgerId:guid}/balances").RequireAuthorization()
            .RequireBusinessBodyProtection().AddEndpointFilter<LedgerApiFilter>();
        routes.MapGet("", async (Guid ledgerId, HttpContext http, LedgerManagementService service, IDataProtectionProvider protection) =>
            Results.Ok(await service.ListBalancesAsync(ledgerId, http.Request.Query, protection,
                http.GetCurrentSession(), http.RequestAborted)))
            .RequireRateLimiting(LedgerRateLimits.ReadPolicy);
        routes.MapGet("/estimates", async (Guid ledgerId, HttpContext http, LedgerManagementService service) =>
            Results.Ok(await service.EstimateBalancesAsync(ledgerId, http.Request.Query,
                http.GetCurrentSession(), http.RequestAborted)))
            .RequireRateLimiting(LedgerRateLimits.ReadPolicy);
        routes.MapPatch("", async (Guid ledgerId, HttpContext http, LedgerManagementService service) =>
        {
            var actor = http.GetCurrentSession();
            await service.RequireLedgerWriterAsync(ledgerId, actor, http.RequestAborted);
            var key = BusinessRequestId.Read(http.Request.Headers).Require();
            LedgerPayload.RequireEmptyQuery(http.Request.Query);
            var input = BalanceChange.Read(await LedgerPayload.ReadAsync(http, "balances"));
            await service.SaveBalancesAsync(ledgerId, key, input, actor, http.RequestAborted);
            return Results.NoContent();
        }).RequireRateLimiting(LedgerRateLimits.WritePolicy);
    }
}
