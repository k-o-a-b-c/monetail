using Monetail.Domain.Receipts;

namespace Monetail.Domain.Analytics;

/// <summary>1人分の期間集計に使う税込相当の参考額。会計額や丸め済みのグループ表示額とは別に求める。</summary>
public static class PersonShareAmount
{
    /// <summary>1グループの値引後金額を明細の全対象人数で割り、税率別に合算する。結果は円に丸めない。</summary>
    public static decimal CalculateUnroundedGroup(Guid selectedPerson, TaxInclusionMode taxMode,
        IEnumerable<(decimal NetAmount, decimal? TaxRate, IReadOnlySet<Guid> PersonIds)> details)
    {
        var byRate = details.Where(detail => detail.PersonIds.Contains(selectedPerson)).GroupBy(detail => detail.TaxRate);
        decimal total = 0;
        foreach (var group in byRate)
        {
            var share = group.Sum(detail => detail.NetAmount / detail.PersonIds.Count);
            total += taxMode == TaxInclusionMode.Exclusive && group.Key is decimal rate
                ? share * (1m + rate / 100m)
                : share;
        }
        return total;
    }

    /// <summary>全科目の未丸め参考額を足し、最後に一度だけ円に丸めて範囲を判定する。</summary>
    public static long? TotalForReport(IEnumerable<decimal> unroundedGroupAmounts)
    {
        var rounded = RoundForDisplay(unroundedGroupAmounts.Sum());
        return rounded < long.MinValue || rounded > long.MaxValue ? null : (long)rounded;
    }

    /// <summary>表示する集計範囲の未丸め値をすべて足した後で一度だけ適用する。</summary>
    public static decimal RoundForDisplay(decimal unroundedTotal) =>
        decimal.Round(unroundedTotal, 0, MidpointRounding.AwayFromZero);
}
