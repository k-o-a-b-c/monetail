namespace Monetail.Domain.Analytics;

/// <summary>残高集計の参照値・比較月を選び、対象行の金額から前年比と表の合計を求める。</summary>
public static class BalanceReportValue
{
    /// <summary>通常残高は月末当日の実残高を優先し、ないときだけその日の日末推算値を使う。</summary>
    public static long? ForMonth(bool valuationMode, bool allowsValuation, DateOnly monthEnd, long? estimatedBalance,
        IEnumerable<(DateOnly Day, long? Balance, long? Valuation)> candidates)
    {
        if (valuationMode && allowsValuation)
            return Latest(candidates, true, day => day <= monthEnd);

        return Latest(candidates, false, day => day == monthEnd) ?? estimatedBalance;
    }

    /// <summary>前年12月中で、モードが参照する列に実際に値がある最後の登録を使う。推算しない。</summary>
    public static long? ForPreviousDecember(bool valuationMode, bool allowsValuation, int reportYear,
        IEnumerable<(DateOnly Day, long? Balance, long? Valuation)> candidates) =>
        Latest(candidates, valuationMode && allowsValuation, day => day.Year + 1 == reportYear && day.Month == 12);

    /// <summary>候補は表の対象行のいずれかに月末値がある月末日だけ。年末終了済みなら値の有無を問わず12月。</summary>
    public static DateOnly? ComparisonMonthEnd(int reportYear, DateOnly completedThrough, IEnumerable<DateOnly> monthEndsWithValues)
    {
        var decemberEnd = new DateOnly(reportYear, 12, 31);
        if (completedThrough >= decemberEnd)
            return decemberEnd;
        if (completedThrough.Year < reportYear)
            return null;

        return monthEndsWithValues
            .Where(day => day.Year == reportYear && day <= completedThrough && day.Day == DateTime.DaysInMonth(day.Year, day.Month))
            .Max(day => (DateOnly?)day);
    }

    /// <summary>共通比較月末の金額から前年12月の基準額を引く。欠測または範囲外なら金額なし。</summary>
    public static long? YearOverYearChange(long? monthEndAmount, long? previousDecemberAmount) =>
        monthEndAmount is long current && previousDecemberAmount is long previous
            ? InReportRange((Int128)current - previous)
            : null;

    /// <summary>月別額または各行の前年比を合計する。対象外の行は渡さず、対象行の欠測は省かない。</summary>
    public static long? CompleteTotal(IEnumerable<long?> amounts)
    {
        Int128 total = 0;
        var hasRows = false;
        foreach (var amount in amounts)
        {
            if (amount is not long value)
                return null;

            total += value;
            hasRows = true;
        }
        return hasRows ? InReportRange(total) : null;
    }

    private static long? InReportRange(Int128 amount) =>
        amount < long.MinValue || amount > long.MaxValue ? null : (long)amount;

    private static long? Latest(IEnumerable<(DateOnly Day, long? Balance, long? Valuation)> candidates,
        bool useValuation, Func<DateOnly, bool> includes)
    {
        DateOnly? latestDay = null;
        long? latest = null;
        foreach (var (day, balance, valuation) in candidates)
        {
            var value = useValuation ? valuation : balance;
            if (value.HasValue && includes(day) && (latestDay is null || day > latestDay))
            {
                latestDay = day;
                latest = value;
            }
        }
        return latest;
    }
}
