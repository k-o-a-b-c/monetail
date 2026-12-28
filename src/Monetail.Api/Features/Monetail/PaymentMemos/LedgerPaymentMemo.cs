namespace Monetail.Api.Features.Monetail.PaymentMemos;

/// <summary>支払方法ごとの最新の確認日・メモ。両方が未設定なら行は存在しない。</summary>
public sealed class LedgerPaymentMemo
{
    public Guid LedgerId { get; set; }
    public Guid PaymentMethodId { get; set; }
    public DateOnly? CheckDate { get; set; }
    public string? Memo { get; set; }
    public Guid Revision { get; set; }
    public string CreatedByAuthUserId { get; set; } = null!;
    public DateTime CreatedAtUtc { get; set; }
    public string UpdatedByAuthUserId { get; set; } = null!;
    public DateTime UpdatedAtUtc { get; set; }
}
