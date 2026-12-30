namespace Monetail.Domain.Receipts;

/// <summary>入力値を検証した結果。権限・更新版・DB上のマスタとの整合はまだ確認していない。</summary>
public sealed class ParsedReceipt
{
    public DateTime TransactionAt { get; }
    public TaxInclusionMode TaxInclusionMode { get; }
    public TaxRoundingMode TaxRoundingMode { get; }
    public IReadOnlyList<ParsedGroup> Groups { get; }

    internal ParsedReceipt(DateTime transactionAt, TaxInclusionMode taxInclusionMode,
        TaxRoundingMode taxRoundingMode, IReadOnlyList<ParsedGroup> groups)
    {
        TransactionAt = transactionAt;
        TaxInclusionMode = taxInclusionMode;
        TaxRoundingMode = taxRoundingMode;
        Groups = groups;
    }
}

public sealed class ParsedGroup
{
    public Guid CategoryId { get; }
    public IReadOnlyList<ParsedDetail> Details { get; }

    internal ParsedGroup(Guid categoryId, IReadOnlyList<ParsedDetail> details)
    {
        CategoryId = categoryId;
        Details = details;
    }
}

public sealed class ParsedDetail
{
    public int UnitPrice { get; }
    public int Quantity { get; }
    public int DiscountAmount { get; }
    public decimal DiscountRate { get; }
    public decimal? TaxRate { get; }
    public ExpenseType ExpenseType { get; }
    public OccurrenceType OccurrenceType { get; }

    internal ParsedDetail(int unitPrice, int quantity, int discountAmount, decimal discountRate,
        decimal? taxRate, ExpenseType expenseType, OccurrenceType occurrenceType)
    {
        UnitPrice = unitPrice;
        Quantity = quantity;
        DiscountAmount = discountAmount;
        DiscountRate = discountRate;
        TaxRate = taxRate;
        ExpenseType = expenseType;
        OccurrenceType = occurrenceType;
    }
}
