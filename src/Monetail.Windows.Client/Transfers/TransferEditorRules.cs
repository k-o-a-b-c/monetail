using Monetail.Domain.Ledgers;
using Monetail.Windows.Client.Ledgers;
using Monetail.Windows.Client.Transport;

namespace Monetail.Windows.Client.Transfers;

/// <summary>画面用の既存マスタ判定。保存確定時の最終検証はAPIが行う。</summary>
public static class TransferEditorRules
{
    public static bool CanCreate(PeoplePermissions? permissions) => permissions?.CurrentRole == LedgerRole.Admin || permissions is { CurrentRole: LedgerRole.Editor, MyPersonId: not null };
    public static bool CanUse(PeoplePermissions? permissions, PaymentMethodsInfo methods, Guid paymentId) => methods.PaymentMethods.FirstOrDefault(p => p.PaymentMethodId == paymentId) is { } payment &&
        (permissions?.CurrentRole == LedgerRole.Admin || permissions?.CurrentRole == LedgerRole.Editor && permissions.MyPersonId == payment.OwnerPersonId);
    public static bool IsActive(DateOnly day, DateOnly? from, DateOnly? to) => (from is null || from <= day) && (to is null || day <= to);
    public static void Validate(TransferSnapshot snapshot, PeopleInfo people, PaymentMethodsInfo methods, PeoplePermissions? permissions)
    {
        var day = DateOnly.FromDateTime(snapshot.TransactionAt);
        void Check(Guid id, string field)
        {
            var payment = methods.PaymentMethods.FirstOrDefault(p => p.PaymentMethodId == id);
            var person = people.People.FirstOrDefault(p => p.PersonId == payment?.OwnerPersonId);
            if (payment is null || person is null) throw new TransferInputException(field, "支払方法と所有人物を確認してください。");
            if (!CanUse(permissions, methods, id)) throw new TransferInputException(field, "使用できる支払方法を選択してください。");
            if (!IsActive(day, payment.ValidFrom, payment.ValidTo) || !IsActive(day, person.ValidFrom, person.ValidTo))
                throw new TransferInputException(field, "取引日に有効な支払方法と人物を選択してください。");
        }
        Check(snapshot.FromPaymentMethodId, "fromPaymentMethodId"); Check(snapshot.ToPaymentMethodId, "toPaymentMethodId");
    }
}
