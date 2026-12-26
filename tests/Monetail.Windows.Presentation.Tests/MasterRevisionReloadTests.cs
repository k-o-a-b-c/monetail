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
        var other = old with { CategoryId = Guid.NewGuid() }; // 同じ版でも別の対象は止めない。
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
        vm.CloseEditor();
        vm.Selected = vm.Rows[1];
        await vm.EditCommand.ExecuteAsync(null);
        Assert.True(vm.CanSave);
        vm.CloseEditor();
        vm.Selected = vm.Rows[0];
        await vm.DeleteCommand.ExecuteAsync(null);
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
    public async Task AReadOfTheRejectedVersionOrAResponseAfterLeavingCannotReenableTheOldEditor(bool leave)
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
        Assert.False(vm.CanSave);
        Assert.Equal(!leave, vm.HasEditor);
        Assert.Equal(row, vm.Rows.Single().Category);
        if (!leave)
        {
            Assert.True(vm.HasRowConflict);
            Assert.Equal("編集中", vm.Name);
            Assert.Same(row, vm.Editing);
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

    [Fact]
    public async Task SecondRowConflictCannotRestoreAnEarlierRejectedVersion()
    {
        var first = new CategoryInfo(Guid.NewGuid(), "R1", IncomeExpenseKind.Expense, "Standard", null, null, Guid.NewGuid());
        var second = first with { Name = "R2", Revision = Guid.NewGuid() };
        var third = first with { Name = "R3", Revision = Guid.NewGuid() };
        var list = new CategoriesInfo([first], Guid.NewGuid(), LedgerRole.Admin);
        var reads = new Queue<CategoryInfo>([second, first, third]);
        using var fixture = new ManagementTestContext(req => req.Method == HttpMethod.Get
            ? Json(list with { Categories = [reads.Dequeue()] }) : RevisionProblem(third));
        using var vm = new CategoriesManagementViewModel(fixture.Context);
        vm.Apply(list);
        vm.Selected = vm.Rows.Single();
        await vm.EditCommand.ExecuteAsync(null);
        vm.Name = "変更1";
        Assert.False(await vm.SaveEditorAsync(null, null));
        await vm.ReloadConflictCommand.ExecuteAsync(null);
        Assert.Equal(second, vm.Editing);
        vm.Name = "変更2";
        Assert.False(await vm.SaveEditorAsync(null, null));

        var beforeStaleRead = vm.Info;
        await vm.ReloadConflictCommand.ExecuteAsync(null);
        Assert.Same(beforeStaleRead, vm.Info);
        Assert.Equal(second, vm.Editing);
        Assert.Equal("変更2", vm.Name);
        Assert.True(vm.HasRowConflict);
        Assert.True(vm.RecoveryReadOnly);
        Assert.False(vm.CanSave);
        Assert.False(await vm.SaveEditorAsync(null, null));

        await vm.ReloadConflictCommand.ExecuteAsync(null);
        Assert.Equal(third, vm.Editing);
        Assert.Equal(third.Name, vm.Name);
        Assert.True(vm.CanSave);
        Assert.Equal(new[] { HttpMethod.Patch, HttpMethod.Get, HttpMethod.Patch, HttpMethod.Get, HttpMethod.Get },
            fixture.Requests.Select(request => request.Method));
    }

    [Fact]
    public async Task SecondPersonOrderConflictRejectsAnEarlierVersionWithoutDiscardingMoves()
    {
        var a = new PersonInfo(Guid.NewGuid(), "A", null, null, Guid.NewGuid());
        var b = new PersonInfo(Guid.NewGuid(), "B", null, null, Guid.NewGuid());
        var c = new PersonInfo(Guid.NewGuid(), "C", null, null, Guid.NewGuid());
        var first = new PeopleInfo([a, b], null, LedgerRole.Admin, Guid.NewGuid());
        var second = first with { People = [b, c], OrderRevision = Guid.NewGuid() };
        var third = first with { People = [c, a], OrderRevision = Guid.NewGuid() };
        var reads = new Queue<PeopleInfo>([second, first, third]);
        using var fixture = new ManagementTestContext(req => req.Method == HttpMethod.Get
            ? Json(reads.Dequeue()) : RevisionProblem(new PeopleOrderInfo(third.People, third.OrderRevision)));
        using var vm = new PeopleManagementViewModel(fixture.Context);
        vm.Apply(first);
        vm.OrderCommand.Execute(null);
        vm.SelectedOrder = vm.OrderRows[0];
        vm.MoveDownCommand.Execute(null);
        await vm.SaveOrderCommand.ExecuteAsync(null);
        await vm.ReloadConflictCommand.ExecuteAsync(null);
        Assert.Equal(second.OrderRevision, vm.OrderRevision);
        vm.SelectedOrder = vm.OrderRows[0];
        vm.MoveDownCommand.Execute(null);
        await vm.SaveOrderCommand.ExecuteAsync(null);

        var beforeStaleRead = vm.Info;
        await vm.ReloadConflictCommand.ExecuteAsync(null);
        Assert.Same(beforeStaleRead, vm.Info);
        Assert.Equal(second.OrderRevision, vm.OrderRevision);
        Assert.Equal(new[] { c, b }, vm.OrderRows.Select(r => r.Person));
        Assert.True(vm.HasOrderConflict);
        Assert.False(vm.SaveOrderCommand.CanExecute(null));
        Assert.False(vm.MoveUpCommand.CanExecute(null));
        await vm.SaveOrderCommand.ExecuteAsync(null);

        await vm.ReloadConflictCommand.ExecuteAsync(null);
        Assert.Equal(third.OrderRevision, vm.OrderRevision);
        Assert.Equal(third.People, vm.OrderRows.Select(r => r.Person));
        Assert.True(vm.SaveOrderCommand.CanExecute(null));
        Assert.Equal(new[] { HttpMethod.Put, HttpMethod.Get, HttpMethod.Put, HttpMethod.Get, HttpMethod.Get },
            fixture.Requests.Select(request => request.Method));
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
        vm.OrderCommand.Execute(other);
        Assert.True(vm.SaveOrderCommand.CanExecute(null));
        vm.CancelOrderCommand.Execute(null);
        vm.OrderCommand.Execute(owner);
        Assert.True(vm.HasOrderConflict);
        await vm.ReloadConflictCommand.ExecuteAsync(null);
        Assert.False(vm.HasOrderConflict);
        Assert.Equal(newest.OwnerOrderRevisions[0].OrderRevision, vm.OrderRevision);
        Assert.Equal(b, Assert.Single(vm.OrderRows).Payment);
        Assert.True(vm.SaveOrderCommand.CanExecute(null));
        Assert.Equal(new[] { HttpMethod.Put, HttpMethod.Get, HttpMethod.Get, HttpMethod.Get, HttpMethod.Get }, fixture.Requests.Select(request => request.Method));
        Assert.Equal(new[] { "people", "payment-methods", "people", "payment-methods" }, fixture.Requests.Skip(1).Select(request => request.Path.Split('/')[^1]));
    }
}
