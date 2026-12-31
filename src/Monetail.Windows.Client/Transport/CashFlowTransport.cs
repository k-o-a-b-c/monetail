using System.Globalization;
using System.Net;
using Monetail.Windows.Authentication;
using Monetail.Windows.Client.Ledgers;

namespace Monetail.Windows.Client.Transport;

public sealed record CashFlowAmounts(long? Income, long? Expense, long? Net);
public sealed record CashFlowInfo(CashFlowAmounts[] Months, CashFlowAmounts Annual);

public sealed class CashFlowRequestException(HttpStatusCode status)
    : DefiniteApiResponseException("収支集計を取得できませんでした。")
{
    public HttpStatusCode StatusCode { get; } = status;
}

public sealed partial class MonetailApiClient
{
    public Task<CashFlowInfo> GetCashFlowAsync(Guid ledgerId, int year, Guid? ownerPersonId, CancellationToken token = default)
    {
        if (ledgerId == Guid.Empty || ownerPersonId == Guid.Empty) throw new ArgumentException("有効なIDを指定してください。");
        if (year is < 1 or > 9999) throw new ArgumentOutOfRangeException(nameof(year));
        var path = $"ledgers/{ledgerId:D}/reports/cash-flow?year={year.ToString("D4", CultureInfo.InvariantCulture)}";
        if (ownerPersonId is Guid owner) path += $"&ownerPersonId={owner:D}";
        return ExecuteMasterAsync(ledgerId, (access, ct) => SendResponseAsync(HttpMethod.Get, path, access, ct,
            async (content, readToken) =>
            {
                RequireJsonContent(content);
                var result = RecordPayloadJson.Read<CashFlowInfo>(await ReadBusinessResponseAsync(content, readToken));
                if (result.Months is not { Length: 12 } || result.Months.Any(row => row is null) || result.Annual is null)
                    throw new ApiConnectionException();
                return result;
            }, successStatus: HttpStatusCode.OK,
            recordBoundaryFailure: (status, _) => new CashFlowRequestException(status),
            requestFailure: (status, _, _) => new CashFlowRequestException(status)), null, token);
    }

    // 支払者の候補だけを共有取得。対象不在時は一覧と同じ権限確認に参加する。
    public Task<PeopleInfo> GetCashFlowPeopleAsync(Guid ledger, CancellationToken token) =>
        Masters.GetPeopleAsync(ledger,
            (read, ct) => ReadMasterAsync(read, ledger, (access, cancellation) => FetchPeopleAsync(access, ledger, cancellation), ct),
            token, confirm: denial => Masters.ConfirmReadAsync(denial, (read, ct) => ReadLedgerPermissionAsync(read, ledger, ct), token));
}
