namespace Monetail.Domain.Masters;

/// <summary>科目と税率履歴が共通で使う税区分コードを判定する。</summary>
public static class TaxCategoryCodes
{
    public static bool IsKnown(string? value) => value is "Standard" or "ReducedFood" or "ReducedNewspaper" or "Exempt";
}
