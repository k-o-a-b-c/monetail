using Monetail.Domain.Ledgers;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Monetail.Authentication;
using Monetail.Api.Features.Monetail.Transfers;

namespace Monetail.Api.Features.Monetail.Ledgers;

public sealed partial class LedgerManagementService
{
    public Task<object> TransferAutofillAsync(Guid ledger, IQueryCollection query, CurrentSession actor, CancellationToken token) =>
        ReadInLedgerAsync(ledger, actor, m => m.Role is LedgerRole.Admin or LedgerRole.Editor, async member =>
        {
            var filter = TransferAutofillQuery.Read(query);
            var personId = member.PersonId;
            if (personId is not null && filter.FromPaymentMethodId is not null)
            {
                var payment = await context.Set<LedgerPaymentMethod>().AsNoTracking().SingleOrDefaultAsync(row => row.LedgerId == ledger && row.Id == filter.FromPaymentMethodId, token) ?? throw LedgerPayload.Bad("有効な支払方法を指定してください。", "fromPaymentMethodId");
                if (member.Role == LedgerRole.Editor && payment.OwnerPersonId != personId) throw Forbidden();
            }
            TransferAutofillRow? selected = null;
            if (personId is not null)
            {
                var conditions = new List<string> { "t.ledger_id=@ledger", "t.name COLLATE BINARY=@name", "f.id<>p.id" };
                var parameters = new List<object> { new SqliteParameter("@ledger", ledger), new SqliteParameter("@name", filter.Name) };
                conditions.Add(member.Role == LedgerRole.Editor
                    ? "f.owner_person_id=@person AND p.owner_person_id=@person"
                    : "(f.owner_person_id=@person OR p.owner_person_id=@person)");
                parameters.Add(new SqliteParameter("@person", personId.Value));
                if (filter.FromPaymentMethodId is not null)
                {
                    conditions.Add("t.from_payment_method_id=@from"); parameters.Add(new SqliteParameter("@from", filter.FromPaymentMethodId));
                }
                // 本人の所有条件に合う履歴を絞った後で、同じ履歴の1組だけを取得する。
                var sql = $"""
                    SELECT t.from_payment_method_id AS FromPaymentMethodId,t.to_payment_method_id AS ToPaymentMethodId
                    FROM ledger_transfers t
                    JOIN ledger_payment_methods f ON f.ledger_id=t.ledger_id AND f.id=t.from_payment_method_id
                    JOIN ledger_payment_methods p ON p.ledger_id=t.ledger_id AND p.id=t.to_payment_method_id
                    WHERE {string.Join(" AND ", conditions)}
                    ORDER BY t.updated_at_utc DESC,t.id COLLATE BINARY DESC LIMIT 1
                    """;
                selected = (await context.Database.SqlQueryRaw<TransferAutofillRow>(sql, parameters.ToArray()).ToArrayAsync(token)).FirstOrDefault();
            }
            return new { fromPaymentMethodId = selected is null ? null : D(selected.FromPaymentMethodId), toPaymentMethodId = selected is null ? null : D(selected.ToPaymentMethodId) };
        }, token);
}

internal sealed class TransferAutofillRow
{
    public required Guid FromPaymentMethodId { get; init; }
    public required Guid ToPaymentMethodId { get; init; }
}
