using Monetail.Domain.Ledgers;
using System.Windows.Input;
using Monetail.Windows.Client.Transport;

namespace Monetail.Windows.Presentation.Management;
/// <summary>APIの順序と対象IDを保ち、識別用の内部IDを画面に出さない。</summary>
public sealed class ParticipantRow(MemberInfo member, bool isMe)
{
    public MemberInfo Member { get; } = member;
    public string Name { get; } = isMe ? $"{member.DisplayName}（本人）" : member.DisplayName;
    public string Role { get; } = RoleName(member.Role);
    public string Person { get; } = member.PersonName ?? "未設定";
    public bool CanExclude { get; } = !isMe;

    public static string RoleName(LedgerRole role) => role switch
    {
        LedgerRole.Admin => "管理者",
        LedgerRole.Editor => "編集者",
        _ => "閲覧者"
    };
}

public sealed class LedgerInvitationRow(LedgerInvitationInfo invitation, ICommand cancelCommand)
{
    public LedgerInvitationInfo Invitation { get; } = invitation;
    public ICommand CancelCommand { get; } = cancelCommand;
    public string Expires { get; } = invitation.ExpiresAtUtc.ToLocalTime().ToString("yyyy/MM/dd HH:mm");
}
