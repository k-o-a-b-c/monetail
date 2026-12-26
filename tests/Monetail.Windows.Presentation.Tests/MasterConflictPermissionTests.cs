using Monetail.Domain.Ledgers;
using Monetail.Domain.Masters;
using Monetail.Windows.Client.Transport;
using Monetail.Windows.Presentation.Management;
using Xunit;
using static Monetail.Windows.Presentation.Tests.ManagementTestContext;

namespace Monetail.Windows.Presentation.Tests;

public sealed class MasterConflictPermissionTests
{
    [Theory]
    [InlineData("edit", false)]
    [InlineData("delete", false)]
    [InlineData("order", false)]
    [InlineData("edit", true)]
    [InlineData("delete", true)]
    [InlineData("order", true)]
    public async Task ConfirmedLossEndsTheOldOperationEvenIfAccessReturns(string operation, bool whileReading)
    {
        var a = new CategoryInfo(Guid.NewGuid(), "A", IncomeExpenseKind.Expense, "Standard", null, null, Guid.NewGuid());
        var b = a with { CategoryId = Guid.NewGuid(), Name = "B" };
        var initial = new CategoriesInfo([a, b], Guid.NewGuid(), LedgerRole.Admin);
        var updated = a with { Name = "取得結果", Revision = Guid.NewGuid() };
        var fresh = initial with { Categories = [updated, b], OrderRevision = Guid.NewGuid() };
        Action? duringRead = null;
        using var fixture = new ManagementTestContext(request =>
        {
            if (request.Method != HttpMethod.Get)
                return operation == "order" ? RevisionProblem(new CategoriesOrderInfo(fresh.Categories, fresh.OrderRevision)) : RevisionProblem(updated);
            duringRead?.Invoke();
            return Json(fresh);
        });
        using var vm = new CategoriesManagementViewModel(fixture.Context);
        vm.Apply(initial);
        if (operation == "order")
        {
            vm.OrderCommand.Execute(null);
            vm.SelectedOrder = vm.OrderRows[0];
            vm.MoveDownCommand.Execute(null);
            await vm.SaveOrderCommand.ExecuteAsync(null);
        }
        else
        {
            vm.Selected = vm.Rows[0];
            await (operation == "delete" ? vm.DeleteCommand : vm.EditCommand).ExecuteAsync(null);
            if (operation == "edit")
                vm.Name = "未保存";
            Assert.False(await vm.SaveEditorAsync(null, null));
        }
        Assert.True(vm.ReloadConflictCommand.CanExecute(null));

        void LoseThenRegain()
        {
            fixture.SetPermissions("Viewer", null);
            fixture.SetPermissions("Admin", null);
        }
        if (whileReading)
            duringRead = LoseThenRegain;
        else
            LoseThenRegain();
        await vm.ReloadConflictCommand.ExecuteAsync(null); // CanExecuteを経ない呼出しも阻止する。
        Assert.Same(initial, vm.Info);
        Assert.False(vm.ReloadConflictCommand.CanExecute(null));
        if (operation == "order")
        {
            Assert.True(vm.HasOrderConflict);
            Assert.Equal(initial.OrderRevision, vm.OrderRevision);
            Assert.Equal(new[] { b, a }, vm.OrderRows.Select(r => r.Category));
            Assert.False(vm.SaveOrderCommand.CanExecute(null));
            await vm.SaveOrderCommand.ExecuteAsync(null);
        }
        else
        {
            Assert.True(vm.HasRowConflict);
            Assert.Same(a, vm.Editing);
            Assert.Equal(operation == "edit" ? "未保存" : a.Name, vm.Name);
            Assert.False(await vm.SaveEditorAsync(null, null));
        }
        await vm.ReloadConflictCommand.ExecuteAsync(null);
        Assert.Equal(whileReading ? 2 : 1, fixture.Requests.Count);
    }

    [Fact]
    public async Task RegainingPersonMappingDoesNotReopenAnEditorsLostSelfRename()
    {
        var person = new PersonInfo(Guid.NewGuid(), "本人", null, null, Guid.NewGuid());
        var updated = person with { Name = "取得結果", Revision = Guid.NewGuid() };
        var people = new PeopleInfo([person], person.PersonId, LedgerRole.Editor, Guid.NewGuid());
        using var fixture = new ManagementTestContext(request => request.Method == HttpMethod.Get
            ? Json(people with { People = [updated] }) : RevisionProblem(updated), "Editor", person.PersonId);
        using var vm = new PeopleManagementViewModel(fixture.Context);
        vm.Apply(people);
        vm.Selected = vm.Rows.Single();
        await vm.EditCommand.ExecuteAsync(null);
        vm.Name = "編集中";
        Assert.False(await vm.SaveEditorAsync(null, null));
        fixture.SetPermissions("Editor", null);
        fixture.SetPermissions("Editor", person.PersonId);
        await vm.ReloadConflictCommand.ExecuteAsync(null);
        Assert.Single(fixture.Requests);
        Assert.False(vm.ReloadConflictCommand.CanExecute(null));
        Assert.False(vm.CanSave);
        Assert.Same(person, vm.Editing);
        Assert.Equal("編集中", vm.Name);

        vm.CloseEditor();
        vm.Selected = vm.Rows.Single();
        await vm.EditCommand.ExecuteAsync(null);
        Assert.Equal(new[] { HttpMethod.Patch, HttpMethod.Get }, fixture.Requests.Select(request => request.Method));
        Assert.False(vm.HasRowConflict);
        Assert.Equal(updated, vm.Editing);
        Assert.True(vm.CanSave);
    }

    [Fact]
    public async Task RegainingPaymentOwnerMappingDoesNotReopenTheLostOrder()
    {
        var owner = Guid.NewGuid();
        var a = new PaymentMethodInfo(Guid.NewGuid(), owner, "A", null, null, Guid.NewGuid());
        var b = a with { PaymentMethodId = Guid.NewGuid(), Name = "B" };
        var initial = new PaymentMethodsInfo([a, b], [new(owner, Guid.NewGuid())], owner, LedgerRole.Editor);
        var fresh = initial with { OwnerOrderRevisions = [new(owner, Guid.NewGuid())] };
        var people = new PeopleInfo([new(owner, "本人", null, null, Guid.NewGuid())], owner, LedgerRole.Editor, Guid.NewGuid());
        using var fixture = new ManagementTestContext(request => request.Method == HttpMethod.Put
            ? RevisionProblem(new PaymentMethodOrderInfo(owner, fresh.OwnerOrderRevisions[0].OrderRevision, [a, b]))
            : request.RequestUri!.AbsolutePath.EndsWith("/people", StringComparison.Ordinal) ? Json(people) : Json(fresh), "Editor", owner);
        using var vm = new PaymentMethodsManagementViewModel(fixture.Context);
        vm.Apply(initial);
        vm.OrderCommand.Execute(owner);
        vm.SelectedOrder = vm.OrderRows[0];
        vm.MoveDownCommand.Execute(null);
        await vm.SaveOrderCommand.ExecuteAsync(null);
        fixture.SetPermissions("Editor", null);
        fixture.SetPermissions("Editor", owner);
        await vm.ReloadConflictCommand.ExecuteAsync(null);
        Assert.Single(fixture.Requests);
        Assert.False(vm.ReloadConflictCommand.CanExecute(null));
        Assert.False(vm.SaveOrderCommand.CanExecute(null));
        Assert.Equal(initial.OwnerOrderRevisions[0].OrderRevision, vm.OrderRevision);
        Assert.Equal(new[] { b, a }, vm.OrderRows.Select(row => row.Payment));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task UnconfirmedAccessCanRetryButCannotReloadAfterConfirmedDemotion(bool allowed)
    {
        var row = new CategoryInfo(Guid.NewGuid(), "A", IncomeExpenseKind.Expense, "Standard", null, null, Guid.NewGuid());
        var latest = row with { Name = "確認後", Revision = Guid.NewGuid() };
        var original = new CategoriesInfo([row], Guid.NewGuid(), LedgerRole.Admin);
        using var fixture = new ManagementTestContext(request => request.Method == HttpMethod.Get
            ? Json(original with { Categories = [latest] }) : RevisionProblem(latest));
        using var vm = new CategoriesManagementViewModel(fixture.Context);
        vm.Apply(original);
        vm.Selected = vm.Rows[0];
        await vm.EditCommand.ExecuteAsync(null);
        vm.Name = "編集中";
        Assert.False(await vm.SaveEditorAsync(null, null));
        var context = fixture.Context;
        var cache = context.Api.Masters;
        cache.InvalidateOnMismatch(cache.Capture(), context.LedgerId, default);
        context.RefreshPermissions();
        Assert.Null(context.Permissions);
        Assert.True(vm.HasRowConflict);
        Assert.True(vm.ReloadConflictCommand.CanExecute(null));
        if (!allowed)
            fixture.ConfirmedPermissions = new(LedgerRole.Viewer, null);
        await vm.ReloadConflictCommand.ExecuteAsync(null);
        Assert.Equal(1, fixture.PermissionReads);
        if (!allowed)
        {
            fixture.SetPermissions("Admin", null);
            Assert.False(vm.ReloadConflictCommand.CanExecute(null));
            await vm.ReloadConflictCommand.ExecuteAsync(null);
            Assert.Single(fixture.Requests); // 権限確認GETで降格が確定。業務GETを開始しない。
            Assert.Same(row, vm.Editing);
            Assert.Equal("編集中", vm.Name);
            return;
        }
        Assert.Equal(new[] { HttpMethod.Patch, HttpMethod.Get }, fixture.Requests.Select(r => r.Method));
        Assert.Equal(latest, vm.Editing);
        Assert.True(vm.CanSave);
    }
}
