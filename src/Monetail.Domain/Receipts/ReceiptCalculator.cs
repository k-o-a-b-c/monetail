namespace Monetail.Domain.Receipts;

/// <summary>値引→税率別合算→税端数処理。参考額を会計合計へ再加算しない。</summary>
public static class ReceiptCalculator
{
    public static ReceiptAmounts Calculate(ReceiptCalculationInput input, IReceiptValidationChecks? checks = null) =>
        Calculate(input, out _, checks);

    public static ReceiptAmounts Calculate(ReceiptCalculationInput input, out ParsedReceipt receipt, IReceiptValidationChecks? checks)
    {
        receipt = ReceiptValidation.Parse(input, checks);
        return CalculateParsed(receipt);
    }

    public static ReceiptAmounts CalculateParsed(ParsedReceipt receipt)
    {
        var taxMode = receipt.TaxInclusionMode == TaxInclusionMode.Inclusive
            ? TaxMode.Included
            : receipt.TaxRoundingMode == TaxRoundingMode.Floor ? TaxMode.ExcludedFloor : TaxMode.ExcludedHalfUp;
        return CalculateAmounts(receipt.Groups, taxMode);
    }

    private static ReceiptAmounts CalculateAmounts(IReadOnlyList<ParsedGroup> input, TaxMode taxMode)
    {
        var all = new List<NetDetail>(); var groups = new List<ReceiptGroupAmounts>();
        for (var i = 0; i < input.Count; i++)
        {
            var group = input[i]; var nets = new List<NetDetail>(); var details = new List<ReceiptDetailAmounts>();
            for (var j = 0; j < group.Details.Count; j++)
            {
                var detail = group.Details[j];
                var field = $"groups[{i}].details[{j}]";
                var net = Amount(field, () =>
                {
                    var basis = (decimal)detail.UnitPrice * detail.Quantity - detail.DiscountAmount;
                    return basis - decimal.Ceiling(basis * detail.DiscountRate / 100m);
                });
                var item = new NetDetail(detail.TaxRate, net);
                nets.Add(item);
                all.Add(item);
                var total = ApplyTax(item.Net, item.Rate, taxMode, field);
                details.Add(new(net, AsInt32(total, field)));
            }
            var groupField = $"groups[{i}]";
            var groupTotal = Amount(groupField, () => Sum(nets, taxMode, groupField).Sum(row => row.TotalAmount));
            groups.Add(new(group.CategoryId, AsInt32(groupTotal, groupField), details.AsReadOnly()));
        }
        var subtotals = Sum(all, taxMode, "groups");
        var totalAmount = AsInt32(Amount("groups", () => subtotals.Sum(row => row.TotalAmount)), "groups");
        var income = AsInt32(Amount("groups", () => Sum(all.Where(row => row.Net < 0m), taxMode, "groups").Sum(row => row.TotalAmount)), "groups");
        var expense = AsInt32(Amount("groups", () => Sum(all.Where(row => row.Net > 0m), taxMode, "groups").Sum(row => row.TotalAmount)), "groups");
        return new(totalAmount, income, expense, groups.AsReadOnly(), subtotals);
    }

    private static IReadOnlyList<ReceiptTaxSubtotal> Sum(IEnumerable<NetDetail> details, TaxMode taxMode, string field)
    {
        var buckets = new Dictionary<TaxKey, decimal>();
        foreach (var item in details)
        {
            var key = new TaxKey(item.Rate);
            buckets[key] = Amount(field, () => buckets.GetValueOrDefault(key) + item.Net);
        }
        return buckets.Select(row => new ReceiptTaxSubtotal(row.Key.Rate, row.Value,
            ApplyTax(row.Value, row.Key.Rate, taxMode, field))).ToList().AsReadOnly();
    }

    private static decimal ApplyTax(decimal net, decimal? taxRate, TaxMode taxMode, string field)
    {
        if (taxRate is not decimal rate || taxMode == TaxMode.Included) return net;

        return Amount(field, () => taxMode == TaxMode.ExcludedFloor
            ? decimal.Floor(net * (1m + rate / 100m))
            : net + decimal.Round(net * rate / 100m, 0, MidpointRounding.AwayFromZero));
    }

    private static decimal Amount(string field, Func<decimal> calculation)
    {
        try { return calculation(); }
        catch (OverflowException) { throw new ReceiptValidationException(field, "金額の計算が扱える範囲を超えています。"); }
    }

    private static int AsInt32(decimal value, string field)
    {
        if (value < int.MinValue || value > int.MaxValue) throw new ReceiptValidationException(field, "金額がInt32の範囲を超えています。");
        return decimal.ToInt32(value);
    }

    private enum TaxMode
    {
        Included,
        ExcludedFloor,
        ExcludedHalfUp
    }

    private readonly record struct TaxKey(decimal? Rate);
    private sealed record NetDetail(decimal? Rate, decimal Net);
}
