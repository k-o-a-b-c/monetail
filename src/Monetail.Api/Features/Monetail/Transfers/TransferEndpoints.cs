using Microsoft.AspNetCore.DataProtection;
using Monetail.Authentication;
using Monetail.Api.Http;
using Monetail.Api.Features.Monetail.Ledgers;

namespace Monetail.Api.Features.Monetail.Transfers;

public static class TransferEndpoints
{
    public static void Map(WebApplication app)
    {
        app.MapGet("/ledgers/{ledgerId:guid}/transfers/suggestions", async (Guid ledgerId, HttpContext http, LedgerManagementService service) =>
            Results.Ok(await service.TransferSuggestionsAsync(ledgerId, http.Request.Query,
                http.GetCurrentSession(), http.RequestAborted)))
            .RequireAuthorization().RequireBusinessBodyProtection().AddEndpointFilter<LedgerApiFilter>()
            .RequireRateLimiting(LedgerRateLimits.ReadPolicy);
        app.MapGet("/ledgers/{ledgerId:guid}/transfers/autofill", async (Guid ledgerId, HttpContext http, LedgerManagementService service) =>
            Results.Ok(await service.TransferAutofillAsync(ledgerId, http.Request.Query,
                http.GetCurrentSession(), http.RequestAborted)))
            .RequireAuthorization().RequireBusinessBodyProtection().AddEndpointFilter<LedgerApiFilter>()
            .RequireRateLimiting(LedgerRateLimits.ReadPolicy);
        var routes = app.MapGroup("/ledgers/{ledgerId:guid}/transfers").RequireAuthorization()
            .RequireBusinessBodyProtection().AddEndpointFilter<LedgerApiFilter>();
        routes.MapGet("", async (Guid ledgerId, HttpContext http, LedgerManagementService service, IDataProtectionProvider protection) =>
            Results.Ok(await service.ListTransfersAsync(ledgerId, http.Request.Query, protection,
                http.GetCurrentSession(), http.RequestAborted)))
            .RequireRateLimiting(LedgerRateLimits.ReadPolicy);
        routes.MapPost("", async (Guid ledgerId, HttpContext http, LedgerManagementService service) =>
        {
            var actor = http.GetCurrentSession();
            var input = await ReadWriteInputAsync(ledgerId, actor, http, service, TransferCreateInput.Fields);
            var result = (TransferCreatedResult)await service.CreateTransferAsync(ledgerId, input, BusinessRequestId.Read(http.Request.Headers), actor, http.RequestAborted);
            http.Response.Headers.Location = $"/ledgers/{ledgerId:D}/transfers/{result.TransferId:D}";
            return Results.StatusCode(201);
        }).RequireRateLimiting(LedgerRateLimits.WritePolicy);
        routes.MapPut("/{transferId:guid}", async (Guid ledgerId, Guid transferId, HttpContext http, LedgerManagementService service) =>
        {
            var actor = http.GetCurrentSession();
            var input = await ReadWriteInputAsync(ledgerId, actor, http, service, TransferUpdateInput.Fields);
            await service.UpdateTransferAsync(ledgerId, transferId, input, BusinessRequestId.Read(http.Request.Headers), actor, http.RequestAborted);
            return Results.NoContent();
        }).RequireRateLimiting(LedgerRateLimits.WritePolicy);
        routes.MapDelete("/{transferId:guid}", async (Guid ledgerId, Guid transferId, HttpContext http, LedgerManagementService service) =>
        {
            var actor = http.GetCurrentSession();
            await service.RequireLedgerWriterAsync(ledgerId, actor, http.RequestAborted);
            var revision = BusinessDeleteInput.Read(http.Request.Query).RequireRevision();
            var requestId = BusinessRequestId.Read(http.Request.Headers).Require();
            await service.DeleteTransferAsync(ledgerId, transferId, requestId, revision, actor, http.RequestAborted);
            return Results.NoContent();
        }).RequireRateLimiting(LedgerRateLimits.WritePolicy);
        routes.MapGet("/{transferId:guid}", async (Guid ledgerId, Guid transferId, HttpContext http, LedgerManagementService service) =>
            Results.Ok(await service.GetTransferAsync(ledgerId, transferId,
                http.Request.Query, http.GetCurrentSession(), http.RequestAborted)))
            .RequireRateLimiting(LedgerRateLimits.ReadPolicy);
    }

    private static async Task<LedgerPayload> ReadWriteInputAsync(Guid ledgerId, CurrentSession actor, HttpContext http,
        LedgerManagementService service, string[] allowed)
    {
        await service.RequireLedgerWriterAsync(ledgerId, actor, http.RequestAborted);
        LedgerPayload.RequireEmptyQuery(http.Request.Query);

        return await LedgerPayload.ReadAsync(http, allowed);
    }
}
