using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Monetail.Api.Features.Monetail.Receipts;
using Monetail.Authentication;
using Monetail.Domain.Analytics;
using Monetail.Domain.Masters;
using Monetail.Domain.Receipts;

namespace Monetail.Api.Features.Monetail.Ledgers;

public sealed partial class LedgerManagementService
{
    public Task<object> CashFlowAsync(Guid ledger, IQueryCollection query, CurrentSession actor, CancellationToken token) =>
        ReadInLedgerAsync(ledger, actor, _ => true, async _ =>
        {
            var (receipts, _) = ReportReceipts(ledger, query, categories: false);

            // 必要な年・所有者の計算列だけを1本のSELECTで読む。一度に保持する明細は1レシート分。
            var rows = from r in receipts
                       join g in context.Set<LedgerReceiptGroup>() on new { r.LedgerId, ReceiptId = r.Id } equals new { g.LedgerId, g.ReceiptId }
                       join d in context.Set<LedgerReceiptDetail>() on new { g.LedgerId, GroupId = g.Id } equals new { d.LedgerId, d.GroupId }
                       join c in context.Set<LedgerCategory>() on new { g.LedgerId, g.CategoryId } equals new { c.LedgerId, CategoryId = c.Id }
                       orderby r.TransactionAt, r.Id
                       select new { r.Id, r.TransactionAt, r.TaxInclusionMode, r.TaxRoundingMode, c.IncomeExpense,
                           d.TaxRate, d.UnitPrice, d.Quantity, d.DiscountAmount, d.DiscountRate };
            var months = Enumerable.Range(1, 12).Select(i => new CashFlowPeriod()).ToArray();
            var annual = new CashFlowPeriod();
            List<(IncomeExpenseKind, decimal?, decimal)> details = [];
            Guid? receipt = null;
            var month = 0;
            TaxInclusionMode inclusion = default;
            TaxRoundingMode rounding = default;
            void Finish()
            {
                if (receipt is null) return;
                var amounts = CashFlowReport.ForReceipt(inclusion, rounding, details);
                months[month - 1].Add(amounts);
                annual.Add(amounts);
                details.Clear();
            }

            await foreach (var row in rows.AsAsyncEnumerable().WithCancellation(token))
            {
                if (receipt != row.Id)
                {
                    Finish();
                    receipt = row.Id;
                    month = row.TransactionAt.Month;
                    inclusion = row.TaxInclusionMode;
                    rounding = row.TaxRoundingMode;
                }
                details.Add((row.IncomeExpense, row.TaxRate,
                    ReceiptCalculator.NetAmount(row.UnitPrice, row.Quantity, row.DiscountAmount, row.DiscountRate)));
            }
            Finish();
            return new { months = months.Select(CashFlowFields).ToArray(), annual = CashFlowFields(annual) };
        }, token);

    private static object CashFlowFields(CashFlowPeriod period)
    {
        var (income, expense, net) = period.Amounts;
        return new { income = income?.ToString(CultureInfo.InvariantCulture), expense = expense?.ToString(CultureInfo.InvariantCulture),
            net = net?.ToString(CultureInfo.InvariantCulture) };
    }

    private (IQueryable<LedgerReceipt> Receipts, int Year) ReportReceipts(Guid ledger, IQueryCollection query, bool categories)
    {
        string[] allowed = categories
            ? ["year", "ownerPersonId", "personIds", "exactMatch", "onePerson"]
            : ["year", "ownerPersonId"];
        var (year, owner) = ReportConditions(query, allowed);
        var start = new DateTime(year, 1, 1);
        var end = new DateOnly(year, 12, 31).ToDateTime(TimeOnly.MaxValue);
        var receipts = context.Set<LedgerReceipt>().Where(r => r.LedgerId == ledger && r.TransactionAt >= start && r.TransactionAt <= end);
        if (owner.HasValue)
        {
            receipts = receipts.Where(r => context.Set<LedgerPaymentMethod>().Any(p =>
                p.LedgerId == r.LedgerId && p.Id == r.PaymentMethodId && p.OwnerPersonId == owner));
        }
        return (receipts, year);
    }

    private static (int Year, Guid? Owner) ReportConditions(IQueryCollection query, params string[] allowed)
    {
        foreach (var pair in query)
            if (pair.Value.Count != 1 || !allowed.Contains(pair.Key, StringComparer.OrdinalIgnoreCase))
                throw LedgerPayload.Bad("検索項目を確認してください。", pair.Key);
        var text = query["year"].ToString();
        if (text.Length != 4 || !text.All(char.IsAsciiDigit) ||
            !int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var year) || year == 0)
            throw LedgerPayload.Bad("年は0001から9999までの4桁で指定してください。", "year");
        return (year, query.TryGetValue("ownerPersonId", out var ownerText)
            ? LedgerPayload.QueryUuid(ownerText.ToString(), "ownerPersonId") : null);
    }
}
