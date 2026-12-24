using Monetail.Domain.Ledgers;
using Monetail.Windows.Authentication;
using System.Net;
using Monetail.Windows.Client.Ledgers;

namespace Monetail.Windows.Client.Transport;

public sealed record TransferSummaryInfo(Guid TransferId, DateTime TransactionAt, string Name, Guid FromPaymentMethodId, Guid ToPaymentMethodId, int Amount, string? Memo);
public sealed record TransferListInfo(TransferSummaryInfo[] Transfers, string? NextCursor);
public sealed record TransferInfo(Guid TransferId, DateTime TransactionAt, string Name, Guid FromPaymentMethodId, Guid ToPaymentMethodId, int Amount, string? Memo, Guid Revision);
public sealed record TransferSuggestionsInfo(string[] Suggestions, bool HasMore);
public sealed record TransferAutofillInfo(Guid? FromPaymentMethodId, Guid? ToPaymentMethodId);

public sealed class TransferRequestException(HttpStatusCode status, string? code, string? field, PeoplePermissions? permissions = null, TransferInfo? latestTransfer = null)
    : DefiniteApiResponseException("振替の操作を完了できませんでした。")
{
    public HttpStatusCode StatusCode { get; } = status;
    public string? Code { get; } = code;
    public string? Field { get; } = field;
    public PeoplePermissions? Permissions { get; } = permissions;
    public TransferInfo? LatestTransfer { get; } = latestTransfer;
}

public sealed partial class MonetailApiClient
{
    public Task<TransferListInfo> ListTransfersAsync(Guid ledgerId, TransferListQuery query, CancellationToken token = default) =>
        Session.ExecuteAuthenticatedAsync(async (access, cancellation) =>
        {
            var page = await SendTransferAsync<TransferPagePayload>($"{TransferPath(ledgerId)}/transfers?{query.Query}", access, cancellation, stream: true, allowLegacyCursor: true);
            if (page.Transfers is null || page.Transfers.Select(row => row.TransferId).Distinct().Count() != page.Transfers.Count ||
                query.FocusTransferId is Guid focus && (page.Transfers.Count == 0 || page.Transfers[0].TransferId != focus)) throw new ApiConnectionException();
            return new TransferListInfo(page.Transfers.Select(row => row with { Memo = CheckTransfer(row.Name, row.FromPaymentMethodId, row.ToPaymentMethodId, row.Amount, row.Memo) }).ToArray(), page.NextCursor);
        }, token);
    public Task<TransferInfo> GetTransferAsync(Guid ledgerId, Guid transferId, CancellationToken token = default) =>
        Session.ExecuteAuthenticatedAsync(async (access, cancellation) =>
        {
            TransferQueries.Id(transferId, "transferId");
            var row = await SendTransferAsync<TransferInfo>($"{TransferPath(ledgerId)}/transfers/{transferId:D}", access, cancellation, stream: true);
            return ValidateTransfer(row, transferId);
        }, token);
    public Task<TransferSuggestionsInfo> GetTransferSuggestionsAsync(Guid ledgerId, TransferSuggestionQuery query, CancellationToken token = default) =>
        Session.ExecuteAuthenticatedAsync(async (access, cancellation) =>
        {
            var suffix = query.Query;
            var result = await SendTransferAsync<TransferSuggestionsPayload>($"{TransferPath(ledgerId)}/transfers/suggestions" + (suffix.Length == 0 ? "" : "?" + suffix), access, cancellation);
            if (result.Suggestions is null || result.Suggestions.Distinct(StringComparer.Ordinal).Count() != result.Suggestions.Count) throw new ApiConnectionException();
            return new TransferSuggestionsInfo(result.Suggestions.ToArray(), result.HasMore);
        }, token);
    public Task<TransferAutofillInfo> GetTransferAutofillAsync(Guid ledgerId, TransferAutofillQuery query, CancellationToken token = default) =>
        Session.ExecuteAuthenticatedAsync(async (access, cancellation) =>
        {
            var result = await SendTransferAsync<TransferAutofillInfo>($"{TransferPath(ledgerId)}/transfers/autofill?{query.Query}", access, cancellation);
            if (result.FromPaymentMethodId is null != (result.ToPaymentMethodId is null) ||
                result.FromPaymentMethodId is Guid from && (from == result.ToPaymentMethodId || query.FromPaymentMethodId is Guid requested && from != requested)) throw new ApiConnectionException();
            return result;
        }, token);
    private Task<T> SendTransferAsync<T>(string path, string access, CancellationToken token, bool stream = false, bool allowLegacyCursor = false) where T : class =>
        SendResponseAsync<T>(HttpMethod.Get, path, access, token,
            stream ? TransferJson.ReadAsync<T> : async (content, ct) => TransferJson.Read<T>(await ReadBoundedAsync(content, ct)),
            failure: ReadTransferFailure, problemFailure: (status, code, field) => new TransferRequestException(status, code, field), successStatus: HttpStatusCode.OK, allowLegacyCursor: allowLegacyCursor);
    private static string TransferPath(Guid ledgerId) { TransferQueries.Id(ledgerId, "ledgerId"); return $"ledgers/{ledgerId:D}"; }
    private static TransferInfo ValidateTransfer(TransferInfo row, Guid transferId)
    {
        if (row.TransferId != transferId || row.Revision.Version != 4 || (row.Revision.ToByteArray()[8] & 0xc0) != 0x80) throw new ApiConnectionException();
        return row with { Memo = CheckTransfer(row.Name, row.FromPaymentMethodId, row.ToPaymentMethodId, row.Amount, row.Memo) };
    }
    private static string? CheckTransfer(string name, Guid from, Guid to, int amount, string? memo)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Length > 100 || from == to || amount <= 0 || memo?.Length > 100 ||
            memo?.IndexOfAny(['\r', '\n', '\v', '\f', '\u0085', '\u2028', '\u2029']) >= 0) throw new ApiConnectionException();
        return memo is "" ? null : memo;
    }
    private static TransferRequestException ReadTransferFailure(HttpStatusCode status, byte[] bytes)
    {
        if (bytes.Length == 0) return new(status, null, null);
        var failure = TransferJson.Read<TransferFailurePayload>(bytes);
        PeoplePermissions? permission = null;
        if (failure.Permissions is { } payload)
        {
            if (payload.CurrentRole is { } name)
            {
                if (!TryReadEnum<LedgerRole>(name, out var role)) throw new ApiConnectionException();
                permission = new(role, payload.MyPersonId);
            }
            else
            {
                if (payload.MyPersonId is not null) throw new ApiConnectionException();
                permission = new(null, null);
            }
        }
        return new(status, failure.Code, failure.Field, status is HttpStatusCode.Forbidden or HttpStatusCode.NotFound ? permission : null);
    }
}
