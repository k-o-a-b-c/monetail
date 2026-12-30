namespace Monetail.Domain.Receipts;

// HTTP/EFモデルではない。保存APIの入力変換後に使用し、未保存値・保存済みモデルを変更しない。
public sealed record ReceiptCalculationInput(DateTime? TransactionAt, string ShopName, string? ShopLocation,
    TaxInclusionMode TaxInclusionMode, TaxRoundingMode TaxRoundingMode, long? RecurrenceInterval, RecurrenceUnit? RecurrenceUnit,
    IReadOnlyList<ReceiptCalculationGroup> Groups);
public sealed record ReceiptCalculationGroup(Guid CategoryId, IReadOnlyList<ReceiptCalculationDetail> Details);
public sealed record ReceiptCalculationDetail(string Name, long UnitPrice, long Quantity, long DiscountAmount,
    decimal DiscountRate, decimal? TaxRate, ExpenseType ExpenseType, OccurrenceType OccurrenceType, long DisplayOrder = 0);
