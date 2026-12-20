using Monetail.Domain.Masters;
using Monetail.Domain.Receipts;
using Xunit;

namespace Monetail.Domain.Tests;

public sealed class ReceiptExpenseTypeTests
{
    [Theory]
    [InlineData(IncomeExpenseKind.Income, ExpenseType.Excluded, true)]
    [InlineData(IncomeExpenseKind.Income, ExpenseType.Fixed, false)]
    [InlineData(IncomeExpenseKind.Income, ExpenseType.Variable, false)]
    [InlineData(IncomeExpenseKind.Expense, ExpenseType.Excluded, true)]
    [InlineData(IncomeExpenseKind.Expense, ExpenseType.Fixed, true)]
    [InlineData(IncomeExpenseKind.Expense, ExpenseType.Variable, true)]
    [InlineData(IncomeExpenseKind.Expense, (ExpenseType)(-1), false)]
    [InlineData(IncomeExpenseKind.Expense, null, false)]
    [InlineData(IncomeExpenseKind.Income, (ExpenseType)(-1), false)]
    [InlineData(IncomeExpenseKind.Income, null, false)]
    [InlineData((IncomeExpenseKind)(-1), ExpenseType.Excluded, false)]
    [InlineData(null, ExpenseType.Excluded, false)]
    public void ChecksTheCategoryAndDetailCombination(IncomeExpenseKind? categoryIncomeExpense, ExpenseType? expenseType, bool expected) =>
        Assert.Equal(expected, ReceiptExpenseType.IsAllowed(categoryIncomeExpense, expenseType));
}
