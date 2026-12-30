using Monetail.Domain.Receipts;
using System.Globalization;

namespace Monetail.Windows.Client.Receipts;

public enum ReceiptInputSource { Initial, Automatic, Manual, Saved }

/// <summary>値の変更と明示選択を分離する。再描画はこの状態を変更せず、HTTPは呼ばない。</summary>
public sealed class ReceiptParentInputState(ReceiptHeaderDraft header, bool existingReceipt)
{
    public ReceiptInputSource PaymentSource { get; private set; } = existingReceipt ? ReceiptInputSource.Saved : ReceiptInputSource.Initial;
    public bool CanAutofillPayment => PaymentSource is ReceiptInputSource.Initial or ReceiptInputSource.Automatic;
    public void SelectPayment(Guid? id)
    {
        header.PaymentMethodId = id;
        PaymentSource = ReceiptInputSource.Manual;
    }
    public void TryAutofillPayment(Guid? id)
    {
        if (!CanAutofillPayment)
            return;
        header.PaymentMethodId = id;
        PaymentSource = id is null ? ReceiptInputSource.Initial : ReceiptInputSource.Automatic;
    }
    public ReceiptInputSource TaxInclusionSource { get; private set; } = existingReceipt ? ReceiptInputSource.Saved : ReceiptInputSource.Initial;
    public ReceiptInputSource TaxRoundingSource { get; private set; } = existingReceipt ? ReceiptInputSource.Saved : ReceiptInputSource.Initial;
    public bool CanAutofillTaxInclusion => !existingReceipt && TaxInclusionSource != ReceiptInputSource.Manual;
    public bool CanAutofillTaxRounding => !existingReceipt && TaxRoundingSource != ReceiptInputSource.Manual;
    public void SelectTaxInclusion(TaxInclusionMode value)
    {
        ValidateInclusion(value); header.TaxInclusionMode = value; TaxInclusionSource = ReceiptInputSource.Manual;
    }
    public void SelectTaxRounding(TaxRoundingMode value)
    {
        ValidateRounding(value); header.TaxRoundingMode = value; TaxRoundingSource = ReceiptInputSource.Manual;
    }
    public bool TryAutofillTaxInclusion(TaxInclusionMode? value)
    {
        if (!CanAutofillTaxInclusion) return false;
        ValidateInclusion(value ?? TaxInclusionMode.Inclusive); header.TaxInclusionMode = value ?? TaxInclusionMode.Inclusive;
        TaxInclusionSource = value is null ? ReceiptInputSource.Initial : ReceiptInputSource.Automatic; return true;
    }
    public bool TryAutofillTaxRounding(TaxRoundingMode? value)
    {
        if (!CanAutofillTaxRounding) return false;
        ValidateRounding(value ?? TaxRoundingMode.Floor); header.TaxRoundingMode = value ?? TaxRoundingMode.Floor;
        TaxRoundingSource = value is null ? ReceiptInputSource.Initial : ReceiptInputSource.Automatic; return true;
    }
    private static void ValidateInclusion(TaxInclusionMode value) { if (!Enum.IsDefined(value)) throw new ArgumentOutOfRangeException(nameof(value)); }
    private static void ValidateRounding(TaxRoundingMode value) { if (!Enum.IsDefined(value)) throw new ArgumentOutOfRangeException(nameof(value)); }
}

public readonly record struct ReceiptRecurrenceInput(bool IsValid, int? Interval, RecurrenceUnit? Unit)
{
    public static ReceiptRecurrenceInput Parse(string text, string? unit)
    {
        if (text.Length == 0) return new(true, null, null);
        return int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var interval) && interval > 0
            && Enum.TryParse<RecurrenceUnit>(unit, out var parsed) && Enum.IsDefined(parsed) && parsed.ToString() == unit
            ? new(true, interval, parsed) : new(false, null, null);
    }
}
