namespace Monetail.Domain.Text;

/// <summary>保存前の正規化にだけ使う。保存済みの値や検索語は変換しない。</summary>
public static class SavedText
{
    public const int MaxLength = 100;

    public static string Normalize(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        // ReplaceLineEndingsの対象外である垂直タブもDEC-383の改行に含む。
        return value.ReplaceLineEndings("").Replace("\v", "").Trim();
    }

    public static bool TryNormalize(string? value, bool required, out string? normalized)
    {
        normalized = null;
        if (value is null)
            return !required;

        var text = Normalize(value);
        if (text.Length == 0)
            return !required;
        if (text.Length > MaxLength)
            return false;

        normalized = text;
        return true;
    }
}
