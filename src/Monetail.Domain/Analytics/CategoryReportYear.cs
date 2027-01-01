namespace Monetail.Domain.Analytics;

/// <summary>科目行または全科目の計。添字0は年計、1〜12は月額。表示値を他の欄に加算しない。</summary>
public sealed class CategoryReportYear(bool onePerson)
{
    private readonly Int128[]? amounts = onePerson ? null : new Int128[13];
    private readonly decimal[]? shares = onePerson ? new decimal[13] : null;

    public void Add(int month, long groupAmount)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(month, 1);
        if (amounts is null)
            throw new InvalidOperationException();
        amounts[month] += groupAmount;
        amounts[0] += groupAmount;
    }

    public void AddShare(int month, decimal unroundedGroup)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(month, 1);
        if (shares is null)
            throw new InvalidOperationException();
        shares[month] += unroundedGroup;
        shares[0] += unroundedGroup;
    }

    public long? Annual => Value(0);

    public long? Month(int month)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(month, 1);
        return Value(month);
    }

    private long? Value(int index)
    {
        if (amounts is not null)
        {
            var amount = amounts[index];
            return amount < long.MinValue || amount > long.MaxValue ? null : (long)amount;
        }
        var rounded = PersonShareAmount.RoundForDisplay(shares![index]);
        return rounded < long.MinValue || rounded > long.MaxValue ? null : (long)rounded;
    }
}
