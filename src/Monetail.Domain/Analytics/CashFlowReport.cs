using Monetail.Domain.Masters;
using Monetail.Domain.Receipts;

namespace Monetail.Domain.Analytics;

public static class CashFlowReport
{
    /// <summary>保存可能な1レシートの値引後金額を、科目の収支区分と実税率でまとめて税計算する。</summary>
    public static (long Income, long Expense) ForReceipt(TaxInclusionMode inclusion, TaxRoundingMode rounding,
        IEnumerable<(IncomeExpenseKind Kind, decimal? TaxRate, decimal NetAmount)> details)
    {
        var buckets = new Dictionary<(IncomeExpenseKind Kind, decimal? Rate), decimal>();
        foreach (var (kind, rate, net) in details)
        {
            var key = (kind, rate);
            buckets[key] = buckets.GetValueOrDefault(key) + net;
        }

        var tax = new ReceiptTax(inclusion, rounding);
        decimal income = 0;
        decimal expense = 0;
        foreach (var (key, net) in buckets)
        {
            var amount = tax.Apply(net, key.Rate);
            switch (key.Kind)
            {
                case IncomeExpenseKind.Income:
                    income -= amount;
                    break;
                case IncomeExpenseKind.Expense:
                    expense += amount;
                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(details), "科目の収支区分が不明です。");
            }
        }
        return ((long)income, (long)expense);
    }

    /// <summary>対象月または年のレシート別収支を合算する。税をかけ直さず、最終の欄ごとに判定する。</summary>
    public static (long? Income, long? Expense, long? Net) Total(IEnumerable<(long Income, long Expense)> receipts)
    {
        Int128 income = 0;
        Int128 expense = 0;
        foreach (var row in receipts)
        {
            income += row.Income;
            expense += row.Expense;
        }
        return (InRange(income), InRange(expense), InRange(income - expense));
    }

    private static long? InRange(Int128 value) =>
        value < long.MinValue || value > long.MaxValue ? null : (long)value;
}
