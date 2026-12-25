namespace Monetail.Windows.Client.Ledgers;

/// <summary>応答喪失後も同じ要求IDを保持する。トークンや招待URLは保存しない。</summary>
public sealed record LedgerInvitationDraft
{
    public Guid RequestId { get; } = Guid.NewGuid();
    public Guid? ReplaceInvitationId { get; }

    public LedgerInvitationDraft(Guid? replaceInvitationId = null)
    {
        if (replaceInvitationId == Guid.Empty)
            throw new ArgumentException("再発行する招待IDが必要です。", nameof(replaceInvitationId));
        ReplaceInvitationId = replaceInvitationId;
    }
}
