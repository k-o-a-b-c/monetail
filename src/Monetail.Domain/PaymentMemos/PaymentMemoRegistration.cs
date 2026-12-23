namespace Monetail.Domain.PaymentMemos;

public enum PaymentMemoAction { Save, Delete, NoChange }

/// <summary>検証・正規化済みの入力を実際の保存値と比較する。確認日は未来日も有効。</summary>
public static class PaymentMemoRegistration
{
    public static PaymentMemoAction Decide((DateOnly? CheckDate, string? Memo)? saved,
        DateOnly? checkDate, string? normalizedMemo)
    {
        if (checkDate is null && normalizedMemo is null)
            return saved.HasValue ? PaymentMemoAction.Delete : PaymentMemoAction.NoChange;

        return saved is { } previous && previous == (checkDate, normalizedMemo)
            ? PaymentMemoAction.NoChange
            : PaymentMemoAction.Save;
    }
}
