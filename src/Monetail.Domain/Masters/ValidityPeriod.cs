namespace Monetail.Domain.Masters;

/// <summary>対象日で判定する閉区間。端が未設定なら、その方向に制限を設けない。</summary>
public readonly record struct ValidityPeriod
{
    public ValidityPeriod(DateOnly? from, DateOnly? to)
    {
        if (!IsOrdered(from, to))
            throw new ArgumentException("有効終了日は有効開始日以降を指定してください。", nameof(to));

        From = from;
        To = to;
    }

    public DateOnly? From { get; }
    public DateOnly? To { get; }

    /// <summary>両端が指定されたときだけ、終了日が開始日より前でないことを確かめる。</summary>
    public static bool IsOrdered(DateOnly? from, DateOnly? to) => !(from > to);

    public bool Contains(DateOnly day) => Contains(day, From, To);

    /// <summary>取得済みの期間に日付が含まれるかを、両端を含めて判定する。</summary>
    public static bool Contains(DateOnly day, DateOnly? from, DateOnly? to) =>
        (from is null || from <= day) && (to is null || day <= to);

    public bool Overlaps(ValidityPeriod other) =>
        (To is null || other.From is null || other.From <= To) &&
        (other.To is null || From is null || From <= other.To);
}

/// <summary>取引や推算の対象日には、支払方法とその所有人物の双方が有効であること。</summary>
public static class PaymentMethodAvailability
{
    public static bool IsActiveOn(DateOnly day, (DateOnly? From, DateOnly? To) payment, (DateOnly? From, DateOnly? To) owner) =>
        ValidityPeriod.Contains(day, payment.From, payment.To) && ValidityPeriod.Contains(day, owner.From, owner.To);
}
