using Monetail.Domain.Receipts;

namespace Monetail.Domain.Analytics;

/// <summary>［1人分］ではない科目別集計。収入・支出とも保存上の符号を維持する。</summary>
public static class CategoryReportAmount
{
    /// <summary>1レシートの1科目で人物条件に一致した明細だけを、実税率ごとに親設定で税計算する。</summary>
    public static long ForReceiptGroup(TaxInclusionMode inclusion, TaxRoundingMode rounding,
        IEnumerable<(decimal NetAmount, decimal? TaxRate)> matchingDetails)
    {
        var tax = new ReceiptTax(inclusion, rounding);
        var byRate = matchingDetails.GroupBy(detail => detail.TaxRate, detail => detail.NetAmount);
        return (long)byRate.Sum(bucket => tax.Apply(bucket.Sum(), bucket.Key));
    }

    /// <summary>対象月・年のレシート別科目額を、科目行または全科目の計として合算する。0件は0円、範囲超過は最終結果で判定する。</summary>
    public static long? Total(IEnumerable<long> receiptGroupAmounts)
    {
        Int128 total = 0;
        foreach (var amount in receiptGroupAmounts)
            total += amount;

        return total < long.MinValue || total > long.MaxValue ? null : (long)total;
    }
}
