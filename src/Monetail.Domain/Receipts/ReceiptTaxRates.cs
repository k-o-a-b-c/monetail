using Monetail.Domain.Masters;

namespace Monetail.Domain.Receipts;

public sealed class TaxRatePeriod(string categoryCode, DateOnly from, DateOnly? to, decimal? rate)
{
    internal ValidityPeriod Validity { get; } = new(from, to);
    public string CategoryCode { get; } = categoryCode;
    public decimal? Rate { get; } = rate;

    public bool Includes(DateOnly day) => Validity.Contains(day);
}

/// <summary>取得済み税率履歴だけを参照し、税額計算は行わない。</summary>
public static class ReceiptTaxRates
{
    /// <summary>税率履歴の1行が税区分・期間・税率の契約を満たすかを判定する。</summary>
    public static bool IsValidHistoryRow(string? categoryCode, DateOnly from, DateOnly? to, decimal? rate) =>
        categoryCode is ("Standard" or "ReducedFood" or "ReducedNewspaper" or "Exempt") &&
        (to is null || to >= from) && (categoryCode != "Exempt" || rate is null);

    public static bool HasOverlappingPeriods(IEnumerable<TaxRatePeriod> history)
    {
        TaxRatePeriod? previous = null;
        foreach (var row in history.OrderBy(item => item.CategoryCode, StringComparer.Ordinal).ThenBy(item => item.Validity.From))
        {
            if (previous is not null && previous.CategoryCode == row.CategoryCode && previous.Validity.Overlaps(row.Validity))
                return true;
            previous = row;
        }
        return false;
    }

    public static IReadOnlySet<decimal> TaxedOn(DateOnly day, IEnumerable<TaxRatePeriod> history) =>
        history.Where(row => row.Includes(day) && row.Rate.HasValue).Select(row => row.Rate!.Value).ToHashSet();

    public static bool IsAllowed(decimal? rate, IReadOnlySet<decimal> taxedRates) =>
        rate is null || taxedRates.Contains(rate.Value);

    public static (bool IsSelected, decimal? Rate) InitialOn(string categoryCode, DateOnly? day, IEnumerable<TaxRatePeriod> history)
    {
        if (categoryCode == "Exempt")
            return (true, null);
        if (day is not DateOnly date)
            return (false, null);

        var row = history.FirstOrDefault(item => item.CategoryCode == categoryCode && item.Includes(date));
        return row is null ? (false, null) : (true, row.Rate);
    }
}
