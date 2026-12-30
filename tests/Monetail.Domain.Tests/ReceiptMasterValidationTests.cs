using System.Text.Json;
using Monetail.Domain.Masters;
using Monetail.Domain.Receipts;
using Xunit;
using static Monetail.Domain.Tests.ReceiptCalculationTestData;

namespace Monetail.Domain.Tests;

public sealed class ReceiptMasterValidationTests
{
    [Theory]
    [InlineData("header", "transactionAt", "有効なローカル日時を秒まで指定してください。")]
    [InlineData("category", "groups[0].categoryId", "科目を確認してください。")]
    [InlineData("quantity", "groups[0].details[0].quantity", "数量は1以上を指定してください。")]
    [InlineData("tax", "groups[0].details[0].taxRate", "取引日に適用される税率を選択してください。")]
    [InlineData("income", "groups[0].details[0].expenseType", "収入科目の費用区分は対象外を指定してください。")]
    [InlineData("expense", "groups[0].details[0].expenseType", "費用区分を指定してください。")]
    public void BasicAndMasterChecksKeepTheirFieldPathsAndMessages(string kind, string field, string message)
    {
        var line = kind switch
        {
            "quantity" => Detail(100) with { Quantity = 0, OccurrenceType = (OccurrenceType)(-1) },
            "tax" => Detail(100) with { TaxRate = 9m },
            "expense" => Detail(100) with { ExpenseType = (ExpenseType)(-1) },
            _ => Detail(100)
        };
        var input = Input(Group(line));
        var categories = new Dictionary<Guid, IncomeExpenseKind> { [Category] = kind is "income" or "tax" ? IncomeExpenseKind.Income : IncomeExpenseKind.Expense };
        if (kind is "header" or "category")
            categories.Clear();
        if (kind == "header")
            input = input with { TransactionAt = null };
        var before = JsonSerializer.Serialize(input);
        var exception = Assert.Throws<ReceiptValidationException>(() => CalculateWithMasters(input,
            new(categories, [new("Standard", new(2026, 1, 1), null, 10m)])));
        Assert.Equal(field, exception.Field);
        Assert.Equal(message, exception.Message);
        Assert.Equal(before, JsonSerializer.Serialize(input));
    }

    [Fact]
    public void SaveValidationReturnsNormalizedInputUsedToCalculateAmounts()
    {
        var at = new DateTime(2026, 11, 10, 12, 34, 56, DateTimeKind.Utc);
        var input = Input(Group(Detail(200) with { Quantity = 3, DiscountAmount = 100 })) with { TransactionAt = at };
        var masters = new ReceiptMasterData(new Dictionary<Guid, IncomeExpenseKind> { [Category] = IncomeExpenseKind.Expense },
            [new("Standard", new(2026, 1, 1), null, 10m)]);

        var parsed = ReceiptValidation.Parse(input);
        masters.Validate(parsed);
        var amounts = ReceiptCalculator.CalculateParsed(parsed);

        Assert.Equal(550, amounts.TotalAmount);
        Assert.Equal(at.Ticks, parsed.TransactionAt.Ticks);
        Assert.Equal(DateTimeKind.Unspecified, parsed.TransactionAt.Kind);
        var detail = Assert.Single(Assert.Single(parsed.Groups).Details);
        Assert.Equal(3, detail.Quantity);
        Assert.Equal(100, detail.DiscountAmount);
    }

    [Fact]
    public void ChangingSourceGroupsAndDetailsAfterParseDoesNotChangeCalculationOrderOrAmounts()
    {
        var details = new[] { Detail(100), Detail(200) };
        var groups = new[] { Group(details), GroupB(Detail(300)) };
        var parsed = ReceiptValidation.Parse(Input(groups));

        groups[0] = groups[1];
        details[0] = Detail(500);
        details[1] = Detail(400);

        var amounts = ReceiptCalculator.CalculateParsed(parsed);
        Assert.Equal(new[] { Category, OtherCategory }, amounts.Groups.Select(group => group.CategoryId));
        Assert.Equal(new[] { 110, 220 }, amounts.Groups[0].Details.Select(detail => detail.TotalAmount));
        Assert.Equal(330, Assert.Single(amounts.Groups[1].Details).TotalAmount);
        Assert.Equal(660, amounts.TotalAmount);
    }

    [Theory]
    [InlineData(false, "groups[1].details[0].expenseType")]
    [InlineData(true, "groups[0].details[0].expenseType")]
    public void ExpenseTypeUsesTheCategoryOfEachGroup(bool incomeFirst, string incomeField)
    {
        var categories = new Dictionary<Guid, IncomeExpenseKind>
        {
            [Category] = IncomeExpenseKind.Expense,
            [OtherCategory] = IncomeExpenseKind.Income
        };
        var masters = new ReceiptMasterData(categories, [new("Standard", new(2026, 1, 1), null, 10m)]);
        var expense = Group(Detail(100));
        var income = GroupB(Detail(-200) with { ExpenseType = ExpenseType.Excluded });
        var valid = incomeFirst ? Input(income, expense) : Input(expense, income);
        Assert.Equal(-110, CalculateWithMasters(valid, masters).TotalAmount);

        var invalidIncome = GroupB(Detail(-200));
        var invalid = incomeFirst ? Input(invalidIncome, expense) : Input(expense, invalidIncome);
        var error = Assert.Throws<ReceiptValidationException>(() => CalculateWithMasters(invalid, masters));
        Assert.Equal(incomeField, error.Field);
        Assert.Equal("収入科目の費用区分は対象外を指定してください。", error.Message);
    }
}
