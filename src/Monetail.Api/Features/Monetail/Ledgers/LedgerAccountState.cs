namespace Monetail.Api.Features.Monetail.Ledgers;

/// <summary>アカウント別の家計簿一覧の順序版と最終選択を保持する。</summary>
public sealed class LedgerAccountState
{
    public string AuthUserId { get; set; } = null!;
    public Guid? LastOpenedLedgerId { get; set; }
    public Guid OrderRevision { get; set; }
}
