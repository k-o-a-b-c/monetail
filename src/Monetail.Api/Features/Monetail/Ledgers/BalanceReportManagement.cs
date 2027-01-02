using System.Globalization;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Monetail.Authentication;
using Monetail.Domain.Analytics;
using Monetail.Domain.Balances;
using Monetail.Domain.Masters;

namespace Monetail.Api.Features.Monetail.Ledgers;

public sealed partial class LedgerManagementService
{
    public Task<object> BalanceReportAsync(Guid ledger, IQueryCollection query, CurrentSession actor, CancellationToken token) =>
        ReadInLedgerAsync(ledger, actor, _ => true, async _ =>
        {
            var (year, owner) = ReportConditions(query, "year", "ownerPersonId", "valuation");
            var valuation = ReportFlag(query, "valuation");
            var today = DateOnly.FromDateTime(time.GetLocalNow().DateTime);
            var start = new DateOnly(year, 1, 1);
            var ends = Enumerable.Range(1, 12).Select(month => new DateOnly(year, month, DateTime.DaysInMonth(year, month))).ToArray();
            var end = ends[^1];
            var methods = await (from p in context.Set<LedgerPaymentMethod>().AsNoTracking()
                                 join o in context.Set<LedgerPerson>().AsNoTracking()
                                     on new { p.LedgerId, Id = p.OwnerPersonId } equals new { o.LedgerId, o.Id }
                                 where p.LedgerId == ledger && (!owner.HasValue || p.OwnerPersonId == owner)
                                     && (p.ValidFrom == null || p.ValidFrom <= end) && (p.ValidTo == null || p.ValidTo >= start)
                                     && (o.ValidFrom == null || o.ValidFrom <= end) && (o.ValidTo == null || o.ValidTo >= start)
                                     && (p.ValidFrom == null || o.ValidTo == null || p.ValidFrom <= o.ValidTo)
                                     && (o.ValidFrom == null || p.ValidTo == null || o.ValidFrom <= p.ValidTo)
                                 orderby o.DisplayOrder, o.Id, p.DisplayOrder, p.Id
                                 select new { p.Id, p.Name, OwnerId = o.Id, OwnerName = o.Name, p.HasValuation,
                                     p.ValidFrom, p.ValidTo, OwnerFrom = o.ValidFrom, OwnerTo = o.ValidTo }).ToListAsync(token);
            var history = await ReadReportBalances(ledger, methods.Select(p => p.Id), start, end, valuation, token);
            var lastEstimateMonth = year > today.Year ? 0 : year < today.Year ? 12 : today.Month;
            var estimates = await YearEndEstimates(ledger, start, ends, lastEstimateMonth,
                methods.Where(p => !valuation || !p.HasValuation).Select(p => p.Id).ToArray(), token);

            var rows = methods.Select(p =>
            {
                var dates = history[p.Id];
                var active = ends.Select(e => PaymentMethodAvailability.IsActiveOn(e,
                    (p.ValidFrom, p.ValidTo), (p.OwnerFrom, p.OwnerTo))).ToArray();
                var values = new BalanceCell[12];
                for (var i = 0; i < ends.Length; i++)
                {
                    if (!active[i])
                        continue;
                    // 未来月は対象列の月末実登録だけ。評価額は過去・当月だけ繰越可能。
                    var monthEnd = ends[i];
                    var future = i >= lastEstimateMonth;
                    var selected = future ? dates.Where(r => r.Day == monthEnd) : dates;
                    var estimated = estimates.TryGetValue(p.Id, out var series) ? series[i] : null;
                    var amount = BalanceReportValue.ForMonth(valuation, p.HasValuation, monthEnd, estimated, selected);
                    if (amount.HasValue)
                    {
                        var useValuation = valuation && p.HasValuation;
                        var recorded = dates.Any(r => r.Day == monthEnd && (useValuation ? r.Valuation : r.Balance).HasValue);
                        values[i] = new(amount, recorded ? "recorded" : useValuation ? "carried" : "estimated");
                    }
                }
                var basis = BalanceReportValue.ForPreviousDecember(valuation, p.HasValuation, year, dates);
                return new { p.Id, p.Name, p.OwnerId, p.OwnerName, Active = active, Values = values, Basis = basis };
            }).ToArray();

            var comparison = today == DateOnly.MinValue ? null : BalanceReportValue.ComparisonMonthEnd(year, today.AddDays(-1),
                ends.Where(e => rows.Any(r => r.Values[e.Month - 1].Amount.HasValue)));
            var comparisonIndex = comparison?.Month - 1;
            var differences = rows.Select(r =>
            {
                if (comparisonIndex is not int i || !r.Active[i])
                    return default(BalanceCell);
                var change = BalanceReportValue.YearOverYearChange(r.Values[i].Amount, r.Basis);
                return change.HasValue ? new(change, r.Values[i].Source) : default;
            }).ToArray();

            return new
            {
                comparisonMonth = comparison?.Month,
                paymentMethods = rows.Select((r, i) => new
                {
                    paymentMethodId = D(r.Id), ownerPersonId = D(r.OwnerId), r.OwnerName, r.Name,
                    months = r.Values.Select(c => c.Json()), yearOverYear = differences[i].Json()
                }).ToArray(),
                total = new
                {
                    months = Enumerable.Range(0, 12).Select(i =>
                        BalanceCell.Total(rows.Where(r => r.Active[i]).Select(r => r.Values[i])).Json()).ToArray(),
                    yearOverYear = BalanceCell.Total(differences.Where((_, i) =>
                        comparisonIndex is int m && rows[i].Active[m])).Json()
                }
            };
        }, token);

    private readonly record struct BalanceCell(long? Amount, string? Source)
    {
        public object Json() => new { amount = Amount?.ToString(CultureInfo.InvariantCulture), source = Source };

        public static BalanceCell Total(IEnumerable<BalanceCell> cells)
        {
            var inputs = cells.ToArray();
            var total = BalanceReportValue.CompleteTotal(inputs.Select(c => c.Amount));
            if (!total.HasValue)
                return default;
            var estimated = inputs.Any(c => c.Source == "estimated");
            var carried = inputs.Any(c => c.Source == "carried");
            return new(total, estimated && carried ? "estimated_and_carried" :
                estimated ? "estimated" : carried ? "carried" : "recorded");
        }
    }

    // パラメーター数を行数依存にせず、家計簿・支払方法・日付の索引で対象だけを読む。
    private const string ReportTargets = "WITH targets AS (SELECT value AS id FROM json_each(@targets))";
    private static SqliteParameter ReportIds(IEnumerable<Guid> ids) =>
        new("@targets", JsonSerializer.Serialize(ids.Select(id => id.ToString("D").ToUpperInvariant())));

    private async Task<ILookup<Guid, (DateOnly Day, long? Balance, long? Valuation)>> ReadReportBalances(
        Guid ledger, IEnumerable<Guid> ids, DateOnly start, DateOnly end, bool valuation, CancellationToken token)
    {
        var from = start.Year == 1 ? start : new DateOnly(start.Year - 1, 12, 1);
        // 対象年・前年12月の登録と、必要ならそれ以前の最終評価額1件だけを取得する。
        const string sql = ReportTargets + """

            SELECT b.payment_method_id AS PaymentMethodId, b.date AS Day, b.balance AS Balance, b.valuation_amount AS Valuation
            FROM targets p JOIN ledger_balances b ON b.ledger_id=@ledger AND b.payment_method_id=p.id
                AND b.date BETWEEN @from AND @end
            UNION ALL
            SELECT b.payment_method_id, b.date, b.balance, b.valuation_amount FROM targets p
            JOIN ledger_balances b ON b.ledger_id=@ledger AND b.payment_method_id=p.id AND b.date=(
                SELECT v.date FROM ledger_balances v WHERE v.ledger_id=@ledger AND v.payment_method_id=p.id
                    AND v.date<@from AND v.valuation_amount IS NOT NULL ORDER BY v.date DESC LIMIT 1)
            WHERE @valuation
            """;
        var records = await context.Database.SqlQueryRaw<ReportBalanceEntry>(sql,
            new SqliteParameter("@ledger", ledger), ReportIds(ids), new SqliteParameter("@from", from),
            new SqliteParameter("@end", end), new SqliteParameter("@valuation", valuation)).ToListAsync(token);
        return records.ToLookup(r => r.PaymentMethodId, r => (r.Day, r.Balance, r.Valuation));
    }

    private sealed class ReportBalanceEntry
    {
        public Guid PaymentMethodId { get; set; }
        public DateOnly Day { get; set; }
        public long? Balance { get; set; }
        public long? Valuation { get; set; }
    }

    private async Task<Dictionary<Guid, long?[]>> YearEndEstimates(Guid ledger, DateOnly start, DateOnly[] ends,
        int count, Guid[] ids, CancellationToken token)
    {
        var series = ids.ToDictionary(id => id, _ => new long?[12]);
        if (ids.Length == 0 || count == 0)
            return series;
        // 基準残高以降の取引を一度だけ流す。年内に新たに実残高を登録した日は、日末で起点をリセット。
        var entries = ReportEstimateEntries(ledger, start, ends[count - 1], ids);
        var values = new Dictionary<Guid, BalanceEstimateCalculator>();
        var month = 0;
        void FinishMonth()
        {
            foreach (var (id, current) in values)
                series[id][month] = current.Amount;
            month++;
        }
        await foreach (var entry in entries.AsAsyncEnumerable().WithCancellation(token))
        {
            if (entry.At is DateTime at)
                while (month < count && ends[month] < DateOnly.FromDateTime(at))
                    FinishMonth();
            if (entry.Subtract is bool subtract)
                values[entry.PaymentMethodId].Apply(checked((int)entry.Amount!.Value), subtract);
            else
                values[entry.PaymentMethodId] = new(entry.Amount);
        }
        while (month < count)
            FinishMonth();
        return series;
    }

    private IQueryable<ReportEstimateEntry> ReportEstimateEntries(Guid ledger, DateOnly start, DateOnly end, IEnumerable<Guid> ids)
    {
        const string sql = ReportTargets + "\n" + EstimateEntries + """

            UNION ALL
            SELECT b.payment_method_id, b.date || ' 23:59:59.9999999', 3, b.id, b.balance, NULL
            FROM ledger_balances b JOIN targets p ON p.id=b.payment_method_id
            WHERE b.ledger_id=@ledger AND b.date BETWEEN @day AND @last AND b.balance IS NOT NULL
            )
            SELECT payment AS PaymentMethodId, at AS At, id AS Id, amount AS Amount, subtract AS Subtract
            """ + "\n" + OrderedEstimateEntries;
        return context.Database.SqlQueryRaw<ReportEstimateEntry>(sql,
            new SqliteParameter("@ledger", ledger), ReportIds(ids), new SqliteParameter("@day", start),
            new SqliteParameter("@last", end), new SqliteParameter("@end", end.ToDateTime(TimeOnly.MaxValue)));
    }

    private sealed class ReportEstimateEntry
    {
        public Guid PaymentMethodId { get; set; }
        public DateTime? At { get; set; }
        public Guid? Id { get; set; }
        public long? Amount { get; set; }
        public bool? Subtract { get; set; }
    }
}
