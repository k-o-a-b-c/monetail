using Monetail.Domain.Ledgers;
using Monetail.Windows.Client.Transport;

namespace Monetail.Windows.Presentation.Management;

/// <summary>一度の削除確認の対象・元版と、利用者に許可する次の操作。</summary>
public sealed class LedgerDeleteViewModel(LedgerInfo target)
{
    public enum Read { Reload, CheckPermission }
    public const string UnknownNotice = "削除結果を確認できませんでした。";
    public LedgerInfo Target { get; private set; } = target;
    public Read? Retry { get; private set; }
    public string? Notice { get; private set; }
    public bool CanDelete { get; private set; } = true;
    public bool CheckingUnknownDelete { get; internal set; }

    internal void NotVerified() => SetNotice("この家計簿を削除する権限を確認できません。", Read.CheckPermission);
    internal void Conflict() => SetNotice("ほかの操作で家計簿が更新されています。再読込すると最新の内容で削除を確認します。", Read.Reload);
    internal void HasRecords() => SetNotice("レシート・振替・残高・支払メモが残っている家計簿は削除できません。");
    public void ShowError(string message) => SetNotice(message);
    internal void ReadFailed() => SetNotice(Retry == Read.Reload
        ? "再読込できませんでした。削除確認の対象と元の版を保持しています。"
        : ManagementContext.PermissionCheckFailure, Retry ?? Read.CheckPermission);

    internal void AcceptPermission(LedgerInfo verified)
    {
        if (verified.Role != LedgerRole.Admin)
        {
            SetNotice("この家計簿を削除する権限がありません。");
            CanDelete = false;
        }
        else if (Retry == Read.Reload)
        {
            Target = verified;
            SetNotice(null);
        }
        else
            SetNotice("削除は拒否されました。現在の管理権限を確認しました。");
    }

    private void SetNotice(string? message, Read? retry = null)
    {
        Notice = message;
        Retry = retry;
        CanDelete = retry is null;
    }
}
