namespace Monetail.Domain.Analytics;

/// <summary>科目別集計の明細対象人物を識別子の集合で比較する。支払者の絞り込みとは独立。</summary>
public static class DetailPersonFilter
{
    public static bool Matches(IReadOnlySet<Guid> selectedPeople, IReadOnlySet<Guid> detailPeople, bool exactMatch) =>
        exactMatch
            ? selectedPeople.SetEquals(detailPeople)
            : selectedPeople.Count == 0 || selectedPeople.Overlaps(detailPeople);

    public static bool AllowsOnePersonShare(IReadOnlySet<Guid> selectedPeople, bool exactMatch) =>
        !exactMatch && selectedPeople.Count == 1;
}
