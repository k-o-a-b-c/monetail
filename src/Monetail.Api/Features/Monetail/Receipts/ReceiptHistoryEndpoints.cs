using Monetail.Authentication;
using Monetail.Api.Http;
using Monetail.Api.Features.Monetail.Ledgers;

namespace Monetail.Api.Features.Monetail.Receipts;

public static class ReceiptHistoryEndpoints
{
    public static void Map(WebApplication app)
    {
        var routes = app.MapGroup("/ledgers/{ledgerId}").RequireAuthorization()
            .WithBusinessFormat().RequireBusinessCsrfProtection().AddEndpointFilter<LedgerApiFilter>();
        routes.MapGet("/receipt-suggestions", async (string ledgerId, HttpContext http, LedgerManagementService service) =>
            Results.Ok(await service.ReceiptSuggestionsAsync(ReceiptPayload.Uuid(ledgerId, "ledgerId"), http.Request.Query, http.GetCurrentSession(), http.RequestAborted)))
            .RequireRateLimiting(LedgerRateLimits.ReadPolicy);
        routes.MapGet("/receipt-autofill", async (string ledgerId, HttpContext http, LedgerManagementService service) =>
            Results.Ok(await service.ReceiptAutofillAsync(ReceiptPayload.Uuid(ledgerId, "ledgerId"), http.Request.Query, http.GetCurrentSession(), http.RequestAborted)))
            .RequireRateLimiting(LedgerRateLimits.ReadPolicy);
    }
}
