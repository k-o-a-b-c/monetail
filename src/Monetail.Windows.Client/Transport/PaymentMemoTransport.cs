using System.Net;
using Monetail.Domain.Text;
using Monetail.Windows.Authentication;
using Monetail.Windows.Client.Ledgers;

namespace Monetail.Windows.Client.Transport;

public sealed record PaymentMemoInfo(Guid PaymentMethodId, DateOnly? CheckDate, string? Memo, Guid Revision);
internal sealed record PaymentMemosPayload(PaymentMemoInfo[] PaymentMemos);

public sealed class PaymentMemoRequestException(HttpStatusCode status, string? code, string? field = null)
    : DefiniteApiResponseException("支払メモの要求を完了できませんでした。")
{
    public HttpStatusCode StatusCode { get; } = status;
    public string? Code { get; } = code;
    public string? Field { get; } = field;
}

public enum PaymentMemoWriteFailureKind { Connection, Timeout, InvalidResponse }
public sealed class PaymentMemoWriteUncertainException(PaymentMemoWriteFailureKind kind) : Exception("保存結果を確認できませんでした。")
{
    public PaymentMemoWriteFailureKind Kind { get; } = kind;
}

public sealed partial class MonetailApiClient
{
    public Task<PaymentMemoInfo[]> GetPaymentMemosAsync(Guid ledgerId, CancellationToken token = default)
    {
        if (ledgerId == Guid.Empty)
            throw new ArgumentException("有効な家計簿IDを指定してください。", nameof(ledgerId));
        return ExecuteMasterAsync(ledgerId, (access, ct) => SendPaymentMemosAsync(ledgerId, access, null, ct), null, token);
    }

    public Task<PaymentMemoInfo[]> WritePaymentMemosAsync(PaymentMemoWriteRequest request, CancellationToken token = default,
        Action<HttpStatusCode>? onDenial = null)
    {
        CheckRequestSize(request.Body, static () => new PaymentMemoRequestException(HttpStatusCode.RequestEntityTooLarge, null));
        return ExecuteMasterAsync(request.LedgerId, async (access, ct) =>
        {
            try
            {
                return await SendPaymentMemosAsync(request.LedgerId, access, request, ct);
            }
            catch (ApiConnectionException)
            {
                throw new PaymentMemoWriteUncertainException(PaymentMemoWriteFailureKind.InvalidResponse);
            }
        }, null, token, write: true, onDenial: onDenial);
    }

    private Task<PaymentMemoInfo[]> SendPaymentMemosAsync(Guid ledgerId, string access, PaymentMemoWriteRequest? request, CancellationToken ct) =>
        SendResponseAsync(request is null ? HttpMethod.Get : HttpMethod.Patch, $"ledgers/{ledgerId:D}/payment-memos", access, ct,
            ReadPaymentMemosAsync, request?.Body, recordBoundaryFailure: (status, _) => new PaymentMemoRequestException(status, null),
            successStatus: HttpStatusCode.OK, validateSuccess: response => RequireJsonContent(response.Content),
            idempotencyKey: request?.RequestId, requestFailure: (status, code, field) => new PaymentMemoRequestException(status, code, field),
            acceptsForbidden: request is not null, acceptsBatchConflict: request is null ? null : request.AcceptsConflict,
            connectionFailure: request is null ? null : error => new PaymentMemoWriteUncertainException(
                error is OperationCanceledException ? PaymentMemoWriteFailureKind.Timeout : PaymentMemoWriteFailureKind.Connection));

    private static async Task<PaymentMemoInfo[]> ReadPaymentMemosAsync(HttpContent content, CancellationToken token)
    {
        var rows = RecordPayloadJson.Read<PaymentMemosPayload>(await ReadBusinessResponseAsync(content, token)).PaymentMemos;
        var ids = new HashSet<Guid>();
        if (rows is null || rows.Any(row => row is null || !ids.Add(row.PaymentMethodId) ||
            row.Revision.Version != 4 || (row.Revision.ToByteArray()[8] & 0xc0) != 0x80 ||
            row.CheckDate is null && row.Memo is null ||
            row.Memo is { } memo && (!SavedText.TryNormalize(memo, true, out var normalized) || normalized != memo)))
            throw new ApiConnectionException();
        return rows;
    }
}
