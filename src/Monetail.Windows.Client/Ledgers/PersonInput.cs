using Monetail.Domain.Masters;
using Monetail.Domain.Text;

namespace Monetail.Windows.Client.Ledgers;

/// <summary>正規化済みの入力。同じ作成内容の通信再試行では同じ要求IDを維持する。</summary>
public sealed record PersonInput
{
    public string Name { get; }
    public DateOnly? ValidFrom { get; }
    public DateOnly? ValidTo { get; }
    public PersonInput(string name, DateOnly? validFrom, DateOnly? validTo)
    {
        if (!SavedText.TryNormalize(name, required: false, out var value))
            throw new PersonInputException("name", "人物名は100文字以内で入力してください。");
        Name = value ?? throw new PersonInputException("name", "人物名を入力してください。");
        if (!ValidityPeriod.IsOrdered(validFrom, validTo)) throw new PersonInputException("validTo", "有効開始日は有効終了日以前の日付にしてください。");
        ValidFrom = validFrom;
        ValidTo = validTo;
    }
}

public sealed class PersonInputException(string field, string message) : Exception(message)
{
    public string Field { get; } = field;
}

public sealed record PersonCreationDraft
{
    public PersonInput Input { get; }
    public Guid RequestId { get; } = Guid.NewGuid();
    public PersonCreationDraft(PersonInput input) => Input = input;
}
