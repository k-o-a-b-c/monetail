using Microsoft.AspNetCore.DataProtection;
using Monetail.Authentication;
using Monetail.Api.Http;
using Monetail.Api.Features.Monetail.Ledgers;
using Monetail.Api.Features.Monetail.Receipts;

namespace Monetail.Api.Features.Monetail.Transfers;

public static class TransferEndpoints
{
    public static void Map(WebApplication app)
    {
        app.MapGet("/ledgers/{ledgerId}/transfer-suggestions", async (string ledgerId, HttpContext http, LedgerManagementService service) =>
            Results.Ok(await service.TransferSuggestionsAsync(ReceiptPayload.Uuid(ledgerId, "ledgerId"), http.Request.Query,
                http.GetCurrentSession(), http.RequestAborted)))
            .RequireAuthorization().WithBusinessFormat().RequireBusinessCsrfProtection().AddEndpointFilter<LedgerApiFilter>()
            .RequireRateLimiting(LedgerRateLimits.ReadPolicy);
        app.MapGet("/ledgers/{ledgerId}/transfer-autofill", async (string ledgerId, HttpContext http, LedgerManagementService service) =>
            Results.Ok(await service.TransferAutofillAsync(ReceiptPayload.Uuid(ledgerId, "ledgerId"), http.Request.Query,
                http.GetCurrentSession(), http.RequestAborted)))
            .RequireAuthorization().WithBusinessFormat().RequireBusinessCsrfProtection().AddEndpointFilter<LedgerApiFilter>()
            .AddEndpointFilter(WithPublicPermissionIdsAsync).RequireRateLimiting(LedgerRateLimits.ReadPolicy);
        var routes = app.MapGroup("/ledgers/{ledgerId}/transfers").RequireAuthorization()
            .WithBusinessFormat().RequireBusinessCsrfProtection().AddEndpointFilter<LedgerApiFilter>()
            .AddEndpointFilter(WithPublicPermissionIdsAsync);
        routes.MapGet("", async (string ledgerId, HttpContext http, LedgerManagementService service, IDataProtectionProvider protection) =>
            Results.Ok(await service.ListTransfersAsync(ReceiptPayload.Uuid(ledgerId, "ledgerId"), http.Request.Query, protection,
                http.GetCurrentSession(), http.RequestAborted)))
            .RequireRateLimiting(LedgerRateLimits.ReadPolicy);
        routes.MapPost("", async (string ledgerId, HttpContext http, LedgerManagementService service) =>
        {
            var ledger = ReceiptPayload.Uuid(ledgerId, "ledgerId");
            var actor = http.GetCurrentSession();
            var input = await ReadWriteInputAsync(ledger, actor, http, service, TransferCreateInput.Fields);
            var result = (TransferCreatedResult)await service.CreateTransferAsync(ledger, input, actor, http.RequestAborted);
            http.Response.Headers.Location = $"/ledgers/{ledger:D}/transfers/{result.TransferId:D}";
            return Results.StatusCode(201);
        }).WithMetadata(new BusinessBodyPolicy(BusinessBody.NoSuccess)).RequireRateLimiting(LedgerRateLimits.WritePolicy);
        routes.MapPut("/{transferId}", async (string ledgerId, string transferId, HttpContext http, LedgerManagementService service) =>
        {
            var ledger = ReceiptPayload.Uuid(ledgerId, "ledgerId");
            var id = ReceiptPayload.Uuid(transferId, "transferId");
            var actor = http.GetCurrentSession();
            var input = await ReadWriteInputAsync(ledger, actor, http, service, TransferUpdateInput.Fields);
            await service.UpdateTransferAsync(ledger, id, input, actor, http.RequestAborted);
            return Results.NoContent();
        }).WithMetadata(new BusinessBodyPolicy(BusinessBody.NoSuccess)).RequireRateLimiting(LedgerRateLimits.WritePolicy);
        routes.MapDelete("/{transferId}", async (string ledgerId, string transferId, HttpContext http, LedgerManagementService service) =>
        {
            var ledger = ReceiptPayload.Uuid(ledgerId, "ledgerId");
            var id = ReceiptPayload.Uuid(transferId, "transferId");
            var actor = http.GetCurrentSession();
            var input = await ReadWriteInputAsync(ledger, actor, http, service, TransferDeleteInput.Fields);
            await service.DeleteTransferAsync(ledger, id, input, actor, http.RequestAborted);
            return Results.NoContent();
        }).WithMetadata(new BusinessBodyPolicy(BusinessBody.NoSuccess)).RequireRateLimiting(LedgerRateLimits.WritePolicy);
        routes.MapGet("/{transferId}", async (string ledgerId, string transferId, HttpContext http, LedgerManagementService service) =>
            Results.Ok(await service.GetTransferAsync(ReceiptPayload.Uuid(ledgerId, "ledgerId"), ReceiptPayload.Uuid(transferId, "transferId"),
                http.GetCurrentSession(), http.RequestAborted)))
            .RequireRateLimiting(LedgerRateLimits.ReadPolicy);
    }

    private static async Task<LedgerPayload> ReadWriteInputAsync(Guid ledger, CurrentSession actor, HttpContext http,
        LedgerManagementService service, string[] allowed)
    {
        await service.RequireLedgerWriterAsync(ledger, actor, http.RequestAborted);
        if (http.Request.Query.Count != 0)
            throw LedgerPayload.Bad("検索項目を確認してください。", http.Request.Query.Keys.First());

        return await LedgerPayload.ReadAsync(http, allowed);
    }

    private static async ValueTask<object?> WithPublicPermissionIdsAsync(EndpointFilterInvocationContext invocation, EndpointFilterDelegate next)
    {
        try { return await next(invocation); }
        catch (LedgerApiFault error)
        {
            // 共通エラーの人物IDも、振替APIではD形式にする。
            if (error.Permissions is { MyPersonId: not null } permission)
                error.WithPermissions(permission with { MyPersonId = Guid.Parse(permission.MyPersonId).ToString("D") });
            throw;
        }
    }
}
