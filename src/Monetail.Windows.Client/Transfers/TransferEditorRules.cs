using Monetail.Domain.Masters;
using Monetail.Domain.Ledgers;
using Monetail.Windows.Client.Ledgers;
using Monetail.Windows.Client.Transport;

namespace Monetail.Windows.Client.Transfers;

/// <summary>画面用の既存マスタ判定。保存確定時の最終検証はAPIが行う。</summary>
public static class TransferEditorRules
{
    public static bool CanCreate(PeoplePermissions? permissions) =>
        LedgerWriteRules.CanStartPaymentRecord(permissions?.CurrentRole, permissions?.MyPersonId);
    public static bool CanUse(PeoplePermissions? permissions, PaymentMethodsInfo methods, Guid paymentId) => methods.PaymentMethods.FirstOrDefault(p => p.PaymentMethodId == paymentId) is { } payment &&
        LedgerWriteRules.CanWriteForPaymentOwner(permissions?.CurrentRole, permissions?.MyPersonId, payment.OwnerPersonId);
    public static bool CanEdit(PeoplePermissions? permissions, PaymentMethodsInfo methods, Guid from, Guid to) =>
        CanUse(permissions, methods, from) && CanUse(permissions, methods, to);
    public static string? PaymentError(Guid id, DateOnly day, PeopleInfo people, PaymentMethodsInfo methods, PeoplePermissions? permissions)
    {
        var payment = methods.PaymentMethods.FirstOrDefault(p => p.PaymentMethodId == id);
        var person = people.People.FirstOrDefault(p => p.PersonId == payment?.OwnerPersonId);
        if (payment is null || person is null)
            return "支払方法と所有人物を確認してください。";
        if (!LedgerWriteRules.CanWriteForPaymentOwner(permissions?.CurrentRole, permissions?.MyPersonId, payment.OwnerPersonId))
            return "使用できる支払方法を選択してください。";
        if (!PaymentMethodAvailability.IsActiveOn(day, (payment.ValidFrom, payment.ValidTo), (person.ValidFrom, person.ValidTo)))
            return "取引日に有効な支払方法と人物を選択してください。";
        return null;
    }

    public static void Validate(TransferSnapshot snapshot, PeopleInfo people, PaymentMethodsInfo methods, PeoplePermissions? permissions)
    {
        var day = DateOnly.FromDateTime(snapshot.TransactionAt);
        void Check(Guid id, string field)
        {
            if (PaymentError(id, day, people, methods, permissions) is { } error)
                throw new TransferInputException(field, error);
        }
        Check(snapshot.FromPaymentMethodId, "fromPaymentMethodId");
        Check(snapshot.ToPaymentMethodId, "toPaymentMethodId");
    }
}
