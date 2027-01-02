using Microsoft.AspNetCore.DataProtection;
using Monetail.Authentication;
using Monetail.Api.Http;

namespace Monetail.Api.Features.Monetail.Ledgers;

/// <summary>人物・参加者・招待の操作を、共通の認証境界へ登録する。</summary>
public static class LedgerManagementEndpoints
{
    public static void MapLedgerManagement(this WebApplication app)
    {
        global::Monetail.Api.Features.Monetail.Receipts.ReceiptEndpoints.Map(app);
        global::Monetail.Api.Features.Monetail.Transfers.TransferEndpoints.Map(app);
        global::Monetail.Api.Features.Monetail.Balances.BalanceEndpoints.Map(app);
        global::Monetail.Api.Features.Monetail.PaymentMemos.PaymentMemoEndpoints.Map(app);
        global::Monetail.Api.Features.Monetail.Receipts.ReceiptHistoryEndpoints.Map(app);
        var routes = app.MapGroup("/ledgers/{ledgerId:guid}").RequireAuthorization()
            .RequireBusinessBodyProtection().AddEndpointFilter<LedgerApiFilter>();
        routes.MapGet("/reports/cash-flow", async (Guid ledgerId, HttpContext http, LedgerManagementService service) =>
            Results.Ok(await service.CashFlowAsync(ledgerId, http.Request.Query, http.GetCurrentSession(), http.RequestAborted)))
            .RequireRateLimiting(LedgerRateLimits.ReadPolicy);
        routes.MapGet("/reports/cash-flow/breakdown", async (Guid ledgerId, HttpContext http, LedgerManagementService service, IDataProtectionProvider protection) =>
            Results.Ok(await service.ReportBreakdownAsync(ledgerId, http.Request.Query, protection, http.GetCurrentSession(), http.RequestAborted, cashFlow: true)))
            .RequireRateLimiting(LedgerRateLimits.ReadPolicy);
        routes.MapGet("/reports/categories", async (Guid ledgerId, HttpContext http, LedgerManagementService service) =>
            Results.Ok(await service.CategoryReportAsync(ledgerId, http.Request.Query, http.GetCurrentSession(), http.RequestAborted)))
            .RequireRateLimiting(LedgerRateLimits.ReadPolicy);
        routes.MapGet("/reports/categories/breakdown", async (Guid ledgerId, HttpContext http, LedgerManagementService service, IDataProtectionProvider protection) =>
            Results.Ok(await service.ReportBreakdownAsync(ledgerId, http.Request.Query, protection, http.GetCurrentSession(), http.RequestAborted, cashFlow: false)))
            .RequireRateLimiting(LedgerRateLimits.ReadPolicy);
        routes.MapGet("/reports/balances", async (Guid ledgerId, HttpContext http, LedgerManagementService service) =>
            Results.Ok(await service.BalanceReportAsync(ledgerId, http.Request.Query, http.GetCurrentSession(), http.RequestAborted)))
            .RequireRateLimiting(LedgerRateLimits.ReadPolicy);
        routes.MapGet("/inspections/receipts", async (Guid ledgerId, HttpContext http, LedgerManagementService service, IDataProtectionProvider protection) =>
            Results.Ok(await service.InspectReceiptsAsync(ledgerId, http.Request.Query, protection, http.GetCurrentSession(), http.RequestAborted)))
            .RequireRateLimiting(LedgerRateLimits.ReadPolicy);
        routes.MapGet("/inspections/balances", async (Guid ledgerId, HttpContext http, LedgerManagementService service, IDataProtectionProvider protection) =>
            Results.Ok(await service.InspectBalancesAsync(ledgerId, http.Request.Query, protection, http.GetCurrentSession(), http.RequestAborted)))
            .RequireRateLimiting(LedgerRateLimits.ReadPolicy);
        routes.MapGet("/categories", async (Guid ledgerId, HttpContext http, LedgerManagementService service) =>
            Reply(await service.GetCategoriesAsync(ledgerId, http.Request.Query.Keys.FirstOrDefault(), http.GetCurrentSession(), http.RequestAborted))).RequireRateLimiting(LedgerRateLimits.ReadPolicy);
        routes.MapPost("/categories", async (Guid ledgerId, HttpContext http, LedgerManagementService service) =>
            Reply(await service.CreateCategoryAsync(ledgerId, await ReadProtectedAsync(http, ledgerId, service.RequireLedgerAdminAsync, "name", "incomeExpense", "taxCategoryCode", "validFrom", "validTo"), BusinessRequestId.Read(http.Request.Headers), http.GetCurrentSession(), http.RequestAborted))).RequireRateLimiting(LedgerRateLimits.WritePolicy);
        routes.MapPut("/categories/order", async (Guid ledgerId, HttpContext http, LedgerManagementService service) =>
            Reply(await service.SaveCategoryOrderAsync(ledgerId, await ReadProtectedAsync(http, ledgerId, service.RequireLedgerAdminAsync, "revision", "categoryIds"), http.GetCurrentSession(), http.RequestAborted))).RequireRateLimiting(LedgerRateLimits.WritePolicy);
        routes.MapPatch("/categories/{categoryId:guid}", async (Guid ledgerId, Guid categoryId, HttpContext http, LedgerManagementService service) =>
            Reply(await service.UpdateCategoryAsync(ledgerId, categoryId, await ReadProtectedAsync(http, ledgerId, service.RequireLedgerAdminAsync, "revision", "name", "incomeExpense", "taxCategoryCode", "validFrom", "validTo"), http.GetCurrentSession(), http.RequestAborted))).RequireRateLimiting(LedgerRateLimits.WritePolicy);
        routes.MapDelete("/categories/{categoryId:guid}", async (Guid ledgerId, Guid categoryId, HttpContext http, LedgerManagementService service) =>
            Reply(await service.DeleteCategoryAsync(ledgerId, categoryId, BusinessDeleteInput.Read(http.Request.Query), http.GetCurrentSession(), http.RequestAborted))).RequireRateLimiting(LedgerRateLimits.WritePolicy);
        routes.MapGet("/payment-methods", async (Guid ledgerId, HttpContext http, LedgerManagementService service) =>
            Reply(await service.GetPaymentMethodsAsync(ledgerId, http.Request.Query.Keys.FirstOrDefault(), http.GetCurrentSession(), http.RequestAborted))).RequireRateLimiting(LedgerRateLimits.ReadPolicy);
        routes.MapPost("/payment-methods", async (Guid ledgerId, HttpContext http, LedgerManagementService service) =>
            Reply(await service.CreatePaymentMethodAsync(ledgerId, await ReadProtectedAsync(http, ledgerId, service.RequireLedgerWriterAsync, "ownerPersonId", "name", "validFrom", "validTo", "hasValuation"), BusinessRequestId.Read(http.Request.Headers), http.GetCurrentSession(), http.RequestAborted))).RequireRateLimiting(LedgerRateLimits.WritePolicy);
        routes.MapPut("/payment-methods/order", async (Guid ledgerId, HttpContext http, LedgerManagementService service) =>
            Reply(await service.SavePaymentOrderAsync(ledgerId, await ReadProtectedAsync(http, ledgerId, service.RequireLedgerWriterAsync, "ownerPersonId", "revision", "paymentMethodIds"), http.GetCurrentSession(), http.RequestAborted))).RequireRateLimiting(LedgerRateLimits.WritePolicy);
        routes.MapPatch("/payment-methods/{paymentMethodId:guid}", async (Guid ledgerId, Guid paymentMethodId, HttpContext http, LedgerManagementService service) =>
        {
            var input = await ReadProtectedAsync(http, ledgerId, service.RequireLedgerWriterAsync, "revision", "name", "validFrom", "validTo", "hasValuation");
            return Reply(await service.UpdatePaymentMethodAsync(ledgerId, paymentMethodId, new MasterPatchInput(input), input.OptionalBoolean("hasValuation"), http.GetCurrentSession(), http.RequestAborted));
        }).RequireRateLimiting(LedgerRateLimits.WritePolicy);
        routes.MapDelete("/payment-methods/{paymentMethodId:guid}", async (Guid ledgerId, Guid paymentMethodId, HttpContext http, LedgerManagementService service) =>
            Reply(await service.DeletePaymentMethodAsync(ledgerId, paymentMethodId, BusinessDeleteInput.Read(http.Request.Query), http.GetCurrentSession(), http.RequestAborted))).RequireRateLimiting(LedgerRateLimits.WritePolicy);
        routes.MapGet("/people", async (Guid ledgerId, HttpContext http, LedgerManagementService service) =>
            Reply(await service.GetPeopleAsync(ledgerId, http.Request.Query.Keys.FirstOrDefault(), http.GetCurrentSession(), http.RequestAborted))).RequireRateLimiting(LedgerRateLimits.ReadPolicy);
        routes.MapPost("/people", async (Guid ledgerId, HttpContext http, LedgerManagementService service) =>
            Reply(await service.CreatePersonAsync(ledgerId, await ReadProtectedAsync(http, ledgerId, service.RequireLedgerAdminAsync, "name", "validFrom", "validTo"), BusinessRequestId.Read(http.Request.Headers), http.GetCurrentSession(), http.RequestAborted)))
            .RequireRateLimiting(LedgerRateLimits.WritePolicy);
        routes.MapPatch("/people/{personId:guid}", async (Guid ledgerId, Guid personId, HttpContext http, LedgerManagementService service) =>
        {
            var input = await ReadProtectedAsync(http, ledgerId, service.RequireLedgerParticipantAsync, "revision", "name", "validFrom", "validTo");
            return Reply(await service.UpdatePersonAsync(ledgerId, personId, new MasterPatchInput(input), http.GetCurrentSession(), http.RequestAborted));
        }).RequireRateLimiting(LedgerRateLimits.WritePolicy);
        routes.MapDelete("/people/{personId:guid}", async (Guid ledgerId, Guid personId, HttpContext http, LedgerManagementService service) =>
            Reply(await service.DeletePersonAsync(ledgerId, personId, BusinessDeleteInput.Read(http.Request.Query), http.GetCurrentSession(), http.RequestAborted)))
            .RequireRateLimiting(LedgerRateLimits.WritePolicy);
        routes.MapPut("/people/order", async (Guid ledgerId, HttpContext http, LedgerManagementService service) =>
            Reply(await service.SaveOrderAsync(ledgerId, await ReadProtectedAsync(http, ledgerId, service.RequireLedgerAdminAsync, "revision", "personIds"), http.GetCurrentSession(), http.RequestAborted)))
            .RequireRateLimiting(LedgerRateLimits.WritePolicy);
        routes.MapGet("/members", async (Guid ledgerId, HttpContext http, LedgerManagementService service) =>
            Reply(await service.GetMembersAsync(ledgerId, http.Request.Query.Keys.FirstOrDefault(), http.GetCurrentSession(), http.RequestAborted))).RequireRateLimiting(LedgerRateLimits.ReadPolicy);
        routes.MapPatch("/members/{accountId:guid}", async (Guid ledgerId, Guid accountId, HttpContext http, LedgerManagementService service) =>
            Reply(await service.UpdateMemberAsync(ledgerId, accountId, await ReadProtectedAsync(http, ledgerId, service.RequireLedgerAdminAsync, "revision", "role", "personId"), http.GetCurrentSession(), http.RequestAborted)))
            .RequireRateLimiting(LedgerRateLimits.WritePolicy);
        routes.MapDelete("/members/{accountId:guid}", async (Guid ledgerId, Guid accountId, HttpContext http, LedgerManagementService service) =>
            Reply(await service.ExcludeMemberAsync(ledgerId, accountId, BusinessDeleteInput.Read(http.Request.Query), http.GetCurrentSession(), http.RequestAborted)))
            .RequireRateLimiting(LedgerRateLimits.WritePolicy);
        routes.MapGet("/invitations", async (Guid ledgerId, HttpContext http, LedgerManagementService service) =>
            Reply(await service.GetInvitationsAsync(ledgerId, http.Request.Query.Keys.FirstOrDefault(), http.GetCurrentSession(), http.RequestAborted))).WithMetadata(new BusinessBodyPolicy(BusinessBody.Secret)).RequireRateLimiting(LedgerRateLimits.ReadPolicy);
        routes.MapPost("/invitations", async (Guid ledgerId, HttpContext http, LedgerManagementService service) =>
        {
            var input = await ReadProtectedAsync(http, ledgerId, service.RequireLedgerAdminAsync, "replaceInvitationId");
            Guid? replaceId = input.Has("replaceInvitationId") ? input.Uuid("replaceInvitationId") : null;
            return Reply(await service.CreateInvitationAsync(ledgerId, replaceId, BusinessRequestId.Read(http.Request.Headers),
                http.GetCurrentSession(), http.RequestAborted));
        })
            .WithMetadata(new BusinessBodyPolicy(BusinessBody.Secret)).RequireRateLimiting(LedgerRateLimits.WritePolicy);
        routes.MapDelete("/invitations/{invitationId:guid}", async (Guid ledgerId, Guid invitationId, HttpContext http, LedgerManagementService service) =>
            Reply(await service.RevokeInvitationAsync(ledgerId, invitationId, http.Request.Query.Keys.FirstOrDefault(), http.GetCurrentSession(), http.RequestAborted)))
            .WithMetadata(new BusinessBodyPolicy(BusinessBody.Secret | BusinessBody.NoRequest)).RequireRateLimiting(LedgerRateLimits.WritePolicy);

        var receive = app.MapGroup("/ledger-invitations").RequireAuthorization()
            .RequireBusinessBodyProtection(BusinessBody.Secret).AddEndpointFilter<LedgerApiFilter>();
        receive.MapPost("/preview", async (HttpContext http, LedgerManagementService service) =>
            Reply(await service.PreviewInvitationAsync((await ReadPayloadAsync(http, "token")).Text("token"), http.GetCurrentSession(), http.RequestAborted)))
            .RequireRateLimiting(LedgerRateLimits.ReadPolicy);
        receive.MapPost("/accept", async (HttpContext http, LedgerManagementService service) =>
            Reply(await service.AcceptInvitationAsync((await ReadPayloadAsync(http, "token")).Text("token"), http.GetCurrentSession(), http.RequestAborted)))
            .RequireRateLimiting(LedgerRateLimits.WritePolicy);
    }

    private static async Task<LedgerPayload> ReadProtectedAsync(HttpContext http, Guid ledgerId,
        Func<Guid, CurrentSession, CancellationToken, Task> require, params string[] allowed)
    {
        await require(ledgerId, http.GetCurrentSession(), http.RequestAborted);
        return await ReadPayloadAsync(http, allowed);
    }

    private static Task<LedgerPayload> ReadPayloadAsync(HttpContext http, params string[] allowed)
    {
        LedgerPayload.RequireEmptyQuery(http.Request.Query);
        return LedgerPayload.ReadAsync(http, allowed);
    }

    private static IResult Reply(object value) => value is LedgerCreatedBody created
        ? Results.Json(created.Body, statusCode: created.Replayed ? 200 : 201) : Results.Ok(value);
}
