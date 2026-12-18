namespace Monetail.Domain.Masters;

public enum MasterOrderDecision { Invalid, Unchanged, Changed }

/// <summary>全対象IDを一度ずつ指定した並び替えだけを認める。対象は期間外の行も含めて呼び出し元が取得する。</summary>
public static class MasterOrder
{
    public static MasterOrderDecision Evaluate(IReadOnlyList<Guid> current, IReadOnlyList<Guid> requested)
    {
        if (current.Count != requested.Count)
            return MasterOrderDecision.Invalid;

        var remaining = current.ToHashSet();
        foreach (var id in requested)
        {
            if (!remaining.Remove(id))
                return MasterOrderDecision.Invalid;
        }

        return current.SequenceEqual(requested) ? MasterOrderDecision.Unchanged : MasterOrderDecision.Changed;
    }
}
