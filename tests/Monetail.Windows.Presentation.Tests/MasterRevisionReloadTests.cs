using System.Net;
using Monetail.Domain.Ledgers;
using Monetail.Domain.Masters;
using Monetail.Windows.Client.Transport;
using Monetail.Windows.Presentation.Management;
using Xunit;
using static Monetail.Windows.Presentation.Tests.ManagementTestContext;

namespace Monetail.Windows.Presentation.Tests;

public sealed class MasterRevisionReloadTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DeleteRequiresExplicitReadThenFreshConfirmationOrReturnsToList(bool removed)
    {
        var old = new CategoryInfo(Guid.NewGuid(), "元の科目", IncomeExpenseKind.Expense, "Standard", null, null, Guid.NewGuid());
        var fresh = old with { Name = "取得した科目", Revision = Guid.NewGuid() };
        var other = old with { CategoryId = Guid.NewGuid() };
        var before = new CategoriesInfo([old, other], Guid.NewGuid(), LedgerRole.Admin);
        var after = before with { Categories = removed ? [other] : [fresh, other] };
        var writes = 0;
        var deleteQueries = new List<string>();
        using var fixture = new ManagementTestContext(request =>
        {
            if (request.Method == HttpMethod.Get) return Json(after);
            deleteQueries.Add(request.RequestUri!.Query);
            return ++writes == 1 ? RevisionProblem(fresh with { Name = "競合本文" }) : Json(before with { Categories = [other] });
        });
        using var vm = new CategoriesManagementViewModel(fixture.Context);
        vm.Apply(before);
        vm.Selected = vm.Rows[0];
        await vm.DeleteCommand.ExecuteAsync(null);
        Assert.False(await vm.SaveEditorAsync(null, null));
        Assert.True(vm.HasRowConflict);
        Assert.Same(old, vm.Editing);
        Assert.False(vm.CanSave);
        Assert.False(await vm.SaveEditorAsync(null, null));
        Assert.Single(fixture.Requests);
        await vm.ReloadConflictCommand.ExecuteAsync(null);
        Assert.Equal(new[] { HttpMethod.Delete, HttpMethod.Get }, fixture.Requests.Select(request => request.Method));
        Assert.False(vm.HasRowConflict);
        if (removed)
        {
            Assert.False(vm.HasEditor);
            Assert.Null(vm.Editing);
            Assert.Contains("一覧にありません", vm.ListError);
            Assert.Equal(other, Assert.Single(vm.Rows).Category);
        }
        else
        {
            Assert.True(vm.IsDeleting);
            Assert.Equal(fresh, vm.Editing);
            Assert.Contains(fresh.Name, vm.DeleteNotice);
            Assert.True(await vm.SaveEditorAsync(null, null));
            Assert.Equal(HttpMethod.Delete, fixture.Requests[2].Method);
            Assert.Equal(new[] { $"?revision={old.Revision:D}", $"?revision={fresh.Revision:D}" }, deleteQueries);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExplicitReadInitializesFromTheResponseUnlessTheEditorHasBeenLeft(bool leave)
    {
        var row = new CategoryInfo(Guid.NewGuid(), "元の名前", IncomeExpenseKind.Expense, "Standard", null, null, Guid.NewGuid());
        var old = new CategoriesInfo([row], Guid.NewGuid(), LedgerRole.Admin);
        var fresh = row with { Revision = Guid.NewGuid(), Name = "新しい名前" };
        Action? duringRead = null;
        using var fixture = new ManagementTestContext(request =>
        {
            if (request.Method != HttpMethod.Get) return RevisionProblem(fresh);
            duringRead?.Invoke();
            return Json(leave ? old with { Categories = [fresh] } : old);
        });
        using var vm = new CategoriesManagementViewModel(fixture.Context);
        vm.Apply(old);
        vm.Selected = vm.Rows[0];
        await vm.EditCommand.ExecuteAsync(null);
        vm.Name = "編集中";
        Assert.False(await vm.SaveEditorAsync(null, null));
        if (leave) duringRead = vm.Leave;
        await vm.ReloadConflictCommand.ExecuteAsync(null);
        Assert.Equal(!leave, vm.CanSave);
        Assert.Equal(!leave, vm.HasEditor);
        Assert.Equal(row, vm.Rows.Single().Category);
        Assert.False(vm.HasRowConflict);
        if (!leave)
        {
            Assert.Equal(row.Name, vm.Name);
            Assert.Equal(row, vm.Editing);
        }
        Assert.Equal(new[] { HttpMethod.Patch, HttpMethod.Get }, fixture.Requests.Select(request => request.Method));
    }

    [Fact]
    public async Task LateConflictCannotLockAnEditorOpenedForAnotherRow()
    {
        var first = new CategoryInfo(Guid.NewGuid(), "最初", IncomeExpenseKind.Expense, "Standard", null, null, Guid.NewGuid());
        var second = first with { CategoryId = Guid.NewGuid(), Name = "次の科目" };
        Action? changeEditor = null;
        using var fixture = new ManagementTestContext(_ =>
        {
            changeEditor!();
            return RevisionProblem(first with { Revision = Guid.NewGuid() });
        });
        using var vm = new CategoriesManagementViewModel(fixture.Context);
        vm.Apply(new([first, second], Guid.NewGuid(), LedgerRole.Admin));
        vm.Selected = vm.Rows[0];
        await vm.EditCommand.ExecuteAsync(null);
        changeEditor = () =>
        {
            vm.CloseEditor();
            vm.Selected = vm.Rows[1];
            vm.EditCommand.Execute(null);
        };
        Assert.False(await vm.SaveEditorAsync(null, null));
        Assert.Same(second, vm.Editing);
        Assert.True(vm.CanSave);
        Assert.False(vm.HasRowConflict);
        Assert.Single(fixture.Requests);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OpeningARowAfterCancellingAConflictUsesTheCurrentList(bool anotherRow)
    {
        var first = new CategoryInfo(Guid.NewGuid(), "A", IncomeExpenseKind.Expense, "Standard", null, null, Guid.NewGuid());
        var second = first with { CategoryId = Guid.NewGuid(), Name = "B" };
        var before = new CategoriesInfo([first, second], Guid.NewGuid(), LedgerRole.Admin);
        var selected = anotherRow ? second : first;
        var fresh = selected with { Name = "再取得した科目", Revision = Guid.NewGuid() };
        var reads = 0;
        using var fixture = new ManagementTestContext(request => request.Method != HttpMethod.Get
            ? RevisionProblem(first with { Revision = Guid.NewGuid() }) : ++reads == 1 ? new(HttpStatusCode.BadGateway)
            : Json(before with { Categories = [fresh] }));
        using var vm = new CategoriesManagementViewModel(fixture.Context);
        vm.Apply(before);
        vm.Selected = vm.Rows[0];
        await vm.EditCommand.ExecuteAsync(null);
        Assert.False(await vm.SaveEditorAsync(null, null));
        vm.CloseEditor();
        vm.Selected = vm.Rows.Single(row => row.Category == selected);
        Assert.True(vm.EditCommand.CanExecute(null));
        await vm.EditCommand.ExecuteAsync(null);
        Assert.False(vm.HasEditor);
        Assert.NotNull(vm.ListError);
        await vm.EditCommand.ExecuteAsync(null);
        Assert.Equal(fresh, vm.Editing);
        Assert.True(vm.CanSave);
        Assert.False(vm.HasRowConflict);
        Assert.Equal(new[] { HttpMethod.Patch, HttpMethod.Get, HttpMethod.Get }, fixture.Requests.Select(row => row.Method));
    }

    [Fact]
    public async Task LosingWriteAccessDuringReloadDoesNotInferRemovalOrDiscardTheDraft()
    {
        var row = new CategoryInfo(Guid.NewGuid(), "科目", IncomeExpenseKind.Expense, "Standard", null, null, Guid.NewGuid());
        var original = new CategoriesInfo([row], Guid.NewGuid(), LedgerRole.Admin);
        using var fixture = new ManagementTestContext(request => request.Method == HttpMethod.Get
            ? Json(original with { CurrentRole = LedgerRole.Viewer, Categories = [] })
            : RevisionProblem(row with { Revision = Guid.NewGuid() }));
        using var vm = new CategoriesManagementViewModel(fixture.Context);
        vm.Apply(original);
        vm.Selected = vm.Rows[0];
        await vm.EditCommand.ExecuteAsync(null);
        vm.Name = "未保存";
        Assert.False(await vm.SaveEditorAsync(null, null));
        fixture.ConfirmedPermissions = new(LedgerRole.Viewer, null);
        await vm.ReloadConflictCommand.ExecuteAsync(null);
        Assert.Equal(1, fixture.PermissionReads);
        Assert.True(vm.HasEditor);
        Assert.True(vm.HasRowConflict);
        Assert.False(vm.CanSave);
        Assert.Same(row, vm.Editing);
        Assert.Equal("未保存", vm.Name);
        Assert.Contains("権限", vm.SaveError);
    }

    [Fact]
    public async Task PaymentOrderConflictIsOwnerScopedAndRetriesTheEntireReadWithoutWriting()
    {
        var owner = Guid.NewGuid();
        var other = Guid.NewGuid();
        var people = new PeopleInfo([new(owner, "本人", null, null, Guid.NewGuid()), new(other, "別人", null, null, Guid.NewGuid())],
            owner, LedgerRole.Admin, Guid.NewGuid());
        var a = new PaymentMethodInfo(Guid.NewGuid(), owner, "現金", null, null, Guid.NewGuid());
        var b = a with { PaymentMethodId = Guid.NewGuid(), Name = "銀行" };
        var version = Guid.NewGuid();
        var before = new PaymentMethodsInfo([a, b], [new(owner, version), new(other, version)], owner, LedgerRole.Admin);
        var latest = new PaymentMethodOrderInfo(owner, Guid.NewGuid(), []);
        var newest = before with { PaymentMethods = [b], OwnerOrderRevisions = [new(owner, Guid.NewGuid()), new(other, version)] };
        var reads = 0;
        using var fixture = new ManagementTestContext(request => request.Method == HttpMethod.Put
            ? RevisionProblem(latest) : request.RequestUri!.AbsolutePath.EndsWith("/people", StringComparison.Ordinal)
                ? Json(people) : ++reads == 1 ? new(HttpStatusCode.BadGateway) : Json(newest), person: owner);
        using var vm = new PaymentMethodsManagementViewModel(fixture.Context);
        vm.Apply(before);
        vm.OrderCommand.Execute(owner);
        vm.SelectedOrder = vm.OrderRows[0];
        vm.MoveDownCommand.Execute(null);
        await vm.SaveOrderCommand.ExecuteAsync(null);
        Assert.True(vm.HasOrderConflict);
        Assert.False(vm.MoveUpCommand.CanExecute(null));
        Assert.False(vm.SaveOrderCommand.CanExecute(null));
        await vm.SaveOrderCommand.ExecuteAsync(null);
        Assert.Single(fixture.Requests);
        await vm.ReloadConflictCommand.ExecuteAsync(null);
        Assert.Equal(new[] { b, a }, vm.OrderRows.Select(row => row.Payment));
        Assert.Equal(version, vm.OrderRevision);
        Assert.True(vm.HasOrderConflict);
        vm.CancelOrderCommand.Execute(null);
        await vm.OrderCommand.ExecuteAsync(other);
        Assert.Equal(other, vm.OrderOwner);
        Assert.True(vm.SaveOrderCommand.CanExecute(null));
        vm.CancelOrderCommand.Execute(null);
        await vm.OrderCommand.ExecuteAsync(owner);
        Assert.False(vm.HasOrderConflict);
        Assert.Equal(newest.OwnerOrderRevisions[0].OrderRevision, vm.OrderRevision);
        Assert.Equal(b, Assert.Single(vm.OrderRows).Payment);
        Assert.True(vm.SaveOrderCommand.CanExecute(null));
        Assert.Equal(new[] { HttpMethod.Put, HttpMethod.Get, HttpMethod.Get, HttpMethod.Get, HttpMethod.Get }, fixture.Requests.Select(request => request.Method));
        Assert.Equal(new[] { "people", "payment-methods", "people", "payment-methods" }, fixture.Requests.Skip(1).Select(request => request.Path.Split('/')[^1]));
    }
}
