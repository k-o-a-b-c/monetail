using Microsoft.AspNetCore.DataProtection;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Monetail.Authentication;
using Monetail.Api.Features.Monetail.Transfers;
using Monetail.Domain.Text;

namespace Monetail.Api.Features.Monetail.Ledgers;

public sealed partial class LedgerManagementService
{
    public Task<object> ListTransfersAsync(Guid ledger, IQueryCollection query, IDataProtectionProvider protection,
        CurrentSession actor, CancellationToken token) => InLedgerAsync(ledger, actor, _ => true, async _ =>
    {
        var filter = TransferListQuery.Read(query); var position = filter.Position(ledger, protection); var search = filter.Filter;
        var connection = (SqliteConnection)context.Database.GetDbConnection();
        connection.CreateFunction<string, string, bool>("monetail_transfer_contains", (name, value) =>
            SearchText.Normalize(name).Contains(value, StringComparison.Ordinal), isDeterministic: true);
        var predicates = new List<string> { "t.ledger_id = @ledger" };
        var parameters = new List<object> { new SqliteParameter("@ledger", ledger) };
        void Add(string sql, string name, object value) { predicates.Add(sql); parameters.Add(new SqliteParameter(name, value)); }
        if (search.From is not null)
        {
            Add("t.transaction_at >= @from", "@from", search.From.Value);
            Add("t.transaction_at <= @to", "@to", search.To!.Value);
        }
        if (search.OwnerPersonId is not null)
            Add("EXISTS (SELECT 1 FROM ledger_payment_methods p WHERE p.ledger_id = t.ledger_id AND (p.id = t.from_payment_method_id OR p.id = t.to_payment_method_id) AND p.owner_person_id = @owner)", "@owner", search.OwnerPersonId.Value);
        if (search.PaymentMethodId is not null)
            Add("(t.from_payment_method_id = @payment OR t.to_payment_method_id = @payment)", "@payment", search.PaymentMethodId.Value);
        if (search.Search is not null)
            Add("monetail_transfer_contains(t.name, @search) = 1", "@search", SearchText.Normalize(search.Search));
        var select = """
            SELECT t.id AS TransferId, t.transaction_at AS TransactionAt, t.name AS Name,
                   t.from_payment_method_id AS FromPaymentMethodId, t.to_payment_method_id AS ToPaymentMethodId, t.amount AS Amount, t.memo AS Memo
            FROM ledger_transfers t
            """;
        if (filter.FocusTransferId is not null)
        {
            // 同じ家計簿・全フィルターで対象を解決し、未存在/別家計簿/条件外を区別しない。
            var focusSql = select + $" WHERE {string.Join(" AND ", predicates)} AND t.id = @focus";
            var focused = (await context.Database.SqlQueryRaw<TransferListRow>(focusSql,
                parameters.Append(new SqliteParameter("@focus", filter.FocusTransferId.Value)).ToArray()).ToArrayAsync(token)).SingleOrDefault() ?? throw Missing();
            predicates.Add("(t.transaction_at, t.id COLLATE BINARY) <= (@at, @id)");
            parameters.Add(new SqliteParameter("@at", focused.TransactionAt)); parameters.Add(new SqliteParameter("@id", focused.TransferId));
        }
        else if (position is not null)
        {
            predicates.Add("(t.transaction_at, t.id COLLATE BINARY) < (@at, @id)");
            parameters.Add(new SqliteParameter("@at", position.Value.TransactionAt)); parameters.Add(new SqliteParameter("@id", position.Value.TransferId));
        }
        var sql = select + $" WHERE {string.Join(" AND ", predicates)} ORDER BY t.transaction_at DESC, t.id COLLATE BINARY DESC LIMIT 101";
        var rows = await context.Database.SqlQueryRaw<TransferListRow>(sql, parameters.ToArray()).ToArrayAsync(token);
        if (filter.FocusTransferId is not null && (rows.Length == 0 || rows[0].TransferId != filter.FocusTransferId.Value)) throw Missing();
        var page = rows.Take(100).Select(row => new
        {
            transferId = D(row.TransferId), transactionAt = row.TransactionAt.ToString("yyyy-MM-dd'T'HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture), name = row.Name,
            fromPaymentMethodId = D(row.FromPaymentMethodId), toPaymentMethodId = D(row.ToPaymentMethodId), amount = row.Amount,
            memo = row.Memo == "" ? null : row.Memo
        }).ToArray();
        return new { transfers = page, nextCursor = rows.Length > 100 ? filter.Next(ledger, rows[99].TransactionAt, rows[99].TransferId, protection) : null };
    }, token);
}

internal sealed class TransferListRow
{
    public required Guid TransferId { get; init; }
    public required DateTime TransactionAt { get; init; }
    public required string Name { get; init; }
    public required Guid FromPaymentMethodId { get; init; }
    public required Guid ToPaymentMethodId { get; init; }
    public int Amount { get; init; }
    public string? Memo { get; init; }
}
