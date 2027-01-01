using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Monetail.Api.Features.Monetail.Receipts;
using Monetail.Authentication;
using Monetail.Domain.Analytics;
using Monetail.Domain.Receipts;

namespace Monetail.Api.Features.Monetail.Ledgers;

public sealed partial class LedgerManagementService
{
    public Task<object> CategoryReportAsync(Guid ledger, IQueryCollection query, CurrentSession actor, CancellationToken token) =>
        ReadInLedgerAsync(ledger, actor, _ => true, async _ =>
        {
            var (receipts, year) = ReportReceipts(ledger, query, categories: true);
            var (selected, exact, onePerson) = CategoryPeopleConditions(query);

            var start = new DateOnly(year, 1, 1);
            var end = new DateOnly(year, 12, 31);
            var ids = await context.Set<LedgerCategory>()
                .Where(c => c.LedgerId == ledger && (c.ValidFrom == null || c.ValidFrom <= end) &&
                    (c.ValidTo == null || c.ValidTo >= start))
                .OrderBy(c => c.DisplayOrder).ThenBy(c => c.Id).Select(c => c.Id).ToArrayAsync(token);
            var totals = ids.ToDictionary(id => id, _ => new CategoryReportYear(onePerson));
            var total = new CategoryReportYear(onePerson);

            // 対象人物なしの明細も残し、選択条件を適用する前に明細の全対象人物を復元する。
            var rows = from r in receipts
                       join g in context.Set<LedgerReceiptGroup>() on new { r.LedgerId, ReceiptId = r.Id } equals new { g.LedgerId, g.ReceiptId }
                       join d in context.Set<LedgerReceiptDetail>() on new { g.LedgerId, GroupId = g.Id } equals new { d.LedgerId, d.GroupId }
                       join p in context.Set<LedgerReceiptDetailPerson>() on new { d.LedgerId, DetailId = d.Id } equals new { p.LedgerId, p.DetailId } into people
                       from person in people.DefaultIfEmpty()
                       orderby r.TransactionAt, r.Id, g.Id, d.DisplayOrder, d.Id
                       select new { r.TransactionAt, r.TaxInclusionMode, r.TaxRoundingMode, g.CategoryId,
                           d.GroupId, d.Id, d.UnitPrice, d.Quantity, d.DiscountAmount, d.DiscountRate, d.TaxRate,
                           PersonId = (Guid?)person.PersonId };

            List<(decimal Net, decimal? Rate, IReadOnlySet<Guid> People)> details = [];
            Guid? group = null;
            Guid? detail = null;
            HashSet<Guid> targets = [];
            CategoryReportYear? category = null;
            var month = 0;
            TaxInclusionMode inclusion = default;
            TaxRoundingMode rounding = default;

            void FinishGroup()
            {
                if (category is null)
                    return;
                if (onePerson)
                {
                    var share = PersonShareAmount.CalculateUnroundedGroup(selected.Single(), inclusion, details);
                    category.AddShare(month, share);
                    total.AddShare(month, share);
                }
                else
                {
                    var matching = details.Where(d => DetailPersonFilter.Matches(selected, d.People, exact));
                    var amount = CategoryReportAmount.ForReceiptGroup(inclusion, rounding, matching.Select(d => (d.Net, d.Rate)));
                    category.Add(month, amount);
                    total.Add(month, amount);
                }
                details.Clear();
            }

            await foreach (var row in rows.AsAsyncEnumerable().WithCancellation(token))
            {
                if (group != row.GroupId)
                {
                    FinishGroup();
                    group = row.GroupId;
                    totals.TryGetValue(row.CategoryId, out category);
                    month = row.TransactionAt.Month;
                    inclusion = row.TaxInclusionMode;
                    rounding = row.TaxRoundingMode;
                }
                if (category is null)
                    continue;
                if (detail != row.Id)
                {
                    detail = row.Id;
                    targets = [];
                    var net = ReceiptCalculator.NetAmount(row.UnitPrice, row.Quantity, row.DiscountAmount, row.DiscountRate);
                    details.Add((net, row.TaxRate, targets));
                }
                if (row.PersonId is Guid id)
                    targets.Add(id);
            }
            FinishGroup();
            static string?[] Months(CategoryReportYear row) => Enumerable.Range(1, 12)
                .Select(m => row.Month(m)?.ToString(CultureInfo.InvariantCulture)).ToArray();
            return new
            {
                categories = ids.Select(id => new
                {
                    categoryId = id,
                    months = Months(totals[id]),
                    annual = totals[id].Annual?.ToString(CultureInfo.InvariantCulture)
                }).ToArray(),
                total = new { months = Months(total), annual = total.Annual?.ToString(CultureInfo.InvariantCulture) }
            };
        }, token);

    private static (HashSet<Guid> People, bool Exact, bool OnePerson) CategoryPeopleConditions(IQueryCollection query)
    {
        var selected = ReportPeople(query);
        var exact = ReportFlag(query, "exactMatch");
        var onePerson = ReportFlag(query, "onePerson");
        if (onePerson && !DetailPersonFilter.AllowsOnePersonShare(selected, exact))
            throw LedgerPayload.Bad("1人分は部分一致で1人を指定してください。", "onePerson");
        return (selected, exact, onePerson);
    }

    private static HashSet<Guid> ReportPeople(IQueryCollection query)
    {
        HashSet<Guid> selected = [];
        if (query.TryGetValue("personIds", out var ids))
        {
            foreach (var text in ids.ToString().Split(','))
            {
                if (text.Length != 36 || !Guid.TryParseExact(text, "D", out var id) || id == Guid.Empty ||
                    !text.Equals(id.ToString("D"), StringComparison.OrdinalIgnoreCase) || !selected.Add(id))
                    throw LedgerPayload.Bad("明細の対象人物をD形式で重複なく指定してください。", "personIds");
            }
        }
        return selected;
    }

    private static bool ReportFlag(IQueryCollection query, string field)
    {
        if (!query.TryGetValue(field, out var value))
            return false;
        if (!bool.TryParse(value.ToString(), out var flag))
            throw LedgerPayload.Bad("真偽値を指定してください。", field);
        return flag;
    }
}
