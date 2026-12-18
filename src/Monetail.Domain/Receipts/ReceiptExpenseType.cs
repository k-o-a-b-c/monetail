namespace Monetail.Domain.Receipts;

/// <summary>科目の収支区分に対して、明細で指定できる費用区分を判定する。</summary>
public static class ReceiptExpenseType
{
    private const string Excluded = "Excluded";

    public static bool IsAllowed(string? categoryIncomeExpense, string? expenseType) => categoryIncomeExpense switch
    {
        "Income" => expenseType == Excluded,
        "Expense" => IsKnown(expenseType),
        _ => false
    };

    /// <summary>明細で指定できる費用区分の値かを判定する。</summary>
    public static bool IsKnown(string? expenseType) => expenseType is "Fixed" or "Variable" or Excluded;
}
