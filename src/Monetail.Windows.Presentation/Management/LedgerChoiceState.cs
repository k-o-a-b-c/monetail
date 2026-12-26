using Monetail.Domain.Ledgers;
using Monetail.Windows.Client.Transport;

namespace Monetail.Windows.Presentation.Management;

/// <summary>同じ本人・接続先で共有する所属一覧。画面の再表示とサーバーからの取得成功を区別する。</summary>
public sealed class LedgerChoiceState
{
    private enum ListStatus { Unverified, Verified, Failed }

    private ListStatus status;
    private readonly HashSet<Guid> unverifiedTargets = [];

    // 画面から離れても、同じ本人・接続先で否定済みの版を新しい編集に使わない。
    private readonly HashSet<(Guid LedgerId, Guid Revision)> rejectedRows = [];
    private readonly HashSet<Guid> rejectedOrders = [];

    internal void RejectRow(LedgerInfo target) => rejectedRows.Add((target.LedgerId, target.Revision));
    internal bool IsRejected(LedgerInfo target) => rejectedRows.Contains((target.LedgerId, target.Revision));
    internal void RejectOrder(Guid revision) => rejectedOrders.Add(revision);
    internal bool IsOrderRejected(Guid revision) => rejectedOrders.Contains(revision);

    public LedgerList? List { get; private set; }
    public bool CanStartOrder => status == ListStatus.Verified;
    public bool NeedsListRetry => status == ListStatus.Failed;
    public bool ShowRetry => NeedsListRetry || unverifiedTargets.Count != 0;

    public bool CanRename(LedgerInfo row) => CanStartOrder && row.Role == LedgerRole.Admin &&
        !unverifiedTargets.Contains(row.LedgerId) && List!.Ledgers.Contains(row);

    // 失敗前の行・順序版は閲覧に残す。残っていることを最新の確認済み状態の代用にしない。
    public void BeginRefresh() => status = ListStatus.Unverified;
    public void FailRefresh() => status = ListStatus.Failed;

    public void AcceptList(LedgerList list)
    {
        List = list;
        status = ListStatus.Verified;
        unverifiedTargets.Clear();
    }

    public void MarkPermissionUnknown(Guid id)
    {
        if (List?.Ledgers.Any(row => row.LedgerId == id) == true)
            unverifiedTargets.Add(id);
    }

    public void AcceptPermission(LedgerInfo verified)
    {
        if (List is not { } list || !list.Ledgers.Any(row => row.LedgerId == verified.LedgerId))
            return;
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

    public void ClearList()
    {
        List = null;
        status = ListStatus.Unverified;
        unverifiedTargets.Clear();
    }

    public void Clear()
    {
        ClearList();
        rejectedRows.Clear();
        rejectedOrders.Clear();
    }
}
