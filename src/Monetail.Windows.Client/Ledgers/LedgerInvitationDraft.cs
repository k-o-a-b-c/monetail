namespace Monetail.Windows.Client.Ledgers;

/// <summary>応答喪失後も同じ要求IDを保持する。トークンや招待URLは保存しない。</summary>
public sealed record LedgerInvitationDraft
{
    public Guid RequestId { get; } = Guid.NewGuid();
}
