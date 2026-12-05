namespace Monetail.Api.Features.Monetail.Receipts;

public enum TaxInclusionMode { Inclusive, Exclusive }
public enum TaxRoundingMode { Floor, HalfUp }
public enum RecurrenceUnit { Week, Month, Year }
public enum ExpenseType { Fixed, Variable, Excluded }
public enum OccurrenceType { Regular, Irregular, Temporary }

/// <summary>子のグループ・明細・対象人物を含む一括保存単位。取引日時はローカル日時。</summary>
public sealed class LedgerReceipt
{
    public Guid LedgerId { get; set; }
    public Guid Id { get; set; }
    public DateTime TransactionAt { get; set; }
    public string ShopName { get; set; } = null!;
    public string? ShopLocation { get; set; }
    public Guid PaymentMethodId { get; set; }
    public TaxInclusionMode TaxInclusionMode { get; set; }
    public TaxRoundingMode TaxRoundingMode { get; set; }
    public int? RecurrenceInterval { get; set; }
    public RecurrenceUnit? RecurrenceUnit { get; set; }
    public int TotalAmount { get; set; }
    public string? Memo { get; set; }
    public Guid Revision { get; set; }
    public string CreatedByAuthUserId { get; set; } = null!;
    public DateTime CreatedAtUtc { get; set; }
    public string UpdatedByAuthUserId { get; set; } = null!;
    public DateTime UpdatedAtUtc { get; set; }
}

/// <summary>一つのレシート内の一つの科目。税率・独自の表示順・更新版は持たない。</summary>
public sealed class LedgerReceiptGroup
{
    public Guid LedgerId { get; set; }
    public Guid Id { get; set; }
    public Guid ReceiptId { get; set; }
    public Guid CategoryId { get; set; }
    public string? Memo { get; set; }
}

/// <summary>実税率と費用・発生区分を保持する明細。DecimalはTEXTで保存する。</summary>
public sealed class LedgerReceiptDetail
{
    public Guid LedgerId { get; set; }
    public Guid Id { get; set; }
    public Guid GroupId { get; set; }
    public int DisplayOrder { get; set; }
    public string Name { get; set; } = null!;
    public int UnitPrice { get; set; }
    public int Quantity { get; set; }
    public int UnitDiscountAmount { get; set; }
    public decimal DiscountRate { get; set; }
    public decimal? TaxRate { get; set; }
    public ExpenseType ExpenseType { get; set; }
    public OccurrenceType OccurrenceType { get; set; }
    public string? Memo { get; set; }
}

/// <summary>明細の対象人物。認証アカウントとは別の人物マスタを参照する。</summary>
public sealed class LedgerReceiptDetailPerson
{
    public Guid LedgerId { get; set; }
    public Guid DetailId { get; set; }
    public Guid PersonId { get; set; }
}
