using Monetail.Domain.Masters;

namespace Monetail.Domain.Receipts;

/// <summary>科目の収支区分に対して、明細で指定できる費用区分を判定する。</summary>
public static class ReceiptExpenseType
{
    public static bool IsAllowed(IncomeExpenseKind? categoryIncomeExpense, ExpenseType? expenseType) => categoryIncomeExpense switch
    {
        IncomeExpenseKind.Income => expenseType == ExpenseType.Excluded,
        IncomeExpenseKind.Expense => expenseType is { } value && Enum.IsDefined(value),
        _ => false
    };
}
