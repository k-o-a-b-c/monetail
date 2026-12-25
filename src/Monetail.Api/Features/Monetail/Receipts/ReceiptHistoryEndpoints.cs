using Monetail.Authentication;
using Monetail.Api.Http;
using Monetail.Api.Features.Monetail.Ledgers;

namespace Monetail.Api.Features.Monetail.Receipts;

public static class ReceiptHistoryEndpoints
{
    public static void Map(WebApplication app)
    {
        var routes = app.MapGroup("/ledgers/{ledgerId:guid}/receipts").RequireAuthorization()
            .RequireBusinessBodyProtection().AddEndpointFilter<LedgerApiFilter>();
        routes.MapGet("/suggestions", async (Guid ledgerId, HttpContext http, LedgerManagementService service) =>
            Results.Ok(await service.ReceiptSuggestionsAsync(ledgerId, http.Request.Query, http.GetCurrentSession(), http.RequestAborted)))
            .RequireRateLimiting(LedgerRateLimits.ReadPolicy);
        routes.MapGet("/autofill", async (Guid ledgerId, HttpContext http, LedgerManagementService service) =>
            Results.Ok(await service.ReceiptAutofillAsync(ledgerId, http.Request.Query, http.GetCurrentSession(), http.RequestAborted)))
            .RequireRateLimiting(LedgerRateLimits.ReadPolicy);
    }
}
