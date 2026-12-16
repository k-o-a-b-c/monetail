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
        global::Monetail.Api.Features.Monetail.Receipts.ReceiptHistoryEndpoints.Map(app);
        var routes = app.MapGroup("/ledgers/{ledgerId:guid}").RequireAuthorization()
            .WithBusinessFormat().RequireBusinessCsrfProtection().AddEndpointFilter<LedgerApiFilter>();
        routes.MapGet("/tax-rates", async (Guid ledgerId, HttpContext http, LedgerManagementService service) =>
            Reply(await service.GetTaxRatesAsync(ledgerId, http.GetCurrentSession(), http.RequestAborted))).RequireRateLimiting(LedgerRateLimits.ReadPolicy);
        routes.MapGet("/categories", async (Guid ledgerId, HttpContext http, LedgerManagementService service) =>
            Reply(await service.GetCategoriesAsync(ledgerId, http.GetCurrentSession(), http.RequestAborted))).RequireRateLimiting(LedgerRateLimits.ReadPolicy);
        routes.MapPost("/categories", async (Guid ledgerId, HttpContext http, LedgerManagementService service) =>
            Reply(await service.CreateCategoryAsync(ledgerId, await LedgerPayload.ReadAsync(http, "requestId", "name", "incomeExpense", "taxCategoryCode", "validFrom", "validTo"), http.GetCurrentSession(), http.RequestAborted))).RequireRateLimiting(LedgerRateLimits.WritePolicy);
        routes.MapPut("/categories/order", async (Guid ledgerId, HttpContext http, LedgerManagementService service) =>
            Reply(await service.SaveCategoryOrderAsync(ledgerId, await LedgerPayload.ReadAsync(http, "revision", "categoryIds"), http.GetCurrentSession(), http.RequestAborted))).RequireRateLimiting(LedgerRateLimits.WritePolicy);
        routes.MapPatch("/categories/{categoryId:guid}", async (Guid ledgerId, Guid categoryId, HttpContext http, LedgerManagementService service) =>
            Reply(await service.UpdateCategoryAsync(ledgerId, categoryId, await LedgerPayload.ReadAsync(http, "revision", "name", "incomeExpense", "taxCategoryCode", "validFrom", "validTo"), http.GetCurrentSession(), http.RequestAborted))).RequireRateLimiting(LedgerRateLimits.WritePolicy);
        routes.MapDelete("/categories/{categoryId:guid}", async (Guid ledgerId, Guid categoryId, HttpContext http, LedgerManagementService service) =>
            Reply(await service.DeleteCategoryAsync(ledgerId, categoryId, await LedgerPayload.ReadAsync(http, "revision"), http.GetCurrentSession(), http.RequestAborted))).RequireRateLimiting(LedgerRateLimits.WritePolicy);
        routes.MapGet("/payment-methods", async (Guid ledgerId, HttpContext http, LedgerManagementService service) =>
            Reply(await service.GetPaymentMethodsAsync(ledgerId, http.GetCurrentSession(), http.RequestAborted))).RequireRateLimiting(LedgerRateLimits.ReadPolicy);
        routes.MapPost("/payment-methods", async (Guid ledgerId, HttpContext http, LedgerManagementService service) =>
            Reply(await service.CreatePaymentMethodAsync(ledgerId, await LedgerPayload.ReadAsync(http, "requestId", "ownerPersonId", "name", "validFrom", "validTo"), http.GetCurrentSession(), http.RequestAborted))).RequireRateLimiting(LedgerRateLimits.WritePolicy);
        routes.MapPut("/payment-methods/order", async (Guid ledgerId, HttpContext http, LedgerManagementService service) =>
            Reply(await service.SavePaymentOrderAsync(ledgerId, await LedgerPayload.ReadAsync(http, "ownerPersonId", "revision", "paymentMethodIds"), http.GetCurrentSession(), http.RequestAborted))).RequireRateLimiting(LedgerRateLimits.WritePolicy);
        routes.MapPatch("/payment-methods/{paymentMethodId:guid}", async (Guid ledgerId, Guid paymentMethodId, HttpContext http, LedgerManagementService service) =>
            Reply(await service.UpdatePaymentMethodAsync(ledgerId, paymentMethodId, await LedgerPayload.ReadAsync(http, "revision", "name", "validFrom", "validTo"), http.GetCurrentSession(), http.RequestAborted))).RequireRateLimiting(LedgerRateLimits.WritePolicy);
        routes.MapDelete("/payment-methods/{paymentMethodId:guid}", async (Guid ledgerId, Guid paymentMethodId, HttpContext http, LedgerManagementService service) =>
            Reply(await service.DeletePaymentMethodAsync(ledgerId, paymentMethodId, await LedgerPayload.ReadAsync(http, "revision"), http.GetCurrentSession(), http.RequestAborted))).RequireRateLimiting(LedgerRateLimits.WritePolicy);
        routes.MapGet("/people", async (Guid ledgerId, HttpContext http, LedgerManagementService service) =>
            Reply(await service.GetPeopleAsync(ledgerId, http.GetCurrentSession(), http.RequestAborted))).RequireRateLimiting(LedgerRateLimits.ReadPolicy);
        routes.MapPost("/people", async (Guid ledgerId, HttpContext http, LedgerManagementService service) =>
            Reply(await service.CreatePersonAsync(ledgerId, await LedgerPayload.ReadAsync(http, "requestId", "name", "validFrom", "validTo"), http.GetCurrentSession(), http.RequestAborted)))
            .RequireRateLimiting(LedgerRateLimits.WritePolicy);
        routes.MapPatch("/people/{personId:guid}", async (Guid ledgerId, Guid personId, HttpContext http, LedgerManagementService service) =>
            Reply(await service.UpdatePersonAsync(ledgerId, personId, await LedgerPayload.ReadAsync(http, "revision", "name", "validFrom", "validTo"), http.GetCurrentSession(), http.RequestAborted)))
            .RequireRateLimiting(LedgerRateLimits.WritePolicy);
        routes.MapDelete("/people/{personId:guid}", async (Guid ledgerId, Guid personId, HttpContext http, LedgerManagementService service) =>
            Reply(await service.DeletePersonAsync(ledgerId, personId, await LedgerPayload.ReadAsync(http, "revision"), http.GetCurrentSession(), http.RequestAborted)))
            .RequireRateLimiting(LedgerRateLimits.WritePolicy);
        routes.MapPut("/people/order", async (Guid ledgerId, HttpContext http, LedgerManagementService service) =>
            Reply(await service.SaveOrderAsync(ledgerId, await LedgerPayload.ReadAsync(http, "revision", "personIds"), http.GetCurrentSession(), http.RequestAborted)))
            .RequireRateLimiting(LedgerRateLimits.WritePolicy);
        routes.MapGet("/members", async (Guid ledgerId, HttpContext http, LedgerManagementService service) =>
            Reply(await service.GetMembersAsync(ledgerId, http.GetCurrentSession(), http.RequestAborted))).RequireRateLimiting(LedgerRateLimits.ReadPolicy);
        routes.MapGet("/members/{accountId}/edit", async (Guid ledgerId, string accountId, HttpContext http, LedgerManagementService service) =>
            Reply(await service.GetMemberEditAsync(ledgerId, accountId, http.GetCurrentSession(), http.RequestAborted))).RequireRateLimiting(LedgerRateLimits.ReadPolicy);
        routes.MapPatch("/members/{accountId}", async (Guid ledgerId, string accountId, HttpContext http, LedgerManagementService service) =>
            Reply(await service.UpdateMemberAsync(ledgerId, accountId, await LedgerPayload.ReadAsync(http, "revision", "role", "personId"), http.GetCurrentSession(), http.RequestAborted)))
            .RequireRateLimiting(LedgerRateLimits.WritePolicy);
        routes.MapDelete("/members/{accountId}", async (Guid ledgerId, string accountId, HttpContext http, LedgerManagementService service) =>
            Reply(await service.ExcludeMemberAsync(ledgerId, accountId, await LedgerPayload.ReadAsync(http, "revision"), http.GetCurrentSession(), http.RequestAborted)))
            .RequireRateLimiting(LedgerRateLimits.WritePolicy);
        routes.MapGet("/invitations", async (Guid ledgerId, HttpContext http, LedgerManagementService service) =>
            Reply(await service.GetInvitationsAsync(ledgerId, http.GetCurrentSession(), http.RequestAborted))).WithMetadata(new BusinessBodyPolicy(BusinessBody.Secret)).RequireRateLimiting(LedgerRateLimits.ReadPolicy);
        routes.MapPost("/invitations", async (Guid ledgerId, HttpContext http, LedgerManagementService service) =>
            Reply(await service.CreateInvitationAsync(ledgerId, await LedgerPayload.ReadAsync(http, "requestId"), http.GetCurrentSession(), http.RequestAborted)))
            .WithMetadata(new BusinessBodyPolicy(BusinessBody.Secret)).RequireRateLimiting(LedgerRateLimits.WritePolicy);
        routes.MapDelete("/invitations/{invitationId:guid}", async (Guid ledgerId, Guid invitationId, HttpContext http, LedgerManagementService service) =>
            Reply(await service.RevokeInvitationAsync(ledgerId, invitationId, http.GetCurrentSession(), http.RequestAborted)))
            .WithMetadata(new BusinessBodyPolicy(BusinessBody.Secret | BusinessBody.NoRequest)).RequireRateLimiting(LedgerRateLimits.WritePolicy);

        var receive = app.MapGroup("/ledger-invitations").RequireAuthorization()
            .WithBusinessFormat().WithMetadata(new BusinessBodyPolicy(BusinessBody.Secret)).RequireBusinessCsrfProtection().AddEndpointFilter<LedgerApiFilter>();
        receive.MapPost("/preview", async (HttpContext http, LedgerManagementService service) =>
            Reply(await service.PreviewInvitationAsync((await LedgerPayload.ReadAsync(http, "token")).Text("token"), http.GetCurrentSession(), http.RequestAborted)))
            .RequireRateLimiting(LedgerRateLimits.ReadPolicy);
        receive.MapPost("/accept", async (HttpContext http, LedgerManagementService service) =>
            Reply(await service.AcceptInvitationAsync((await LedgerPayload.ReadAsync(http, "token")).Text("token"), http.GetCurrentSession(), http.RequestAborted)))
            .RequireRateLimiting(LedgerRateLimits.WritePolicy);
    }

    private static IResult Reply(object value) => value is LedgerCreatedBody created
        ? Results.Json(created.Body, statusCode: created.Replayed ? 200 : 201) : Results.Ok(value);
}
