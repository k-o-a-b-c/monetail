using Monetail.Domain.Ledgers;
using Monetail.Windows.Authentication;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Monetail.Windows.Client.Ledgers;

namespace Monetail.Windows.Client.Transport;

public sealed record PaymentMethodInfo(Guid PaymentMethodId, Guid OwnerPersonId, string Name, int DisplayOrder,
    DateOnly? ValidFrom, DateOnly? ValidTo, Guid Revision);
public sealed record PaymentOwnerOrderInfo(Guid OwnerPersonId, Guid OrderRevision);
public sealed record PaymentMethodsInfo(PaymentMethodInfo[] PaymentMethods, PaymentOwnerOrderInfo[] OwnerOrderRevisions,
    Guid? MyPersonId, LedgerRole CurrentRole);
public sealed record PaymentMethodCreationInfo(Guid PaymentMethodId, PaymentMethodsInfo State);
public sealed record PaymentMethodOrderInfo(Guid OwnerPersonId, Guid OrderRevision, PaymentMethodInfo[] PaymentMethods)
{
    public PaymentMethodsInfo ApplyTo(PaymentMethodsInfo current)
    {
        var others = current.PaymentMethods.Where(row => row.OwnerPersonId != OwnerPersonId).ToArray();
        if (others.Select(row => row.PaymentMethodId).Intersect(PaymentMethods.Select(row => row.PaymentMethodId)).Any())
            throw new ApiConnectionException();
        return current with
        {
            PaymentMethods = others.Concat(PaymentMethods).OrderBy(row => row.OwnerPersonId.ToString("N"), StringComparer.Ordinal).ToArray(),
            OwnerOrderRevisions = current.OwnerOrderRevisions.Select(row => row.OwnerPersonId == OwnerPersonId
                ? row with { OrderRevision = OrderRevision } : row).ToArray()
        };
    }
}

public sealed class PaymentMethodRequestException(HttpStatusCode status, string? code, string? field,
    PaymentMethodInfo? latestPaymentMethod = null,
    PaymentMethodOrderInfo? latestOrder = null, PeoplePermissions? permissions = null)
    : DefiniteApiResponseException("支払方法の操作を完了できませんでした。")
{
    public HttpStatusCode StatusCode { get; } = status;
    public string? Code { get; } = code;
    public string? Field { get; } = field;
    public PaymentMethodInfo? LatestPaymentMethod { get; } = latestPaymentMethod;
    public PaymentMethodOrderInfo? LatestOrder { get; } = latestOrder;
    public PeoplePermissions? Permissions { get; } = permissions;
}

public sealed partial class MonetailApiClient
{
    public Task<PaymentMethodsInfo> ListPaymentMethodsAsync(Guid ledgerId, CancellationToken token = default) =>
        ExecuteMasterAsync(ledgerId, (access, ct) => FetchPaymentsAsync(access, ledgerId, ct), Masters.UpdatePayments, token);

    public Task<PaymentMethodsInfo> GetPaymentsAsync(Guid ledgerId, CancellationToken token = default) =>
        Masters.GetPaymentsAsync(ledgerId,
            (read, ct) => ReadMasterAsync(read, ledgerId, (access, cancellation) => FetchPaymentsAsync(access, ledgerId, cancellation), ct),
            token, confirm: mismatch => ConfirmMasterReadAsync(ledgerId, mismatch, token));

    private async Task<PaymentMethodsInfo> FetchPaymentsAsync(string access, Guid ledgerId, CancellationToken cancellation)
    {
        using var json = await SendPaymentAsync(HttpMethod.Get, PaymentPath(ledgerId), access, null, cancellation);
        return ReadPayments(json.RootElement);
    }

    public Task<PaymentMethodCreationInfo> CreatePaymentMethodAsync(Guid ledgerId, PaymentMethodCreationDraft draft, CancellationToken token = default) =>
        ExecuteMasterAsync(ledgerId, async (access, cancellation) =>
        {
            using var json = await SendPaymentAsync(HttpMethod.Post, PaymentPath(ledgerId), access,
                new { draft.OwnerPersonId, draft.Input.Name, draft.Input.ValidFrom, draft.Input.ValidTo }, cancellation, idempotencyKey: draft.RequestId);
            var state = ReadPayments(json.RootElement);
            var id = ReadUuidProperty(json.RootElement, "paymentMethodId");
            if (!state.PaymentMethods.Any(row => row.PaymentMethodId == id && row.OwnerPersonId == draft.OwnerPersonId)) throw new ApiConnectionException();
            return new PaymentMethodCreationInfo(id, state);
        }, (generation, ledger, created) => Masters.UpdatePayments(generation, ledger, created.State), token, write: true);
    public Task<PaymentMethodsInfo> UpdatePaymentMethodAsync(Guid ledgerId, PaymentMethodInfo row,
        PaymentMethodChanges changes, CancellationToken token = default) =>
        ExecuteMasterAsync(ledgerId, async (access, cancellation) =>
        {
            CheckPaymentRowIds(row);
            using var json = await SendPaymentAsync(HttpMethod.Patch, $"{PaymentPath(ledgerId)}/{row.PaymentMethodId:N}", access,
                changes.Body(row), cancellation, row);
            return ReadPayments(json.RootElement);
        }, Masters.UpdatePayments, token, write: true);
    public Task<PaymentMethodsInfo> DeletePaymentMethodAsync(Guid ledgerId, PaymentMethodInfo row, CancellationToken token = default) =>
        ExecuteMasterAsync(ledgerId, async (access, cancellation) =>
        {
            CheckPaymentRowIds(row);
            using var json = await SendPaymentAsync(HttpMethod.Delete, $"{PaymentPath(ledgerId)}/{row.PaymentMethodId:N}?revision={row.Revision:D}", access,
                null, cancellation, row);
            return ReadPayments(json.RootElement);
        }, Masters.UpdatePayments, token, write: true);
    public Task<PaymentMethodsInfo> SavePaymentMethodOrderAsync(Guid ledgerId, Guid ownerPersonId, Guid revision,
        IReadOnlyList<Guid> paymentMethodIds, CancellationToken token = default)
    {
        var ids = paymentMethodIds.ToArray();
        return ExecuteMasterAsync(ledgerId, async (access, cancellation) =>
        {
            PaymentMethodInput.CheckId(ownerPersonId, "ownerPersonId");
            PaymentMethodInput.CheckId(revision, "revision");
            if (ids.Any(id => id == Guid.Empty) || ids.Distinct().Count() != ids.Length)
                throw new PaymentMethodInputException("paymentMethodIds", "支払方法のIDを重複なく指定してください。");
            using var json = await SendPaymentAsync(HttpMethod.Put, $"{PaymentPath(ledgerId)}/order", access,
                new { ownerPersonId, revision, paymentMethodIds = ids }, cancellation, owner: ownerPersonId);
            return ReadPayments(json.RootElement);
        }, Masters.UpdatePayments, token, (generation, ledger, error) =>
        {
            if (error is PaymentMethodRequestException { LatestOrder: { } latest })
                Masters.UpdatePaymentsOrder(generation, ledger, latest);
        }, write: true);
    }
    private static void CheckPaymentRowIds(PaymentMethodInfo row)
    {
        PaymentMethodInput.CheckId(row.PaymentMethodId, "paymentMethodId"); PaymentMethodInput.CheckId(row.OwnerPersonId, "ownerPersonId");
        PaymentMethodInput.CheckId(row.Revision, "revision");
    }
    private static string PaymentPath(Guid ledgerId)
    {
        PaymentMethodInput.CheckId(ledgerId, "ledgerId"); return $"ledgers/{ledgerId:N}/payment-methods";
    }
    private async Task<JsonDocument> SendPaymentAsync(HttpMethod method, string path, string access, object? input,
        CancellationToken token, PaymentMethodInfo? row = null, Guid? owner = null, Guid? idempotencyKey = null)
    {
        using var body = input is null ? null : JsonContent.Create(input);
        return Parse(await SendAsync(method, path, access, token, body,
            ReadPaymentFailure,
            problemFailure: (status, code, field) => new PaymentMethodRequestException(status, code, field), idempotencyKey: idempotencyKey,
            master: MasterResource.PaymentMethods, revisionConflict: owner is Guid target ? latest =>
            {
                var order = ReadPaymentOrder(latest);
                if (order.OwnerPersonId != target) throw new ApiConnectionException();
                return new PaymentMethodRequestException(HttpStatusCode.Conflict, "revision_conflict", null, latestOrder: order);
            } : row is null ? null : latest =>
            {
                var value = ReadPayment(latest);
                if (value.PaymentMethodId != row.PaymentMethodId || value.OwnerPersonId != row.OwnerPersonId) throw new ApiConnectionException();
                return new PaymentMethodRequestException(HttpStatusCode.Conflict, "revision_conflict", null, latestPaymentMethod: value);
            }));
    }
    private static PaymentMethodRequestException ReadPaymentFailure(HttpStatusCode status, byte[] bytes)
    {
        if (status is HttpStatusCode.Forbidden or HttpStatusCode.NotFound or HttpStatusCode.TooManyRequests)
        {
            var error = ReadPeopleFailure(status, bytes);
            return new(status, error.Code, error.Field, permissions: error.Permissions);
        }
        using var json = Parse(bytes); var root = json.RootElement; var code = String(root, "code"); var field = String(root, "field");
        return new(status, code, field);
    }
    private static PaymentMethodsInfo ReadPayments(JsonElement json)
    {
        if (json.ValueKind != JsonValueKind.Object || !json.TryGetProperty("paymentMethods", out var rows) || rows.ValueKind != JsonValueKind.Array ||
            !json.TryGetProperty("ownerOrderRevisions", out var owners) || owners.ValueKind != JsonValueKind.Array ||
            !TryReadEnum<LedgerRole>(String(json, "currentRole"), out var currentRole) || !json.TryGetProperty("myPersonId", out var mine)) throw new ApiConnectionException();
        var payments = rows.EnumerateArray().Select(ReadPayment).ToArray();
        var versions = owners.EnumerateArray().Select(p => p.ValueKind == JsonValueKind.Object
            ? new PaymentOwnerOrderInfo(ReadUuidProperty(p, "ownerPersonId"), ReadUuidProperty(p, "orderRevision")) : throw new ApiConnectionException()).ToArray();
        Guid? myId = mine.ValueKind == JsonValueKind.Null ? null : ReadUuid(mine);
        var ownerIds = versions.Select(p => p.OwnerPersonId).ToHashSet();
        if (ownerIds.Count != versions.Length || payments.Select(p => p.PaymentMethodId).Distinct().Count() != payments.Length ||
            payments.Any(p => !ownerIds.Contains(p.OwnerPersonId)) || myId is not null && !ownerIds.Contains(myId.Value)) throw new ApiConnectionException();
        // API配列順と有効期間外の行・0件人物の版をそのまま保持し、表示時の絞り込みは行わない。
        return new(payments, versions, myId, currentRole);
    }
    private static PaymentMethodInfo ReadPayment(JsonElement json)
    {
        if (json.ValueKind != JsonValueKind.Object || String(json, "name") is not { Length: > 0 and <= 100 } name || string.IsNullOrWhiteSpace(name) ||
            !json.TryGetProperty("displayOrder", out var order) || order.ValueKind != JsonValueKind.Number || !order.TryGetInt32(out var position) || position < 0)
            throw new ApiConnectionException();
        var from = ReadPersonDate(json, "validFrom"); var to = ReadPersonDate(json, "validTo");
        if (from > to) throw new ApiConnectionException();
        return new(ReadUuidProperty(json, "paymentMethodId"), ReadUuidProperty(json, "ownerPersonId"), name, position, from, to, ReadUuidProperty(json, "revision"));
    }
    private static PaymentMethodOrderInfo ReadPaymentOrder(JsonElement json)
    {
        if (json.ValueKind != JsonValueKind.Object ||
            !json.TryGetProperty("paymentMethods", out var values) || values.ValueKind != JsonValueKind.Array)
            throw new ApiConnectionException();
        var owner = ReadUuidProperty(json, "ownerPersonId");
        var payments = values.EnumerateArray().Select(ReadPayment).ToArray();
        if (payments.Any(row => row.OwnerPersonId != owner) || payments.Select(row => row.PaymentMethodId).Distinct().Count() != payments.Length)
            throw new ApiConnectionException();
        return new(owner, ReadUuidProperty(json, "orderRevision"), payments);
    }
}
