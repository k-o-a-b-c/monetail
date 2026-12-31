using Monetail.Domain.Analytics;
using Monetail.Domain.Masters;
using Monetail.Domain.Receipts;
using Xunit;
using static Monetail.Domain.Masters.IncomeExpenseKind;

namespace Monetail.Domain.Tests;

public sealed class CashFlowReportTests
{
    [Fact]
    public void SalaryDeductionStaysWithSalaryAndGroceriesRemainAnExpense()
    {
        var salary = Guid.NewGuid();
        var food = Guid.NewGuid();
        var input = new ReceiptCalculationInput(new DateTime(2026, 1, 1), "店", null,
            TaxInclusionMode.Inclusive, TaxRoundingMode.Floor, null, null,
            [new(salary, [Line(-30), Line(10)]), new(food, [Line(10) with { DiscountAmount = 5 }])]);
        var calculated = ReceiptCalculator.Calculate(input);
        var amounts = CashFlowReport.ForReceipt(input.TaxInclusionMode, input.TaxRoundingMode,
            calculated.Groups.SelectMany(group => group.Details.Select(detail =>
                (group.CategoryId == salary ? Income : Expense, (decimal?)null, detail.NetAmount))));

        Assert.Equal((20L, 5L), amounts);
        Assert.Equal(((long?)20, (long?)5, (long?)15), Total([amounts]));
        // レシート会計と従来の明細符号別額は新しい収支集計で置き換えない。
        Assert.Equal((-15, -30, 15), (calculated.TotalAmount, calculated.IncomeAmount, calculated.ExpenseAmount));
    }

    [Fact]
    public void RefundAndIncomeReversalReduceTheirOwnColumns()
    {
        var receipt = CashFlowReport.ForReceipt(TaxInclusionMode.Inclusive, TaxRoundingMode.HalfUp,
            [(Expense, 10m, -5m), (Income, 10m, 7m)]);

        Assert.Equal((-7L, -5L), receipt);
        Assert.Equal((long?)-2, Total([receipt]).Net);
    }

    [Fact]
    public void SameKindAndRateAreRoundedTogetherOnlyWithinOneReceipt()
    {
        var input = new ReceiptCalculationInput(new DateTime(2026, 1, 1), "店", null,
            TaxInclusionMode.Exclusive, TaxRoundingMode.Floor, null, null,
            [new(Guid.NewGuid(), [Line(19, 10m)]), new(Guid.NewGuid(), [Line(19, 10m)])]);
        var calculated = ReceiptCalculator.Calculate(input);
        var rows = calculated.Groups.SelectMany(group => group.Details.Select(detail =>
            (Expense, (decimal?)10m, detail.NetAmount)));
        Assert.Equal(40, calculated.Groups.Sum(group => group.TotalAmount));
        Assert.Equal(41L, CashFlowReport.ForReceipt(input.TaxInclusionMode, input.TaxRoundingMode, rows).Expense);

        var separate = CashFlowReport.ForReceipt(input.TaxInclusionMode, input.TaxRoundingMode, [(Expense, 10m, 19m)]);
        Assert.Equal((long?)40, Total([separate, separate]).Expense);
    }

    [Theory]
    [InlineData(TaxInclusionMode.Exclusive, TaxRoundingMode.Floor, 22, 21)]
    [InlineData(TaxInclusionMode.Exclusive, TaxRoundingMode.HalfUp, 21, 22)]
    [InlineData(TaxInclusionMode.Inclusive, TaxRoundingMode.Floor, 19, 21)]
    public void EachKindUsesSignedNetAndItsOwnRateBuckets(TaxInclusionMode inclusion,
        TaxRoundingMode rounding, long expectedIncome, long expectedExpense)
    {
        // 収入: −15×1.10 と −4×1.08。支出: 6×1.10、6×1.08、課税0%と非課税。
        var amounts = CashFlowReport.ForReceipt(inclusion, rounding,
            [(Income, 10m, -15m), (Income, 8m, -4m), (Expense, 10m, 6m), (Expense, 8m, 6m),
             (Expense, 0m, 4m), (Expense, null, 5m)]);
        Assert.Equal((expectedIncome, expectedExpense), amounts);
    }

    [Fact]
    public void IndependentlyRoundedKindsNeedNotReconstructReceiptAmount()
    {
        var inputs = new ReceiptCalculationInput(new DateTime(2026, 1, 1), "店", null,
            TaxInclusionMode.Exclusive, TaxRoundingMode.Floor, null, null,
            [new(Guid.NewGuid(), [Line(-1, 10m)]), new(Guid.NewGuid(), [Line(19, 10m)])]);
        Assert.Equal(19, ReceiptCalculator.Calculate(inputs).TotalAmount);
        var receipt = CashFlowReport.ForReceipt(inputs.TaxInclusionMode, inputs.TaxRoundingMode,
            [(Income, 10m, -1m), (Expense, 10m, 19m)]);
        Assert.Equal(((long?)2, (long?)20, (long?)-18), Total([receipt]));
    }

    [Fact]
    public void EmptyPeriodAndCancellingAmountsAreNumericZero()
    {
        Assert.Equal(((long?)0, (long?)0, (long?)0), Total([]));
        Assert.Equal(Total([]), Total([(20, 5), (-20, -5)]));
    }

    [Fact]
    public void RangeIsCheckedIndependentlyAfterAccumulation()
    {
        (long Income, long Expense)[] receipts = [(long.MaxValue, long.MaxValue), (1, 1)];
        Assert.Equal(((long?)null, (long?)null, (long?)0), Total(receipts));
        Assert.Equal(((long?)long.MaxValue, (long?)-1, (long?)null), Total([(long.MaxValue, -1)]));
        Assert.Equal(((long?)long.MinValue, (long?)1, (long?)null), Total([(long.MinValue, 1)]));
        var withRefund = receipts.Append((-1L, -1L)).ToArray();
        Assert.Equal(((long?)long.MaxValue, (long?)long.MaxValue, (long?)0), Total(withRefund));
        Assert.Equal(Total(withRefund), Total(withRefund.Reverse()));
    }

    private static (long? Income, long? Expense, long? Net) Total(IEnumerable<(long Income, long Expense)> receipts)
    {
        var period = new CashFlowPeriod();
        foreach (var receipt in receipts) period.Add(receipt);
        return period.Amounts;
    }

    private static ReceiptCalculationDetail Line(int amount, decimal? rate = null) =>
        new("明細", amount, 1, 0, 0m, rate, ExpenseType.Excluded, OccurrenceType.Irregular);
}
