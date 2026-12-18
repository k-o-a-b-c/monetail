using Monetail.Domain.Receipts;
using Monetail.Windows.Client.Transport;

namespace Monetail.Windows.Client.Receipts;

public enum ReceiptTaxValidity { Valid, Unselected, NeedsReselection, Unknown }

/// <summary>取得済み全履歴だけを参照する。入力・履歴・保存済みの税率を変更しない。</summary>
public static class ReceiptTaxRules
{
    public static IReadOnlyList<ReceiptTaxSelection> Candidates(TaxRatesInfo history, DateOnly? day)
    {
        ArgumentNullException.ThrowIfNull(history);
        return day is DateOnly date
            ? ReceiptTaxRates.TaxedOn(date, Periods(history)).Order().Select(ReceiptTaxSelection.Taxed).Prepend(ReceiptTaxSelection.Exempt).ToArray()
            : [ReceiptTaxSelection.Exempt];
    }

    public static ReceiptTaxSelection Initial(TaxRatesInfo history, string categoryCode, DateOnly? day)
    {
        ArgumentNullException.ThrowIfNull(history);
        var (selected, rate) = ReceiptTaxRates.InitialOn(categoryCode, day, Periods(history));
        return !selected ? ReceiptTaxSelection.Unselected
            : rate is decimal taxed ? ReceiptTaxSelection.Taxed(taxed) : ReceiptTaxSelection.Exempt;
    }

    public static ReceiptTaxValidity Check(TaxRatesInfo? history, DateOnly? day, ReceiptTaxSelection value) =>
        Check(TaxedOn(history, day), value);

    internal static IReadOnlySet<decimal>? TaxedOn(TaxRatesInfo? history, DateOnly? day) =>
        history is not null && day is DateOnly date ? ReceiptTaxRates.TaxedOn(date, Periods(history)) : null;

    internal static ReceiptTaxValidity Check(IReadOnlySet<decimal>? rates, ReceiptTaxSelection value)
    {
        if (!value.IsSelected) return ReceiptTaxValidity.Unselected;
        if (value.Rate is null) return ReceiptTaxValidity.Valid;
        if (rates is null) return ReceiptTaxValidity.Unknown;
        return ReceiptTaxRates.IsAllowed(value.Rate, rates) ? ReceiptTaxValidity.Valid : ReceiptTaxValidity.NeedsReselection;
    }

    private static IEnumerable<TaxRatePeriod> Periods(TaxRatesInfo history) =>
        history.Rates.Select(row => new TaxRatePeriod(row.TaxCategoryCode, row.ValidFrom, row.ValidTo, row.Rate));
}
