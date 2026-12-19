namespace Monetail.Domain.Transfers;

/// <summary>振替元と振替先の残高に対する移動。マスタの存在、有効期間、権限は扱わない。</summary>
public sealed class TransferMovement
{
    public TransferMovement(Guid fromPaymentMethodId, Guid toPaymentMethodId, long amount)
    {
        if (fromPaymentMethodId == Guid.Empty)
            throw new ArgumentException("振替元を指定してください。", nameof(fromPaymentMethodId));
        if (toPaymentMethodId == Guid.Empty)
            throw new ArgumentException("振替先を指定してください。", nameof(toPaymentMethodId));
        if (!HasDistinctEndpoints(fromPaymentMethodId, toPaymentMethodId))
            throw new ArgumentException("振替元と振替先は異なる支払方法を指定してください。", nameof(toPaymentMethodId));
        if (!IsValidAmount(amount))
            throw new ArgumentOutOfRangeException(nameof(amount), "金額は1以上のInt32整数を指定してください。");

        FromPaymentMethodId = fromPaymentMethodId;
        ToPaymentMethodId = toPaymentMethodId;
        Amount = (int)amount;
    }

    public static bool HasDistinctEndpoints(Guid fromPaymentMethodId, Guid toPaymentMethodId) =>
        fromPaymentMethodId != toPaymentMethodId;

    public static bool IsValidAmount(long amount) => amount is >= 1 and <= int.MaxValue;

    public Guid FromPaymentMethodId { get; }
    public Guid ToPaymentMethodId { get; }
    public int Amount { get; }
    public int FromBalanceDelta => -Amount;
    public int ToBalanceDelta => Amount;
}
