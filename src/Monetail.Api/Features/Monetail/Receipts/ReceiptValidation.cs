using Monetail.Domain.Receipts;
using Monetail.Api.Features.Monetail.Ledgers;
using Shared = Monetail.Domain.Receipts;

namespace Monetail.Api.Features.Monetail.Receipts;

/// <summary>取得済みマスタの検証だけをAPIに残し、元の判定順序で共通計算へ接続する。</summary>
public static class ReceiptValidation
{
    public static ReceiptAmounts ValidateForSave(ReceiptCalculationInput input, ReceiptMasterData masters) =>
        ValidateForSave(input, masters, out _);

    internal static ReceiptAmounts ValidateForSave(ReceiptCalculationInput input, ReceiptMasterData masters, out Shared.ParsedReceipt receipt)
    {
        ArgumentNullException.ThrowIfNull(masters);
        return Shared.ReceiptCalculator.Calculate(input, out receipt, new MasterChecks(masters));
    }

    internal static void ValidateMasters(ReceiptCalculationInput input, Shared.ParsedReceipt parsed, ReceiptMasterData masters)
    {
        var checks = new MasterChecks(masters);
        checks.Initialize(DateOnly.FromDateTime(parsed.TransactionAt));
        for (var i = 0; i < parsed.Groups.Count; i++)
        {
            var group = parsed.Groups[i];
            var path = $"groups[{i}]";
            checks.ValidateCategory(group.CategoryId, path + ".categoryId");
            for (var j = 0; j < group.Details.Count; j++)
            {
                var field = $"{path}.details[{j}]";
                checks.ValidateTaxRate(group.Details[j].TaxRate, field + ".taxRate");
                checks.ValidateExpenseType(group.CategoryId, input.Groups[i].Details[j].ExpenseType, field + ".expenseType");
            }
        }
    }

    private sealed class MasterChecks(ReceiptMasterData masters) : Shared.IReceiptValidationChecks
    {
        private IReadOnlySet<decimal> rates = null!;
        public void Initialize(DateOnly day) => rates = Shared.ReceiptTaxRates.TaxedOn(day, masters.TaxPeriods);
        public void ValidateCategory(Guid categoryId, string field)
        {
            if (!masters.CategoryIncomeExpenses.TryGetValue(categoryId, out var found) || !Enum.IsDefined(found))
                throw Shared.ReceiptValidation.Invalid(field, "科目を確認してください。");
        }
        public void ValidateTaxRate(decimal? taxRate, string field)
        {
            if (!Shared.ReceiptTaxRates.IsAllowed(taxRate, rates))
                throw Shared.ReceiptValidation.Invalid(field, "取引日に適用される税率を選択してください。");
        }
        public void ValidateExpenseType(Guid categoryId, ExpenseType expenseType, string field)
        {
            if (!Shared.ReceiptExpenseType.IsAllowed(masters.CategoryIncomeExpenses[categoryId], expenseType))
                throw Shared.ReceiptValidation.Invalid(field, "収入科目の費用区分は対象外を指定してください。");
        }
    }
}
