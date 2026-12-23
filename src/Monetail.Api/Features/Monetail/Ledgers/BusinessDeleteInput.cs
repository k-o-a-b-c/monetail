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
        : throw new DeleteInputError(InvalidField, InvalidField == "revision"
            ? "更新版を有効なUUIDで1つ指定してください。" : "未定義のクエリ項目です。");

    internal static Guid ReadRequestId(IHeaderDictionary headers)
    {
        const string name = "Idempotency-Key";
        var values = headers[name];
        if (values.Count == 1)
        {
            var value = values[0].AsSpan().Trim(' ');
            if (value.Length >= 2 && value[0] == '"' && value[^1] == '"')
            {
                var uuid = value[1..^1];
                // Structured Field Stringの引用符・逆斜線は、UUIDそのものには現れない。
                if (!uuid.ContainsAnyExceptInRange(' ', '~') && !uuid.ContainsAny('"', '\\') &&
                    Guid.TryParse(uuid, out var id) && id != Guid.Empty)
                    return id;
            }
        }
        throw new DeleteInputError(name, "有効な要求IDを引用符付きで1つ指定してください。");
    }
}

internal sealed class DeleteInputError(string field, string message) : Exception(message)
{
    internal string Field { get; } = field;
}
