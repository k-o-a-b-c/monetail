using System.Text.Json;
using Monetail.Domain.Ledgers;
using Monetail.Windows.Client.Ledgers;

namespace Monetail.Windows.Client.Transport;

/// <summary>容量拒否後の修正判定も、正規化済みの入力から実送信と同じJSONで測る。</summary>
public static class BusinessWriteSize
{
    public const int MaximumBytes = 64 * 1024;

    internal static byte[] Serialize(object value) => JsonSerializer.SerializeToUtf8Bytes(value, JsonSerializerOptions.Web);

    internal static byte[] PersonBody(PersonInput input, PersonInfo? editing, bool includePeriod) =>
        editing is null ? Serialize(new { input.Name, input.ValidFrom, input.ValidTo }) :
        includePeriod ? Serialize(new { editing.Revision, input.Name, input.ValidFrom, input.ValidTo }) :
        Serialize(new { editing.Revision, input.Name });

    public static int Person(PersonInput input, PersonInfo? editing, bool includePeriod) =>
        PersonBody(input, editing, includePeriod).Length;

    internal static byte[] CategoryBody(CategoryInput input) =>
        Serialize(new { input.Name, IncomeExpense = input.IncomeExpense.ToString(), input.TaxCategoryCode, input.ValidFrom, input.ValidTo });

    public static int Category(CategoryInput input) => CategoryBody(input).Length;
    public static int Category(CategoryChanges changes, CategoryInfo editing) => Serialize(changes.Body(editing)).Length;

    internal static byte[] PaymentBody(PaymentMethodInput input, Guid ownerPersonId) =>
        Serialize(new { ownerPersonId, input.Name, input.ValidFrom, input.ValidTo, input.HasValuation });

    public static int PaymentMethod(PaymentMethodInput input, Guid ownerPersonId) => PaymentBody(input, ownerPersonId).Length;
    public static int PaymentMethod(PaymentMethodChanges changes, PaymentMethodInfo editing) => Serialize(changes.Body(editing)).Length;

    internal static byte[] MemberBody(MemberInfo member, LedgerRole role, Guid? personId, Guid accountId) =>
        member.AccountId == accountId ? Serialize(new { member.Revision, personId }) :
        Serialize(new { member.Revision, role = role.ToString(), personId });

    public static int Member(MemberInfo member, LedgerRole role, Guid? personId, Guid accountId) =>
        MemberBody(member, role, personId, accountId).Length;
}
