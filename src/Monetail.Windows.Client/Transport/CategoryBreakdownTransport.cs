using System.Globalization;
using Monetail.Windows.Authentication;

namespace Monetail.Windows.Client.Transport;

public enum CashFlowBreakdownKind { Income, Expense, Net }

public sealed record CategoryBreakdownInfo(CategoryBreakdownRow[] Rows, string? NextCursor);
public sealed record CategoryBreakdownRow(Guid ReceiptId, Guid GroupId, Guid CategoryId, DateTime TransactionAt,
    string ShopName, string? ShopLocation, Guid PaymentMethodId, Guid OwnerPersonId, string OwnerName,
    string PaymentMethodName, string? ReceiptMemo, string CategoryName, string? GroupMemo, bool IsProvisional,
    long? ReferenceAmount, Guid? DetailId, string? Name, int? Quantity, string? DetailMemo);

public sealed partial class MonetailApiClient
{
    public Task<CategoryBreakdownInfo> GetCategoryBreakdownAsync(Guid ledgerId, int year, Guid? ownerPersonId,
        IReadOnlySet<Guid> personIds, bool exactMatch, bool onePerson, int? month, Guid? categoryId, bool details,
        string? cursor, CancellationToken token = default)
    {
        var path = CategoryReportPath(ledgerId, "categories/breakdown", year, ownerPersonId, personIds, exactMatch, onePerson);
        return ReadBreakdownAsync(ledgerId, path, year, ownerPersonId, month, categoryId, details, cursor, token);
    }

    public Task<CategoryBreakdownInfo> GetCashFlowBreakdownAsync(Guid ledgerId, int year, Guid? ownerPersonId,
        CashFlowBreakdownKind kind, int? month, bool details, string? cursor, CancellationToken token = default)
    {
        var row = kind switch
        {
            CashFlowBreakdownKind.Income => "income",
            CashFlowBreakdownKind.Expense => "expense",
            CashFlowBreakdownKind.Net => "net",
            _ => throw new ArgumentOutOfRangeException(nameof(kind))
        };
        var path = ReportPath(ledgerId, "cash-flow/breakdown", year, ownerPersonId) + $"&kind={row}";
        return ReadBreakdownAsync(ledgerId, path, year, ownerPersonId, month, null, details, cursor, token);
    }

    private Task<CategoryBreakdownInfo> ReadBreakdownAsync(Guid ledgerId, string path, int year, Guid? ownerPersonId,
        int? month, Guid? categoryId, bool details, string? cursor, CancellationToken token)
    {
        if (month is < 1 or > 12)
            throw new ArgumentOutOfRangeException(nameof(month));
        if (categoryId == Guid.Empty)
            throw new ArgumentException("有効な科目IDを指定してください。", nameof(categoryId));
        if (month.HasValue)
            path += "&month=" + month.Value.ToString(CultureInfo.InvariantCulture);
        if (categoryId.HasValue)
            path += $"&categoryId={categoryId:D}";
        if (details)
            path += "&details=true";
        if (cursor is not null)
            path += "&cursor=" + Uri.EscapeDataString(cursor);

        return ReadReportAsync<CategoryBreakdownInfo>(ledgerId, path, ValidPage, token,
            ResponseSizeFailure.SearchResult, cursorSent: cursor is not null);

        bool ValidPage(CategoryBreakdownInfo page)
        {
            if (page.Rows is not { Length: <= 100 } ||
                page.NextCursor is { } next && (page.Rows.Length != 100 || next.Length == 0 || next == cursor))
                return false;
            var seen = new HashSet<Guid>();
            foreach (var row in page.Rows)
            {
                if (row is null || row.TransactionAt.Year != year || month.HasValue && row.TransactionAt.Month != month ||
                    ownerPersonId.HasValue && row.OwnerPersonId != ownerPersonId || categoryId.HasValue && row.CategoryId != categoryId ||
                    !ValidBreakdownRow(row, details) || !seen.Add(row.DetailId ?? row.GroupId))
                    return false;
            }
            return true;
        }
    }

    // 同じ行型で両方の表示を受けるが、明細専用項目は一組として検証する。
    private static bool ValidBreakdownRow(CategoryBreakdownRow row, bool details)
    {
        if (!ValidLabel(row.ShopName) || row.ShopLocation?.Length > 100 || !ValidLabel(row.OwnerName) ||
            !ValidLabel(row.PaymentMethodName) || !ValidLabel(row.CategoryName) ||
            row.ReceiptMemo?.Length > 100 || row.GroupMemo?.Length > 100 || row.DetailMemo?.Length > 100)
            return false;
        return details ? row.DetailId.HasValue && ValidLabel(row.Name) && row.Quantity is > 0
            : row.DetailId is null && row.Name is null && row.Quantity is null && row.DetailMemo is null;

        static bool ValidLabel(string? name) => name is { Length: > 0 and <= 100 } && !string.IsNullOrWhiteSpace(name);
    }
}
