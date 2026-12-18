using System.Text.Json;
using Monetail.Api.Features.Monetail.Ledgers;
using Monetail.Api.Features.Monetail.Receipts;
using Xunit;
using Shared = Monetail.Calculations.Receipts;
using static Monetail.Api.Tests.ReceiptCalculationTestData;

namespace Monetail.Api.Tests;

public sealed class SharedReceiptCalculationTests
{
    [Fact]
    public void ApiReferencesDependencyFreeCalculationAssembly()
    {
        var assembly = typeof(Shared.ReceiptCalculator).Assembly;
        Assert.Equal("Monetail.Calculations", assembly.GetName().Name);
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
        var line = Detail(100) with { OccurrenceType = "invalid" };
        if (kind is "quantity" or "tax") line = line with { TaxRate = 9m, ExpenseType = "invalid" };
        if (kind == "quantity") line = line with { Quantity = 0 };
        if (kind == "expense") line = line with { ExpenseType = "invalid" };
        var input = Input(Group(line));
        var categories = new Dictionary<Guid, IncomeExpenseKind> { [Category] = kind == "income" ? IncomeExpenseKind.Income : IncomeExpenseKind.Expense };
        if (kind is "header" or "category") { categories.Clear(); input = input with { Groups = [new(Category, [])] }; }
        if (kind == "header") input = input with { TransactionAt = ReadTransactionAt("invalid") };
        var before = JsonSerializer.Serialize(input);
        var exception = Assert.Throws<ReceiptValidationException>(() => ReceiptValidation.ValidateForSave(input,
            new(categories, [new(new(2026, 1, 1), null, 10m)])));
        Assert.Equal(field, exception.Field); Assert.Equal(message, exception.Message);
        Assert.Equal(before, JsonSerializer.Serialize(input));
    }
}
