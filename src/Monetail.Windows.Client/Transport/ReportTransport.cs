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

public sealed record BalanceReportCell(long? Amount, string? Source);
public sealed record BalanceReportRow(Guid PaymentMethodId, Guid OwnerPersonId, string OwnerName, string Name,
    BalanceReportCell[] Months, BalanceReportCell YearOverYear);
public sealed record BalanceReportTotal(BalanceReportCell[] Months, BalanceReportCell YearOverYear);
public sealed record BalanceReportInfo(int? ComparisonMonth, BalanceReportRow[] PaymentMethods, BalanceReportTotal Total);

public sealed class ReportRequestException(HttpStatusCode status, string? code = null)
    : DefiniteApiResponseException("集計を取得できませんでした。")
{
    public HttpStatusCode StatusCode { get; } = status;
    public string? Code { get; } = code;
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
        var path = CategoryReportPath(ledgerId, "categories", year, ownerPersonId, personIds, exactMatch, onePerson);
        return ReadReportAsync<CategoryReportInfo>(ledgerId, path, static result =>
        {
            var seen = new HashSet<Guid>();
            return result.Total?.Months is { Length: 12 } && result.Categories is not null &&
                result.Categories.All(row => row?.Months is { Length: 12 } && seen.Add(row.CategoryId));
        }, token);
    }

    public Task<BalanceReportInfo> GetBalanceReportAsync(Guid ledgerId, int year, Guid? ownerPersonId, bool valuation,
        CancellationToken token = default)
    {
        var path = ReportPath(ledgerId, "balances", year, ownerPersonId);
        if (valuation)
            path += "&valuation=true";
        return ReadReportAsync<BalanceReportInfo>(ledgerId, path, result =>
        {
            if (result.ComparisonMonth is < 1 or > 12 || result.PaymentMethods is null || result.Total is null)
                return false;
            var seen = new HashSet<Guid>();
            return ValidAmounts(result.Total.Months, result.Total.YearOverYear, true) && result.PaymentMethods.All(row =>
                row is not null && seen.Add(row.PaymentMethodId) && (!ownerPersonId.HasValue || row.OwnerPersonId == ownerPersonId)
                && ValidName(row.Name) && ValidName(row.OwnerName) && ValidAmounts(row.Months, row.YearOverYear, false));

            bool ValidAmounts(BalanceReportCell[]? months, BalanceReportCell? change, bool total) =>
                months is { Length: 12 } && months.All(cell => ValidCell(cell, total)) && ValidCell(change, total)
                && (result.ComparisonMonth.HasValue || change!.Amount is null);
        }, token);

        bool ValidCell(BalanceReportCell? cell, bool total) => cell is not null && (cell.Amount.HasValue
            ? cell.Source is "recorded" or "estimated" || valuation && (cell.Source == "carried" || total && cell.Source == "estimated_and_carried")
            : cell.Source is null);
        static bool ValidName(string name) => name is { Length: > 0 and <= 100 } && !string.IsNullOrWhiteSpace(name);
    }

    private static string CategoryReportPath(Guid ledgerId, string report, int year, Guid? ownerPersonId,
        IReadOnlySet<Guid> personIds, bool exactMatch, bool onePerson)
    {
        var path = ReportPath(ledgerId, report, year, ownerPersonId);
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
        return path;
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

    private Task<T> ReadReportAsync<T>(Guid ledgerId, string path, Func<T, bool> valid, CancellationToken token,
        ResponseSizeFailure sizeFailure = ResponseSizeFailure.FixedResponse, bool cursorSent = false) where T : class
    {
        return ExecuteMasterAsync(ledgerId, (access, ct) => SendResponseAsync(HttpMethod.Get, path, access, ct,
            async (content, readToken) =>
            {
                RequireJsonContent(content);
                var result = RecordPayloadJson.Read<T>(await ReadBusinessResponseAsync(content, readToken, sizeFailure));
                if (!valid(result))
                    throw new ApiConnectionException();
                return result;
            }, successStatus: HttpStatusCode.OK,
            recordBoundaryFailure: (status, _) => new ReportRequestException(status),
            requestFailure: (status, code, _) => new ReportRequestException(status, code), cursorSent: cursorSent), null, token);
    }

    // 支払者・明細対象人物の候補だけを共有取得。対象不在時は一覧と同じ権限確認に参加する。
    public Task<PeopleInfo> GetReportPeopleAsync(Guid ledger, CancellationToken token) =>
        Masters.GetPeopleAsync(ledger,
            (read, ct) => ReadMasterAsync(read, ledger, (access, cancellation) => FetchPeopleAsync(access, ledger, cancellation), ct),
            token, confirm: denial => Masters.ConfirmReadAsync(denial, (read, ct) => ReadLedgerPermissionAsync(read, ledger, ct), token));
}
