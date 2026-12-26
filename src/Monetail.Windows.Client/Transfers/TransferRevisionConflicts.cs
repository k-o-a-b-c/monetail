using Monetail.Windows.Client.Transport;

namespace Monetail.Windows.Client.Transfers;

/// <summary>同じ所属で過去に否定された振替IDと更新版。編集画面を閉じても保持する。</summary>
public sealed class TransferRevisionConflicts
{
    private readonly HashSet<(Guid Id, Guid Revision)> rejected = [];

    public bool IsRejected(TransferInfo saved) => rejected.Contains((saved.TransferId, saved.Revision));

    internal void Reject(Guid id, Guid revision) => rejected.Add((id, revision));
}
