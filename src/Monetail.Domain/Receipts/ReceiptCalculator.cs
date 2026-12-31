namespace Monetail.Domain.Receipts;

/// <summary>値引→税率別合算→税端数処理。参考額を会計合計へ再加算しない。</summary>
public static class ReceiptCalculator
{
    public static ReceiptAmounts Calculate(ReceiptCalculationInput input) =>
        CalculateParsed(ReceiptValidation.Parse(input));

    public static ReceiptAmounts CalculateParsed(ParsedReceipt receipt)
    {
        var tax = new ReceiptTax(receipt.TaxInclusionMode, receipt.TaxRoundingMode);
        return CalculateAmounts(receipt.Groups, tax);
    }

    /// <summary>保存・収支集計で共通の値引後、税適用前の明細額。</summary>
    public static decimal NetAmount(int unitPrice, int quantity, int discountAmount, decimal discountRate)
    {
        var basis = (decimal)unitPrice * quantity - discountAmount;
        return basis - decimal.Ceiling(basis * discountRate / 100m);
    }

    private static ReceiptAmounts CalculateAmounts(IReadOnlyList<ParsedGroup> input, ReceiptTax tax)
    {
        var all = new List<NetDetail>();
        var groups = new List<ReceiptGroupAmounts>();
        for (var i = 0; i < input.Count; i++)
        {
            var group = input[i];
            var nets = new List<NetDetail>();
            var details = new List<ReceiptDetailAmounts>();
            for (var j = 0; j < group.Details.Count; j++)
            {
                var detail = group.Details[j];
                var field = $"groups[{i}].details[{j}]";
                var net = Amount(field, () => NetAmount(detail.UnitPrice, detail.Quantity, detail.DiscountAmount, detail.DiscountRate));
                var item = new NetDetail(detail.TaxRate, net);
                nets.Add(item);
                all.Add(item);
                var total = Amount(field, () => tax.Apply(item.Net, item.Rate));
                details.Add(new(net, AsInt32(total, field)));
            }
            var groupField = $"groups[{i}]";
            var groupTotal = Amount(groupField, () => Sum(nets, tax, groupField).Sum(row => row.TotalAmount));
            groups.Add(new(group.CategoryId, AsInt32(groupTotal, groupField), details.AsReadOnly()));
        }
        var subtotals = Sum(all, tax, "groups");
        var totalAmount = AsInt32(Amount("groups", () => subtotals.Sum(row => row.TotalAmount)), "groups");
        var income = AsInt32(Amount("groups", () => Sum(all.Where(row => row.Net < 0m), tax, "groups").Sum(row => row.TotalAmount)), "groups");
        var expense = AsInt32(Amount("groups", () => Sum(all.Where(row => row.Net > 0m), tax, "groups").Sum(row => row.TotalAmount)), "groups");
        return new(totalAmount, income, expense, groups.AsReadOnly(), subtotals);
    }

    private static IReadOnlyList<ReceiptTaxSubtotal> Sum(IEnumerable<NetDetail> details, ReceiptTax tax, string field)
    {
        var buckets = new Dictionary<TaxKey, decimal>();
        foreach (var item in details)
        {
            var key = new TaxKey(item.Rate);
            buckets[key] = Amount(field, () => buckets.GetValueOrDefault(key) + item.Net);
        }
        return buckets.Select(row => new ReceiptTaxSubtotal(row.Key.Rate, row.Value,
            Amount(field, () => tax.Apply(row.Value, row.Key.Rate)))).ToList().AsReadOnly();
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

    private readonly record struct TaxKey(decimal? Rate);
    private sealed record NetDetail(decimal? Rate, decimal Net);
}
