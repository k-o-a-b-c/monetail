using Monetail.Domain.Masters;
using Monetail.Windows.Authentication;
using System.Net;
using System.Text.Json;
using Monetail.Windows.Client.Ledgers;

namespace Monetail.Windows.Client.Transport;

public sealed record PaymentMethodInfo(Guid PaymentMethodId, Guid OwnerPersonId, string Name,
    DateOnly? ValidFrom, DateOnly? ValidTo, Guid Revision, bool HasValuation = false);
public sealed record PaymentOwnerOrderInfo(Guid OwnerPersonId, Guid OrderRevision);
public sealed record PaymentMethodsInfo(PaymentMethodInfo[] PaymentMethods, PaymentOwnerOrderInfo[] OwnerOrderRevisions);

public sealed class PaymentMethodRequestException(HttpStatusCode status, string? code, string? field)
    : DefiniteApiResponseException("支払方法の操作を完了できませんでした。")
{
    public HttpStatusCode StatusCode { get; } = status;
    public string? Code { get; } = code;
    public string? Field { get; } = field;
}

public sealed partial class MonetailApiClient
{
    public Task<PaymentMethodsInfo> ListPaymentMethodsAsync(Guid ledgerId, CancellationToken token = default) =>
        ExecuteMasterAsync(ledgerId, (access, ct) => FetchPaymentsAsync(access, ledgerId, ct), Masters.UpdatePayments, token);

    public Task<PaymentMethodsInfo> GetPaymentsAsync(Guid ledgerId, CancellationToken token = default) =>
        Masters.GetPaymentsAsync(ledgerId,
            (read, ct) => ReadMasterAsync(read, ledgerId, (access, cancellation) => FetchPaymentsAsync(access, ledgerId, cancellation), ct),
            token);

    private async Task<PaymentMethodsInfo> FetchPaymentsAsync(string access, Guid ledgerId, CancellationToken cancellation)
    {
        using var json = await SendPaymentAsync(HttpMethod.Get, PaymentPath(ledgerId), access, null, cancellation);
        return ReadPayments(json.RootElement);
    }

    public Task<PaymentMethodsInfo> CreatePaymentMethodAsync(Guid ledgerId, PaymentMethodCreationDraft draft, CancellationToken token = default)
    {
        var body = CheckedPaymentBody(BusinessWriteSize.PaymentBody(draft.Input, draft.OwnerPersonId));
        return ExecuteMasterAsync(ledgerId, async (access, cancellation) =>
        {
            using var json = await SendPaymentAsync(HttpMethod.Post, PaymentPath(ledgerId), access,
                body, cancellation, idempotencyKey: draft.RequestId);
            var state = ReadPayments(json.RootElement);
            if (!state.PaymentMethods.Any(row => row.OwnerPersonId == draft.OwnerPersonId)) throw new ApiConnectionException();
            return state;
        }, Masters.UpdatePayments, token, write: true);
    }

    public Task<PaymentMethodsInfo> UpdatePaymentMethodAsync(Guid ledgerId, PaymentMethodInfo row,
        PaymentMethodChanges changes, CancellationToken token = default, Action? onNotFound = null)
    {
        CheckPaymentRowIds(row);
        var body = CheckedPaymentBody(BusinessWriteSize.Serialize(changes.Body(row)));
        return ExecuteMasterAsync(ledgerId, async (access, cancellation) =>
        {
            using var json = await SendPaymentAsync(HttpMethod.Patch, $"{PaymentPath(ledgerId)}/{row.PaymentMethodId:D}", access,
                body, cancellation, acceptsValuationConflict: row.HasValuation && changes.HasValuation == false);
            return ReadPayments(json.RootElement);
        }, Masters.UpdatePayments, token, write: true, onNotFound: onNotFound);
    }

    public Task<PaymentMethodsInfo> DeletePaymentMethodAsync(Guid ledgerId, PaymentMethodInfo row, CancellationToken token = default, Action? onNotFound = null) =>
        ExecuteMasterAsync(ledgerId, async (access, cancellation) =>
        {
            CheckPaymentRowIds(row);
            using var json = await SendPaymentAsync(HttpMethod.Delete, $"{PaymentPath(ledgerId)}/{row.PaymentMethodId:D}?revision={row.Revision:D}", access,
                null, cancellation);
            return ReadPayments(json.RootElement);
        }, Masters.UpdatePayments, token, write: true, onNotFound: onNotFound);
    public Task<PaymentMethodsInfo> SavePaymentMethodOrderAsync(Guid ledgerId, Guid ownerPersonId, Guid revision,
        IReadOnlyList<Guid> paymentMethodIds, CancellationToken token = default, Action? onNotFound = null)
    {
        var ids = paymentMethodIds.ToArray();
        PaymentMethodInput.CheckId(ownerPersonId, "ownerPersonId");
        PaymentMethodInput.CheckId(revision, "revision");
        if (ids.Any(id => id == Guid.Empty) || ids.Distinct().Count() != ids.Length)
            throw new PaymentMethodInputException("paymentMethodIds", "支払方法のIDを重複なく指定してください。");
        var body = CheckedPaymentBody(BusinessWriteSize.Serialize(new { ownerPersonId, revision, paymentMethodIds = ids }));
        return ExecuteMasterAsync(ledgerId, async (access, cancellation) =>
        {
            using var json = await SendPaymentAsync(HttpMethod.Put, $"{PaymentPath(ledgerId)}/order", access,
                body, cancellation);
            return ReadPayments(json.RootElement);
        }, Masters.UpdatePayments, token, write: true, onNotFound: onNotFound);
    }
    private static byte[] CheckedPaymentBody(byte[] bytes) =>
        CheckRequestSize(bytes, static () => new PaymentMethodRequestException(HttpStatusCode.RequestEntityTooLarge, null, null));

    private static void CheckPaymentRowIds(PaymentMethodInfo row)
    {
        PaymentMethodInput.CheckId(row.PaymentMethodId, "paymentMethodId"); PaymentMethodInput.CheckId(row.OwnerPersonId, "ownerPersonId");
        PaymentMethodInput.CheckId(row.Revision, "revision");
    }
    private static string PaymentPath(Guid ledgerId)
    {
        PaymentMethodInput.CheckId(ledgerId, "ledgerId");
        return $"ledgers/{ledgerId:D}/payment-methods";
    }
    private async Task<JsonDocument> SendPaymentAsync(HttpMethod method, string path, string access, byte[]? body,
        CancellationToken token, Guid? idempotencyKey = null, bool acceptsValuationConflict = false)
    {
        return ReadBusinessJson(await SendAsync(method, path, access, token, body,
            requestFailure: (status, code, field) => code == "payment_method_valuation_conflict" && !acceptsValuationConflict
                ? throw new ApiConnectionException() : new PaymentMethodRequestException(status, code, field),
            idempotencyKey: idempotencyKey, acceptsForbidden: method != HttpMethod.Get,
            master: MasterResource.PaymentMethods));
    }
    private static PaymentMethodsInfo ReadPayments(JsonElement json)
    {
        if (json.ValueKind != JsonValueKind.Object || !json.TryGetProperty("paymentMethods", out var rows) || rows.ValueKind != JsonValueKind.Array ||
            !json.TryGetProperty("ownerOrderRevisions", out var owners) || owners.ValueKind != JsonValueKind.Array)
            throw new ApiConnectionException();
        var payments = rows.EnumerateArray().Select(ReadPayment).ToArray();
        var versions = owners.EnumerateArray().Select(p => p.ValueKind == JsonValueKind.Object
            ? new PaymentOwnerOrderInfo(ReadUuidProperty(p, "ownerPersonId"), ReadUuidProperty(p, "orderRevision")) : throw new ApiConnectionException()).ToArray();
        var ownerIds = versions.Select(p => p.OwnerPersonId).ToHashSet();
        if (ownerIds.Count != versions.Length || payments.Select(p => p.PaymentMethodId).Distinct().Count() != payments.Length ||
            payments.Any(p => !ownerIds.Contains(p.OwnerPersonId))) throw new ApiConnectionException();
        // API配列順と有効期間外の行・0件人物の版をそのまま保持し、表示時の絞り込みは行わない。
        return new(payments, versions);
    }
    private static PaymentMethodInfo ReadPayment(JsonElement json)
    {
        if (json.ValueKind != JsonValueKind.Object || String(json, "name") is not { Length: > 0 and <= 100 } name || string.IsNullOrWhiteSpace(name))
            throw new ApiConnectionException();
        var from = ReadPersonDate(json, "validFrom"); var to = ReadPersonDate(json, "validTo");
        if (!ValidityPeriod.IsOrdered(from, to) || !json.TryGetProperty("hasValuation", out var valuation) ||
            valuation.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            throw new ApiConnectionException();
        return new(ReadUuidProperty(json, "paymentMethodId"), ReadUuidProperty(json, "ownerPersonId"), name, from, to, ReadUuidProperty(json, "revision"), valuation.GetBoolean());
    }
}
