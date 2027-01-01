using System.Globalization;
using System.Net;
using Monetail.Windows.Authentication;
using Monetail.Domain.Analytics;

namespace Monetail.Windows.Client.Transport;

public sealed record CashFlowAmounts(long? Income, long? Expense, long? Net);
public sealed record CashFlowInfo(CashFlowAmounts[] Months, CashFlowAmounts Annual);

public sealed record CategoryReportRow(Guid CategoryId, long?[] Months, long? Annual);
public sealed record CategoryReportTotal(long?[] Months, long? Annual);
public sealed record CategoryReportInfo(CategoryReportRow[] Categories, CategoryReportTotal Total);

public sealed class ReportRequestException(HttpStatusCode status)
    : DefiniteApiResponseException("集計を取得できませんでした。")
{
    public HttpStatusCode StatusCode { get; } = status;
}

public sealed partial class MonetailApiClient
{
    public Task<CashFlowInfo> GetCashFlowAsync(Guid ledgerId, int year, Guid? ownerPersonId, CancellationToken token = default)
        => ReadReportAsync<CashFlowInfo>(ledgerId, ReportPath(ledgerId, "cash-flow", year, ownerPersonId),
            static result => result.Months is { Length: 12 } && result.Months.All(row => row is not null)
                && result.Annual is not null, token);

    public Task<CategoryReportInfo> GetCategoryReportAsync(Guid ledgerId, int year, Guid? ownerPersonId,
        IReadOnlySet<Guid> personIds, bool exactMatch, bool onePerson, CancellationToken token = default)
    {
        var path = ReportPath(ledgerId, "categories", year, ownerPersonId);
        ArgumentNullException.ThrowIfNull(personIds);
        if (personIds.Contains(Guid.Empty))
            throw new ArgumentException("有効な人物IDを指定してください。", nameof(personIds));
        if (onePerson && !DetailPersonFilter.AllowsOnePersonShare(personIds, exactMatch))
            throw new ArgumentException("1人分は部分一致で1人選択した場合だけ指定できます。", nameof(onePerson));

        if (personIds.Count != 0)
            path += "&personIds=" + string.Join(",", personIds.Order().Select(id => id.ToString("D")));
        if (exactMatch)
            path += "&exactMatch=true";
        if (onePerson)
            path += "&onePerson=true";
        return ReadReportAsync<CategoryReportInfo>(ledgerId, path, static result =>
        {
            var seen = new HashSet<Guid>();
            return result.Total?.Months is { Length: 12 } && result.Categories is not null &&
                result.Categories.All(row => row?.Months is { Length: 12 } && seen.Add(row.CategoryId));
        }, token);
    }

    private static string ReportPath(Guid ledgerId, string report, int year, Guid? ownerPersonId)
    {
        if (ledgerId == Guid.Empty || ownerPersonId == Guid.Empty)
            throw new ArgumentException("有効なIDを指定してください。");
        if (year is < 1 or > 9999)
            throw new ArgumentOutOfRangeException(nameof(year));
        var path = $"ledgers/{ledgerId:D}/reports/{report}?year={year.ToString("D4", CultureInfo.InvariantCulture)}";
        return ownerPersonId is Guid owner ? path + $"&ownerPersonId={owner:D}" : path;
    }

    private Task<T> ReadReportAsync<T>(Guid ledgerId, string path, Func<T, bool> valid, CancellationToken token) where T : class
    {
        return ExecuteMasterAsync(ledgerId, (access, ct) => SendResponseAsync(HttpMethod.Get, path, access, ct,
            async (content, readToken) =>
            {
                RequireJsonContent(content);
                var result = RecordPayloadJson.Read<T>(await ReadBusinessResponseAsync(content, readToken));
                if (!valid(result))
                    throw new ApiConnectionException();
                return result;
            }, successStatus: HttpStatusCode.OK,
            recordBoundaryFailure: (status, _) => new ReportRequestException(status),
            requestFailure: (status, _, _) => new ReportRequestException(status)), null, token);
    }

    // 支払者・明細対象人物の候補だけを共有取得。対象不在時は一覧と同じ権限確認に参加する。
    public Task<PeopleInfo> GetReportPeopleAsync(Guid ledger, CancellationToken token) =>
        Masters.GetPeopleAsync(ledger,
            (read, ct) => ReadMasterAsync(read, ledger, (access, cancellation) => FetchPeopleAsync(access, ledger, cancellation), ct),
            token, confirm: denial => Masters.ConfirmReadAsync(denial, (read, ct) => ReadLedgerPermissionAsync(read, ledger, ct), token));
}
