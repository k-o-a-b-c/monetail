namespace Monetail.Authentication;

/// <summary>初回アカウント発行の要求と結果を保存し、再送による二重作成を防ぐ。</summary>
internal sealed class AccountCreationRequest
{
    public Guid RequestId { get; set; }
    public byte[] RequestHash { get; set; } = null!;
    public string CreatedByAuthUserId { get; set; } = null!;
    public string AuthUserId { get; set; } = null!;
    public DateTime CreatedAtUtc { get; set; }
}
