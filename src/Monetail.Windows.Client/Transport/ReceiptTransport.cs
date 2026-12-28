using Monetail.Domain.Receipts;
using Monetail.Windows.Authentication;
using System.Net;
using Monetail.Windows.Client.Ledgers;

namespace Monetail.Windows.Client.Transport;

public sealed record ReceiptSummaryInfo(Guid ReceiptId, DateTime TransactionAt, string ShopName, string? ShopLocation, Guid PaymentMethodId, int TotalAmount, string? Memo, bool IsProvisional);
public sealed record ReceiptListInfo(ReceiptSummaryInfo[] Receipts, string? NextCursor);
public sealed record ReceiptInfo(Guid ReceiptId, DateTime TransactionAt, string ShopName, string? ShopLocation, Guid PaymentMethodId, bool IsProvisional,
    TaxInclusionMode TaxInclusionMode, TaxRoundingMode TaxRoundingMode, int? RecurrenceInterval, RecurrenceUnit? RecurrenceUnit, string? Memo, Guid Revision, ReceiptGroupInfo[] Groups);
public sealed record ReceiptGroupInfo(Guid GroupId, Guid CategoryId, string? Memo, ReceiptDetailInfo[] Details);
public sealed record ReceiptDetailInfo(Guid DetailId, int DisplayOrder, string Name, int UnitPrice, int Quantity, int DiscountAmount,
    decimal DiscountRate, decimal? TaxRate, ExpenseType ExpenseType, OccurrenceType OccurrenceType, string? Memo, Guid[] PersonIds);
public sealed record ReceiptSuggestionsInfo(string[] Suggestions, bool HasMore);
public sealed record ReceiptAutofillInfo(Guid? PaymentMethodId, TaxInclusionMode? TaxInclusionMode, TaxRoundingMode? TaxRoundingMode, string? ShopLocation);

public sealed class ReceiptRequestException(HttpStatusCode status, string? code, string? field)
    : DefiniteApiResponseException("レシートの操作を完了できませんでした。")
{
    public HttpStatusCode StatusCode { get; } = status;
    public string? Code { get; } = code;
    public string? Field { get; } = field;
}

public sealed partial class MonetailApiClient
{
    public Task<ReceiptListInfo> ListReceiptsAsync(Guid ledgerId, ReceiptListQuery query, CancellationToken token = default) =>
        Session.ExecuteAuthenticatedAsync(async (access, cancellation) =>
        {
            var bytes = await SendResponseAsync(HttpMethod.Get, $"{ReceiptPath(ledgerId)}/receipts?{query.Query}", access, cancellation,
                (content, ct) => ReadBusinessResponseAsync(content, ct, ResponseSizeFailure.SearchResult), recordBoundaryFailure: ReadReceiptFailure, successStatus: HttpStatusCode.OK,
                requestFailure: (status, code, field) => new ReceiptRequestException(status, code, field),
                cursorSent: query.Cursor is not null, acceptsZstd: true);
            var page = ReceiptJson.Read<ReceiptPagePayload>(bytes);
            if (page.Receipts is null || page.Receipts.Any(row => row is null) ||
                page.Receipts.Select(row => row.ReceiptId).Distinct().Count() != page.Receipts.Length ||
                (query.Month == "all" ? page.Receipts.Length > 100 : page.NextCursor is not null))
                throw new ApiConnectionException();
            foreach (var row in page.Receipts) CheckReceiptText(row.ShopName, row.ShopLocation);
            return new ReceiptListInfo(page.Receipts.Select(row => row with { Memo = ReceiptMemoValue.Normalize(row.Memo) }).ToArray(), page.NextCursor);
        }, token);
    public Task<ReceiptInfo> GetReceiptAsync(Guid ledgerId, Guid receiptId, CancellationToken token = default) =>
        Session.ExecuteAuthenticatedAsync(async (access, cancellation) =>
        {
            ReceiptQueries.Id(receiptId, "receiptId");
            var receipt = await SendResponseAsync(HttpMethod.Get, $"{ReceiptPath(ledgerId)}/receipts/{receiptId:D}", access, cancellation,
                ReceiptJson.ReadAsync<ReceiptInfo>, recordBoundaryFailure: ReadReceiptFailure,
                requestFailure: (status, code, field) => new ReceiptRequestException(status, code, field));
            return ValidateReceipt(receipt, receiptId);
        }, token);
    private static ReceiptInfo ValidateReceipt(ReceiptInfo receipt, Guid receiptId)
    {
        if (receipt.ReceiptId != receiptId || receipt.Groups is null || receipt.Groups.Any(g => g is null || g.Details is null) ||
            receipt.Groups.Select(g => g.GroupId).Distinct().Count() != receipt.Groups.Length ||
            receipt.Groups.Select(g => g.CategoryId).Distinct().Count() != receipt.Groups.Length) throw new ApiConnectionException();
        CheckReceiptText(receipt.ShopName, receipt.ShopLocation);
        if (receipt.RecurrenceInterval is null != (receipt.RecurrenceUnit is null) || receipt.RecurrenceInterval <= 0) throw new ApiConnectionException();
        var ids = new HashSet<Guid>();
        foreach (var detail in receipt.Groups.SelectMany(group => group.Details))
        {
            if (detail is null || !ids.Add(detail.DetailId) || detail.DisplayOrder < 0 || detail.Name is not { Length: <= 100 } || detail.Quantity <= 0 ||
                detail.DiscountRate is < 0 or > 100 || detail.PersonIds is null ||
                detail.PersonIds.Distinct().Count() != detail.PersonIds.Length) throw new ApiConnectionException();
        }
        return receipt with {
            Memo = ReceiptMemoValue.Normalize(receipt.Memo),
            Groups = receipt.Groups.Select(group => group with {
                Memo = ReceiptMemoValue.Normalize(group.Memo),
                Details = group.Details.Select(detail => detail with { Memo = ReceiptMemoValue.Normalize(detail.Memo) }).ToArray()
            }).ToArray()
        };
    }
    public Task<ReceiptSuggestionsInfo> GetReceiptSuggestionsAsync(Guid ledgerId, ReceiptSuggestionQuery query, CancellationToken token = default) =>
        Session.ExecuteAuthenticatedAsync(async (access, cancellation) =>
        {
            var result = await ReadReceiptHistoryAsync<ReceiptSuggestionsPayload>($"{ReceiptPath(ledgerId)}/receipts/suggestions?{query.Query}",
                access, cancellation, ResponseSizeFailure.SearchResult);
            if (result.Suggestions is null || result.HasMore && result.Suggestions.Count != 100 ||
                result.Suggestions.Distinct(StringComparer.Ordinal).Count() != result.Suggestions.Count)
                throw new ApiConnectionException();
            return new ReceiptSuggestionsInfo(result.Suggestions.ToArray(), result.HasMore);
        }, token);
    public Task<ReceiptAutofillInfo> GetReceiptAutofillAsync(Guid ledgerId, ReceiptAutofillQuery query, CancellationToken token = default) =>
        Session.ExecuteAuthenticatedAsync(async (access, cancellation) =>
        {
            var result = await ReadReceiptHistoryAsync<ReceiptAutofillInfo>($"{ReceiptPath(ledgerId)}/receipts/autofill?{query.Query}",
                access, cancellation, ResponseSizeFailure.FixedResponse);
            if (result.TaxInclusionMode is null != (result.TaxRoundingMode is null) || result.ShopLocation is { Length: 0 or > 100 })
                throw new ApiConnectionException();
            return result;
        }, token);

    private async Task<T> ReadReceiptHistoryAsync<T>(string path, string access, CancellationToken token, ResponseSizeFailure sizeFailure) where T : class
    {
        var bytes = await SendResponseAsync(HttpMethod.Get, path, access, token, (content, ct) => ReadBusinessResponseAsync(content, ct, sizeFailure),
            recordBoundaryFailure: ReadReceiptFailure, requestFailure: (status, code, field) => new ReceiptRequestException(status, code, field),
            successStatus: HttpStatusCode.OK, validateSuccess: response => RequireJsonContent(response.Content), acceptsZstd: true);
        return ReceiptJson.ReadHistory<T>(bytes);
    }

    private static string ReceiptPath(Guid ledgerId) { ReceiptQueries.Id(ledgerId, "ledgerId"); return $"ledgers/{ledgerId:D}"; }
    private static void CheckReceiptText(string name, string? location)
    {
        if (name is not { Length: <= 100 } || location?.Length > 100) throw new ApiConnectionException();
    }
    private static ReceiptRequestException ReadReceiptFailure(HttpStatusCode status, byte[] bytes)
    {
        if (bytes.Length == 0) return new(status, null, null);
        using var json = Parse(bytes);
        return new(status, String(json.RootElement, "code"), String(json.RootElement, "field"));
    }
}
