using Microsoft.AspNetCore.DataProtection;
using Monetail.Authentication;
using Monetail.Api.Http;
using Monetail.Api.Features.Monetail.Ledgers;

namespace Monetail.Api.Features.Monetail.Receipts;

public static class ReceiptEndpoints
{
    public static void Map(WebApplication app)
    {
        var routes = app.MapGroup("/ledgers/{ledgerId}/receipts").RequireAuthorization()
            .RequireBusinessBodyProtection().AddEndpointFilter<LedgerApiFilter>()
            .AddEndpointFilter(async (invocation, next) =>
            {
                try { return await next(invocation); }
                catch (LedgerApiFault error)
                {
                    // 共通の権限情報も、このAPI境界ではD形式で返す。他の家計簿APIは変更しない。
                    if (error.Permissions is { MyPersonId: not null } permission)
                        error.WithPermissions(permission with { MyPersonId = Guid.Parse(permission.MyPersonId).ToString("D") });
                    throw;
                }
            });
        routes.MapGet("", async (string ledgerId, HttpContext http, LedgerManagementService service, IDataProtectionProvider protection) =>
            Results.Ok(await service.ListReceiptsAsync(ReceiptPayload.Uuid(ledgerId, "ledgerId"), http.Request.Query, protection, http.GetCurrentSession(), http.RequestAborted)))
            .RequireRateLimiting(LedgerRateLimits.ReadPolicy);
        routes.MapGet("/{receiptId}", async (string ledgerId, string receiptId, HttpContext http, LedgerManagementService service) =>
            Results.Ok(await service.GetReceiptAsync(ReceiptPayload.Uuid(ledgerId, "ledgerId"), ReceiptPayload.Uuid(receiptId, "receiptId"), http.Request.Query, http.GetCurrentSession(), http.RequestAborted)))
            .RequireRateLimiting(LedgerRateLimits.ReadPolicy);
        var writes = routes.MapGroup("")
            .RequireRateLimiting(LedgerRateLimits.WritePolicy);
        writes.MapPost("", (string ledgerId, HttpContext http, LedgerManagementService service) =>
            WriteAsync(ledgerId, null, http, service));
        writes.MapPut("/{receiptId}", (string ledgerId, string receiptId, HttpContext http, LedgerManagementService service) =>
            WriteAsync(ledgerId, receiptId, http, service));
        writes.MapDelete("/{receiptId}", (string ledgerId, string receiptId, HttpContext http, LedgerManagementService service) =>
            WriteAsync(ledgerId, receiptId, http, service));
    }

    private static async Task<IResult> WriteAsync(string ledgerId, string? receiptId, HttpContext http, LedgerManagementService service)
    {
        var ledger = ReceiptPayload.Uuid(ledgerId, "ledgerId");
        var id = receiptId is null ? (Guid?)null : ReceiptPayload.Uuid(receiptId, "receiptId");
        var actor = http.GetCurrentSession();
        var token = http.RequestAborted;
        await service.RequireLedgerWriterAsync(ledger, actor, token);

        if (HttpMethods.IsDelete(http.Request.Method) && id is Guid deleteId)
        {
            var revision = BusinessDeleteInput.Read(http.Request.Query).RequireRevision();
            var requestId = BusinessRequestId.Read(http.Request.Headers).Require();
            await service.DeleteReceiptAsync(ledger, deleteId, requestId, revision, actor, token);
            return Results.NoContent();
        }
        LedgerPayload.RequireEmptyQuery(http.Request.Query);

        var json = await LedgerPayload.ReadRootAsync(http);
        var result = await service.WriteReceiptAsync(ledger, id, json, BusinessRequestId.Read(http.Request.Headers), actor, token);
        return Reply(http, ledgerId, result);
    }

    private static IResult Reply(HttpContext http, string ledger, object result)
    {
        var saved = (ReceiptWriteResult)result;
        if (saved.Status == 201) http.Response.Headers.Location = $"/ledgers/{Guid.Parse(ledger):D}/receipts/{saved.ReceiptId:D}";
        return saved.Status == 201 ? Results.StatusCode(201) : Results.NoContent();
    }
}
