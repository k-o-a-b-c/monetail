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
    [InlineData(true)]
    [InlineData(false)]
    public async Task FailedRefreshOfConflictedRowDoesNotBlockOtherRowsOrOrder(bool retrySameRow)
    {
        var a = new CategoryInfo(Guid.NewGuid(), "A", IncomeExpenseKind.Expense, "Standard", null, null, Guid.NewGuid());
        var b = a with { CategoryId = Guid.NewGuid(), Name = "B" };
        var before = new CategoriesInfo([a, b], Guid.NewGuid(), LedgerRole.Admin);
        var freshA = a with { Name = "最新のA", Revision = Guid.NewGuid() };
        var freshB = b with { Name = "編集後のB", Revision = Guid.NewGuid() };
        var reads = 0;
        using var fixture = new ManagementTestContext(request =>
        {
            if (request.Method == HttpMethod.Get)
                return ++reads == 1 || !retrySameRow ? StoreUnavailable() : Json(before with { Categories = [freshA, b] });
            return request.RequestUri!.AbsolutePath.EndsWith($"/{a.CategoryId:D}", StringComparison.Ordinal)
                ? RevisionProblem(freshA) : Json(before with { Categories = [freshA, freshB] });
        });
        using var vm = new CategoriesManagementViewModel(fixture.Context);
        vm.Apply(before);
        vm.Selected = vm.Rows[0];
        await vm.EditCommand.ExecuteAsync(null);
        Assert.False(await vm.SaveEditorAsync(null, null));
        vm.CloseEditor();
        vm.IncludeInactive = true; // 表示行を再生成しても、競合したAだけは手元の版で編集を開始しない。
        vm.Selected = vm.Rows[0];
        await vm.EditCommand.ExecuteAsync(null);
        Assert.False(vm.HasEditor);
        Assert.NotNull(vm.ListError);
        Assert.Equal(new[] { HttpMethod.Patch, HttpMethod.Get }, fixture.Requests.Select(r => r.Method));

        if (retrySameRow)
        {
            await vm.OrderCommand.ExecuteAsync(null);
            Assert.True(vm.SaveOrderCommand.CanExecute(null));
            vm.CancelOrderCommand.Execute(null);
            Assert.Equal(2, fixture.Requests.Count);
            await vm.EditCommand.ExecuteAsync(null);
            Assert.Equal(new[] { HttpMethod.Patch, HttpMethod.Get, HttpMethod.Get }, fixture.Requests.Select(r => r.Method));
        }
        else
        {
            vm.Selected = vm.Rows[1];
            await vm.EditCommand.ExecuteAsync(null);
            Assert.Same(b, vm.Editing);
            vm.Name = freshB.Name;
            Assert.True(await vm.SaveEditorAsync(null, null));
            vm.CloseEditor();
            vm.Selected = vm.Rows[0];
            await vm.EditCommand.ExecuteAsync(null); // B保存の正規全一覧でAも更新済み。
            Assert.Equal(new[] { HttpMethod.Patch, HttpMethod.Get, HttpMethod.Patch }, fixture.Requests.Select(r => r.Method));
            Assert.EndsWith($"/{b.CategoryId:D}", fixture.Requests[^1].Path);
        }
        Assert.Equal(freshA, vm.Editing);
        Assert.True(vm.CanSave);
        Assert.False(vm.HasRowConflict);
    }

    [Fact]
    public async Task ConflictsOnTwoPeopleInvalidateBothRowsUntilTheNextFullList()
    {
        var a = new PersonInfo(Guid.NewGuid(), "A", null, null, Guid.NewGuid());
        var b = a with { PersonId = Guid.NewGuid(), Name = "B" };
        var old = new PeopleInfo([a, b], null, LedgerRole.Admin, Guid.NewGuid());
        var freshA = a with { Revision = Guid.NewGuid(), Name = "最新のA" };
        var freshB = b with { Revision = Guid.NewGuid(), Name = "最新のB" };
        using var fixture = new ManagementTestContext(request => request.Method == HttpMethod.Get
            ? Json(old with { People = [freshA, freshB] })
            : RevisionProblem(request.RequestUri!.AbsolutePath.EndsWith($"/{a.PersonId:D}", StringComparison.Ordinal) ? freshA : freshB));
        using var vm = new PeopleManagementViewModel(fixture.Context);
        vm.Apply(old);
        foreach (var person in old.People)
        {
            vm.Selected = vm.Rows.Single(r => r.Person.PersonId == person.PersonId);
            await vm.EditCommand.ExecuteAsync(null);
            Assert.Same(person, vm.Editing);
            Assert.False(await vm.SaveEditorAsync(null, null));
            Assert.True(vm.HasRowConflict);
            vm.CloseEditor();
        }
        fixture.SetPermissions("Viewer", null);
        fixture.SetPermissions("Admin", null);
        foreach (var person in new[] { freshA, freshB })
        {
            vm.Selected = vm.Rows.Single(r => r.Person.PersonId == person.PersonId);
            await vm.DeleteCommand.ExecuteAsync(null);
            Assert.Equal(person, vm.Editing);
            Assert.Contains(person.Name, vm.DeleteNotice);
            vm.CloseEditor();
        }
        Assert.Equal(new[] { HttpMethod.Patch, HttpMethod.Patch, HttpMethod.Get }, fixture.Requests.Select(r => r.Method));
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
        var c = a with { PaymentMethodId = Guid.NewGuid(), OwnerPersonId = other, Name = "別人の現金" };
        var before = new PaymentMethodsInfo([a, b, c], [new(owner, version), new(other, version)], owner, LedgerRole.Admin);
        var latest = new PaymentMethodOrderInfo(owner, Guid.NewGuid(), []);
        var newest = before with { PaymentMethods = [b, c], OwnerOrderRevisions = [new(owner, Guid.NewGuid()), new(other, version)] };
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
        var requestsAfterFailure = fixture.Requests.Count;
        vm.Selected = vm.Groups.Single(group => group.OwnerId == owner)[0];
        await vm.EditCommand.ExecuteAsync(null); // 所有者の順序版が競合しても行版は有効。
        Assert.Same(a, vm.Editing);
        vm.CloseEditor();
        await vm.OrderCommand.ExecuteAsync(other);
        Assert.Equal(other, vm.OrderOwner);
        Assert.Equal(c, Assert.Single(vm.OrderRows).Payment);
        Assert.Equal(requestsAfterFailure, fixture.Requests.Count);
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
