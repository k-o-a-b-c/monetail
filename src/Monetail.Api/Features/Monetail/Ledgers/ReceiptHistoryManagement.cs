using Monetail.Domain.Receipts;
using Monetail.Domain.Ledgers;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Monetail.Authentication;
using Monetail.Api.Features.Monetail.Receipts;
using Monetail.Domain.Text;

namespace Monetail.Api.Features.Monetail.Ledgers;

public sealed partial class LedgerManagementService
{
    public Task<object> ReceiptSuggestionsAsync(Guid ledger, IQueryCollection query, CurrentSession actor, CancellationToken token) =>
        InLedgerAsync(ledger, actor, _ => true, async _ =>
        {
            var (kind, shop, category, search) = ReceiptHistoryQuery.Suggestions(query);
            var name = kind switch { "shopName" => "r.shop_name", "shopLocation" => "r.shop_location", _ => "d.name" };
            var from = "ledger_receipts r";
            // CROSS JOINでループ順を固定し、店名/科目で絞る前に全明細を正規化する計画を避ける。
            if (kind == "itemName") from += " CROSS JOIN ledger_receipt_groups g ON g.ledger_id=r.ledger_id AND g.receipt_id=r.id CROSS JOIN ledger_receipt_details d ON d.ledger_id=g.ledger_id AND d.group_id=g.id";
            ((SqliteConnection)context.Database.GetDbConnection()).CreateFunction<string?, bool>(
                "monetail_history_nonblank", value => !string.IsNullOrWhiteSpace(value), isDeterministic: true);
            var conditions = new List<string> { "r.ledger_id=@ledger", name + " IS NOT NULL", $"monetail_history_nonblank({name})=1" };
            var parameters = new List<object> { new SqliteParameter("@ledger", ledger) };
            if (shop is not null) { conditions.Add("r.shop_name COLLATE BINARY=@shop"); parameters.Add(new SqliteParameter("@shop", shop)); }
            if (category is not null) { conditions.Add("g.category_id=@category"); parameters.Add(new SqliteParameter("@category", category.Value)); }
            if (search.Length > 0)
            {
                ((SqliteConnection)context.Database.GetDbConnection()).CreateFunction<string?, string, bool>("monetail_history_contains", (value, q) =>
                    value is not null && SearchText.Normalize(value).Contains(q, StringComparison.Ordinal), isDeterministic: true);
                conditions.Add($"monetail_history_contains({name},@search)=1"); parameters.Add(new SqliteParameter("@search", SearchText.Normalize(search)));
            }
            var sql = $"""
                SELECT {name} COLLATE BINARY AS Value FROM {from} WHERE {string.Join(" AND ", conditions)}
                GROUP BY {name} COLLATE BINARY ORDER BY MAX(r.updated_at_utc) DESC, Value COLLATE BINARY ASC LIMIT 101
                """;
            var rows = await context.Database.SqlQueryRaw<ReceiptSuggestionRow>(sql, parameters.ToArray()).ToArrayAsync(token);
            return new { suggestions = rows.Take(100).Select(row => row.Value).ToArray(), hasMore = rows.Length > 100 };
        }, token);

    public async Task<object> ReceiptAutofillAsync(Guid ledger, IQueryCollection query, CurrentSession actor, CancellationToken token)
    {
        // 最後の参加照合の結果で支払方法だけを破棄するため、ここで応答を確定する。共通APIの契約は変えない。
        await using var transaction = await context.Database.BeginTransactionAsync(token);
        var initial = await RequireMemberAsync(ledger, actor, _ => true, token);
        var shop = ReceiptHistoryQuery.Autofill(query);
        var tax = await context.Database.SqlQueryRaw<ReceiptAutofillTaxRow>("""
            SELECT r.tax_inclusion_mode AS TaxInclusionMode,r.tax_rounding_mode AS TaxRoundingMode
            FROM ledger_receipts r WHERE r.ledger_id=@ledger AND r.shop_name COLLATE BINARY=@shop
            ORDER BY r.updated_at_utc DESC,r.id COLLATE BINARY DESC LIMIT 1
            """, new SqliteParameter("@ledger", ledger), new SqliteParameter("@shop", shop)).ToArrayAsync(token);
        ReceiptAutofillOwnedRow? owned = null;
        if (initial.PersonId is not null)
        {
            var rows = await context.Database.SqlQueryRaw<ReceiptAutofillOwnedRow>("""
                SELECT r.shop_location AS ShopLocation,r.payment_method_id AS PaymentMethodId FROM ledger_receipts r
                JOIN ledger_payment_methods p ON p.ledger_id=r.ledger_id AND p.id=r.payment_method_id
                WHERE r.ledger_id=@ledger AND r.shop_name COLLATE BINARY=@shop AND p.owner_person_id=@person
                ORDER BY r.updated_at_utc DESC,r.id COLLATE BINARY DESC LIMIT 1
                """, new SqliteParameter("@ledger", ledger), new SqliteParameter("@shop", shop),
                new SqliteParameter("@person", initial.PersonId)).ToArrayAsync(token);
            owned = rows.SingleOrDefault();
        }
        var current = await RequireMemberAsync(ledger, actor, _ => true, token);
        if (current.PersonId != initial.PersonId)
            owned = null;
        var previousTax = tax.SingleOrDefault();
        var result = new
        {
            shopLocation = owned?.ShopLocation is { Length: > 0 } location ? location : null,
            paymentMethodId = owned is not null && current.Role == initial.Role && (current.Role is LedgerRole.Admin or LedgerRole.Editor) ? D(owned.PaymentMethodId) : null,
            taxInclusionMode = previousTax is null ? (int?)null : PublicTaxInclusion(Enum.Parse<TaxInclusionMode>(previousTax.TaxInclusionMode)),
            taxRoundingMode = previousTax is null ? null : PublicTaxRounding(Enum.Parse<TaxRoundingMode>(previousTax.TaxRoundingMode))
        };
        await transaction.CommitAsync(token);
        return result;
    }
}

internal sealed class ReceiptSuggestionRow { public required string Value { get; init; } }
internal sealed class ReceiptAutofillTaxRow
{
    public required string TaxInclusionMode { get; init; }
    public required string TaxRoundingMode { get; init; }
}
internal sealed class ReceiptAutofillOwnedRow
{
    public required Guid PaymentMethodId { get; init; }
    public string? ShopLocation { get; init; }
}
