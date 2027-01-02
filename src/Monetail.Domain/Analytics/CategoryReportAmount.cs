using Monetail.Domain.Receipts;

namespace Monetail.Domain.Analytics;

/// <summary>［1人分］ではない科目グループの集計と表示用参考額。</summary>
public static class CategoryReportAmount
{
    /// <summary>1レシートの1科目で人物条件に一致した明細だけを、実税率ごとに親設定で税計算する。</summary>
    public static long ForReceiptGroup(TaxInclusionMode inclusion, TaxRoundingMode rounding,
        IEnumerable<(decimal NetAmount, decimal? TaxRate)> matchingDetails, bool negate = false)
    {
        var tax = new ReceiptTax(inclusion, rounding);
        var byRate = matchingDetails.GroupBy(detail => detail.TaxRate, detail => detail.NetAmount);
        var amount = byRate.Sum(bucket => tax.Apply(bucket.Sum(), bucket.Key));
        return (long)(negate ? -amount : amount);
    }
}
