using Monetail.Domain.Receipts;
using Monetail.Domain.Masters;
using Monetail.Windows.Client.Receipts;
using Xunit;

namespace Monetail.Windows.Client.Tests;

public sealed class ReceiptParentInputTests
{
    private static ReceiptEditorState Editor() => ReceiptEditorState.Create(new() { TaxInclusionMode = 0, TaxRoundingMode = TaxRoundingMode.Floor }, (_, _) => new(IncomeExpenseKind.Expense, ReceiptTaxSelection.Unselected));
    [Fact]
    public void InitialAndRepeatedExplicitSelectionAreIndependentFromValueChanges()
    {
        var editor = Editor(); var input = new ReceiptParentInputState(editor.Header, false);
        Assert.Equal(ReceiptInputSource.Initial, input.TaxInclusionSource); Assert.Equal(ReceiptInputSource.Initial, input.TaxRoundingSource);
        Assert.True(input.CanAutofillTaxInclusion); Assert.True(input.CanAutofillTaxRounding); Assert.False(editor.HasUnsavedChanges);
        input.SelectTaxInclusion(0); Assert.Equal(ReceiptInputSource.Manual, input.TaxInclusionSource); Assert.False(input.CanAutofillTaxInclusion);
        Assert.True(input.CanAutofillTaxRounding); Assert.False(editor.HasUnsavedChanges);
        input.SelectTaxRounding(TaxRoundingMode.Floor); Assert.Equal(ReceiptInputSource.Manual, input.TaxRoundingSource); Assert.False(editor.HasUnsavedChanges);
    }
    [Fact]
    public void ManualValuesAreProtectedEvenAfterReturningToOriginalValues()
    {
        var editor = Editor(); var input = new ReceiptParentInputState(editor.Header, false);
        input.SelectTaxInclusion(TaxInclusionMode.Exclusive); input.SelectTaxRounding(TaxRoundingMode.HalfUp); Assert.True(editor.HasUnsavedChanges);
        input.SelectTaxInclusion(0); input.SelectTaxRounding(TaxRoundingMode.Floor); Assert.False(editor.HasUnsavedChanges);
        Assert.False(input.TryAutofillTaxInclusion(TaxInclusionMode.Exclusive)); Assert.False(input.TryAutofillTaxRounding(TaxRoundingMode.HalfUp));
        Assert.Equal(TaxInclusionMode.Inclusive, editor.Header.TaxInclusionMode); Assert.Equal(TaxRoundingMode.Floor, editor.Header.TaxRoundingMode);
    }
    [Fact]
    public void AutomaticFieldsCanChangeBetweenShopsAndMissingHistoryRestoresInitialValues()
    {
        var editor = Editor(); var input = new ReceiptParentInputState(editor.Header, false);
        Assert.True(input.TryAutofillTaxInclusion(TaxInclusionMode.Exclusive)); Assert.True(input.TryAutofillTaxRounding(TaxRoundingMode.HalfUp));
        Assert.Equal(ReceiptInputSource.Automatic, input.TaxInclusionSource); Assert.Equal(ReceiptInputSource.Automatic, input.TaxRoundingSource);
        input.SelectTaxInclusion(TaxInclusionMode.Exclusive); Assert.False(input.TryAutofillTaxInclusion(0)); Assert.True(input.TryAutofillTaxRounding(null));
        Assert.Equal(TaxInclusionMode.Exclusive, editor.Header.TaxInclusionMode); Assert.Equal(TaxRoundingMode.Floor, editor.Header.TaxRoundingMode);
        Assert.Equal(ReceiptInputSource.Initial, input.TaxRoundingSource);
    }
    [Fact]
    public void SavedReceiptValuesCannotBeAutofilled()
    {
        var header = new ReceiptHeaderDraft { TaxInclusionMode = TaxInclusionMode.Exclusive, TaxRoundingMode = TaxRoundingMode.HalfUp }; var input = new ReceiptParentInputState(header, true);
        Assert.Equal(ReceiptInputSource.Saved, input.TaxInclusionSource); Assert.False(input.TryAutofillTaxInclusion(0)); Assert.False(input.TryAutofillTaxRounding(null));
        Assert.Equal(TaxInclusionMode.Exclusive, header.TaxInclusionMode); Assert.Equal(TaxRoundingMode.HalfUp, header.TaxRoundingMode);
    }
    [Theory]
    [InlineData("", "Month", true, null, null)] [InlineData("", "Year", true, null, null)]
    [InlineData("1", "Week", true, 1, "Week")] [InlineData("2147483647", "Year", true, 2147483647, "Year")]
    [InlineData("0", "Month", false, null, null)] [InlineData("-1", "Month", false, null, null)]
    [InlineData("2147483648", "Month", false, null, null)] [InlineData("1.5", "Month", false, null, null)]
    [InlineData("abc", "Month", false, null, null)] [InlineData(" ", "Month", false, null, null)]
    [InlineData("2", null, false, null, null)] [InlineData("2", "Day", false, null, null)]
    public void RecurrenceSeparatesBlankFromInvalidText(string text, string? unit, bool valid, int? interval, string? savedUnit)
    {
        var result = ReceiptRecurrenceInput.Parse(text, unit);
        Assert.Equal(valid, result.IsValid); Assert.Equal(interval, result.Interval); Assert.Equal(savedUnit, result.Unit?.ToString());
    }
}
