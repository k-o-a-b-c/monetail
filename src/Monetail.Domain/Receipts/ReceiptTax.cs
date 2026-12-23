namespace Monetail.Domain.Receipts;

/// <summary>親レシートの税設定を、呼出側で定めた1税率の小計に適用する。</summary>
internal readonly record struct ReceiptTax(TaxInclusionMode Inclusion, TaxRoundingMode Rounding)
{
    internal decimal Apply(decimal net, decimal? rate)
    {
        if (rate is not decimal percent || Inclusion == TaxInclusionMode.Inclusive)
            return net;

        return Rounding == TaxRoundingMode.Floor
            ? decimal.Floor(net * (1m + percent / 100m))
            : net + decimal.Round(net * percent / 100m, 0, MidpointRounding.AwayFromZero);
    }
}
