using Monetail.Api.Features.Monetail.Ledgers;
using Monetail.Api.Http;
using Monetail.Authentication;

namespace Monetail.Api.Features.Monetail.PaymentMemos;

internal static class PaymentMemoEndpoints
{
    internal static void Map(WebApplication app)
    {
        var routes = app.MapGroup("/ledgers/{ledgerId:guid}/payment-memos").RequireAuthorization()
            .RequireBusinessBodyProtection().AddEndpointFilter<LedgerApiFilter>();
        routes.MapGet("", async (Guid ledgerId, HttpContext http, LedgerManagementService service) =>
            Results.Ok(await service.ListPaymentMemosAsync(ledgerId, http.Request.Query.Keys.FirstOrDefault(),
                http.GetCurrentSession(), http.RequestAborted)))
            .RequireRateLimiting(LedgerRateLimits.ReadPolicy);
        routes.MapPatch("", async (Guid ledgerId, HttpContext http, LedgerManagementService service) =>
        {
            var actor = http.GetCurrentSession();
            await service.RequireLedgerWriterAsync(ledgerId, actor, http.RequestAborted);
            var key = BusinessRequestId.Read(http.Request.Headers).Require();
            LedgerPayload.RequireEmptyQuery(http.Request.Query);
            var changes = PaymentMemoChange.Read(await LedgerPayload.ReadAsync(http, "paymentMemos"));
            return Results.Ok(await service.SavePaymentMemosAsync(ledgerId, key, changes, actor, http.RequestAborted));
        }).RequireRateLimiting(LedgerRateLimits.WritePolicy);
    }
}
