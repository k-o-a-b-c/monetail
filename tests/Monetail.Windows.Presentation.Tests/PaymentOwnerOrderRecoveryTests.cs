using System.Net;
using System.Text.Json;
using Monetail.Domain.Ledgers;
using Monetail.Windows.Authentication;
using Monetail.Windows.Client.Transport;
using Monetail.Windows.Presentation.Management;
using Xunit;
using static Monetail.Windows.Presentation.Tests.ManagementTestContext;

namespace Monetail.Windows.Presentation.Tests;

public sealed class PaymentOwnerOrderRecoveryTests
{
    private readonly Guid owner = Guid.NewGuid(), revision = Guid.NewGuid();
    private PaymentMethodsInfo Original() => new([
        new(Guid.NewGuid(), owner, "現金", null, null, Guid.NewGuid()),
        new(Guid.NewGuid(), owner, "口座", null, null, Guid.NewGuid())
    ], [new(owner, revision)]);
    private static readonly PeopleInfo Nobody = new([], Guid.NewGuid());
    private static readonly PaymentMethodsInfo NoMethods = new([], []);

    private async Task<Guid[]> EditOrder(PaymentMethodsManagementViewModel model)
    {
        model.Apply(Original());
        await model.OrderCommand.ExecuteAsync(owner);
        model.SelectedOrder = model.OrderRows[0];
        model.MoveDownCommand.Execute(null);
        Assert.True(model.HasOrderChanges);
        return model.OrderRows.Select(r => r.Payment.PaymentMethodId).ToArray();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MissingOwnerRetriesOnlyOutstandingReadsAndNeverRepeatsPut(bool closeBeforeRetry)
    {
        var peopleReads = 0;
        var methodReads = 0;
        using var fixture = new ManagementTestContext(request =>
        {
            if (request.Method == HttpMethod.Put) return IndividualFailure(HttpStatusCode.NotFound);
            Assert.Equal(HttpMethod.Get, request.Method);
            if (request.RequestUri!.AbsolutePath.EndsWith("/people"))
            {
                peopleReads++;
                return Json(Nobody);
            }
            Assert.EndsWith("/payment-methods", request.RequestUri.AbsolutePath);
            return ++methodReads == 1 ? new(HttpStatusCode.BadGateway) : Json(NoMethods);
        });
        using var model = new PaymentMethodsManagementViewModel(fixture.Context);
        var unsaved = await EditOrder(model);
        fixture.FailPermissionCheck = true;
        await model.SaveOrderCommand.ExecuteAsync(null);

        Assert.Equal((1, 0, 0), (fixture.PermissionReads, peopleReads, methodReads));
        Assert.True(model.CanRetryOrderRead);
        Assert.False(model.SaveOrderCommand.CanExecute(null));
        fixture.FailPermissionCheck = false;
        await model.RetryOrderReadCommand.ExecuteAsync(null);
        Assert.Equal((2, 1, 1), (fixture.PermissionReads, peopleReads, methodReads));
        Assert.True(model.CanRetryOrderRead);
        Assert.Equal(unsaved, model.OrderRows.Select(r => r.Payment.PaymentMethodId));
        Assert.Equal(revision, model.OrderRevision);
        if (closeBeforeRetry)
        {
            model.CancelOrderCommand.Execute(null);
            Assert.True(model.HasListRetry);
            Assert.False(string.IsNullOrWhiteSpace(model.ListError));
            Assert.False(model.OrderCommand.CanExecute(owner));
            Assert.False(model.AddCommand.CanExecute(null));
            await model.AddCommand.ExecuteAsync(null);
            Assert.False(model.HasEditor);
            await model.RetryListCommand.ExecuteAsync(null);
        }
        else
        {
            await model.RetryOrderReadCommand.ExecuteAsync(null);
            Assert.False(model.CanRetryOrderRead);
            Assert.Equal(owner, model.OrderOwner);
            Assert.Equal(revision, model.OrderRevision);
            Assert.Equal(unsaved, model.OrderRows.Select(r => r.Payment.PaymentMethodId));
            Assert.False(model.SaveOrderCommand.CanExecute(null));
            Assert.False(model.MoveUpCommand.CanExecute(null));
            await model.SaveOrderCommand.ExecuteAsync(null);
            model.CancelOrderCommand.Execute(null);
        }
        Assert.Equal((2, 1, 2), (fixture.PermissionReads, peopleReads, methodReads));
        Assert.Empty(model.Info!.OwnerOrderRevisions);
        Assert.False(model.HasListRetry);
        Assert.False(model.OrderCommand.CanExecute(owner));
        Assert.Single(fixture.Requests.Where(r => r.Method == HttpMethod.Put));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ClosedOwnerCheckBlocksOnlyThatOwnersWritesUntilBothListsAreConfirmed(bool failPeopleRead)
    {
        var other = Guid.NewGuid();
        var original = Original();
        var otherPayment = original.PaymentMethods[0] with { PaymentMethodId = Guid.NewGuid(), OwnerPersonId = other };
        var payments = new PaymentMethodsInfo([.. original.PaymentMethods, otherPayment],
            [.. original.OwnerOrderRevisions, new(other, Guid.NewGuid())]);
        var people = new PeopleInfo([new(owner, "自分", null, null, Guid.NewGuid()),
            new(other, "家族", null, null, Guid.NewGuid())], Guid.NewGuid());
        var peopleReads = 0;
        var paymentReads = 0;
        using var fixture = new ManagementTestContext(request =>
        {
            if (request.Method == HttpMethod.Put) return IndividualFailure(HttpStatusCode.NotFound);
            if (request.Method == HttpMethod.Post)
            {
                using var body = JsonDocument.Parse(request.Content!.ReadAsStringAsync().GetAwaiter().GetResult());
                Assert.Equal(other, body.RootElement.GetProperty("ownerPersonId").GetGuid());
                var created = otherPayment with { PaymentMethodId = Guid.NewGuid(), Name = "新規" };
                payments = payments with { PaymentMethods = [.. payments.PaymentMethods, created] };
                return Json(payments, HttpStatusCode.Created);
            }
            Assert.Equal(HttpMethod.Get, request.Method);
            if (request.RequestUri!.AbsolutePath.EndsWith("/people"))
                return ++peopleReads == 2 && failPeopleRead ? new(HttpStatusCode.BadGateway) : Json(people);
            Assert.EndsWith("/payment-methods", request.RequestUri.AbsolutePath);
            return ++paymentReads == 2 && !failPeopleRead ? new(HttpStatusCode.BadGateway) : Json(payments);
        });
        using var model = new PaymentMethodsManagementViewModel(fixture.Context);
        await model.LoadAsync(default);
        var previousOwner = model.Owners.Single(row => row.Person.PersonId == owner);
        await model.OrderCommand.ExecuteAsync(owner);
        await model.SaveOrderCommand.ExecuteAsync(null);
        model.CancelOrderCommand.Execute(null);

        Assert.True(model.HasListRetry);
        Assert.False(string.IsNullOrWhiteSpace(model.ListError));
        model.Selected = model.Groups.Single(group => group.OwnerId == owner).First();
        Assert.False(model.OrderCommand.CanExecute(owner));
        Assert.False(model.EditCommand.CanExecute(null));
        Assert.False(model.DeleteCommand.CanExecute(null));
        await model.EditCommand.ExecuteAsync(null);
        await model.DeleteCommand.ExecuteAsync(null);
        Assert.False(model.HasEditor);
        Assert.False(await model.SaveEditorAsync(null, null));

        model.Selected = model.Groups.Single(group => group.OwnerId == other).Single();
        Assert.True(model.OrderCommand.CanExecute(other));
        Assert.True(model.EditCommand.CanExecute(null));
        Assert.True(model.DeleteCommand.CanExecute(null));
        Assert.True(model.AddCommand.CanExecute(null));
        await model.AddCommand.ExecuteAsync(null);
        var allowed = Assert.Single(model.Owners);
        Assert.Equal(other, allowed.Person.PersonId);
        model.Name = "新規";
        model.SelectedOwner = previousOwner;
        Assert.False(model.CanSave);
        Assert.False(await model.SaveEditorAsync(null, null));
        model.SelectedOwner = allowed;
        Assert.True(await model.SaveEditorAsync(null, null));
        model.CloseEditor();
        Assert.True(model.HasListRetry);
        Assert.False(string.IsNullOrWhiteSpace(model.ListError));
        model.Selected = model.Groups.Single(group => group.OwnerId == owner).First();
        Assert.False(model.EditCommand.CanExecute(null));

        Assert.Equal(failPeopleRead ? 5 : 6, fixture.Requests.Count);
        await model.RetryListCommand.ExecuteAsync(null);
        Assert.False(model.HasListRetry);
        model.Selected = model.Groups.Single(group => group.OwnerId == owner).First();
        Assert.True(model.EditCommand.CanExecute(null));
        Assert.True(model.DeleteCommand.CanExecute(null));
        Assert.True(model.OrderCommand.CanExecute(owner));
        await model.AddCommand.ExecuteAsync(null);
        model.SelectedOwner = model.Owners.Single(row => row.Person.PersonId == owner);
        Assert.True(model.CanSave);
        Assert.Equal(failPeopleRead ? (3, 2) : (2, 3), (peopleReads, paymentReads));
        Assert.Equal(7, fixture.Requests.Count);
        Assert.Equal(1, fixture.PermissionReads);
        Assert.Equal(new[] { HttpMethod.Put, HttpMethod.Post },
            fixture.Requests.Where(request => request.Method != HttpMethod.Get).Select(request => request.Method));
    }

    [Fact]
    public async Task LatePeopleReadAfterLeavingOrderCannotStartPaymentReadOrReplaceTheList()
    {
        Action? leave = null;
        using var fixture = new ManagementTestContext(request =>
        {
            if (request.Method == HttpMethod.Put) return IndividualFailure(HttpStatusCode.NotFound);
            Assert.EndsWith("/people", request.RequestUri!.AbsolutePath);
            leave!();
            return Json(Nobody);
        });
        using var model = new PaymentMethodsManagementViewModel(fixture.Context);
        await EditOrder(model);
        var original = model.Info;
        leave = model.Leave;
        await model.SaveOrderCommand.ExecuteAsync(null);
        Assert.False(model.IsOrdering);
        Assert.Same(original, model.Info);
        Assert.True(model.HasListRetry);
        Assert.False(model.OrderCommand.CanExecute(owner));
        Assert.Collection(fixture.Requests, put => Assert.Equal(HttpMethod.Put, put.Method),
            get => Assert.Equal(HttpMethod.Get, get.Method));
    }

    [Fact]
    public async Task DemotedEditorCannotContinueAnAdminOrderRecoveryEvenForOwnMethods()
    {
        using var fixture = new ManagementTestContext(_ => IndividualFailure(HttpStatusCode.NotFound));
        using var model = new PaymentMethodsManagementViewModel(fixture.Context);
        var unsaved = await EditOrder(model);
        fixture.ConfirmedPermissions = new(LedgerRole.Editor, owner);
        await model.SaveOrderCommand.ExecuteAsync(null);

        Assert.Equal(1, fixture.PermissionReads);
        Assert.Equal(HttpMethod.Put, Assert.Single(fixture.Requests).Method);
        Assert.Equal(unsaved, model.OrderRows.Select(r => r.Payment.PaymentMethodId));
        Assert.False(model.SaveOrderCommand.CanExecute(null));
        Assert.False(model.CanRetryOrderRead);
    }

    [Fact]
    public async Task ReauthenticationDuringPermissionReadRecoversWithoutReplayingTheOrder()
    {
        using var fixture = new ManagementTestContext(request => request.Method == HttpMethod.Put
            ? IndividualFailure(HttpStatusCode.NotFound) : request.RequestUri!.AbsolutePath.EndsWith("/people")
                ? Json(Nobody) : Json(NoMethods));
        using var model = new PaymentMethodsManagementViewModel(fixture.Context);
        var unsaved = await EditOrder(model);
        fixture.RejectPermissionAuthentication = true;
        await Assert.ThrowsAsync<AuthenticationContextChangedException>(() => model.SaveOrderCommand.ExecuteAsync(null));
        fixture.RejectPermissionAuthentication = false;
        fixture.RestoreAuthentication();
        await fixture.Context.Api.GetLedgerAsync(fixture.Context.LedgerId);
        await model.ResumeAsync(default);

        Assert.Equal(owner, model.OrderOwner);
        Assert.Equal(revision, model.OrderRevision);
        Assert.Equal(unsaved, model.OrderRows.Select(r => r.Payment.PaymentMethodId));
        Assert.False(model.SaveOrderCommand.CanExecute(null));
        Assert.Empty(model.Info!.OwnerOrderRevisions);
        Assert.Collection(fixture.Requests, put => Assert.Equal(HttpMethod.Put, put.Method),
            get => Assert.EndsWith("/people", get.Path), get => Assert.EndsWith("/payment-methods", get.Path));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task NormalOrderResumeUsesCurrentOwnerNameOrKeepsTheLastKnownName(bool ownerStillExists)
    {
        var original = Original();
        var person = new PersonInfo(owner, "元の名前", null, null, Guid.NewGuid());
        var people = new PeopleInfo([person], Guid.NewGuid());
        var payments = original;
        using var fixture = new ManagementTestContext(request => request.RequestUri!.AbsolutePath.EndsWith("/people")
            ? Json(people) : Json(payments));
        using var model = new PaymentMethodsManagementViewModel(fixture.Context);
        await model.LoadAsync(default);
        await model.OrderCommand.ExecuteAsync(owner);
        Assert.Equal(person.Name, model.OrderOwnerName);
        model.SelectedOrder = model.OrderRows[0];
        model.MoveDownCommand.Execute(null);
        var draft = model.OrderRows.Select(r => r.Payment.PaymentMethodId).ToArray();

        people = ownerStillExists ? new([person with { Name = "復帰時の名前" }], Guid.NewGuid()) : Nobody;
        payments = ownerStillExists ? original : NoMethods;
        fixture.RestoreAuthentication();
        await fixture.Context.Api.GetLedgerAsync(fixture.Context.LedgerId);
        await model.ResumeAsync(default);

        Assert.Equal(ownerStillExists ? "復帰時の名前" : person.Name, model.OrderOwnerName);
        Assert.Equal(owner, model.OrderOwner);
        Assert.Equal(draft, model.OrderRows.Select(r => r.Payment.PaymentMethodId));
        Assert.Equal(ownerStillExists, model.SaveOrderCommand.CanExecute(null));
        Assert.All(fixture.Requests, request => Assert.Equal(HttpMethod.Get, request.Method));
    }

    [Fact]
    public async Task ValuationConflictKeepsTargetAndDraftAndShowsTheReasonBesideTheFlag()
    {
        var target = Original().PaymentMethods[0] with { HasValuation = true };
        using var fixture = new ManagementTestContext(_ => new(HttpStatusCode.Conflict)
        {
            Content = new StringContent("""{"type":"https://github.com/k-o-a-b-c/monetail/blob/main/docs/specs/api/common/errors.md#payment_method_valuation_conflict","title":"競合","status":409,"detail":"内部の文言","field":"hasValuation"}""",
                System.Text.Encoding.UTF8, "application/problem+json")
        });
        using var model = new PaymentMethodsManagementViewModel(fixture.Context);
        model.Apply(new([target], [new(owner, revision)]));
        model.Selected = model.Groups.Single().Single();
        await model.EditCommand.ExecuteAsync(null);
        Assert.True(model.HasValuation);
        model.HasValuation = false;
        model.Name = "編集中";
        Assert.False(await model.SaveEditorAsync(null, null));
        Assert.Same(target, model.Editing);
        Assert.Equal("編集中", model.Name);
        Assert.False(model.HasValuation);
        Assert.False(model.HasRowConflict);
        Assert.False(string.IsNullOrWhiteSpace(model.ValuationError));
        Assert.Null(model.SaveError);
        Assert.Equal(0, fixture.PermissionReads);
        var patch = Assert.Single(fixture.Requests);
        Assert.Equal(HttpMethod.Patch, patch.Method);
        using var body = JsonDocument.Parse(patch.Body!);
        Assert.False(body.RootElement.GetProperty("hasValuation").GetBoolean());
    }
}
