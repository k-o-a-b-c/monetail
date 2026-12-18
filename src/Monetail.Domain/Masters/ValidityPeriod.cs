namespace Monetail.Domain.Masters;

/// <summary>対象日で判定する閉区間。端が未設定なら、その方向に制限を設けない。</summary>
public readonly record struct ValidityPeriod
{
    public ValidityPeriod(DateOnly? from, DateOnly? to)
    {
        if (from > to)
            throw new ArgumentException("有効終了日は有効開始日以降を指定してください。", nameof(to));

        From = from;
        To = to;
    }

    public DateOnly? From { get; }
    public DateOnly? To { get; }

    public bool Contains(DateOnly day) => (From is null || From <= day) && (To is null || day <= To);

    public bool Overlaps(ValidityPeriod other) =>
        (To is null || other.From is null || other.From <= To) &&
        (other.To is null || From is null || From <= other.To);
}

/// <summary>取引や推算の対象日には、支払方法とその所有人物の双方が有効であること。</summary>
public readonly record struct PaymentMethodAvailability(ValidityPeriod PaymentMethod, ValidityPeriod Owner)
{
    public bool IsActiveOn(DateOnly day) => PaymentMethod.Contains(day) && Owner.Contains(day);
}
