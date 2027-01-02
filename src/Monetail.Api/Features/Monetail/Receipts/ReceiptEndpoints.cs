using Microsoft.AspNetCore.DataProtection;
using Monetail.Authentication;
using Monetail.Api.Http;
using Monetail.Api.Features.Monetail.Ledgers;

namespace Monetail.Api.Features.Monetail.Receipts;

public static class ReceiptEndpoints
{
    public static void Map(WebApplication app)
    {
        var routes = app.MapGroup("/ledgers/{ledgerId:guid}/receipts").RequireAuthorization()
            .RequireBusinessBodyProtection().AddEndpointFilter<LedgerApiFilter>();
        routes.MapGet("", async (Guid ledgerId, HttpContext http, LedgerManagementService service, IDataProtectionProvider protection) =>
            Results.Ok(await service.ListReceiptsAsync(ledgerId, http.Request.Query, protection, http.GetCurrentSession(), http.RequestAborted)))
            .RequireRateLimiting(LedgerRateLimits.ReadPolicy);
        routes.MapGet("/{receiptId:guid}", async (Guid ledgerId, Guid receiptId, HttpContext http, LedgerManagementService service) =>
            Results.Ok(await service.GetReceiptAsync(ledgerId, receiptId, http.Request.Query, http.GetCurrentSession(), http.RequestAborted)))
            .RequireRateLimiting(LedgerRateLimits.ReadPolicy);
        routes.MapPost("/preview", async (Guid ledgerId, HttpContext http, LedgerManagementService service) =>
            Results.Ok(await service.PreviewReceiptAsync(ledgerId, async () =>
            {
                LedgerPayload.RequireEmptyQuery(http.Request.Query);
                return ReceiptPayload.Decode(await LedgerPayload.ReadRootAsync(http), update: false);
            }, http.GetCurrentSession(), http.RequestAborted)))
            .RequireRateLimiting(LedgerRateLimits.ReadPolicy);
        var writes = routes.MapGroup("")
            .RequireRateLimiting(LedgerRateLimits.WritePolicy);
        writes.MapPost("", (Guid ledgerId, HttpContext http, LedgerManagementService service) =>
            WriteAsync(ledgerId, null, http, service));
        writes.MapPut("/{receiptId:guid}", (Guid ledgerId, Guid receiptId, HttpContext http, LedgerManagementService service) =>
            WriteAsync(ledgerId, receiptId, http, service));
        writes.MapDelete("/{receiptId:guid}", (Guid ledgerId, Guid receiptId, HttpContext http, LedgerManagementService service) =>
            WriteAsync(ledgerId, receiptId, http, service));
    }

    private static async Task<IResult> WriteAsync(Guid ledgerId, Guid? receiptId, HttpContext http, LedgerManagementService service)
    {
        var actor = http.GetCurrentSession();
        var token = http.RequestAborted;
        await service.RequireLedgerWriterAsync(ledgerId, actor, token);

        if (HttpMethods.IsDelete(http.Request.Method) && receiptId is Guid deleteId)
        {
            var revision = BusinessDeleteInput.Read(http.Request.Query).RequireRevision();
            var requestId = BusinessRequestId.Read(http.Request.Headers).Require();
            await service.DeleteReceiptAsync(ledgerId, deleteId, requestId, revision, actor, token);
            return Results.NoContent();
        }
        LedgerPayload.RequireEmptyQuery(http.Request.Query);

        var json = await LedgerPayload.ReadRootAsync(http);
        var result = await service.WriteReceiptAsync(ledgerId, receiptId, json, BusinessRequestId.Read(http.Request.Headers), actor, token);
        return Reply(http, ledgerId, result);
    }

    private static IResult Reply(HttpContext http, Guid ledgerId, object result)
    {
        var saved = (ReceiptWriteResult)result;
        if (saved.Status == 201) http.Response.Headers.Location = $"/ledgers/{ledgerId:D}/receipts/{saved.ReceiptId:D}";
        return saved.Status == 201 ? Results.StatusCode(201) : Results.NoContent();
    }
}
