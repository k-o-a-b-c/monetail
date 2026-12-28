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

public sealed class TransferRequestException(HttpStatusCode status, string? code, string? field)
    : DefiniteApiResponseException("振替の操作を完了できませんでした。")
{
    public HttpStatusCode StatusCode { get; } = status;
    public string? Code { get; } = code;
    public string? Field { get; } = field;
}

public sealed partial class MonetailApiClient
{
    public Task<TransferListInfo> ListTransfersAsync(Guid ledgerId, TransferListQuery query, CancellationToken token = default) =>
        Session.ExecuteAuthenticatedAsync(async (access, cancellation) =>
        {
            var bytes = await GetTransferRecordBytesAsync($"{TransferPath(ledgerId)}/transfers?{query.Query}", access, cancellation,
                ResponseSizeFailure.SearchResult, cursorSent: query.Cursor is not null);
            var page = TransferJson.ReadRecord<TransferPagePayload>(bytes);
            if (page.Transfers is null || page.Transfers.Any(row => row is null) ||
                page.Transfers.Select(row => row.TransferId).Distinct().Count() != page.Transfers.Length ||
                (query.Month == "all" ? page.Transfers.Length > 100 : page.NextCursor is not null))
                throw new ApiConnectionException();
            return new TransferListInfo(page.Transfers.Select(row => row with { Memo = CheckTransfer(row.Name, row.FromPaymentMethodId, row.ToPaymentMethodId, row.Amount, row.Memo) }).ToArray(), page.NextCursor);
        }, token);
    public Task<TransferInfo> GetTransferAsync(Guid ledgerId, Guid transferId, CancellationToken token = default) =>
        Session.ExecuteAuthenticatedAsync((access, cancellation) => ReadTransferDetailAsync(ledgerId, transferId, access, cancellation), token);

    // 競合後の明示再読込では、対象不在・拒否に対する既存の権限確認も適用する。
    public Task<TransferInfo> ReloadTransferAsync(Guid ledgerId, Guid transferId, CancellationToken token = default) =>
        ExecuteMasterAsync(ledgerId, (access, cancellation) => ReadTransferDetailAsync(ledgerId, transferId, access, cancellation), null, token);

    private async Task<TransferInfo> ReadTransferDetailAsync(Guid ledgerId, Guid transferId, string access, CancellationToken cancellation)
    {
        TransferQueries.Id(transferId, "transferId");
        var bytes = await GetTransferRecordBytesAsync($"{TransferPath(ledgerId)}/transfers/{transferId:D}", access, cancellation, ResponseSizeFailure.FixedResponse);
        return ValidateTransfer(TransferJson.ReadRecord<TransferInfo>(bytes), transferId);
    }

    private Task<byte[]> GetTransferRecordBytesAsync(string path, string access, CancellationToken token, ResponseSizeFailure sizeFailure, bool cursorSent = false) =>
        SendResponseAsync(HttpMethod.Get, path, access, token, (content, ct) => ReadBusinessResponseAsync(content, ct, sizeFailure),
            recordBoundaryFailure: ReadTransferFailure, requestFailure: (status, code, field) => new TransferRequestException(status, code, field),
            successStatus: HttpStatusCode.OK, validateSuccess: response => RequireJsonContent(response.Content),
            cursorSent: cursorSent, acceptsZstd: true);

    public Task<TransferSuggestionsInfo> GetTransferSuggestionsAsync(Guid ledgerId, TransferSuggestionQuery query, CancellationToken token = default) =>
        Session.ExecuteAuthenticatedAsync(async (access, cancellation) =>
        {
            var suffix = query.Query;
            var result = await SendTransferHistoryAsync<TransferSuggestionsPayload>($"{TransferPath(ledgerId)}/transfers/suggestions" + (suffix.Length == 0 ? "" : "?" + suffix), access, cancellation);
            if (result.Suggestions is null || result.Suggestions.Distinct(StringComparer.Ordinal).Count() != result.Suggestions.Count) throw new ApiConnectionException();
            return new TransferSuggestionsInfo(result.Suggestions.ToArray(), result.HasMore);
        }, token);
    public Task<TransferAutofillInfo> GetTransferAutofillAsync(Guid ledgerId, TransferAutofillQuery query, CancellationToken token = default) =>
        Session.ExecuteAuthenticatedAsync(async (access, cancellation) =>
        {
            var result = await SendTransferHistoryAsync<TransferAutofillInfo>($"{TransferPath(ledgerId)}/transfers/autofill?{query.Query}", access, cancellation, acceptsForbidden: true);
            if (result.FromPaymentMethodId is null != (result.ToPaymentMethodId is null) ||
                result.FromPaymentMethodId is Guid from && (from == result.ToPaymentMethodId || query.FromPaymentMethodId is Guid requested && from != requested)) throw new ApiConnectionException();
            return result;
        }, token);
    private Task<T> SendTransferHistoryAsync<T>(string path, string access, CancellationToken token, bool acceptsForbidden = false) where T : class =>
        SendResponseAsync<T>(HttpMethod.Get, path, access, token,
            async (content, ct) => TransferJson.Read<T>(await ReadBoundedAsync(content, ct)),
            recordBoundaryFailure: ReadTransferFailure, requestFailure: (status, code, field) => new TransferRequestException(status, code, field), successStatus: HttpStatusCode.OK, acceptsForbidden: acceptsForbidden);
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
        // 移行対象外の旧境界応答の解析結果は従来どおり維持する。本文の権限は採用しない。
        if (failure.Permissions is { } payload &&
            (payload.CurrentRole is { } name
                ? !TryReadEnum<LedgerRole>(name, out _)
                : payload.MyPersonId is not null))
            throw new ApiConnectionException();
        return new(status, failure.Code, failure.Field);
    }
}
