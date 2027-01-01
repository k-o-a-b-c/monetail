using System.Globalization;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Monetail.Api.Features.Monetail.Balances;
using Monetail.Authentication;
using Monetail.Domain.Balances;

namespace Monetail.Api.Features.Monetail.Ledgers;

public sealed partial class LedgerManagementService
{
    public Task<object> EstimateBalancesAsync(Guid ledger, IQueryCollection query, CurrentSession actor,
        CancellationToken token) => ReadInLedgerAsync(ledger, actor, _ => true, async _ =>
    {
        var date = BalanceListQuery.RequiredDay(query);
        var entries = context.Database.SqlQueryRaw<EstimateEntry>(EstimateSql,
            new SqliteParameter("@ledger", ledger),
            new SqliteParameter("@day", date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)),
            new SqliteParameter("@end", date.ToDateTime(TimeOnly.MaxValue)));
        var estimates = new Dictionary<Guid, BalanceEstimateCalculator>();
        await foreach (var entry in entries.AsAsyncEnumerable().WithCancellation(token))
        {
            if (entry.Subtract is { } subtract)
                estimates[entry.PaymentMethodId].Apply(checked((int)entry.Amount!.Value), subtract);
            else
                estimates.Add(entry.PaymentMethodId, new(entry.Amount));
        }
        return new
        {
            date,
            estimates = estimates.Select(pair => new
            {
                paymentMethodId = D(pair.Key),
                status = pair.Value.Status switch
                {
                    BalanceEstimateStatus.Calculated => "calculated",
                    BalanceEstimateStatus.NoData => "no_data",
                    BalanceEstimateStatus.Overflow => "overflow",
                    _ => throw new InvalidOperationException()
                },
                amount = pair.Value.Amount?.ToString(CultureInfo.InvariantCulture)
            }).ToArray()
        };
    }, token);

    // 所有人物・支払方法が有効な対象ごとに、過去の非NULL残高から開始位置を決める。
    // 基準行（日時NULL）を先に全件返す。取引は保存順ではなく日時・種類・BINARYのID順。
    private const string DayEstimateTargets = """
        WITH targets AS (
            SELECT p.id FROM ledger_payment_methods p
            JOIN ledger_people o ON o.ledger_id=p.ledger_id AND o.id=p.owner_person_id
            WHERE p.ledger_id=@ledger
              AND (p.valid_from IS NULL OR p.valid_from<=@day) AND (p.valid_to IS NULL OR p.valid_to>=@day)
              AND (o.valid_from IS NULL OR o.valid_from<=@day) AND (o.valid_to IS NULL OR o.valid_to>=@day)
        )
        """;

    // 指定日の推算と年次報告で、基準残高・取引の走査範囲・同時刻の順序を共有する。
    private const string EstimateEntries = """
        , basis_dates AS (
            SELECT b.payment_method_id, MAX(b.date) AS day
            FROM ledger_balances b JOIN targets p ON p.id=b.payment_method_id
            WHERE b.ledger_id=@ledger AND b.date<@day AND b.balance IS NOT NULL
            GROUP BY b.payment_method_id
        ), periods AS (
            SELECT p.id, b.balance, COALESCE(d.day || ' 23:59:59.9999999', '') AS after_at
            FROM targets p LEFT JOIN basis_dates d ON d.payment_method_id=p.id
            LEFT JOIN ledger_balances b ON b.ledger_id=@ledger AND b.payment_method_id=p.id AND b.date=d.day
        ), entries(payment, at, kind, id, amount, subtract) AS (
            SELECT id, NULL, 0, NULL, balance, NULL FROM periods
            UNION ALL
            SELECT p.id, r.transaction_at, 1, r.id, r.total_amount, 1
            FROM ledger_receipts r JOIN periods p ON p.id=r.payment_method_id
            WHERE r.ledger_id=@ledger AND r.transaction_at>p.after_at AND r.transaction_at<=@end
            UNION ALL
            SELECT p.id, t.transaction_at, 2, t.id, t.amount, t.from_payment_method_id=p.id
            FROM ledger_transfers t JOIN periods p ON p.id IN (t.from_payment_method_id,t.to_payment_method_id)
            WHERE t.ledger_id=@ledger AND t.transaction_at>p.after_at AND t.transaction_at<=@end
        """;

    private const string OrderedEstimateEntries = """
        FROM entries ORDER BY at, kind, id COLLATE BINARY
        """;

    private const string EstimateSql = DayEstimateTargets + "\n" + EstimateEntries +
        "\n) SELECT payment AS PaymentMethodId, amount AS Amount, subtract AS Subtract " + OrderedEstimateEntries;

    // Subtractがnullの行は対象の基準残高（値なしを含む）、それ以外はInt32の保存済み取引。
    private sealed class EstimateEntry
    {
        public Guid PaymentMethodId { get; init; }
        public long? Amount { get; init; }
        public bool? Subtract { get; init; }
    }
}
