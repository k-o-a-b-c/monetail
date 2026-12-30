using Monetail.Domain.Receipts;
using Monetail.Domain.Masters;
using Monetail.Domain.Ledgers;
using Monetail.Windows.Client.Ledgers;
using Monetail.Windows.Client.Receipts;
using Monetail.Windows.Client.Transport;
using Monetail.Windows.Presentation.Receipts;
using Xunit;

namespace Monetail.Windows.Presentation.Tests;

public sealed class ReceiptEditorDetailsViewModelTests
{
    private static readonly Guid Category = Guid.Parse("00000000-0000-4000-8000-000000000002");
    private static readonly Guid OtherCategory = Guid.Parse("00000000-0000-4000-8000-000000000001");
    private static readonly Guid Person = Guid.NewGuid();
    private static readonly DateTime At = new(2026, 11, 19, 12, 0, 0);
    private static readonly CategoriesInfo Categories = new([
        new(Category, "食費", IncomeExpenseKind.Expense, "Standard", null, null, Guid.NewGuid()),
        new(OtherCategory, "給料", IncomeExpenseKind.Income, "Exempt", null, null, Guid.NewGuid())], Guid.NewGuid());
    private static ReceiptEditorViewModel Create()
    {
        var editor = ReceiptEditorState.Create(new()
        {
            TransactionAt = At,
            TaxInclusionMode = TaxInclusionMode.Exclusive,
            TaxRoundingMode = TaxRoundingMode.Floor
        },
            (category, _) => new(category == Category ? IncomeExpenseKind.Expense : IncomeExpenseKind.Income, ReceiptTaxSelection.Exempt));
        var model = new ReceiptEditorViewModel(editor, () => new(false, "", false),
            () => (new PeopleInfo([new(Person, "本人", null, null, Guid.NewGuid())], Guid.NewGuid()), null, Categories, new PeoplePermissions(LedgerRole.Admin, Person)))
        {
            TaxHistory = new([])
        };
        model.RebuildGroups();
        return model;
    }
    private static async Task Add(ReceiptEditorViewModel model, Guid? category = null) =>
        await model.TransitionCommand.ExecuteAsync(new ReceiptEditTransition(ReceiptTransitionKind.AddGroup, CategoryId: category ?? Category));
    private static void Fill(ReceiptEditorViewModel model, string name = "明細", string price = "100")
    {
        var input = Assert.IsType<ReceiptDetailInput>(model.DetailInput);
        input.Values.Name = name;
        input.UnitPrice = price;
        model.SynchronizeDetail();
    }
    [Fact]
    public async Task CategoryChoicesAndGroupsUseMasterArrayOrderInsteadOfIdOrInsertionOrder()
    {
        var model = Create();
        Assert.Equal(new Guid?[] { Category, OtherCategory }, model.CategoryChoices().Select(choice => choice.Id));
        await Add(model, OtherCategory);
        Assert.Equal(Category, Assert.Single(model.CategoryChoices()).Id);
        await Add(model, Category);
        Assert.Empty(model.CategoryChoices());
        Assert.Equal(new[] { Category, OtherCategory }, model.Groups.Select(row => row.CategoryId));
        Assert.Equal(Category, model.SelectedGroup!.CategoryId);
    }

    [Fact]
    public async Task SelectionAndProjectionUseOnlyEditorKeysAndExistingInput()
    {
        var model = Create();
        await Add(model);
        var group = Assert.Single(model.Editor.Groups);
        Assert.Equal(group.Key, model.SelectedGroup!.Key);
        Assert.Null(model.SelectedDetail);
        Assert.True(model.CanApply);
        Assert.False(model.CanAddCategory(Category));
        Assert.Equal("食費", model.SelectedGroup.Name);
        Assert.Equal("給料", Assert.Single(model.CategoryChoices()).ToString());
        Fill(model);
        var draft = model.Editor.Draft;
        var source = model.DetailInput;
        Assert.Same(source, model.DetailInput);
        model.Calculate(new(2026, 11, 19), true);
        Assert.Same(draft, model.Editor.Draft);
        Assert.True(model.ApplyDetail());
        Assert.Null(model.Editor.SelectedDetailKey);
        Assert.Equal(100, Assert.Single(model.Editor.SelectedGroup!.Details).Values.UnitPrice);
        Assert.Null(model.Editor.SelectedGroup.Details[0].DetailId);
    }
    [Theory]
    [InlineData(ReceiptDraftChoice.Stay)]
    [InlineData(ReceiptDraftChoice.DiscardAndMove)]
    public async Task TwoChoicesPreserveOrDiscardOnlyTheOriginalDraft(ReceiptDraftChoice choice)
    {
        var model = Create();
        await Add(model);
        var first = model.Editor.SelectedGroup!;
        Fill(model, "保持する下書き");
        var input = model.DetailInput;
        model.SetGroupMemo("残す科目メモ");
        model.ConfirmationRequested += _ => Task.FromResult(choice);
        await Add(model, OtherCategory);
        Assert.Equal("残す科目メモ", first.Memo);
        Assert.Null(model.Editor.PendingTransition);
        if (choice == ReceiptDraftChoice.Stay)
        {
            Assert.Single(model.Editor.Groups);
            Assert.Same(input, model.DetailInput);
            Assert.Equal(first.Key, model.Editor.SelectedGroupKey);
            Assert.Equal("保持する下書き", input!.Values.Name);
        }
        else
        {
            Assert.Equal(2, model.Editor.Groups.Count);
            Assert.Equal(OtherCategory, model.Editor.SelectedGroup!.CategoryId);
            Assert.NotSame(input, model.DetailInput);
        }
        Assert.Empty(first.Details);
    }
    [Fact]
    public async Task InvalidRawInputCannotMoveAndNoConfirmationResultDestroysIt()
    {
        var model = Create();
        await Add(model);
        Fill(model, price: "123x");
        var input = model.DetailInput;
        var key = model.Editor.SelectedGroupKey;
        model.ConfirmationRequested += _ => Task.FromResult(ReceiptDraftChoice.Stay);
        await Add(model, OtherCategory);
        Assert.Same(input, model.DetailInput);
        Assert.Equal("123x", input!.UnitPrice);
        Assert.Equal(key, model.Editor.SelectedGroupKey);
        Assert.Single(model.Editor.Groups);
        Assert.Empty(model.Editor.SelectedGroup!.Details);
        Assert.NotEmpty(model.Calculate(new(2026, 11, 19), true).InputError);
    }
    [Fact]
    public async Task TransitionRunningIsDerivedFromTheCommandAndDoesNotStoreAnotherTarget()
    {
        var model = Create();
        await Add(model);
        Fill(model);
        var gate = new TaskCompletionSource<ReceiptDraftChoice>(TaskCreationOptions.RunContinuationsAsynchronously);
        model.ConfirmationRequested += _ => gate.Task;
        var key = model.Editor.SelectedGroupKey;
        var input = model.DetailInput;
        // コマンドの完了通知はawaitの継続と並行する場合がある。
        var changes = new System.Collections.Concurrent.ConcurrentQueue<string?>();
        model.PropertyChanged += (_, args) => changes.Enqueue(args.PropertyName);
        var running = model.TransitionCommand.ExecuteAsync(new ReceiptEditTransition(ReceiptTransitionKind.AddGroup, CategoryId: OtherCategory));
        Assert.True(model.IsTransitioning);
        Assert.False(model.TransitionCommand.CanExecute(new ReceiptEditTransition(ReceiptTransitionKind.AddGroup, CategoryId: OtherCategory)));
        Assert.Same(input, model.DetailInput);
        Assert.Equal(key, model.Editor.SelectedGroupKey);
        Assert.Null(model.Editor.PendingTransition);
        Assert.False(model.ApplyDetail());
        gate.SetResult(ReceiptDraftChoice.Stay);
        await running;
        Assert.False(model.IsTransitioning);
        Assert.Same(input, model.DetailInput);
        Assert.Contains(nameof(model.IsTransitioning), changes);
    }
    [Fact]
    public async Task DetailSelectionReusesRowsAndUnchangedReselectionNeedsNoPrompt()
    {
        var model = Create();
        await Add(model);
        Fill(model);
        Assert.True(model.ApplyDetail());
        var row = model.Details[0];
        var prompts = 0;
        model.ConfirmationRequested += _ =>
        {
            prompts++;
            return Task.FromResult(ReceiptDraftChoice.Stay);
        };
        var observedInput = false;
        model.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(model.DetailInput))
            {
                Assert.Equal(row.Key, model.SelectedDetail?.Key);
                Assert.Equal("明細", model.DetailInput?.Values.Name);
                observedInput = true;
            }
        };
        await model.TransitionCommand.ExecuteAsync(new ReceiptEditTransition(ReceiptTransitionKind.SelectDetail, DetailKey: row.Key));
        Assert.True(observedInput);
        Assert.Same(row, model.SelectedDetail);
        Assert.Same(row, model.Details[0]);
        Assert.Equal(0, prompts);
        Assert.Equal("更新", model.ApplyText);
        var input = model.DetailInput;
        await model.TransitionCommand.ExecuteAsync(new ReceiptEditTransition(ReceiptTransitionKind.SelectDetail, DetailKey: row.Key));
        Assert.Same(input, model.DetailInput);
        Assert.Equal(0, prompts);
    }
    [Fact]
    public async Task ReuseAndMoveKeepRawInputWhileDeleteClearsSelectionAndCannotDeleteAnotherRow()
    {
        var model = Create();
        await Add(model);
        Fill(model, "先頭");
        Assert.True(model.ApplyDetail());
        Fill(model, "次");
        Assert.True(model.ApplyDetail());
        var first = model.Details[0].Key;
        await model.TransitionCommand.ExecuteAsync(new ReceiptEditTransition(ReceiptTransitionKind.SelectDetail, DetailKey: first));
        var input = model.DetailInput!;
        input.UnitPrice = "不正文字列";
        model.MoveDetail(1);
        Assert.Same(input, model.DetailInput);
        Assert.Equal(first, model.Editor.SelectedDetailKey);
        Assert.Equal(first, model.Details[1].Key);
        model.ReuseDetail();
        Assert.Same(input, model.DetailInput);
        Assert.Equal("不正文字列", input.UnitPrice);
        Assert.Null(model.Editor.SelectedDetailKey);
        Assert.Equal(2, model.Details.Length);
        model.ConfirmationRequested += _ => Task.FromResult(ReceiptDraftChoice.DiscardAndMove);
        await model.TransitionCommand.ExecuteAsync(new ReceiptEditTransition(ReceiptTransitionKind.SelectDetail, DetailKey: first));
        Assert.True(model.DeleteDetail());
        Assert.Null(model.Editor.SelectedDetailKey);
        Assert.False(model.DeleteDetail());
        Assert.Single(model.Editor.SelectedGroup!.Details);
    }
    [Theory]
    [InlineData(ReceiptDraftChoice.Stay)]
    [InlineData(ReceiptDraftChoice.DiscardAndMove)]
    public async Task CategoryDeleteWithDraftUsesOnlyOneConfirmation(ReceiptDraftChoice choice)
    {
        var model = Create();
        await Add(model);
        Fill(model);
        var prompts = new List<ReceiptEditorConfirmation>();
        model.ConfirmationRequested += kind =>
        {
            prompts.Add(kind);
            return Task.FromResult(choice);
        };
        await model.TransitionCommand.ExecuteAsync(new ReceiptEditTransition(ReceiptTransitionKind.RemoveGroup));
        Assert.Equal(new[] { ReceiptEditorConfirmation.RemoveCategoryWithUnapplied }, prompts);
        if (choice == ReceiptDraftChoice.Stay)
        {
            Assert.Empty(Assert.Single(model.Editor.Groups).Details);
            Assert.Equal("明細", model.DetailInput!.Values.Name);
        }
        else
            Assert.Empty(model.Editor.Groups);
        Assert.Null(model.Editor.SelectedDetailKey);
    }
    [Fact]
    public async Task PeopleAndTaxWarningsComeFromExistingInputAndNeverChangeIt()
    {
        var model = Create();
        await Add(model);
        var input = model.DetailInput!;
        var missing = Guid.NewGuid();
        input.Values.PersonIds.Add(missing);
        input.Values.Tax = ReceiptTaxSelection.Taxed(0m);
        input.UnitPrice = "bad";
        var result = model.Calculate(new(2026, 11, 19), true);
        Assert.Contains("再選択", result.TaxWarning);
        Assert.NotEmpty(result.InputError);
        Assert.Equal(new[] { Person, missing }, model.PeopleChoices().Select(p => p.Id));
        Assert.Equal("bad", input.UnitPrice);
        Assert.Equal(0m, input.Values.Tax.Rate);
        Assert.Contains(model.TaxChoices(new(2026, 11, 19)), c => c.Tax == ReceiptTaxSelection.Taxed(0m));
        Assert.Contains(model.TaxChoices(new(2026, 11, 19)), c => c.Tax == ReceiptTaxSelection.Exempt);
    }
    [Fact]
    public async Task DiscardReleasesDetailAndProjectionReferencesWithoutMutatingTheOriginalRows()
    {
        var model = Create();
        await Add(model);
        Fill(model);
        Assert.True(model.ApplyDetail());
        var group = model.Editor.SelectedGroup;
        model.Discard();
        model.Discard();
        Assert.Null(model.DetailInput);
        Assert.Null(model.TaxHistory);
        Assert.Empty(model.Groups);
        Assert.Empty(model.Details);
        Assert.Single(group!.Details);
    }
}
