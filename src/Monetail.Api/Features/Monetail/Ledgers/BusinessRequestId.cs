namespace Monetail.Api.Features.Monetail.Ledgers;

/// <summary>要求IDの候補を読み、入力や認可の所定の段階で不備を通知する。</summary>
internal readonly record struct BusinessRequestId(Guid Value)
{
    internal const string HeaderName = "Idempotency-Key";

    internal static BusinessRequestId Read(IHeaderDictionary headers)
    {
        var values = headers[HeaderName];
        if (values.Count == 1)
        {
            var value = values[0].AsSpan().Trim(' ');
            if (value.Length >= 2 && value[0] == '"' && value[^1] == '"')
            {
                var uuid = value[1..^1];
                // Structured Field Stringの引用符・逆斜線は、UUIDそのものには現れない。
                if (!uuid.ContainsAnyExceptInRange(' ', '~') && !uuid.ContainsAny('"', '\\') &&
                    Guid.TryParse(uuid, out var id))
                    return new(id);
            }
        }
        return default;
    }

    internal Guid Require() => Value != Guid.Empty ? Value
        : throw new BusinessInputError(HeaderName, "有効な要求IDを引用符付きで1つ指定してください。");
}

internal sealed class BusinessInputError(string field, string message) : Exception(message)
{
    internal string Field { get; } = field;
}
