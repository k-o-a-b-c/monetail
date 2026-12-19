using Monetail.Domain.Text;
using Monetail.Windows.Client.Transport;

namespace Monetail.Windows.Client.Ledgers;

/// <summary>起動時の家計簿または一覧・作成画面への行き先を保持する。</summary>
public sealed record LedgerDestination(LedgerInfo? Opened, IReadOnlyList<LedgerInfo> Choices);

/// <summary>通信失敗時の再送でも同じ要求IDと名前を使う作成操作。</summary>
public sealed record LedgerCreationDraft
{
    public Guid RequestId { get; } = Guid.NewGuid();
    public string Name { get; }
    public LedgerCreationDraft(string name) => Name = ValidateName(name);

    /// <summary>入力検証だけを行い、再送要求やrequestIdを生成しない。</summary>
    public static string ValidateName(string name)
    {
        if (SavedText.TryNormalize(name, required: true, out var normalized))
            return normalized!;
        throw new FormatException("家計簿名は1〜100文字で入力してください。");
    }
}
