using Microsoft.AspNetCore.DataProtection;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Monetail.Authentication;
using Monetail.Api.Features.Monetail.Receipts;
using Monetail.Domain.Text;

namespace Monetail.Api.Features.Monetail.Ledgers;

public sealed partial class LedgerManagementService
{
    public Task<object> ListReceiptsAsync(Guid ledger, IQueryCollection query, IDataProtectionProvider protection,
        CurrentSession actor, CancellationToken token) => ReadInLedgerAsync(ledger, actor, _ => true, async _ =>
    {
        var filter = ReceiptListQuery.ReadReceipts(query);
        var position = filter.Position(ledger, protection);
        var connection = (SqliteConnection)context.Database.GetDbConnection();
        connection.CreateFunction<string, string, bool>("monetail_shop_contains", (name, search) =>
            SearchText.Normalize(name).Contains(search, StringComparison.Ordinal), isDeterministic: true);
        var predicates = new List<string> { "r.ledger_id = @ledger" };
        var parameters = new List<object> { new SqliteParameter("@ledger", ledger) };
        void Add(string sql, string name, object value) { predicates.Add(sql); parameters.Add(new SqliteParameter(name, value)); }
        if (filter.From is not null)
        {
            Add("r.transaction_at >= @from", "@from", filter.From.Value);
            Add("r.transaction_at <= @to", "@to", filter.To!.Value);
        }
        if (filter.OwnerPersonId is not null)
            Add("EXISTS (SELECT 1 FROM ledger_payment_methods p WHERE p.ledger_id = r.ledger_id AND p.id = r.payment_method_id AND p.owner_person_id = @owner)", "@owner", filter.OwnerPersonId.Value);
        if (filter.PaymentMethodId is not null) Add("r.payment_method_id = @payment", "@payment", filter.PaymentMethodId.Value);
        if (filter.NormalizedSearch is { } normalized) Add("monetail_shop_contains(r.shop_name, @search) = 1", "@search", normalized);
        var select = """
            SELECT r.id AS ReceiptId, r.transaction_at AS TransactionAt, r.shop_name AS ShopName,
                   r.shop_location AS ShopLocation, r.payment_method_id AS PaymentMethodId, r.total_amount AS TotalAmount, r.memo AS Memo
            FROM ledger_receipts r
            """;
        if (filter.FocusReceiptId is not null)
        {
            // 対象にも全検索条件と家計簿分離を適用し、条件外と不存在を区別しない。
            var focusSql = select + $" WHERE {string.Join(" AND ", predicates)} AND r.id = @focus";
            var focused = (await context.Database.SqlQueryRaw<ReceiptListRow>(focusSql,
                parameters.Append(new SqliteParameter("@focus", filter.FocusReceiptId.Value)).ToArray()).ToArrayAsync(token)).SingleOrDefault()
                ?? throw Missing();
            predicates.Add("(r.transaction_at, r.id COLLATE BINARY) <= (@at, @id)");
            parameters.Add(new SqliteParameter("@at", focused.TransactionAt));
            parameters.Add(new SqliteParameter("@id", focused.ReceiptId));
        }
        else if (position is not null)
        {
            // 行値比較により同日時のIDも含めたキーセット境界を索引へ渡す。OFFSETは使わない。
            predicates.Add("(r.transaction_at, r.id COLLATE BINARY) < (@at, @id)");
            parameters.Add(new SqliteParameter("@at", position.Value.TransactionAt));
            parameters.Add(new SqliteParameter("@id", position.Value.ReceiptId));
        }
        var sql = select + $" WHERE {string.Join(" AND ", predicates)} ORDER BY r.transaction_at DESC, r.id COLLATE BINARY DESC LIMIT 101";
        var rows = await context.Database.SqlQueryRaw<ReceiptListRow>(sql, parameters.ToArray()).ToArrayAsync(token);
        if (filter.FocusReceiptId is not null && (rows.Length == 0 || rows[0].ReceiptId != filter.FocusReceiptId.Value))
            throw Missing();
        var page = rows.Take(100).Select(row => new
        {
            receiptId = D(row.ReceiptId), transactionAt = row.TransactionAt.ToString("yyyy-MM-dd'T'HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture), shopName = row.ShopName, shopLocation = row.ShopLocation,
            paymentMethodId = D(row.PaymentMethodId), totalAmount = row.TotalAmount, memo = ReceiptPayload.NormalizeMemo(row.Memo)
        }).ToArray();
        return new { receipts = page, nextCursor = rows.Length > 100 ? filter.Next(ledger, rows[99].TransactionAt, rows[99].ReceiptId, protection) : null };
    }, token);
}

internal sealed class ReceiptListRow
{
    public required Guid ReceiptId
    {
        get; init;
    }
    public required DateTime TransactionAt
    {
        get; init;
    }
    public required string ShopName
    {
        get; init;
    }
    public string? ShopLocation
    {
        get; init;
    }
    public required Guid PaymentMethodId
    {
        get; init;
    }
    public int TotalAmount
    {
        get; init;
    }
    public string? Memo
    {
        get; init;
    }
}
