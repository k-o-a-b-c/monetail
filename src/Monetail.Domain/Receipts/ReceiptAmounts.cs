namespace Monetail.Domain.Receipts;

public sealed record ReceiptAmounts(int TotalAmount, int IncomeAmount, int ExpenseAmount,
    IReadOnlyList<ReceiptGroupAmounts> Groups, IReadOnlyList<ReceiptTaxSubtotal> TaxSubtotals);
public sealed record ReceiptGroupAmounts(Guid CategoryId, int TotalAmount, IReadOnlyList<ReceiptDetailAmounts> Details);
public sealed record ReceiptDetailAmounts(decimal NetAmount, int TotalAmount);
// 税率別小計はDecimalのまま保持し、最終合計と各参考額のInt32検証とは区別する。
public sealed record ReceiptTaxSubtotal(decimal? TaxRate, decimal NetAmount, decimal TotalAmount);
