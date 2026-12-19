namespace Monetail.Domain.Text;

/// <summary>保存前の正規化にだけ使う。保存済みの値や検索語は変換しない。</summary>
public static class SavedText
{
    public const int MaxLength = 100;

    public static string Normalize(string value) =>
        string.Concat(value.Where(character => character is not ('\r' or '\n' or '\v' or '\f' or '\u0085' or '\u2028' or '\u2029'))).Trim();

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
