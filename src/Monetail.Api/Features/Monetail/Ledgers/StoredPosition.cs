namespace Monetail.Api.Features.Monetail.Ledgers;

/// <summary>確定した並び替えで、同じ書込トランザクション内の保存順位だけを変更する。</summary>
internal readonly record struct StoredPosition(Guid Id, int Position)
{
    internal static async Task UpdateChangedAsync(StoredPosition[] current, IReadOnlyList<Guid> requested,
        Func<Guid, int, Task<int>> update)
    {
        var previous = current.ToDictionary(row => row.Id, row => row.Position);
        for (var position = 0; position < requested.Count; position++)
        {
            var id = requested[position];
            if (previous[id] == position)
                continue;
            if (await update(id, position) != 1)
                throw new InvalidOperationException("表示順を保存できませんでした。");
        }
    }
}
