using Monetail.Domain.Receipts;
using Xunit;

namespace Monetail.Domain.Tests;

public sealed class ReceiptExpenseTypeTests
{
    [Theory]
    [InlineData("Income", "Excluded", true)]
    [InlineData("Income", "Fixed", false)]
    [InlineData("Income", "Variable", false)]
    [InlineData("Expense", "Excluded", true)]
    [InlineData("Expense", "Fixed", true)]
    [InlineData("Expense", "Variable", true)]
    [InlineData("Expense", "Other", false)]
    [InlineData("Expense", null, false)]
    [InlineData("Income", "Other", false)]
    [InlineData("Income", null, false)]
    [InlineData("Other", "Excluded", false)]
    [InlineData(null, "Excluded", false)]
    public void ChecksTheCategoryAndDetailCombination(string? categoryIncomeExpense, string? expenseType, bool expected) =>
        Assert.Equal(expected, ReceiptExpenseType.IsAllowed(categoryIncomeExpense, expenseType));
}
