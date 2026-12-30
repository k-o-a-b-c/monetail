using Monetail.Domain.Receipts;
using Monetail.Domain.Masters;
using System.Text.Json;
using Monetail.Windows.Client.Ledgers;
using Monetail.Windows.Client.Receipts;
using Monetail.Windows.Client.Transport;
using Xunit;

namespace Monetail.Windows.Client.Tests;

public sealed partial class ReceiptEditorStateTests
{
    private static readonly DateOnly TaxDay = new(2026, 11, 10);
    private static TaxRatesInfo History(params TaxRatePeriod[] rows) => new(rows);
    [Fact]
    public void TaxCandidatesAndDefaultsDistinguishEmptyNullZeroAndMissingPeriods()
    {
        var empty = History();
        Assert.Equal(new[] { ReceiptTaxSelection.Exempt }, ReceiptTaxRules.Candidates(empty, TaxDay));
        Assert.Equal(ReceiptTaxSelection.Exempt, ReceiptTaxRules.Initial(empty, "Exempt", TaxDay));
        Assert.False(ReceiptTaxRules.Initial(empty, "Standard", TaxDay).IsSelected);
        var history = History(new TaxRatePeriod("Standard", TaxDay, TaxDay, null), new("ReducedFood", TaxDay, null, 0), new("ReducedNewspaper", TaxDay, null, 0));
        Assert.Equal(ReceiptTaxSelection.Exempt, ReceiptTaxRules.Initial(history, "Standard", TaxDay));
        Assert.Equal(ReceiptTaxSelection.Taxed(0), ReceiptTaxRules.Initial(history, "ReducedFood", TaxDay));
        Assert.Equal(new[] { ReceiptTaxSelection.Exempt, ReceiptTaxSelection.Taxed(0) }, ReceiptTaxRules.Candidates(history, TaxDay));
        Assert.False(ReceiptTaxRules.Initial(history, "Standard", TaxDay.AddDays(1)).IsSelected);
        Assert.False(ReceiptTaxRules.Initial(history, "Standard", TaxDay.AddDays(-1)).IsSelected);
    }
    [Fact]
    public void TaxRulesUseInclusiveDatesDistinctNumericOrderAndNeverAnotherDaysRate()
    {
        var history = History(new TaxRatePeriod("Standard", TaxDay, TaxDay, 10), new("ReducedFood", TaxDay, null, 8.00m),
            new("ReducedNewspaper", TaxDay, null, 8), new("Standard", TaxDay.AddDays(1), null, 1));
        Assert.Equal(new[] { ReceiptTaxSelection.Exempt, ReceiptTaxSelection.Taxed(8), ReceiptTaxSelection.Taxed(10) }, ReceiptTaxRules.Candidates(history, TaxDay));
        Assert.Equal(ReceiptTaxValidity.NeedsReselection, ReceiptTaxRules.Check(history, TaxDay.AddDays(1), ReceiptTaxSelection.Taxed(10)));
        Assert.Equal(ReceiptTaxValidity.Valid, ReceiptTaxRules.Check(history, TaxDay.AddDays(1), ReceiptTaxSelection.Exempt));
        Assert.Equal(ReceiptTaxValidity.NeedsReselection, ReceiptTaxRules.Check(history, TaxDay, ReceiptTaxSelection.Taxed(0)));
        Assert.Equal(ReceiptTaxValidity.Unknown, ReceiptTaxRules.Check(history, null, ReceiptTaxSelection.Taxed(10)));
    }
    [Fact]
    public void TaxRulesDistinguishUnavailableHistoryFromNonTaxableAndZero()
    {
        var history = History(new TaxRatePeriod("Standard", TaxDay, TaxDay, 0));
        Assert.Equal(new[] { ReceiptTaxSelection.Exempt }, ReceiptTaxRules.Candidates(history, null));
        Assert.False(ReceiptTaxRules.Initial(history, "Standard", null).IsSelected);
        Assert.Equal(ReceiptTaxValidity.Unselected, ReceiptTaxRules.Check(null, null, ReceiptTaxSelection.Unselected));
        Assert.Equal(ReceiptTaxValidity.Valid, ReceiptTaxRules.Check(null, null, ReceiptTaxSelection.Exempt));
        Assert.Equal(ReceiptTaxValidity.Unknown, ReceiptTaxRules.Check(null, TaxDay, ReceiptTaxSelection.Taxed(0)));
        Assert.Equal(ReceiptTaxValidity.Valid, ReceiptTaxRules.Check(history, TaxDay, ReceiptTaxSelection.Taxed(0)));
        Assert.Equal(ReceiptTaxValidity.NeedsReselection, ReceiptTaxRules.Check(history, TaxDay.AddDays(1), ReceiptTaxSelection.Taxed(0)));
    }

    [Fact]
    public void FormalDisplayIgnoresUnappliedDraftButPreparingASaveRejectsIt()
    {
        var editor = New(); editor.AddCategory(Category); Fill(editor); editor.ApplyDraft();
        var history = History(new TaxRatePeriod("Standard", DateOnly.MinValue, null, 10));
        var before = ReceiptCalculationDisplay.Evaluate(editor, history, TaxDay, true); Assert.NotNull(before.Amounts);
        editor.Draft!.Name = "未反映"; editor.Draft.UnitPrice = int.MaxValue;
        var snapshot = JsonSerializer.Serialize(editor.Groups); var draft = editor.Draft; var key = editor.SelectedGroupKey;
        Assert.Equal("detailDraft", Assert.Throws<ReceiptInputException>(() => editor.PrepareSave(ReceiptSaveKind.Register)).Field);
        var after = ReceiptCalculationDisplay.Evaluate(editor, history, TaxDay, true);
        Assert.Equal(before.Amounts!.TotalAmount, after.Amounts!.TotalAmount); Assert.Same(draft, editor.Draft);
        Assert.Equal(snapshot, JsonSerializer.Serialize(editor.Groups)); Assert.Equal(key, editor.SelectedGroupKey); Assert.True(editor.HasUnappliedChanges);
    }
    [Fact]
    public void FormalDisplayAndWriteUseTheSameTextWithoutChangingInput()
    {
        var editor = New();
        var text = new string('地', 100);
        var entered = " " + text + " ";
        editor.Header.ShopName = entered;
        editor.Header.ShopLocation = entered;
        editor.AddCategory(Category);
        Fill(editor, entered);
        editor.Draft!.Tax = ReceiptTaxSelection.Exempt;
        editor.ApplyDraft();

        var display = ReceiptCalculationDisplay.Evaluate(editor, History(), TaxDay, true);
        Assert.Equal(100, display.Amounts!.TotalAmount);
        var snapshot = editor.PrepareSave(ReceiptSaveKind.Register).Snapshot;
        var request = ReceiptWriteRequest.Create(Guid.NewGuid(), snapshot);
        using var body = JsonDocument.Parse(request.Body!);
        Assert.Equal(text, body.RootElement.GetProperty("shopName").GetString());
        Assert.Equal(text, body.RootElement.GetProperty("shopLocation").GetString());
        Assert.Equal(text, body.RootElement.GetProperty("groups")[0].GetProperty("details")[0].GetProperty("name").GetString());
        Assert.Equal(entered, editor.Header.ShopName);
        Assert.Equal(entered, editor.Header.ShopLocation);
        Assert.Equal(entered, editor.Groups[0].Details[0].Values.Name);
    }

    [Theory]
    [InlineData("shopName")]
    [InlineData("shopLocation")]
    [InlineData("memo")]
    [InlineData("groups[0].memo")]
    [InlineData("groups[0].details[0].name")]
    [InlineData("groups[0].details[0].memo")]
    public void InvalidAppliedTextIdentifiesTheSameFieldForFormalDisplayAndWrite(string field)
    {
        var text = field is "shopName" or "groups[0].details[0].name" ? " \v　" : new string('あ', 101);
        var saved = Saved();
        var group = saved.Groups[0];
        var detail = group.Details[0];
        detail = field switch
        {
            "groups[0].details[0].name" => detail with { Name = text },
            "groups[0].details[0].memo" => detail with { Memo = text },
            _ => detail
        };
        group = group with { Memo = field == "groups[0].memo" ? text : group.Memo, Details = [detail] };
        saved = saved with
        {
            ShopName = field == "shopName" ? text : saved.ShopName,
            ShopLocation = field == "shopLocation" ? text : saved.ShopLocation,
            Memo = field == "memo" ? text : saved.Memo,
            Groups = [group]
        };
        var editor = ReceiptEditorState.Edit(saved, Defaults);
        var result = ReceiptCalculationDisplay.Evaluate(editor, History(), TaxDay, true);
        Assert.Equal(field, result.Field);
        Assert.Null(result.Amounts);
        Assert.Empty(result.Groups);
        Assert.Empty(result.Details);
        var error = Assert.Throws<ReceiptInputException>(() =>
            ReceiptWriteRequest.Update(Guid.NewGuid(), saved.ReceiptId, saved.Revision, editor.PrepareSave(ReceiptSaveKind.Update).Snapshot));
        Assert.Equal(field, error.Field);
        Assert.False(editor.NeedsLeaveConfirmation);
    }

    [Fact]
    public void ViewingSavedTextDoesNotApplyWriteValidation()
    {
        var saved = Saved() with { ShopName = " " };
        var editor = ReceiptEditorState.Edit(saved, Defaults);
        var history = History(new TaxRatePeriod("Standard", TaxDay, TaxDay, 0), new("ReducedFood", TaxDay, TaxDay, 8));
        var result = ReceiptCalculationDisplay.Evaluate(editor, history, TaxDay, true, viewingSavedReceipt: true);
        Assert.Equal(207, result.Amounts!.TotalAmount);
        Assert.Equal("shopName", ReceiptCalculationDisplay.Evaluate(editor, history, TaxDay, true).Field);
        Assert.Equal(" ", editor.Header.ShopName);
        Assert.False(editor.NeedsLeaveConfirmation);
    }

    [Theory]
    [InlineData("name")]
    [InlineData("memo")]
    public void InvalidDraftTextDoesNotChangeAppliedAmountOrDiscardInput(string field)
    {
        var editor = AppliedTaxes((100, null));
        Fill(editor);
        if (field == "name")
            editor.Draft!.Name = " \r\n ";
        else
            editor.Draft!.Memo = new string('あ', 101);

        var draft = editor.Draft;
        var error = Assert.Throws<ReceiptInputException>(editor.ApplyDraft);
        Assert.Equal("detailDraft." + field, error.Field);
        Assert.Equal(field == "name" ? "品名を入力してください。" : "明細メモは100文字以内で入力してください。", error.Message);
        Assert.Same(draft, editor.Draft);
        Assert.True(editor.HasUnappliedChanges);
        Assert.Single(editor.Groups[0].Details);
        Assert.Equal(100, ReceiptCalculationDisplay.Evaluate(editor, History(), TaxDay, true).Amounts!.TotalAmount);
    }

    private static ReceiptEditorState AppliedTaxes(params (int Price, decimal? Tax)[] rows)
    {
        var editor = New(); editor.AddCategory(Category);
        foreach (var (price, tax) in rows)
        {
            Fill(editor); editor.Draft!.UnitPrice = price; editor.Draft.Tax = tax is decimal rate ? ReceiptTaxSelection.Taxed(rate) : ReceiptTaxSelection.Exempt;
            editor.ApplyDraft();
        }
        return editor;
    }
    [Theory]
    [InlineData(0, "floor", 4)] [InlineData(0, "half_up", 4)] [InlineData(1, "floor", 4)] [InlineData(1, "half_up", 4)]
    public void FormalAmountsUseSharedRulesForSignedAmountsAndRounding(int inclusion, string rounding, int total)
    {
        var editor = AppliedTaxes((5, 10), (-1, 10)); editor.Header.TaxInclusionMode = (TaxInclusionMode)inclusion; editor.Header.TaxRoundingMode = rounding == "floor" ? TaxRoundingMode.Floor : TaxRoundingMode.HalfUp;
        var result = ReceiptCalculationDisplay.Evaluate(editor, History(new TaxRatePeriod("Standard", DateOnly.MinValue, null, 10)), TaxDay, true);
        Assert.Equal(total, result.Amounts!.TotalAmount);
        Assert.Equal(2, result.Details.Count); Assert.Single(result.Groups);
    }
    [Fact]
    public void FormalAccountingIsNotTheSumOfCategoryReferences()
    {
        var editor = AppliedTaxes((19, 10)); editor.Header.TaxRoundingMode = TaxRoundingMode.Floor;
        editor.AddCategory(OtherCategory); Fill(editor); editor.Draft!.Tax = ReceiptTaxSelection.Taxed(10); editor.Draft.ExpenseType = ExpenseType.Excluded; editor.Draft.UnitPrice = 19; editor.ApplyDraft();
        var result = ReceiptCalculationDisplay.Evaluate(editor, History(new TaxRatePeriod("Standard", DateOnly.MinValue, null, 10)), TaxDay, true);
        Assert.Equal(41, result.Amounts!.TotalAmount); Assert.Equal(40, result.Groups.Values.Sum()); Assert.Equal(40, result.Details.Values.Sum());
    }
    [Theory]
    [InlineData("empty")] [InlineData("int-overflow")] [InlineData("decimal-overflow")] [InlineData("header")]
    public void IncompleteOrImpossibleCalculationNeverReturnsZeroOrPreviousAmounts(string kind)
    {
        var rate = kind == "decimal-overflow" ? decimal.MaxValue : 10m;
        var editor = kind == "empty" ? New() : AppliedTaxes((int.MaxValue, rate));
        if (kind == "empty") editor.AddCategory(Category);
        var result = ReceiptCalculationDisplay.Evaluate(editor, History(new TaxRatePeriod("Standard", DateOnly.MinValue, null, rate)), TaxDay, kind != "header");
        Assert.Null(result.Amounts); Assert.Empty(result.Groups); Assert.Empty(result.Details); Assert.NotEmpty(result.Message!);
    }
    [Fact]
    public void DateChangesKeepStoredAndReusedRatesAndExposeAllMismatchesWithoutMutation()
    {
        var editor = AppliedTaxes((100, 10), (10, null), (10, 0));
        editor.SelectDetail(editor.Groups[0].Details[0].Key); editor.ReuseSelectedDetail();
        var history = History(new TaxRatePeriod("Standard", TaxDay, TaxDay, 10), new("ReducedFood", TaxDay, TaxDay, 0));
        var before = JsonSerializer.Serialize(editor.Groups); var draft = editor.Draft; var draftRate = draft!.Tax; var selected = editor.SelectedGroupKey;
        var mismatch = ReceiptCalculationDisplay.Evaluate(editor, history, TaxDay.AddDays(1), true);
        Assert.Null(mismatch.Amounts); Assert.Equal(2, mismatch.Taxes.Values.Count(v => v == ReceiptTaxValidity.NeedsReselection));
        Assert.Equal(1, mismatch.Taxes.Values.Count(v => v == ReceiptTaxValidity.Valid));
        Assert.Equal(before, JsonSerializer.Serialize(editor.Groups)); Assert.Same(draft, editor.Draft); Assert.Equal(draftRate, editor.Draft!.Tax); Assert.Equal(selected, editor.SelectedGroupKey);
        Assert.Null(ReceiptCalculationDisplay.Evaluate(editor, history, null, false).Amounts);
        Assert.All(ReceiptCalculationDisplay.Evaluate(editor, history, null, false).Taxes.Values.Where(v => v != ReceiptTaxValidity.Valid), v => Assert.Equal(ReceiptTaxValidity.Unknown, v));
    }
    [Fact]
    public void NormalNextDraftUsesCategoryDefaultButReuseKeepsTheActualRate()
    {
        var history = History(new TaxRatePeriod("Standard", DateOnly.MinValue, null, 10));
        var editor = ReceiptEditorState.Create(Header(), (_, date) => new(IncomeExpenseKind.Expense, ReceiptTaxRules.Initial(history, "Standard", DateOnly.FromDateTime(date!.Value))));
        editor.AddCategory(Category); Assert.Equal(ReceiptTaxSelection.Taxed(10), editor.Draft!.Tax);
        Fill(editor); editor.Draft.Tax = ReceiptTaxSelection.Exempt; editor.ApplyDraft();
        Assert.Equal(ReceiptTaxSelection.Taxed(10), editor.Draft!.Tax);
        editor.SelectDetail(editor.Groups[0].Details[0].Key); editor.ReuseSelectedDetail(); Assert.Equal(ReceiptTaxSelection.Exempt, editor.Draft!.Tax);
    }

    [Fact]
    public void SavedIdentityRevisionAndDirtyFlagsAreStableDuringTaxEvaluation()
    {
        var saved = Saved(); var editor = ReceiptEditorState.Edit(saved, Defaults);
        editor.SelectGroup(editor.Groups[0].Key); editor.SelectDetail(editor.Groups[0].Details[0].Key);
        var before = JsonSerializer.Serialize(editor.PrepareSave(ReceiptSaveKind.Update)); var groupKey = editor.SelectedGroupKey; var detailKey = editor.SelectedDetailKey; var draft = editor.Draft;
        var result = ReceiptCalculationDisplay.Evaluate(editor, History(new TaxRatePeriod("Standard", DateOnly.MinValue, null, 0), new("ReducedFood", DateOnly.MinValue, null, 8)), TaxDay, true);
        Assert.NotNull(result.Amounts); Assert.False(editor.NeedsLeaveConfirmation); Assert.Equal(saved.ReceiptId, editor.ReceiptId); Assert.Equal(saved.Revision, editor.Revision);
        Assert.Equal(before, JsonSerializer.Serialize(editor.PrepareSave(ReceiptSaveKind.Update))); Assert.Equal(groupKey, editor.SelectedGroupKey); Assert.Equal(detailKey, editor.SelectedDetailKey); Assert.Same(draft, editor.Draft);
    }
    [Fact]
    public void ApplyingAnotherQuantityKeepsTheEnteredLineDiscount()
    {
        var editor = AppliedTaxes((200, null));
        var history = History(new TaxRatePeriod("Standard", DateOnly.MinValue, null, 10));
        editor.SelectDetail(editor.Groups[0].Details[0].Key);
        editor.Draft!.DiscountAmount = 100;
        editor.Draft.Quantity = 3;
        editor.ApplyDraft();
        Assert.Equal(500, ReceiptCalculationDisplay.Evaluate(editor, history, TaxDay, true).Amounts!.TotalAmount);

        editor.SelectDetail(editor.Groups[0].Details[0].Key);
        Assert.Equal(100, editor.Draft!.DiscountAmount);
        editor.Draft.Quantity = 2;
        editor.ApplyDraft();
        Assert.Equal(300, ReceiptCalculationDisplay.Evaluate(editor, history, TaxDay, true).Amounts!.TotalAmount);
        editor.SelectDetail(editor.Groups[0].Details[0].Key);
        Assert.Equal(100, editor.Draft!.DiscountAmount);
    }

    [Theory] [InlineData("floor", 3288)] [InlineData("half_up", 3290)]
    public void MixedRatesNullZeroAndDiscountsUseTheSharedFormalResult(string rounding, int total)
    {
        var editor = AppliedTaxes((1503, 10), (19, 8), (1, null), (2, 0)); editor.Header.TaxRoundingMode = rounding == "floor" ? TaxRoundingMode.Floor : TaxRoundingMode.HalfUp;
        editor.SelectDetail(editor.Groups[0].Details[0].Key); editor.Draft!.DiscountAmount = 3; editor.Draft.Quantity = 2; editor.Draft.DiscountRate = 1.1m; editor.ApplyDraft();
        var history = History(new TaxRatePeriod("Standard", DateOnly.MinValue, null, 10), new("ReducedFood", DateOnly.MinValue, null, 8), new("ReducedNewspaper", DateOnly.MinValue, null, 0));
        var result = ReceiptCalculationDisplay.Evaluate(editor, history, TaxDay, true);
        Assert.Equal(total, result.Amounts!.TotalAmount); Assert.Equal(4, result.Amounts.TaxSubtotals.Count);
    }

    [Fact]
    public void SharedCalculationDoesNotRequirePaymentSelectionOrPerformSaveAndDoesNotCorrectEmptyGroups()
    {
        var editor = New(); editor.Header.PaymentMethodId = null; editor.AddCategory(Category); Fill(editor); editor.ApplyDraft();
        var history = History(new TaxRatePeriod("Standard", DateOnly.MinValue, null, 10));
        Assert.NotNull(ReceiptCalculationDisplay.Evaluate(editor, history, TaxDay, true).Amounts); Assert.Null(editor.Header.PaymentMethodId);
        editor.AddCategory(OtherCategory);
        var result = ReceiptCalculationDisplay.Evaluate(editor, history, TaxDay, true);
        Assert.Null(result.Amounts);
        Assert.Equal("groups[1].details", result.Field); Assert.Equal(2, editor.Groups.Count);
    }
}
