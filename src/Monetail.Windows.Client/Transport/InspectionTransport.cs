using Monetail.Windows.Authentication;

namespace Monetail.Windows.Client.Transport;

public sealed record InspectionPage<T>(T[] Rows, string? NextCursor);
public sealed record ReceiptInspectionRow(Guid ReceiptId, DateTime TransactionAt, string ShopName, string? ShopLocation,
    Guid PaymentMethodId, int TotalAmount, string? Memo, bool IsProvisional, Guid OwnerPersonId, string OwnerName,
    string PaymentMethodName, bool HasUnassignedDetail);
public sealed record BalanceInspectionRow(DateOnly Date, Guid PaymentMethodId, Guid OwnerPersonId, string OwnerName,
    string PaymentMethodName, long Balance, long EstimatedBalance);

public sealed partial class MonetailApiClient
{
    public Task<InspectionPage<ReceiptInspectionRow>> GetReceiptInspectionAsync(Guid ledgerId, string? cursor,
        CancellationToken token = default) =>
        ReadInspectionPageAsync<ReceiptInspectionRow, Guid>(ledgerId, "receipts", cursor, row => row.ReceiptId,
            row => (row.IsProvisional || row.HasUnassignedDetail) && row.ShopName is { Length: <= 100 } &&
                row.ShopLocation?.Length is not > 100 && row.Memo?.Length is not > 100 &&
                ValidInspectionName(row.OwnerName) && ValidInspectionName(row.PaymentMethodName), token);

    public Task<InspectionPage<BalanceInspectionRow>> GetBalanceInspectionAsync(Guid ledgerId, string? cursor,
        CancellationToken token = default) =>
        ReadInspectionPageAsync<BalanceInspectionRow, (DateOnly, Guid)>(ledgerId, "balances", cursor,
            row => (row.Date, row.PaymentMethodId), row => row.Balance != row.EstimatedBalance &&
                ValidInspectionName(row.OwnerName) && ValidInspectionName(row.PaymentMethodName), token);

    private static bool ValidInspectionName(string? name) =>
        name is { Length: > 0 and <= 100 } && !string.IsNullOrWhiteSpace(name);

    private Task<InspectionPage<T>> ReadInspectionPageAsync<T, TKey>(Guid ledger, string section, string? cursor,
        Func<T, TKey> key, Func<T, bool> validRow, CancellationToken token) where T : class where TKey : notnull
    {
        if (ledger == Guid.Empty)
            throw new ArgumentException("有効な家計簿IDを指定してください。", nameof(ledger));
        var path = $"ledgers/{ledger:D}/inspections/{section}";
        if (cursor is not null)
            path += "?cursor=" + Uri.EscapeDataString(cursor);

        return ReadReportAsync<InspectionPage<T>>(ledger, path, page =>
        {
            if (page.Rows is not { Length: <= 100 } || page.NextCursor is { } next &&
                (page.Rows.Length != 100 || next.Length == 0 || next == cursor))
                return false;
            var keys = new HashSet<TKey>();
            return page.Rows.All(row => row is not null && validRow(row) && keys.Add(key(row)));
        }, token, ResponseSizeFailure.FixedResponse, cursorSent: cursor is not null);
    }
}
