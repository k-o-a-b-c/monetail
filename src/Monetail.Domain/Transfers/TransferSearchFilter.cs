namespace Monetail.Domain.Transfers;

/// <summary>振替一覧の人物条件と支払方法条件は、両端にそれぞれ独立して照合する。</summary>
public static class TransferSearchFilter
{
    public static (bool OwnerMatches, bool PaymentMethodMatches) Match(
        (Guid PaymentMethodId, Guid? OwnerPersonId) from,
        (Guid PaymentMethodId, Guid? OwnerPersonId) to,
        Guid? ownerPersonId,
        Guid? paymentMethodId) =>
        (ownerPersonId is null || ownerPersonId == from.OwnerPersonId || ownerPersonId == to.OwnerPersonId,
         paymentMethodId is null || paymentMethodId == from.PaymentMethodId || paymentMethodId == to.PaymentMethodId);
}
