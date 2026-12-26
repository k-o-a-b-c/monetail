using Monetail.Domain.Ledgers;
using Monetail.Windows.Client.Transport;

namespace Monetail.Windows.Presentation.Management;
/// <summary>APIの順序と対象IDを保ち、識別用の内部IDを画面に出さない。</summary>
public sealed class ParticipantRow(MemberInfo member, bool isMe, string person)
{
    public MemberInfo Member { get; } = member;
    internal bool NeedsReload { get; set; }
    public string Name { get; } = isMe ? $"{member.DisplayName}（本人）" : member.DisplayName;
    public string Role { get; } = RoleName(member.Role);
    public string Person { get; } = person;
    public bool CanExclude { get; } = !isMe;

    public static string RoleName(LedgerRole role) => role switch
    {
        LedgerRole.Admin => "管理者",
        LedgerRole.Editor => "編集者",
        _ => "閲覧者"
    };
}

public sealed class LedgerInvitationRow(LedgerInvitationInfo invitation)
{
    public LedgerInvitationInfo Invitation { get; } = invitation;
    public string Expires { get; } = invitation.ExpiresAtUtc.ToLocalTime().ToString("yyyy/MM/dd HH:mm");
}
