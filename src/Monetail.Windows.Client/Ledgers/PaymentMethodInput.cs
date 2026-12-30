using Monetail.Domain.Masters;
using Monetail.Domain.Text;
using Monetail.Windows.Client.Transport;

namespace Monetail.Windows.Client.Ledgers;

public sealed class PaymentMethodInputException(string field, string message) : Exception(message)
{
    public string Field { get; } = field;
}

public sealed record PaymentMethodInput
{
    public string Name { get; }
    public DateOnly? ValidFrom { get; }
    public DateOnly? ValidTo { get; }
    public bool HasValuation { get; }
    public PaymentMethodInput(string name, DateOnly? validFrom = null, DateOnly? validTo = null, bool hasValuation = false)
    {
        Name = NormalizeName(name); CheckPeriod(validFrom, validTo);
        ValidFrom = validFrom;
        ValidTo = validTo;
        HasValuation = hasValuation;
    }
    internal static string NormalizeName(string name)
    {
        if (SavedText.TryNormalize(name, required: true, out var value))
            return value!;
        throw new PaymentMethodInputException("name", "支払方法名は1〜100文字で入力してください。");
    }
    internal static void CheckPeriod(DateOnly? from, DateOnly? to)
    {
        if (!ValidityPeriod.IsOrdered(from, to)) throw new PaymentMethodInputException("validTo", "有効開始日は有効終了日以前の日付にしてください。");
    }
    internal static void CheckId(Guid id, string field)
    {
        if (id == Guid.Empty) throw new PaymentMethodInputException(field, "有効なIDを指定してください。");
    }
}

/// <summary>defaultは省略、new(null)は期間制限の解除。</summary>
public readonly record struct PaymentDateChange
{
    public bool IsSpecified { get; }
    public DateOnly? Value { get; }
    public PaymentDateChange(DateOnly? value) { IsSpecified = true; Value = value; }
}

/// <summary>名前のnullは省略。期間の省略・解除はPaymentDateChangeで区別する。</summary>
public sealed record PaymentMethodChanges
{
    public string? Name { get; }
    public PaymentDateChange ValidFrom { get; }
    public PaymentDateChange ValidTo { get; }
    public bool? HasValuation { get; }
    public PaymentMethodChanges(string? name = null, PaymentDateChange validFrom = default, PaymentDateChange validTo = default, bool? hasValuation = null)
    {
        if (name is null && !validFrom.IsSpecified && !validTo.IsSpecified && hasValuation is null)
            throw new PaymentMethodInputException("name", "変更項目を指定してください。");
        Name = name is null ? null : PaymentMethodInput.NormalizeName(name);
        ValidFrom = validFrom;
        ValidTo = validTo;
        HasValuation = hasValuation;
    }
    internal Dictionary<string, object?> Body(PaymentMethodInfo row)
    {
        PaymentMethodInput.CheckPeriod(ValidFrom.IsSpecified ? ValidFrom.Value : row.ValidFrom,
            ValidTo.IsSpecified ? ValidTo.Value : row.ValidTo);
        var body = new Dictionary<string, object?> { ["revision"] = row.Revision };
        if (Name is not null) body["name"] = Name;
        if (ValidFrom.IsSpecified) body["validFrom"] = ValidFrom.Value;
        if (ValidTo.IsSpecified) body["validTo"] = ValidTo.Value;
        if (HasValuation is bool valuation) body["hasValuation"] = valuation;
        return body;
    }
}

/// <summary>通信失敗・認証更新後も、同じ作成操作には同じ下書きを渡す。</summary>
public sealed record PaymentMethodCreationDraft
{
    public Guid RequestId { get; } = Guid.NewGuid();
    public Guid OwnerPersonId { get; }
    public PaymentMethodInput Input { get; }
    public PaymentMethodCreationDraft(Guid ownerPersonId, PaymentMethodInput input)
    {
        PaymentMethodInput.CheckId(ownerPersonId, "ownerPersonId");
        OwnerPersonId = ownerPersonId; Input = input;
    }
}
