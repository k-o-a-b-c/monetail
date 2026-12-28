namespace Monetail.Api.Features.Monetail.Balances;

/// <summary>一つの支払方法・登録日の実残高と評価額。推算値は保存しない。</summary>
public sealed class LedgerBalance
{
    public Guid LedgerId { get; set; }
    public Guid Id { get; set; }
    public DateOnly Date { get; set; }
    public Guid PaymentMethodId { get; set; }
    public long? Balance { get; set; }
    public long? ValuationAmount { get; set; }
    public string? Memo { get; set; }
    public Guid Revision { get; set; }
    public string CreatedByAuthUserId { get; set; } = null!;
    public DateTime CreatedAtUtc { get; set; }
    public string UpdatedByAuthUserId { get; set; } = null!;
    public DateTime UpdatedAtUtc { get; set; }
}
