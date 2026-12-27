using System.Net;
using Monetail.Domain.Ledgers;
using Monetail.Domain.Masters;
using Monetail.Windows.Client.Transport;
using Monetail.Windows.Presentation.Management;
using Xunit;
using static Monetail.Windows.Presentation.Tests.ManagementTestContext;

namespace Monetail.Windows.Presentation.Tests;

public sealed class MasterTargetNotFoundTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PersonNotFoundRetriesFailedReadsWithoutChangingTargetOrRepeatingWrite(bool delete)
    {
        var target = new PersonInfo(Guid.NewGuid(), "対象", null, null, Guid.NewGuid());
        var other = target with { PersonId = Guid.NewGuid() }; // 同名の別の人物は元の対象ではない。
        var fresh = new PeopleInfo([other], Guid.NewGuid());
        var reads = 0;
        using var fixture = new ManagementTestContext(request =>
        {
            if (request.Method != HttpMethod.Get)
                return IndividualFailure(HttpStatusCode.NotFound);
            Assert.EndsWith("/people", request.RequestUri!.AbsolutePath);
            return ++reads == 1 ? new(HttpStatusCode.BadGateway) : Json(fresh);
        });
        using var model = new PeopleManagementViewModel(fixture.Context);
        var original = new PeopleInfo([target, other], Guid.NewGuid());
        model.Apply(original);
        model.Selected = model.Rows[0];
        await (delete ? model.DeleteCommand : model.EditCommand).ExecuteAsync(null);
        if (!delete)
            model.Name = "編集中";
        fixture.FailPermissionCheck = true;

        Assert.False(await model.SaveEditorAsync(null, null));
        Assert.Equal(1, fixture.PermissionReads);
        Assert.Equal(0, reads);
        Assert.True(model.CanRetryEditorRead);
        Assert.False(model.CanSave);
        fixture.FailPermissionCheck = false;
        await model.RetryEditorReadAsync(); // 権限は確認できたが、人物一覧が失敗。
        Assert.Equal(2, fixture.PermissionReads);
        Assert.Equal(1, reads);
        Assert.Same(original, model.Info);
        Assert.Same(target, model.Editing);
        Assert.True(model.CanRetryEditorRead);
        Assert.False(await model.SaveEditorAsync(null, null));
        await model.RetryEditorReadAsync(); // 失敗した一覧だけ。
        Assert.Equal(2, fixture.PermissionReads);
        Assert.Equal(2, reads);
        Assert.Equal(fresh.OrderRevision, model.Info!.OrderRevision);
        Assert.Equal(other.PersonId, Assert.Single(model.Rows).Person.PersonId);
        Assert.Null(model.Selected);
        Assert.Same(target, model.Editing);
        Assert.Equal(delete ? "対象" : "編集中", model.Name);
        Assert.False(model.CanSave);
        Assert.False(model.CanRetryEditorRead);
        Assert.False(string.IsNullOrWhiteSpace(model.SaveError));
        Assert.Equal(delete ? HttpMethod.Delete : HttpMethod.Patch, Assert.Single(fixture.Requests.Where(r => r.Method != HttpMethod.Get)).Method);
    }

    [Fact]
    public async Task ClosingEditorWhileTargetListIsReadIgnoresItsLateResult()
    {
        var target = new CategoryInfo(Guid.NewGuid(), "元", IncomeExpenseKind.Expense, "Standard", null, null, Guid.NewGuid());
        var original = new CategoriesInfo([target], Guid.NewGuid());
        Action? close = null;
        using var fixture = new ManagementTestContext(request =>
        {
            if (request.Method != HttpMethod.Get)
                return IndividualFailure(HttpStatusCode.NotFound);
            close!(); // 対象一覧を要求済みだが、応答前に編集画面を閉じる。
            return Json(new CategoriesInfo([], Guid.NewGuid()));
        });
        using var model = new CategoriesManagementViewModel(fixture.Context);
        model.Apply(original);
        model.Selected = model.Rows.Single();
        await model.EditCommand.ExecuteAsync(null);
        close = model.CloseEditor;

        Assert.False(await model.SaveEditorAsync(null, null));
        Assert.Equal(1, fixture.PermissionReads);
        Assert.False(model.HasEditor);
        Assert.Same(original, model.Info);
        Assert.False(string.IsNullOrWhiteSpace(model.ListError));
        Assert.True(model.HasListRetry);
        Assert.False(model.OrderCommand.CanExecute(null));
        Assert.False(model.CanRetryEditorRead);
        Assert.Collection(fixture.Requests, r => Assert.Equal(HttpMethod.Patch, r.Method),
            r => Assert.EndsWith("/categories", r.Path));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task CategoryNotFoundRefreshesOnlyWithConfirmedWriteAccess(bool delete, bool demoted)
    {
        var target = new CategoryInfo(Guid.NewGuid(), "元", IncomeExpenseKind.Expense, "Standard", null, null, Guid.NewGuid());
        var updated = target with { Name = "別の編集結果", Revision = Guid.NewGuid() };
        var fresh = new CategoriesInfo([updated], Guid.NewGuid());
        using var fixture = new ManagementTestContext(request => request.Method == HttpMethod.Get
            ? Json(fresh) : IndividualFailure(HttpStatusCode.NotFound));
        using var model = new CategoriesManagementViewModel(fixture.Context);
        var original = new CategoriesInfo([target], Guid.NewGuid());
        model.Apply(original);
        model.Selected = model.Rows.Single();
        await (delete ? model.DeleteCommand : model.EditCommand).ExecuteAsync(null);
        if (!delete)
            model.Name = "編集中";
        if (demoted)
            fixture.ConfirmedPermissions = new(LedgerRole.Viewer, null);

        Assert.False(await model.SaveEditorAsync(null, null));
        Assert.Equal(1, fixture.PermissionReads);
        Assert.Same(target, model.Editing);
        Assert.Equal(delete ? target.Name : "編集中", model.Name);
        Assert.Equal(!demoted, model.CanSave);
        Assert.False(model.CanRetryEditorRead);
        Assert.Single(fixture.Requests.Where(r => r.Method != HttpMethod.Get));
        var reads = fixture.Requests.Where(r => r.Method == HttpMethod.Get);
        if (demoted)
        {
            Assert.Empty(reads);
            Assert.Same(original, model.Info);
        }
        else
        {
            Assert.EndsWith("/categories", Assert.Single(reads).Path);
            Assert.Equal(fresh.OrderRevision, model.Info!.OrderRevision);
            Assert.Equal(updated.Revision, Assert.Single(model.Rows).Category.Revision);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PaymentNotFoundRefreshesOnlyMethodsAndKeepsOriginalOwnerAndRevision(bool delete)
    {
        var owner = Guid.NewGuid();
        var target = new PaymentMethodInfo(Guid.NewGuid(), owner, "現金", null, null, Guid.NewGuid());
        var latestVersion = Guid.NewGuid();
        var fresh = new PaymentMethodsInfo([], [new(owner, latestVersion)]);
        using var fixture = new ManagementTestContext(request => request.Method == HttpMethod.Get
            ? Json(fresh) : IndividualFailure(HttpStatusCode.NotFound), "Editor", owner);
        using var model = new PaymentMethodsManagementViewModel(fixture.Context);
        model.Apply(new([target], [new(owner, Guid.NewGuid())]));
        model.Selected = model.Groups.Single().Single();
        await (delete ? model.DeleteCommand : model.EditCommand).ExecuteAsync(null);
        if (!delete)
            model.Name = "編集中";

        Assert.False(await model.SaveEditorAsync(null, null));
        Assert.Equal(1, fixture.PermissionReads);
        Assert.Equal(latestVersion, Assert.Single(model.Info!.OwnerOrderRevisions).OrderRevision);
        Assert.Empty(model.Groups);
        Assert.Null(model.Selected);
        Assert.Same(target, model.Editing);
        Assert.Equal(owner, model.ChosenOwner);
        Assert.Equal(delete ? target.Name : "編集中", model.Name);
        Assert.False(model.CanSave);
        Assert.False(await model.SaveEditorAsync(null, null));
        Assert.Collection(fixture.Requests,
            r => Assert.Equal(delete ? HttpMethod.Delete : HttpMethod.Patch, r.Method),
            r =>
            {
                Assert.Equal(HttpMethod.Get, r.Method);
                Assert.EndsWith("/payment-methods", r.Path);
            });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PeopleKeepFailedListCheckAfterClosingEditor(bool delete)
    {
        var target = new PersonInfo(Guid.NewGuid(), "対象", null, null, Guid.NewGuid());
        var other = target with { PersonId = Guid.NewGuid(), Name = "別人" };
        var original = new PeopleInfo([target, other], Guid.NewGuid());
        var fresh = new PeopleInfo([other], Guid.NewGuid());
        var reads = 0;
        using var fixture = new ManagementTestContext(request => request.Method != HttpMethod.Get
            ? IndividualFailure(HttpStatusCode.NotFound)
            : ++reads <= 2 ? new(HttpStatusCode.BadGateway) : Json(fresh));
        using var model = new PeopleManagementViewModel(fixture.Context);
        model.Apply(original);
        model.Selected = model.Rows[0];
        await (delete ? model.DeleteCommand : model.EditCommand).ExecuteAsync(null);
        Assert.False(await model.SaveEditorAsync(null, null));
        model.CloseEditor();
        model.IncludeInactive = true;
        await model.AddCommand.ExecuteAsync(null);
        model.CloseEditor();

        Assert.True(model.HasListRetry);
        Assert.False(string.IsNullOrWhiteSpace(model.ListError));
        Assert.True(model.RetryListCommand.CanExecute(null));
        Assert.Same(original, model.Info);
        model.Selected = model.Rows[0];
        Assert.False(model.EditCommand.CanExecute(null));
        Assert.False(model.DeleteCommand.CanExecute(null));
        Assert.False(model.OrderCommand.CanExecute(null));
        model.Selected = model.Rows[1];
        Assert.True(model.EditCommand.CanExecute(null));
        Assert.Equal(1, reads);
        await model.RetryListCommand.ExecuteAsync(null);
        Assert.True(model.HasListRetry);
        Assert.False(string.IsNullOrWhiteSpace(model.ListError));
        Assert.False(model.OrderCommand.CanExecute(null));
        await model.RetryListCommand.ExecuteAsync(null);
        Assert.False(model.HasListRetry);
        Assert.True(model.OrderCommand.CanExecute(null));
        Assert.Equal(fresh.OrderRevision, model.Info!.OrderRevision);
        Assert.Equal(other.PersonId, Assert.Single(model.Rows).Person.PersonId);
        Assert.Equal(1, fixture.PermissionReads);
        AssertSingleWriteThenList(fixture, delete, "people", 3);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CategoriesRetryOnlyNecessaryReadsFromListAfterClosingEditor(bool delete)
    {
        var target = new CategoryInfo(Guid.NewGuid(), "対象", IncomeExpenseKind.Expense, "Standard", null, null, Guid.NewGuid());
        var other = target with { CategoryId = Guid.NewGuid(), Name = "別科目" };
        var fresh = new CategoriesInfo([other], Guid.NewGuid());
        var reads = 0;
        using var fixture = new ManagementTestContext(request => request.Method != HttpMethod.Get
            ? IndividualFailure(HttpStatusCode.NotFound)
            : ++reads == 1 ? new(HttpStatusCode.BadGateway) : Json(fresh));
        using var model = new CategoriesManagementViewModel(fixture.Context);
        model.Apply(new([target, other], Guid.NewGuid()));
        model.Selected = model.Rows[0];
        await (delete ? model.DeleteCommand : model.EditCommand).ExecuteAsync(null);
        fixture.FailPermissionCheck = true;
        Assert.False(await model.SaveEditorAsync(null, null));
        model.CloseEditor();
        Assert.Equal(1, fixture.PermissionReads);
        Assert.Equal(0, reads);

        Assert.True(model.HasListRetry);
        Assert.False(string.IsNullOrWhiteSpace(model.ListError));
        Assert.True(model.RetryListCommand.CanExecute(null));
        Assert.False(model.OrderCommand.CanExecute(null));
        fixture.FailPermissionCheck = false;
        await model.RetryListCommand.ExecuteAsync(null); // 権限は確認できたが一覧は取得失敗。
        Assert.Equal(2, fixture.PermissionReads);
        Assert.True(model.HasListRetry);
        Assert.False(string.IsNullOrWhiteSpace(model.ListError));
        Assert.False(model.OrderCommand.CanExecute(null));
        model.Selected = model.Rows[0];
        Assert.False(model.EditCommand.CanExecute(null));
        Assert.False(model.DeleteCommand.CanExecute(null));
        model.Selected = model.Rows[1];
        Assert.True(model.EditCommand.CanExecute(null));
        await model.RetryListCommand.ExecuteAsync(null);
        Assert.Equal(2, fixture.PermissionReads);
        Assert.False(model.HasListRetry);
        Assert.True(model.OrderCommand.CanExecute(null));
        Assert.Equal(other.CategoryId, Assert.Single(model.Rows).Category.CategoryId);
        Assert.Equal(fresh.OrderRevision, model.Info!.OrderRevision);
        AssertSingleWriteThenList(fixture, delete, "categories", 2);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PaymentListFailureKeepsOnlyAffectedOwnersOrderDisabled(bool delete)
    {
        var owner = Guid.NewGuid();
        var otherOwner = Guid.NewGuid();
        var target = new PaymentMethodInfo(Guid.NewGuid(), owner, "現金", null, null, Guid.NewGuid());
        var sibling = target with { PaymentMethodId = Guid.NewGuid(), Name = "口座" };
        var other = target with { PaymentMethodId = Guid.NewGuid(), OwnerPersonId = otherOwner };
        var otherRevision = Guid.NewGuid();
        var fresh = new PaymentMethodsInfo([sibling, other], [new(owner, Guid.NewGuid()), new(otherOwner, otherRevision)]);
        var reads = 0;
        using var fixture = new ManagementTestContext(request => request.Method != HttpMethod.Get
            ? IndividualFailure(HttpStatusCode.NotFound)
            : ++reads == 1 ? new(HttpStatusCode.BadGateway) : Json(fresh));
        using var model = new PaymentMethodsManagementViewModel(fixture.Context);
        model.Apply(new([target, sibling, other], [new(owner, Guid.NewGuid()), new(otherOwner, otherRevision)]));
        model.Selected = model.Groups.SelectMany(g => g).Single(r => r.Payment.PaymentMethodId == target.PaymentMethodId);
        await (delete ? model.DeleteCommand : model.EditCommand).ExecuteAsync(null);
        Assert.False(await model.SaveEditorAsync(null, null));
        model.CloseEditor();

        Assert.True(model.HasListRetry);
        Assert.False(string.IsNullOrWhiteSpace(model.ListError));
        model.Selected = model.Groups.SelectMany(g => g).Single(r => r.Payment.PaymentMethodId == target.PaymentMethodId);
        Assert.False(model.EditCommand.CanExecute(null));
        Assert.False(model.DeleteCommand.CanExecute(null));
        model.Selected = model.Groups.SelectMany(g => g).Single(r => r.Payment.PaymentMethodId == sibling.PaymentMethodId);
        Assert.True(model.EditCommand.CanExecute(null));
        Assert.False(model.OrderCommand.CanExecute(owner));
        Assert.True(model.OrderCommand.CanExecute(otherOwner));
        await model.OrderCommand.ExecuteAsync(otherOwner);
        Assert.True(model.IsOrdering);
        model.CancelOrderCommand.Execute(null);
        Assert.True(model.HasListRetry);
        Assert.False(model.OrderCommand.CanExecute(owner));
        await model.RetryListCommand.ExecuteAsync(null);
        Assert.False(model.HasListRetry);
        Assert.True(model.OrderCommand.CanExecute(owner));
        Assert.Equal(new[] { sibling.PaymentMethodId, other.PaymentMethodId }, model.Info!.PaymentMethods.Select(row => row.PaymentMethodId));
        Assert.Equal(fresh.OwnerOrderRevisions[0].OrderRevision, model.Info.OwnerOrderRevisions[0].OrderRevision);
        Assert.Equal(1, fixture.PermissionReads);
        AssertSingleWriteThenList(fixture, delete, "payment-methods", 2);
    }

    private static void AssertSingleWriteThenList(ManagementTestContext fixture, bool delete, string resource, int reads)
    {
        Assert.Equal(reads + 1, fixture.Requests.Count);
        Assert.Equal(delete ? HttpMethod.Delete : HttpMethod.Patch, fixture.Requests[0].Method);
        Assert.All(fixture.Requests.Skip(1), request =>
        {
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.EndsWith("/" + resource, request.Path);
        });
    }
}
