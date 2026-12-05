namespace Monetail.Api.Features.Monetail.Transfers;

/// <summary>同一家計簿の二つの支払方法間の資金移動。採番・版照合・監査値の設定は保存APIの責務。</summary>
public sealed class LedgerTransfer
{
    public Guid LedgerId { get; set; }
    public Guid Id { get; set; }
    public DateTime TransactionAt { get; set; }
    public string Name { get; set; } = null!;
    public Guid FromPaymentMethodId { get; set; }
    public Guid ToPaymentMethodId { get; set; }
    public int Amount { get; set; }
    public string? Memo { get; set; }
    public Guid Revision { get; set; }
    public string CreatedByAuthUserId { get; set; } = null!;
    public DateTime CreatedAtUtc { get; set; }
    public string UpdatedByAuthUserId { get; set; } = null!;
    public DateTime UpdatedAtUtc { get; set; }
}
