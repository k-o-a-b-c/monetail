using Monetail.Domain.Masters;

namespace Monetail.Domain.Receipts;

/// <summary>取得済みの科目・税率履歴を使い、解析済みレシートの取引日と各明細を照合する。</summary>
public sealed record ReceiptMasterData(IReadOnlyDictionary<Guid, IncomeExpenseKind> CategoryIncomeExpenses,
    IReadOnlyList<TaxRatePeriod> TaxPeriods)
{
    public void Validate(ParsedReceipt receipt)
    {
        ArgumentNullException.ThrowIfNull(receipt);
        var rates = ReceiptTaxRates.TaxedOn(DateOnly.FromDateTime(receipt.TransactionAt), TaxPeriods);
        for (var i = 0; i < receipt.Groups.Count; i++)
        {
            var group = receipt.Groups[i];
            var path = $"groups[{i}]";
            if (!CategoryIncomeExpenses.TryGetValue(group.CategoryId, out var kind) || !Enum.IsDefined(kind))
                throw new ReceiptValidationException(path + ".categoryId", "科目を確認してください。");

            for (var j = 0; j < group.Details.Count; j++)
            {
                var detail = group.Details[j];
                var field = $"{path}.details[{j}]";
                if (!ReceiptTaxRates.IsAllowed(detail.TaxRate, rates))
                    throw new ReceiptValidationException(field + ".taxRate", "取引日に適用される税率を選択してください。");
                if (!ReceiptExpenseType.IsAllowed(kind, detail.ExpenseType))
                    throw new ReceiptValidationException(field + ".expenseType", "収入科目の費用区分は対象外を指定してください。");
            }
        }
    }
}
