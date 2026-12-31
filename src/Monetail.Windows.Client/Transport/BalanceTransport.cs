using System.Globalization;
using System.Net;
using Monetail.Windows.Authentication;
using Monetail.Windows.Client.Ledgers;

namespace Monetail.Windows.Client.Transport;

public sealed record BalanceInfo(Guid BalanceId, DateOnly Date, Guid PaymentMethodId, long? Balance, long? ValuationAmount, string? Memo, Guid Revision);
public sealed record BalanceListInfo(BalanceInfo[] Balances, string? NextCursor);

public sealed class BalanceRequestException(HttpStatusCode status, string? code, string? field = null)
    : DefiniteApiResponseException("残高の要求を完了できませんでした。")
{
    public HttpStatusCode StatusCode { get; } = status;
    public string? Code { get; } = code;
    public string? Field { get; } = field;
}

public sealed partial class MonetailApiClient
{
    public Task<BalanceListInfo> ListBalancesAsync(Guid ledgerId, BalanceListQuery query, CancellationToken token = default)
    {
        return GetBalancePayloadAsync(ledgerId, $"balances?{query.Query}", bytes =>
        {
            var page = RecordPayloadJson.Read<BalanceListInfo>(bytes);
            if (page.Balances is null || (query.Month != "all" && page.NextCursor is not null))
                throw new ApiConnectionException();
            var ids = new HashSet<Guid>();
            DateOnly? previous = null;
            var days = 0;
            foreach (var row in page.Balances)
            {
                if (row is null || !ids.Add(row.BalanceId) || row.Balance is null && row.ValuationAmount is null ||
                    row.Date > previous || query.PaymentMethodId is { } method && row.PaymentMethodId != method)
                    throw new ApiConnectionException();
                if (previous != row.Date)
                {
                    if (query.Month == "all" ? ++days > 100 : row.Date.ToString("yyyy-MM", CultureInfo.InvariantCulture) != query.Month)
                        throw new ApiConnectionException();
                    previous = row.Date;
                }
            }
            return page;
        }, ResponseSizeFailure.SearchResult, query.Cursor is not null, token);
    }

    private Task<T> GetBalancePayloadAsync<T>(Guid ledger, string path, Func<byte[], T> read, ResponseSizeFailure sizeFailure, bool cursorSent, CancellationToken token)
    {
        if (ledger == Guid.Empty)
            throw new ArgumentException("有効な家計簿IDを指定してください。", nameof(ledger));
        return ExecuteMasterAsync(ledger, async (access, ct) =>
        {
            var bytes = await SendResponseAsync(HttpMethod.Get, $"ledgers/{ledger:D}/{path}", access, ct,
                (content, readToken) => ReadBusinessResponseAsync(content, readToken, sizeFailure),
                recordBoundaryFailure: (status, _) => new BalanceRequestException(status, null),
                successStatus: HttpStatusCode.OK, validateSuccess: response => RequireJsonContent(response.Content),
                requestFailure: (status, code, field) => new BalanceRequestException(status, code, field), cursorSent: cursorSent);
            return read(bytes);
        }, null, token);
    }
}
