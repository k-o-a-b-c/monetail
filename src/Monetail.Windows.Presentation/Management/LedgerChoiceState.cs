using Monetail.Domain.Ledgers;
using Monetail.Windows.Client.Transport;

namespace Monetail.Windows.Presentation.Management;

/// <summary>同じ本人・接続先で共有する所属一覧。画面の再表示とサーバーからの取得成功を区別する。</summary>
public sealed class LedgerChoiceState
{
    private enum ListStatus { Unverified, Verified, OrderStale, Failed }

    private ListStatus status;
    private readonly HashSet<Guid> unverifiedTargets = [];

    public LedgerList? List { get; private set; }
    public bool CanStartOrder => status == ListStatus.Verified;
    public bool NeedsListRetry => status == ListStatus.Failed;
    public bool ShowRetry => NeedsListRetry || unverifiedTargets.Count != 0;

    public bool CanRename(LedgerInfo row) => (status is ListStatus.Verified or ListStatus.OrderStale) && row.Role == LedgerRole.Admin &&
        !unverifiedTargets.Contains(row.LedgerId) && List!.Ledgers.Contains(row);

    // 失敗前の行・順序版は閲覧に残す。残っていることを最新の確認済み状態の代用にしない。
    public void BeginRefresh() => status = ListStatus.Unverified;
    public void FailRefresh() => status = ListStatus.Failed;

    // 順序の競合では行の編集まで止めない。一覧の取得失敗中ならその停止を優先する。
    public void InvalidateOrder()
    {
        if (status == ListStatus.Verified)
            status = ListStatus.OrderStale;
    }

    public void AcceptList(LedgerList list)
    {
        List = list;
        status = ListStatus.Verified;
        unverifiedTargets.Clear();
    }

    public void MarkTargetUnverified(Guid id)
    {
        if (List?.Ledgers.Any(row => row.LedgerId == id) == true)
            unverifiedTargets.Add(id);
    }

    public void AcceptPermission(LedgerInfo verified, bool verifiedRow = true)
    {
        if (List is not { } list || !list.Ledgers.Any(row => row.LedgerId == verified.LedgerId))
            return;
        if (verifiedRow)
            unverifiedTargets.Remove(verified.LedgerId);
        List = list with { Ledgers = list.Ledgers.Select(row => row.LedgerId == verified.LedgerId ? verified : row).ToArray() };
    }

    public void RemoveTarget(Guid id)
    {
        BeginRefresh();
        unverifiedTargets.Remove(id);
        if (List is { } list)
            List = list with { Ledgers = list.Ledgers.Where(row => row.LedgerId != id).ToArray() };
    }

    public void Clear()
    {
        List = null;
        status = ListStatus.Unverified;
        unverifiedTargets.Clear();
    }
}
