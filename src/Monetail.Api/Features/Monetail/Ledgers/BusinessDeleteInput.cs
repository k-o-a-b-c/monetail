namespace Monetail.Api.Features.Monetail.Ledgers;

/// <summary>版はHTTP境界で読み取り、不備の通知は参加・操作権限や本人除外禁止の確認後に行う。</summary>
internal readonly record struct BusinessDeleteInput(Guid Revision, string? InvalidField)
{
    internal static BusinessDeleteInput Read(IQueryCollection query)
    {
        foreach (var name in query.Keys)
            if (!string.Equals(name, "revision", StringComparison.OrdinalIgnoreCase))
                return new(default, name);

        var values = query["revision"];
        return values.Count == 1 && Guid.TryParse(values[0], out var revision) && revision != Guid.Empty
            ? new(revision, null)
            : new(default, "revision");
    }

    internal Guid RequireRevision() => InvalidField is null ? Revision
        : throw new BusinessInputError(InvalidField, InvalidField == "revision"
            ? "更新版を有効なUUIDで1つ指定してください。" : "未定義のクエリ項目です。");

}
