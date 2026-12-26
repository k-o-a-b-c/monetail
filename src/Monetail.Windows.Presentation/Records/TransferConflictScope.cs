using Monetail.Windows.Client.Transfers;

namespace Monetail.Windows.Presentation.Records;

/// <summary>Window内の同じ本人・接続先・所属ごとに、振替の否定済み版だけを保持する。</summary>
public sealed class TransferConflictScope
{
    private (Guid AccountId, string Origin)? owner;
    private readonly Dictionary<Guid, TransferRevisionConflicts> ledgers = [];

    public void Bind(Guid accountId, string origin)
    {
        if (owner == (accountId, origin))
            return;
        Clear();
        owner = (accountId, origin);
    }

    public TransferRevisionConflicts ForLedger(Guid accountId, string origin, Guid ledgerId)
    {
        Bind(accountId, origin);
        if (!ledgers.TryGetValue(ledgerId, out var conflicts))
            ledgers.Add(ledgerId, conflicts = new());
        return conflicts;
    }

    public void AcceptMembership(IEnumerable<Guid> ledgerIds)
    {
        var current = ledgerIds.ToHashSet();
        foreach (var missing in ledgers.Keys.Where(id => !current.Contains(id)).ToArray())
            RemoveLedger(missing);
    }

    public void RemoveLedger(Guid ledgerId) => ledgers.Remove(ledgerId);

    public void ChangeOrigin(string? origin)
    {
        if (owner is { } current && current.Origin != origin)
            Clear();
    }

    public void Clear()
    {
        owner = null;
        ledgers.Clear();
    }
}
