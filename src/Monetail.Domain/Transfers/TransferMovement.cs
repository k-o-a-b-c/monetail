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
        if (fromPaymentMethodId == toPaymentMethodId)
            throw new ArgumentException("振替元と振替先は異なる支払方法を指定してください。", nameof(toPaymentMethodId));
        if (amount is < 1 or > int.MaxValue)
            throw new ArgumentOutOfRangeException(nameof(amount), "金額は1以上のInt32整数を指定してください。");

        FromPaymentMethodId = fromPaymentMethodId;
        ToPaymentMethodId = toPaymentMethodId;
        Amount = (int)amount;
    }

    public Guid FromPaymentMethodId { get; }
    public Guid ToPaymentMethodId { get; }
    public int Amount { get; }
    public int FromBalanceDelta => -Amount;
    public int ToBalanceDelta => Amount;
}
