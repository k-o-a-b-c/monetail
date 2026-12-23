namespace Monetail.Domain.Analytics;

/// <summary>1つの支払方法の集計参照値を選ぶ。履歴は同じ日につき1件、通常残高の取得・推算は呼出側で行う。</summary>
public static class BalanceReportValue
{
    /// <summary>呼出側が選んだ参照日を含め、それまでの直近の有効評価額を参照する。</summary>
    public static long? ForMonth(bool valuationMode, bool allowsValuation, long? balance, DateOnly through,
        IEnumerable<(DateOnly Day, long? Valuation)> history) =>
        valuationMode && allowsValuation
            ? LatestValuation(history, day => day <= through)
            : balance;

    /// <summary>前年比の評価額の基準だけは前年12月内に限る。通常残高は解決済みの基準値をそのまま使う。</summary>
    public static long? ForPreviousDecember(bool valuationMode, bool allowsValuation, long? decemberBalance,
        int reportYear, IEnumerable<(DateOnly Day, long? Valuation)> history) =>
        valuationMode && allowsValuation
            ? LatestValuation(history, day => day.Year + 1 == reportYear && day.Month == 12)
            : decemberBalance;

    private static long? LatestValuation(IEnumerable<(DateOnly Day, long? Valuation)> history, Func<DateOnly, bool> includes)
    {
        DateOnly? latestDay = null;
        long? latest = null;
        foreach (var (day, valuation) in history)
        {
            if (valuation.HasValue && includes(day) && (latestDay is null || day > latestDay))
            {
                latestDay = day;
                latest = valuation;
            }
        }
        return latest;
    }
}
