using ReceiptValidation = Monetail.Api.Features.Monetail.Receipts.ReceiptValidation;
using Monetail.Domain.Receipts;
using Monetail.Domain.Masters;
using System.Text.Json;
using Monetail.Api.Features.Monetail.Ledgers;
using Monetail.Api.Features.Monetail.Receipts;
using Xunit;
using Shared = Monetail.Domain.Receipts;
using static Monetail.Api.Tests.ReceiptCalculationTestData;

namespace Monetail.Api.Tests;

public sealed class SharedReceiptCalculationTests
{
    [Fact]
    public void ApiReferencesDependencyFreeCalculationAssembly()
    {
        var assembly = typeof(Shared.ReceiptCalculator).Assembly;
        Assert.Equal("Monetail.Domain", assembly.GetName().Name);
        Assert.Contains(typeof(Program).Assembly.GetReferencedAssemblies(), a => a.Name == assembly.GetName().Name);
        var runtimeDirectory = System.Runtime.InteropServices.RuntimeEnvironment.GetRuntimeDirectory();
        Assert.All(assembly.GetReferencedAssemblies(), reference =>
            Assert.True(File.Exists(Path.Combine(runtimeDirectory, reference.Name + ".dll")),
                $"{assembly.GetName().Name} references a non-BCL assembly: {reference.Name}"));
    }

    [Theory]
    [InlineData("header", "transactionAt", "有効なローカル日時を秒まで指定してください。")]
    [InlineData("category", "groups[0].categoryId", "科目を確認してください。")]
    [InlineData("quantity", "groups[0].details[0].quantity", "数量は1以上を指定してください。")]
    [InlineData("tax", "groups[0].details[0].taxRate", "取引日に適用される税率を選択してください。")]
    [InlineData("income", "groups[0].details[0].expenseType", "収入科目の費用区分は対象外を指定してください。")]
    [InlineData("expense", "groups[0].details[0].expenseType", "費用区分を指定してください。")]
    public void MasterAndBasicChecksKeepOriginalErrorPriorityAndMessages(string kind, string field, string message)
    {
        var line = Detail(100) with { OccurrenceType = (OccurrenceType)(-1) };
        if (kind is "quantity" or "tax") line = line with { TaxRate = 9m, ExpenseType = (ExpenseType)(-1) };
        if (kind == "quantity") line = line with { Quantity = 0 };
        if (kind == "expense") line = line with { ExpenseType = (ExpenseType)(-1) };
        var input = Input(Group(line));
        var categories = new Dictionary<Guid, IncomeExpenseKind> { [Category] = kind == "income" ? IncomeExpenseKind.Income : IncomeExpenseKind.Expense };
        if (kind is "header" or "category") { categories.Clear(); input = input with { Groups = [new(Category, [])] }; }
        if (kind == "header") input = input with { TransactionAt = ReadTransactionAt("invalid") };
        var before = JsonSerializer.Serialize(input);
        var exception = Assert.Throws<ReceiptValidationException>(() => ReceiptValidation.ValidateForSave(input,
            new(categories, [new("Standard", new(2026, 1, 1), null, 10m)])));
        Assert.Equal(field, exception.Field); Assert.Equal(message, exception.Message);
        Assert.Equal(before, JsonSerializer.Serialize(input));
    }

    [Fact]
    public void SaveValidationReturnsNormalizedInputUsedToCalculateAmounts()
    {
        var at = new DateTime(2026, 11, 10, 12, 34, 56, DateTimeKind.Utc);
        var input = Input(Group(Detail(200) with { Quantity = 3, DiscountAmount = 100 })) with { TransactionAt = at };
        var masters = new ReceiptMasterData(new Dictionary<Guid, IncomeExpenseKind> { [Category] = IncomeExpenseKind.Expense },
            [new("Standard", new(2026, 1, 1), null, 10m)]);

        var amounts = ReceiptValidation.ValidateForSave(input, masters, out var parsed);

        Assert.Equal(550, amounts.TotalAmount);
        Assert.Equal(at.Ticks, parsed.TransactionAt.Ticks);
        Assert.Equal(DateTimeKind.Unspecified, parsed.TransactionAt.Kind);
        var detail = Assert.Single(Assert.Single(parsed.Groups).Details);
        Assert.Equal(3, detail.Quantity);
        Assert.Equal(100, detail.DiscountAmount);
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
        Assert.Equal(-110, ReceiptValidation.ValidateForSave(valid, masters).TotalAmount);

        var invalidIncome = GroupB(Detail(-200));
        var invalid = incomeFirst ? Input(invalidIncome, expense) : Input(expense, invalidIncome);
        var error = Assert.Throws<ReceiptValidationException>(() => ReceiptValidation.ValidateForSave(invalid, masters));
        Assert.Equal(incomeField, error.Field);
        Assert.Equal("収入科目の費用区分は対象外を指定してください。", error.Message);
    }
}
