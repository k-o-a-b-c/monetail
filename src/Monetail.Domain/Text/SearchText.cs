using System.Text;

namespace Monetail.Domain.Text;

/// <summary>部分一致検索用の文字列だけを変換する。保存値や完全一致には適用しない。</summary>
public static class SearchText
{
    public static string Normalize(string value)
    {
        // NFKCの互換分解を先に行い、濁点を保持したままカタカナをひらがなに寄せてから合成する。
        var text = value.Normalize(NormalizationForm.FormKD).ToCharArray();
        for (var index = 0; index < text.Length; index++)
        {
            var character = text[index];
            if (character is >= 'ァ' and <= 'ヶ' or 'ヽ' or 'ヾ')
                text[index] = (char)(character - ('ア' - 'あ'));
        }

        return new string(text).ToUpperInvariant().Normalize(NormalizationForm.FormC);
    }

    public static bool Contains(string candidate, string? query) =>
        string.IsNullOrEmpty(query) || Normalize(candidate).Contains(Normalize(query), StringComparison.Ordinal);
}
