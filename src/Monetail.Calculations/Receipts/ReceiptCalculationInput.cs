using System.Globalization;

namespace Monetail.Calculations.Receipts;

// HTTP/EFモデルではない。保存APIの入力変換後に使用し、未保存値・保存済みモデルを変更しない。
public sealed record ReceiptCalculationInput(string TransactionAt, string ShopName, string? ShopLocation,
    int TaxInclusionMode, string TaxRoundingMode, long? RecurrenceInterval, string? RecurrenceUnit,
    IReadOnlyList<ReceiptCalculationGroup> Groups)
{
    private string transactionAt = TransactionAt;

    public string TransactionAt
    {
        get => TypedTransactionAt?.ToString("yyyy-MM-dd'T'HH:mm:ss.FFFFFFF", CultureInfo.InvariantCulture) ?? transactionAt;
        init
        {
            transactionAt = value;
            TypedTransactionAt = null;
        }
    }

    internal DateTime? TypedTransactionAt { get; private set; }

    internal ReceiptCalculationInput(DateTime transactionAt, string shopName, string? shopLocation,
        int taxInclusionMode, string taxRoundingMode, long? recurrenceInterval, string? recurrenceUnit,
        IReadOnlyList<ReceiptCalculationGroup> groups)
        : this(null!, shopName, shopLocation, taxInclusionMode, taxRoundingMode, recurrenceInterval, recurrenceUnit, groups) =>
        TypedTransactionAt = transactionAt;
}
public sealed record ReceiptCalculationGroup(Guid CategoryId, IReadOnlyList<ReceiptCalculationDetail> Details);
public sealed record ReceiptCalculationDetail(string Name, long UnitPrice, long Quantity, long UnitDiscountAmount,
    string DiscountRate, string? TaxRate, string ExpenseType, string OccurrenceType, long DisplayOrder = 0)
{
    private string discountRate = DiscountRate;
    private string? taxRate = TaxRate;

    public string DiscountRate
    {
        get => TypedDiscountRate?.ToString(CultureInfo.InvariantCulture) ?? discountRate;
        init
        {
            discountRate = value;
            TypedDiscountRate = null;
        }
    }

    public string? TaxRate
    {
        get => TypedTaxRate?.ToString(CultureInfo.InvariantCulture) ?? taxRate;
        init
        {
            taxRate = value;
            TypedTaxRate = null;
        }
    }

    internal decimal? TypedDiscountRate { get; private set; }
    internal decimal? TypedTaxRate { get; private set; }

    internal ReceiptCalculationDetail(string name, long unitPrice, long quantity, long unitDiscountAmount,
        decimal discountRate, decimal? taxRate, string expenseType, string occurrenceType, long displayOrder)
        : this(name, unitPrice, quantity, unitDiscountAmount, null!, null, expenseType, occurrenceType, displayOrder)
    {
        TypedDiscountRate = discountRate;
        TypedTaxRate = taxRate;
    }
}

public sealed record ReceiptAmounts(int TotalAmount, int IncomeAmount, int ExpenseAmount,
    IReadOnlyList<ReceiptGroupAmounts> Groups, IReadOnlyList<ReceiptTaxSubtotal> TaxSubtotals);
public sealed record ReceiptGroupAmounts(Guid CategoryId, int TotalAmount, IReadOnlyList<ReceiptDetailAmounts> Details);
public sealed record ReceiptDetailAmounts(decimal NetAmount, int TotalAmount);
// 税率別小計はDecimalのまま保持し、最終合計と各参考額のInt32検証とは区別する。
public sealed record ReceiptTaxSubtotal(decimal? TaxRate, decimal NetAmount, decimal TotalAmount);

/// <summary>HTTPに依存しない入力エラー。保存APIで既存invalid_inputと配列fieldへ変換する。</summary>
public sealed class ReceiptValidationException(string field, string message) : Exception(message)
{
    public string Field { get; } = field;
}

public sealed record ParsedReceipt(DateTime TransactionAt, int TaxInclusionMode, string TaxRoundingMode,
    IReadOnlyList<ParsedGroup> Groups);
public sealed record ParsedGroup(Guid CategoryId, IReadOnlyList<ParsedDetail> Details);
public sealed record ParsedDetail(int UnitPrice, int Quantity, int UnitDiscountAmount, decimal DiscountRate,
    decimal? TaxRate, string ExpenseType);
