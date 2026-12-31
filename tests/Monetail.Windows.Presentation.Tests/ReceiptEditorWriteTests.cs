using System.Net;
using System.Net.Http.Json;
using Monetail.Domain.Ledgers;
using Monetail.Domain.Masters;
using Monetail.Domain.Receipts;
using Monetail.Windows.Client.Ledgers;
using Monetail.Windows.Client.Receipts;
using Monetail.Windows.Client.Transport;
using Monetail.Windows.Presentation.Receipts;
using Xunit;

namespace Monetail.Windows.Presentation.Tests;

public sealed class ReceiptEditorWriteTests
{
    private static readonly DateTime At = new(2026, 12, 24, 0, 0, 0);
    private static readonly Guid Person = Guid.NewGuid(), Payment = Guid.NewGuid(), Category = Guid.NewGuid();

    private static ReceiptEditorViewModel Edit(ManagementTestContext fixture)
    {
        var receipt = new ReceiptInfo(Guid.CreateVersion7(), At, "保存店", null, Payment, false,
            TaxInclusionMode.Exclusive, TaxRoundingMode.Floor, null, null, null, Guid.NewGuid(),
            [new(Guid.NewGuid(), Category, null, [new(Guid.NewGuid(), 0, "明細", 10, 1, 0, 0, null,
                ExpenseType.Variable, OccurrenceType.Temporary, null, [Person])])]);
        var editor = ReceiptEditorState.Edit(receipt, (_, _) => new(IncomeExpenseKind.Expense, ReceiptTaxSelection.Exempt));
        var f = fixture.Context;
        var model = new ReceiptEditorViewModel(editor, static () => default)
        {
            TaxHistory = new([]), Context = new(f.Api, f.LedgerId, f.AccountId, f.Origin, f.Token)
        };
        model.Calculate(DateOnly.FromDateTime(At), true);
        return model;
    }

    [Theory]
    [InlineData(false, false, true, false)]
    [InlineData(true, false, false, false)]
    [InlineData(false, true, true, true)]
    [InlineData(true, true, false, true)]
    public void CompletedReceiptInvalidatesOnlyOriginalAndSavedMethodsOnOrBeforeToday(bool reuse, bool savedToday,
        bool includeOld, bool includeNew)
    {
        using var f = new ManagementTestContext(_ => throw new InvalidOperationException());
        var model = Edit(f);
        var newMethod = Guid.NewGuid();
        var target = DateOnly.FromDateTime(At);
        var snapshot = model.PrepareSave(reuse).Snapshot with
        {
            TransactionAt = savedToday ? At : At.AddDays(1), PaymentMethodId = newMethod
        };
        var req = reuse ? ReceiptWriteRequest.Create(f.Context.LedgerId, snapshot) :
            ReceiptWriteRequest.Update(f.Context.LedgerId, model.Editor.ReceiptId!.Value, model.Editor.Revision!.Value, snapshot);
        var completed = new ReceiptWriteCompletion(req, snapshot, null);
        var methods = completed.AffectedEstimates(model.Editor, target).ToArray();
        Assert.Equal(includeOld, methods.Contains(Payment));
        Assert.Equal(includeNew, methods.Contains(newMethod));
        model.PrepareDeleteWrite(f.Context.LedgerId);
        var deleted = new ReceiptWriteCompletion(model.PendingRequest!, null, null);
        Assert.Equal([Payment], deleted.AffectedEstimates(model.Editor, target));
        Assert.Empty(deleted.AffectedEstimates(model.Editor, target.AddDays(-1)));
    }

    [Fact]
    public async Task SuccessfulWriteReturnsTheSerializedShopNameForSearchWithoutChangingTheEditor()
    {
        using var f = new ManagementTestContext(_ => new(HttpStatusCode.NoContent));
        var model = Edit(f);
        model.Editor.Header.ShopName = " 店  ";
        model.PrepareWrite(f.Context.LedgerId, model.PrepareSave(false));
        var result = await model.SendPendingAsync();
        var saved = Assert.IsType<ReceiptSnapshot>(result.Completion!.Snapshot);
        using var body = System.Text.Json.JsonDocument.Parse(Assert.Single(f.Requests).Body!);
        Assert.Equal("店", saved.ShopName);
        Assert.Equal(body.RootElement.GetProperty("shopName").GetString(), saved.ShopName);
        Assert.Equal(" 店  ", model.Editor.Header.ShopName);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ChangedStoreForUpdateOrReuseKeepsSavedPaymentAndTaxButUsesNewLocation(bool reuse)
    {
        using var f = new ManagementTestContext(_ => ManagementTestContext.Json(new
        {
            paymentMethodId = Guid.NewGuid(), shopLocation = "新所在地", taxInclusionMode = "Inclusive", taxRoundingMode = "HalfUp"
        }), person: Person);
        var model = Edit(f);
        Assert.True(await model.ConfirmShopForSaveAsync("保存店", default));
        Assert.Empty(f.Requests);
        Assert.True(await model.ConfirmShopForSaveAsync("新店", default));
        var prepared = model.PrepareSave(reuse);
        Assert.Equal(reuse ? ReceiptSaveKind.ReuseRegistration : ReceiptSaveKind.Update, prepared.Kind);
        Assert.Equal("新所在地", prepared.Snapshot.ShopLocation);
        Assert.Equal(Payment, prepared.Snapshot.PaymentMethodId);
        Assert.Equal(TaxInclusionMode.Exclusive, prepared.Snapshot.TaxInclusionMode);
        Assert.Equal(TaxRoundingMode.Floor, prepared.Snapshot.TaxRoundingMode);
        Assert.EndsWith("/receipts/autofill", Assert.Single(f.Requests).Path);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task UnknownWriteReplaysOriginalIdentityEvenIfOwnerOrMappingChanges(bool delete)
    {
        var calls = 0;
        using var f = new ManagementTestContext(_ => ++calls == 1 ? throw new IOException("synthetic") : new(HttpStatusCode.NoContent));
        var model = Edit(f);
        if (delete)
            model.PrepareDeleteWrite(f.Context.LedgerId);
        else
            model.PrepareWrite(f.Context.LedgerId, model.PrepareSave(false));
        var original = model.PendingRequest!;
        Assert.Null((await model.SendPendingAsync()).Completion);
        Assert.True(model.HasUnknownWrite);
        Assert.True(model.IsReadOnly);
        Assert.False(model.CanDelete);
        Assert.False(model.CanSave);
        Assert.True(model.CanRetryPendingWrite);
        f.SetPermissions("Editor", null);
        model.RefreshPermissions(null);
        Assert.True(model.CanRetryPendingWrite);
        Assert.Single(f.Requests);
        var completed = Assert.IsType<ReceiptWriteCompletion>((await model.SendPendingAsync()).Completion);
        Assert.Same(original, completed.Request);
        Assert.Equal(model.Editor.ReceiptId, completed.SavedId);
        Assert.Equal(delete, completed.Snapshot is null);
        Assert.Null(model.PendingRequest);
        Assert.Equal(2, f.Requests.Count);
        Assert.Equal(f.Requests[0], f.Requests[1]);
        Assert.Equal(0, f.PermissionReads);
    }

    [Fact]
    public async Task Confirmed403AfterUnknownKeepsRequestOnlyForParticipatingWriteRole()
    {
        var calls = 0;
        using var f = new ManagementTestContext(_ => ++calls == 1 ? throw new IOException("synthetic") : new(HttpStatusCode.Forbidden));
        var model = Edit(f);
        model.PrepareDeleteWrite(f.Context.LedgerId);
        var original = model.PendingRequest;
        await model.SendPendingAsync();
        f.ConfirmedPermissions = new(LedgerRole.Editor, null);
        await model.SendPendingAsync();
        Assert.Equal(1, f.PermissionReads);
        Assert.True(model.HasUnknownWrite);
        Assert.Same(original, model.PendingRequest);
        Assert.True(model.CanRetryPendingWrite);
        f.ConfirmedPermissions = new(LedgerRole.Viewer, Person);
        await model.SendPendingAsync();
        Assert.Equal(2, f.PermissionReads);
        Assert.Null(model.PendingRequest);
        Assert.False(model.CanRetryPendingWrite);
        Assert.Contains("結果を確認できません", model.NoticeMessage);
        f.SetPermissions("Admin", Person);
        model.RefreshPermissions(null);
        Assert.True(model.IsReadOnly);
        Assert.False(model.CanRetryPendingWrite);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FailedConfirmationRetriesLedgerOnlyWithoutRepeatingWrite(bool missing)
    {
        using var f = new ManagementTestContext(_ => ManagementTestContext.IndividualFailure(
            missing ? HttpStatusCode.NotFound : HttpStatusCode.Forbidden));
        f.FailPermissionCheck = true;
        var model = Edit(f);
        model.PrepareDeleteWrite(f.Context.LedgerId);
        await model.SendPendingAsync();
        Assert.Equal(1, f.PermissionReads);
        Assert.True(model.NeedsWriteRecovery);
        Assert.True(model.ShowRetryMasters);
        Assert.False(model.HasUnknownWrite);
        Assert.False(model.CanRetryPendingWrite);
        Assert.False(model.IsMissing);
        f.FailPermissionCheck = false;
        Assert.True(await model.LoadRecoveryMastersAsync(default));
        Assert.Equal(2, f.PermissionReads);
        Assert.Single(f.Requests);
        Assert.Equal(missing, model.IsMissing);
        Assert.False(model.ReturnToListOnMissing);
        Assert.Equal(missing, model.IsReadOnly);
        Assert.Null(model.PendingRequest);
    }

    [Fact]
    public async Task RevisionConflictDoesNotReadUntilExplicitReloadAndKeepsOriginalOnFailedRead()
    {
        using var f = new ManagementTestContext(r => r.Method == HttpMethod.Get ? new(HttpStatusCode.InternalServerError) : ManagementTestContext.RevisionProblem());
        var model = Edit(f);
        model.Editor.Header.ShopName = "入力保持";
        var revision = model.Editor.Revision;
        model.PrepareWrite(f.Context.LedgerId, model.PrepareSave(false));
        await model.SendPendingAsync();
        Assert.True(model.CanLoadLatest);
        Assert.True(model.IsReadOnly);
        Assert.Null(model.PendingRequest);
        Assert.Single(f.Requests);
        Assert.Null(await model.ReloadConflictAsync());
        Assert.True(model.CanLoadLatest);
        Assert.Equal("入力保持", model.Editor.Header.ShopName);
        Assert.Equal(revision, model.Editor.Revision);
        Assert.Equal(new[] { HttpMethod.Put, HttpMethod.Get }, f.Requests.Select(r => r.Method));
    }

    [Theory]
    [InlineData("Admin", true)]
    [InlineData("Viewer", false)]
    public async Task MissingDetailAfterConflictHonorsTheConfirmedPermissionBeforeLeaving(string role, bool canLeave)
    {
        using var f = new ManagementTestContext(r => r.Method == HttpMethod.Delete
            ? ManagementTestContext.RevisionProblem() : ManagementTestContext.IndividualFailure(HttpStatusCode.NotFound));
        var model = Edit(f);
        model.Editor.Header.Memo = "元の入力";
        model.PrepareDeleteWrite(f.Context.LedgerId);
        await model.SendPendingAsync();
        f.FailPermissionCheck = true;
        Assert.Null(await model.ReloadConflictAsync());
        Assert.True(model.ShowRetryMasters);
        Assert.False(model.IsMissing);
        Assert.False(model.ReturnToListOnMissing);
        Assert.Equal("元の入力", model.Editor.Header.Memo);
        f.FailPermissionCheck = false;
        f.ConfirmedPermissions = new(Enum.Parse<LedgerRole>(role), Person);
        Assert.True(await model.LoadRecoveryMastersAsync(default));
        Assert.Equal(canLeave, model.ReturnToListOnMissing);
        Assert.True(model.IsReadOnly);
        Assert.Equal(2, f.PermissionReads);
        Assert.Equal(new[] { HttpMethod.Delete, HttpMethod.Get }, f.Requests.Select(r => r.Method));
    }

    [Fact]
    public async Task MasterChangedRefreshesOnlyTheRequiredTaxHistoryAndDoesNotReplay()
    {
        const string field = "groups[0].details[0].taxRate";
        using var f = new ManagementTestContext(r => r.Method == HttpMethod.Put
            ? new(HttpStatusCode.BadRequest)
            {
                Content = JsonContent.Create(new { type = "https://github.com/k-o-a-b-c/monetail/blob/main/docs/specs/api/common/errors.md#master_changed",
                    status = 400, title = "変更", detail = "参照変更", field }, mediaType: new("application/problem+json"))
            }
            : ManagementTestContext.Json(new { rates = Array.Empty<object>() }));
        var model = Edit(f);
        var editor = model.Editor;
        model.PrepareWrite(f.Context.LedgerId, model.PrepareSave(false));
        var result = await model.SendPendingAsync();
        Assert.True(result.RefreshMasters);
        Assert.Equal(field, result.Field);
        Assert.True(model.IsReadOnly);
        Assert.Single(f.Requests);
        Assert.True(await model.LoadRecoveryMastersAsync(default));
        Assert.Same(editor, model.Editor);
        Assert.Null(model.PendingRequest);
        Assert.False(model.IsReadOnly);
        Assert.Equal(2, f.Requests.Count);
        Assert.Equal("/tax-rates", f.Requests[1].Path);
        Assert.Equal(0, f.PermissionReads);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Confirmed401KeepsOriginalWriteButDoesNotSendDuringLogin(bool previouslyUnknown)
    {
        var calls = 0;
        using var f = new ManagementTestContext(_ =>
            previouslyUnknown && ++calls == 1 ? throw new IOException("synthetic") : new(HttpStatusCode.Unauthorized))
        { RejectPermissionAuthentication = true };
        var model = Edit(f);
        model.AuthenticationRequired += model.SuspendForAuthentication;
        model.PrepareDeleteWrite(f.Context.LedgerId);
        var request = model.PendingRequest;
        if (previouslyUnknown)
            await model.SendPendingAsync();
        await model.SendPendingAsync();
        Assert.True(model.AwaitingLogin);
        Assert.Equal(previouslyUnknown, model.HasUnknownWrite);
        Assert.Same(request, model.PendingRequest);
        Assert.False(model.CanRetryPendingWrite);
        Assert.False(model.CanDelete);
        var attempts = f.Requests.Count;
        Assert.Null((await model.SendPendingAsync()).Completion);
        Assert.Equal(attempts, f.Requests.Count);
        Assert.Equal(0, f.PermissionReads);
    }

    [Theory]
    [InlineData(422)]
    [InlineData(429)]
    [InlineData(415)]
    [InlineData(413)]
    [InlineData(503)]
    public async Task RefusalOnReplayDoesNotClaimThatThePreviousWriteFailed(int code)
    {
        var calls = 0;
        using var f = new ManagementTestContext(_ => ++calls == 1 ? throw new IOException("synthetic") : code switch
        {
            422 => new(HttpStatusCode.UnprocessableEntity) { Content = JsonContent.Create(new
            {
                type = "https://github.com/k-o-a-b-c/monetail/blob/main/docs/specs/api/common/errors.md#request_conflict",
                status = 422, title = "要求競合", detail = "確認してください。"
            }, mediaType: new("application/problem+json")) },
            503 => ManagementTestContext.StoreUnavailable(),
            _ => new((HttpStatusCode)code)
        });
        var model = Edit(f);
        model.PrepareWrite(f.Context.LedgerId, model.PrepareSave(false));
        var original = model.PendingRequest;
        await model.SendPendingAsync();
        await model.SendPendingAsync();
        Assert.True(model.IsReadOnly);
        Assert.False(model.CanDelete);
        Assert.False(model.CanLoadLatest);
        Assert.Equal(2, f.Requests.Count);
        Assert.Equal(f.Requests[0], f.Requests[1]);
        Assert.Equal(code != 422 && code != 413, model.CanRetryPendingWrite);
        if (code == 422)
        {
            Assert.Null(model.PendingRequest);
            Assert.Contains("前回の保存結果を確認できません", model.NoticeMessage);
        }
        else
        {
            Assert.Same(original, model.PendingRequest);
            Assert.True(model.HasUnknownWrite);
            Assert.Contains("未確認", model.NoticeMessage);
        }
    }

    [Fact]
    public async Task OversizeRejectsSameBodyButAllowsASmallerNewSave()
    {
        using var f = new ManagementTestContext(_ => new(HttpStatusCode.RequestEntityTooLarge));
        var model = Edit(f);
        model.Editor.Header.ShopName = "保存する店舗";
        model.PrepareWrite(f.Context.LedgerId, model.PrepareSave(false));
        var original = model.PendingRequest!;
        await model.SendPendingAsync();
        Assert.Null(model.PendingRequest);
        Assert.False(model.CanSave);
        Assert.Throws<ReceiptInputException>(() => model.PrepareSave(false));
        model.Editor.Header.ShopName = "店";
        model.Calculate(DateOnly.FromDateTime(At), true);
        Assert.True(model.CanSave);
        model.PrepareWrite(f.Context.LedgerId, model.PrepareSave(false));
        Assert.NotEqual(original.RequestId, model.PendingRequest!.RequestId);
        Assert.True(model.PendingRequest.BodyByteCount < original.BodyByteCount);
        Assert.Single(f.Requests);
    }
}
