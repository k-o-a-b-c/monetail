using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Monetail.Api.Features.Monetail.Receipts;
using Monetail.Authentication;
using Monetail.Domain.Analytics;
using Monetail.Domain.Masters;
using Monetail.Domain.Receipts;

namespace Monetail.Api.Features.Monetail.Ledgers;

public sealed partial class LedgerManagementService
{
    public Task<object> ReportBreakdownAsync(Guid ledger, IQueryCollection query, IDataProtectionProvider protection,
        CurrentSession actor, CancellationToken token, bool cashFlow) => ReadInLedgerAsync(ledger, actor, _ => true, async _ =>
    {
        var (year, owner) = ReportConditions(query, cashFlow
            ? ["year", "ownerPersonId", "kind", "month", "details", "cursor"]
            : ["year", "ownerPersonId", "personIds", "exactMatch", "onePerson", "month", "categoryId", "details", "cursor"]);
        var kind = cashFlow ? query["kind"].ToString() : null;
        if (cashFlow && kind is not ("income" or "expense" or "net"))
            throw LedgerPayload.Bad("収入・支出・差引のいずれかを指定してください。", "kind");
        var (people, exact, onePerson) = CategoryPeopleConditions(query);
        int? month = null;
        if (query.TryGetValue("month", out var text))
        {
            if (!int.TryParse(text.ToString(), NumberStyles.None, CultureInfo.InvariantCulture, out var n) || n is < 1 or > 12)
                throw LedgerPayload.Bad("月は1から12で指定してください。", "month");
            month = n;
        }
        var category = query.TryGetValue("categoryId", out var id) ? LedgerPayload.QueryUuid(id.ToString(), "categoryId") : (Guid?)null;
        var details = ReportFlag(query, "details");
        // 条件は解析済みの値と人物集合で照合する。クエリの表記や列挙順には結び付けない。
        var protector = cashFlow
            ? protection.CreateProtector("Monetail.CashFlowBreakdown.Cursor.v1", JsonSerializer.Serialize(new { ledger, year, month, owner, kind, details }))
            : protection.CreateProtector("Monetail.CategoryBreakdown.Cursor.v1", JsonSerializer.Serialize(new
            {
                ledger, year, month, category, owner, people = people.Order().ToArray(), exact, onePerson, details
            }));
        var after = query.TryGetValue("cursor", out var cursor) ? ReadBreakdownPosition(protector, cursor.ToString()) : null;
        var yearStart = new DateOnly(year, 1, 1);
        var yearEnd = new DateOnly(year, 12, 31);
        var start = new DateTime(year, month ?? 1, 1);
        var lastMonth = month ?? 12;
        var to = new DateOnly(year, lastMonth, DateTime.DaysInMonth(year, lastMonth)).ToDateTime(TimeOnly.MaxValue);

        var source = from r in context.Set<LedgerReceipt>()
                     join g in context.Set<LedgerReceiptGroup>() on new { r.LedgerId, ReceiptId = r.Id } equals new { g.LedgerId, g.ReceiptId }
                     join c in context.Set<LedgerCategory>() on new { g.LedgerId, g.CategoryId } equals new { c.LedgerId, CategoryId = c.Id }
                     join d in context.Set<LedgerReceiptDetail>() on new { g.LedgerId, GroupId = g.Id } equals new { d.LedgerId, d.GroupId }
                     join pm in context.Set<LedgerPaymentMethod>() on new { r.LedgerId, r.PaymentMethodId } equals new { pm.LedgerId, PaymentMethodId = pm.Id }
                     join o in context.Set<LedgerPerson>() on new { pm.LedgerId, pm.OwnerPersonId } equals new { o.LedgerId, OwnerPersonId = o.Id }
                     where r.LedgerId == ledger && r.TransactionAt >= start && r.TransactionAt <= to
                     select new { r, g, c, d, pm, o };
        if (!cashFlow)
            source = source.Where(x => (x.c.ValidFrom == null || x.c.ValidFrom <= yearEnd) &&
                (x.c.ValidTo == null || x.c.ValidTo >= yearStart));
        if (kind is "income" or "expense")
        {
            var classification = kind == "income" ? IncomeExpenseKind.Income : IncomeExpenseKind.Expense;
            source = source.Where(x => x.c.IncomeExpense == classification);
        }
        if (owner is not null)
            source = source.Where(x => x.o.Id == owner);
        if (category is not null)
            source = source.Where(x => x.c.Id == category);
        if (after is not null)
        {
            // グループには固有表示順がない。科目の表示順・ID、次いで明細の表示順・IDを使う。
            source = source.Where(x => x.r.TransactionAt <= after.At &&
                (x.r.TransactionAt < after.At ||
                (x.r.Id != after.Receipt ? x.r.Id.CompareTo(after.Receipt) < 0 :
                 x.c.DisplayOrder != after.CategoryOrder ? x.c.DisplayOrder > after.CategoryOrder :
                 x.c.Id != after.Category ? x.c.Id.CompareTo(after.Category) > 0 :
                 details && (x.d.DisplayOrder > after.DetailOrder ||
                     (x.d.DisplayOrder == after.DetailOrder && x.d.Id.CompareTo(after.Detail) > 0)))));
        }
        // 収支では明細の対象人物による抽出・按分がないため、人物数だけSQLの行を増やさない。
        var selected = cashFlow ? source.Select(x => new { x, PersonId = (Guid?)null })
            : from x in source
              join p in context.Set<LedgerReceiptDetailPerson>() on new { x.d.LedgerId, DetailId = x.d.Id } equals new { p.LedgerId, p.DetailId } into targets
              from person in targets.DefaultIfEmpty()
              select new { x, PersonId = (Guid?)person.PersonId };
        var lines = from row in selected
                    let x = row.x
                    orderby x.r.TransactionAt descending, x.r.Id descending, x.c.DisplayOrder, x.c.Id, x.d.DisplayOrder, x.d.Id
                    select new
                    {
                        ReceiptId = x.r.Id, x.r.TransactionAt, x.r.ShopName, x.r.ShopLocation, x.r.PaymentMethodId, x.r.IsProvisional,
                        ReceiptMemo = x.r.Memo, x.r.TaxInclusionMode, x.r.TaxRoundingMode, x.pm.OwnerPersonId,
                        OwnerName = x.o.Name, PaymentMethodName = x.pm.Name, GroupId = x.g.Id, GroupMemo = x.g.Memo,
                        x.g.CategoryId, CategoryName = x.c.Name, CategoryOrder = x.c.DisplayOrder,
                        DetailId = x.d.Id, DetailOrder = x.d.DisplayOrder, x.d.Name, x.d.Quantity, DetailMemo = x.d.Memo,
                        x.d.UnitPrice, x.d.DiscountAmount, x.d.DiscountRate, x.d.TaxRate, row.PersonId
                    };

        List<object> rows = [];
        BreakdownPosition? last = null;
        string? nextCursor = null;
        // JOINで増えた人物行を明細に戻す。ページ境界はDB行ではなく条件に一致した表示行で判定する。
        await using var reader = lines.AsAsyncEnumerable().GetAsyncEnumerator(token);
        var available = await reader.MoveNextAsync();
        while (available)
        {
            var first = reader.Current;
            List<(decimal Net, decimal? Rate, IReadOnlySet<Guid> People)> matching = [];
            do
            {
                var d = reader.Current;
                HashSet<Guid> targets = [];
                do
                {
                    if (reader.Current.PersonId is Guid person)
                        targets.Add(person);
                    available = await reader.MoveNextAsync();
                }
                while (available && reader.Current.DetailId == d.DetailId);
                if (DetailPersonFilter.Matches(people, targets, exact))
                    matching.Add((ReceiptCalculator.NetAmount(d.UnitPrice, d.Quantity, d.DiscountAmount, d.DiscountRate), d.TaxRate, targets));
            }
            while (!details && available && reader.Current.GroupId == first.GroupId);
            if (matching.Count == 0)
                continue;
            if (rows.Count == 100)
            {
                nextCursor = protector.Protect(JsonSerializer.Serialize(last!));
                break;
            }
            rows.Add(new
            {
                first.ReceiptId, first.GroupId, first.CategoryId,
                transactionAt = first.TransactionAt.ToString("yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture),
                first.ShopName, shopLocation = ReceiptPayload.EmptyAsNull(first.ShopLocation), first.PaymentMethodId,
                first.OwnerPersonId, first.OwnerName, first.PaymentMethodName, receiptMemo = ReceiptPayload.EmptyAsNull(first.ReceiptMemo),
                first.CategoryName, groupMemo = ReceiptPayload.EmptyAsNull(first.GroupMemo), first.IsProvisional,
                referenceAmount = BreakdownAmount(first.TaxInclusionMode, first.TaxRoundingMode, matching, onePerson ? people.Single() : null, kind is "income" or "net"),
                detailId = details ? first.DetailId : (Guid?)null, name = details ? first.Name : null,
                quantity = details ? first.Quantity : (int?)null, detailMemo = details ? ReceiptPayload.EmptyAsNull(first.DetailMemo) : null
            });
            last = new(first.TransactionAt, first.ReceiptId, first.CategoryOrder, first.CategoryId, first.DetailOrder, first.DetailId);
        }
        return new { rows, nextCursor };
    }, token);

    // 明細表示は1件だけを同じ規則に渡す。期間集計用の未丸め按分額とは区別する。
    private static string? BreakdownAmount(TaxInclusionMode inclusion, TaxRoundingMode rounding,
        List<(decimal Net, decimal? Rate, IReadOnlySet<Guid> People)> matching, Guid? person, bool negate)
    {
        try
        {
            var amount = person is Guid id
                ? (long)PersonShareAmount.CalculateGroupForDisplay(id, inclusion, rounding, matching)
                : CategoryReportAmount.ForReceiptGroup(inclusion, rounding, matching.Select(d => (d.Net, d.Rate)), negate);
            return amount.ToString(CultureInfo.InvariantCulture);
        }
        catch (OverflowException)
        {
            return null;
        }
    }

    private sealed record BreakdownPosition(DateTime At, Guid Receipt, int CategoryOrder, Guid Category, int DetailOrder, Guid Detail);

    private static BreakdownPosition ReadBreakdownPosition(IDataProtector protector, string cursor)
    {
        try
        {
            return JsonSerializer.Deserialize<BreakdownPosition>(protector.Unprotect(cursor)) ?? throw new JsonException();
        }
        catch (Exception error) when (error is CryptographicException or JsonException or FormatException or ArgumentException)
        {
            throw new LedgerApiFault(400, "invalid_cursor", "続きの取得位置を確認できません。検索条件を指定し直してください。", "cursor");
        }
    }
}
