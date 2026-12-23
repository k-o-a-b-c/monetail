using Monetail.Domain.Receipts;

namespace Monetail.Domain.Analytics;

/// <summary>1人分の参考額。個別グループの表示額と、期間集計に使う未丸めの額を区別する。</summary>
public static class PersonShareAmount
{
    /// <summary>1グループの税込相当額を円に丸めず、期間集計に渡す。</summary>
    public static decimal CalculateUnroundedGroup(Guid selectedPerson, TaxInclusionMode taxMode,
        IEnumerable<(decimal NetAmount, decimal? TaxRate, IReadOnlySet<Guid> PersonIds)> details) =>
        SharesByRate(selectedPerson, details).Sum(bucket =>
            taxMode == TaxInclusionMode.Exclusive && bucket.Rate is decimal rate
                ? bucket.Share * (1m + rate / 100m)
                : bucket.Share);

    /// <summary>1グループの内訳表示用。親の方式で税率別に税計算し、合算後に残る端数を円に丸める。</summary>
    public static decimal CalculateGroupForDisplay(Guid selectedPerson, TaxInclusionMode inclusion, TaxRoundingMode rounding,
        IEnumerable<(decimal NetAmount, decimal? TaxRate, IReadOnlySet<Guid> PersonIds)> details)
    {
        var tax = new ReceiptTax(inclusion, rounding);
        var total = SharesByRate(selectedPerson, details).Sum(bucket => tax.Apply(bucket.Share, bucket.Rate));
        return rounding == TaxRoundingMode.Floor ? decimal.Floor(total) : RoundForDisplay(total);
    }

    /// <summary>全科目の未丸め参考額を足し、最後に一度だけ円に丸めて範囲を判定する。</summary>
    public static long? TotalForReport(IEnumerable<decimal> unroundedGroupAmounts)
    {
        var rounded = RoundForDisplay(unroundedGroupAmounts.Sum());
        return rounded < long.MinValue || rounded > long.MaxValue ? null : (long)rounded;
    }

    /// <summary>円単位で四捨五入する。期間集計では未丸め値をすべて足した後に一度だけ適用する。</summary>
    public static decimal RoundForDisplay(decimal unroundedTotal) =>
        decimal.Round(unroundedTotal, 0, MidpointRounding.AwayFromZero);

    private static IEnumerable<(decimal? Rate, decimal Share)> SharesByRate(Guid selectedPerson,
        IEnumerable<(decimal NetAmount, decimal? TaxRate, IReadOnlySet<Guid> PersonIds)> details) =>
        details.Where(detail => detail.PersonIds.Contains(selectedPerson))
            .GroupBy(detail => detail.TaxRate, detail => detail.NetAmount / detail.PersonIds.Count)
            .Select(bucket => (bucket.Key, bucket.Sum()));
}
