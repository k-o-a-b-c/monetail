using Monetail.Domain.Masters;
using Monetail.Domain.Receipts;
using Monetail.Domain.Ledgers;
using Monetail.Windows.Authentication;
using System.Net;
using System.Net.Http.Json;
using Monetail.Windows.Client;
using Monetail.Windows.Client.Ledgers;
using Monetail.Windows.Client.Receipts;
using Monetail.Windows.Client.Transfers;
using Monetail.Windows.Client.Transport;
using Monetail.Windows.Presentation.Receipts;
using Monetail.Windows.Presentation.Records;
using Monetail.Windows.Presentation.Transfers;
using Xunit;

namespace Monetail.Windows.Presentation.Tests;

public sealed partial class RecordEditorLifecycleTests
{
    [Theory]
    [InlineData(TransferWriteOperation.Create)]
    [InlineData(TransferWriteOperation.Update)]
    [InlineData(TransferWriteOperation.Delete)]
    public async Task WriteCompletionUsesTheOriginalRequestAndDoesNotFetchDetails(TransferWriteOperation operation)
    {
        using var f = new Fixture();
        var model = f.Transfer();
        if (operation == TransferWriteOperation.Delete)
            model.PrepareDeleteWrite(f.Context.LedgerId);
        else
            model.PrepareWrite(f.Context.LedgerId, model.PrepareSave(operation == TransferWriteOperation.Create));
        var request = model.PendingRequest;
        var snapshot = model.PendingSnapshot;
        var result = await model.SendPendingAsync();
        Assert.NotNull(result.Completion);
        Assert.Same(request, result.Completion.Request);
        Assert.Same(snapshot, result.Completion.Snapshot);
        Assert.Equal(operation, result.Completion.Request.Operation);
        Assert.Null(model.PendingRequest);
        Assert.False(model.IsSending);
        var write = Assert.Single(f.Writes);
        if (operation == TransferWriteOperation.Delete)
            Assert.Equal($"?revision={result.Completion.Request.Revision:D}\n\"{result.Completion.Request.RequestId:D}\"", write);
        Assert.Empty(f.Reads);
    }

    [Fact]
    public async Task UnknownResultKeepsTheSameRequestUntilExplicitRetry()
    {
        using var f = new Fixture();
        var count = 0;
        f.Write = _ => ++count == 1 ? throw new HttpRequestException("cut") : new(HttpStatusCode.NoContent);
        var model = f.Transfer();
        model.PrepareWrite(f.Context.LedgerId, model.PrepareSave(false));
        var request = model.PendingRequest;
        var snapshot = model.PendingSnapshot;
        Assert.Null((await model.SendPendingAsync()).Completion);
        Assert.Same(request, model.PendingRequest);
        Assert.Same(snapshot, model.PendingSnapshot);
        Assert.True(model.HasUnknownWrite);
        Assert.True(model.CanRetryPendingWrite);
        Assert.False(model.SaveCommand.CanExecute(null));
        Assert.Single(f.Writes);
        var result = await model.SendPendingAsync();
        Assert.Same(request, result.Completion!.Request);
        Assert.Equal(2, f.Writes.Count);
        Assert.Equal(f.Writes[0], f.Writes[1]);
        Assert.Empty(f.Reads);
    }

    [Theory]
    [InlineData(413, false)]
    [InlineData(415, false)]
    [InlineData(413, true)]
    [InlineData(415, true)]
    public async Task TransferBoundaryRefusalPreservesDraftAndNeverReplacesAnUnknownWrite(int status, bool previouslyUnknown)
    {
        using var f = new Fixture();
        var model = f.Transfer();
        model.Editor.Draft.Name = "長い振替名";
        model.PrepareWrite(f.Context.LedgerId, model.PrepareSave(false));
        var request = Assert.IsType<TransferWriteRequest>(model.PendingRequest);
        var snapshot = model.PendingSnapshot;
        if (previouslyUnknown)
        {
            f.Write = _ => throw new HttpRequestException("cut");
            Assert.Null((await model.SendPendingAsync()).Completion);
        }
        f.Write = _ => new((HttpStatusCode)status);
        Assert.Null((await model.SendPendingAsync()).Completion);
        Assert.Equal("長い振替名", model.Editor.Draft.Name);
        Assert.Equal(request.Revision, model.Editor.Revision);
        Assert.Contains(status == 413 ? "上限" : "形式", model.NoticeMessage);
        if (previouslyUnknown)
        {
            Assert.True(model.IsFrozen);
            Assert.Same(request, model.PendingRequest);
            Assert.Same(snapshot, model.PendingSnapshot);
            Assert.Contains("未確認", model.NoticeMessage);
            Assert.Equal(status != 413, model.RetryWriteCommand.CanExecute(null));
            if (status == 413)
                Assert.Null((await model.SendPendingAsync()).Completion);
            Assert.Equal(2, f.Writes.Count);
            Assert.Equal(f.Writes[0], f.Writes[1]);
        }
        else
        {
            Assert.False(model.IsFrozen);
            Assert.Null(model.PendingRequest);
            Assert.Equal(status != 413, model.SaveCommand.CanExecute(null));
            if (status == 413)
            {
                Assert.Throws<TransferInputException>(() => model.PrepareSave(false));
                model.Editor.Draft.Name = "A";
                model.Refresh();
                Assert.True(model.SaveCommand.CanExecute(null));
            }
            Assert.Single(f.Writes);
            f.Write = null;
            model.PrepareWrite(f.Context.LedgerId, model.PrepareSave(false));
            Assert.NotEqual(request.RequestId, model.PendingRequest!.RequestId);
            Assert.NotNull((await model.SendPendingAsync()).Completion);
            Assert.Equal(2, f.Writes.Count);
        }
        Assert.Empty(f.Reads);
    }

    [Fact]
    public async Task MalformedDeleteExtensionKeepsRevisionAndRequestIdUntilExplicitRetry()
    {
        using var f = new Fixture();
        f.Write = _ => f.Writes.Count == 1
            ? new(HttpStatusCode.BadRequest)
            {
                Content = new StringContent("""{"type":"https://github.com/k-o-a-b-c/monetail/blob/main/docs/specs/api/common/errors.md#invalid_input","status":400,"title":"入力不正","detail":"版が不正です。","errors":{"revision":["invalid"]},"extension":{"items":["\uD800"]}}""",
                    System.Text.Encoding.UTF8, "application/problem+json")
            }
            : new(HttpStatusCode.NoContent);
        var model = f.Transfer();
        model.PrepareDeleteWrite(f.Context.LedgerId);
        var request = Assert.IsType<TransferWriteRequest>(model.PendingRequest);

        Assert.Null((await model.SendPendingAsync()).Completion);
        Assert.Same(request, model.PendingRequest);
        Assert.True(model.HasUnknownWrite);
        Assert.True(model.CanRetryPendingWrite);
        Assert.False(model.DeleteCommand.CanExecute(null));
        var firstWrite = Assert.Single(f.Writes);
        Assert.Equal($"?revision={request.Revision:D}\n\"{request.RequestId:D}\"", firstWrite);
        Assert.Empty(f.Reads);

        var retry = await model.SendPendingAsync();
        Assert.Same(request, retry.Completion!.Request);
        Assert.Equal(2, f.Writes.Count);
        Assert.Equal(firstWrite, f.Writes[1]);
        Assert.Null(model.PendingRequest);
        Assert.Empty(f.Reads);
    }

    [Theory]
    [InlineData("revision_conflict", false)] [InlineData("revision_conflict", true)]
    [InlineData("request_conflict", false)] [InlineData("request_conflict", true)]
    public async Task ConflictDoesNotReplaceInputOrRevision(string code, bool previouslyUnknown)
    {
        using var f = new Fixture();
        var model = f.Transfer();
        var revision = model.Editor.Revision;
        model.Editor.Draft.Name = "未保存";
        model.PrepareWrite(f.Context.LedgerId, model.PrepareSave(false));
        var original = model.PendingRequest;
        if (previouslyUnknown)
        {
            f.Write = _ => throw new HttpRequestException("応答なし");
            Assert.Null((await model.SendPendingAsync()).Completion);
            Assert.Same(original, model.PendingRequest);
            Assert.True(model.HasUnknownWrite);
        }
        f.Write = _ => code == "request_conflict"
            ? new(HttpStatusCode.UnprocessableEntity)
            {
                Content = new StringContent("""{"type":"https://github.com/k-o-a-b-c/monetail/blob/main/docs/specs/api/common/errors.md#request_conflict","title":"要求の競合","status":422,"detail":"要求を確認してください。"}""",
                    System.Text.Encoding.UTF8, "application/problem+json")
            }
            : ManagementTestContext.RevisionProblem();
        var result = await model.SendPendingAsync();
        Assert.Null(result.Completion);
        Assert.Equal("未保存", model.Editor.Draft.Name);
        Assert.Equal(revision, model.Editor.Revision);
        Assert.Equal(code == "revision_conflict", model.CanReloadConflict);
        Assert.Equal(code == "request_conflict", model.IsStopped);
        Assert.Null(model.PendingRequest);
        Assert.Equal(previouslyUnknown ? 2 : 1, f.Writes.Count);
        Assert.All(f.Writes, write => Assert.Equal(f.Writes[0], write));
        Assert.Empty(f.Reads);
        if (code == "revision_conflict")
        {
            Assert.False(model.CanSave);
            Assert.False(model.CanDelete);
            Assert.True(model.CanLoadLatest);
            // 明示GETが返した正規の対象を通常初期化する。過去の版の履歴で再読込を妨げない。
            f.TransferGet = () => Fixture.Json(f.Saved);
            Assert.Equal(TransferConflictReloadResult.Reloaded, await model.ReloadConflictAsync());
            Assert.Equal(f.Saved.Revision, model.Editor.Revision);
            Assert.Equal(f.Saved.Name, model.Editor.Draft.Name);
            Assert.False(model.Editor.HasUnsavedChanges);
            Assert.True(model.CanSave);
            Assert.True(model.CanDelete);
            Assert.Equal(previouslyUnknown ? 2 : 1, f.Writes.Count);
            Assert.Single(f.Reads.Where(path => path.EndsWith($"/transfers/{f.Saved.TransferId:D}")));
        }
    }

    [Fact]
    public async Task TransferReopenUsesNormalDetailWithoutConflictHistory()
    {
        using var f = new Fixture();
        var model = Assert.IsType<TransferEditorViewModel>(await TransferEditorViewModel.OpenAsync(f.Context, f.Saved.TransferId, default));
        model.Editor.Draft.Name = "入力中";
        model.PrepareWrite(f.Context.LedgerId, model.PrepareSave(false));
        f.Write = _ => ManagementTestContext.RevisionProblem();
        Assert.Null((await model.SendPendingAsync()).Completion);
        Assert.True(model.CanLoadLatest);
        model.Release();

        var reads = f.Reads.Count;
        var reopened = Assert.IsType<TransferEditorViewModel>(await TransferEditorViewModel.OpenAsync(f.Context, f.Saved.TransferId, default));
        Assert.Equal(reads + 1, f.Reads.Count);
        Assert.Equal(f.Saved.Revision, reopened.Editor.Revision);
        Assert.Equal(f.Saved.Name, reopened.Editor.Draft.Name);
        Assert.False(reopened.Editor.HasUnsavedChanges);
        Assert.False(reopened.CanLoadLatest);
        Assert.True(reopened.CanSave);
        Assert.True(reopened.CanDelete);
        Assert.Single(f.Writes);
    }

    [Theory]
    [InlineData(true)] [InlineData(false)]
    public async Task TransferConflictReloadPreservesInputWhenLatestUsesAnotherPersonsPayment(bool changesFrom)
    {
        using var f = new Fixture();
        f.PaymentRole = "Editor";
        f.IncludeOtherPayment = true;
        var api = f.Context.Api;
        api.Masters.ConfirmPermissions(api.Masters.Capture(), f.Context.LedgerId, new(LedgerRole.Editor, f.Person), default);
        var model = Assert.IsType<TransferEditorViewModel>(await TransferEditorViewModel.OpenAsync(f.Context, f.Saved.TransferId, default));
        Assert.True(model.CanSave);
        model.Editor.Draft.Name = "未保存の入力";
        var latest = f.Saved with
        {
            Revision = Guid.NewGuid(),
            Name = "他人所有",
            FromPaymentMethodId = changesFrom ? f.OtherPayment : f.From,
            ToPaymentMethodId = changesFrom ? f.To : f.OtherPayment
        };
        model.PrepareWrite(f.Context.LedgerId, model.PrepareSave(false));
        f.Write = _ => ManagementTestContext.RevisionProblem();
        var before = f.Reads.Count;
        Assert.Null((await model.SendPendingAsync()).Completion);
        Assert.Equal(before, f.Reads.Count);
        Assert.True(model.CanLoadLatest);
        f.TransferGet = () => Fixture.Json(latest);

        Assert.Equal(TransferConflictReloadResult.Unchanged, await model.ReloadConflictAsync());

        Assert.Equal(TransferReadOnlyReason.Forbidden, model.Editor.ReadOnlyReason);
        Assert.Equal("未保存の入力", model.Editor.Draft.Name);
        Assert.Equal(f.Saved.Revision, model.Editor.Revision);
        Assert.Equal(f.From, model.Editor.Draft.From.PaymentMethodId);
        Assert.Equal(f.To, model.Editor.Draft.To.PaymentMethodId);
        Assert.True(model.Editor.HasUnsavedChanges);
        Assert.False(model.CanSave);
        Assert.False(model.CanDelete);
        Assert.False(model.CanLoadLatest);
        Assert.Null(model.PendingRequest);
        Assert.Single(f.Writes);
        Assert.Equal(before + 1, f.Reads.Count);
        Assert.EndsWith($"/transfers/{f.Saved.TransferId:D}", f.Reads[^1]);
    }

    [Theory]
    [InlineData(true)] [InlineData(false)]
    public async Task TransferConflictReloadRefreshesMissingPaymentBeforeCheckingOwnership(bool changesFrom)
    {
        using var f = new Fixture();
        f.PaymentRole = "Editor";
        var api = f.Context.Api;
        api.Masters.ConfirmPermissions(api.Masters.Capture(), f.Context.LedgerId, new(LedgerRole.Editor, f.Person), default);
        var model = Assert.IsType<TransferEditorViewModel>(await TransferEditorViewModel.OpenAsync(f.Context, f.Saved.TransferId, default));
        // 実画面と同じマスタ更新通知でも、否定済み元行の支払方法で拒否しない。
        api.MastersChanged += (_, ledger, _) =>
            model.UpdateMasters(api.CachedPeople(ledger), api.CachedPayments(ledger));
        model.Editor.Draft.Name = "未保存の入力";
        var latest = f.Saved with
        {
            Revision = Guid.NewGuid(), Name = "本人の新支払方法",
            FromPaymentMethodId = changesFrom ? f.NewPayment : f.From,
            ToPaymentMethodId = changesFrom ? f.To : f.NewPayment
        };
        model.PrepareWrite(f.Context.LedgerId, model.PrepareSave(false));
        f.Write = _ => ManagementTestContext.RevisionProblem();
        var ledgerPath = $"/ledgers/{f.Context.LedgerId:D}";
        var expected = new[] { $"{ledgerPath}/transfers/{f.Saved.TransferId:D}", $"{ledgerPath}/people", $"{ledgerPath}/payment-methods" };
        var reads = f.Reads.Count;
        Assert.Null((await model.SendPendingAsync()).Completion);
        Assert.Equal(reads, f.Reads.Count);
        f.TransferGet = () => Fixture.Json(latest);

        void AssertPreserved()
        {
            Assert.Equal(TransferReadOnlyReason.Conflict, model.Editor.ReadOnlyReason);
            Assert.Equal("未保存の入力", model.Editor.Draft.Name);
            Assert.Equal(f.Saved.Revision, model.Editor.Revision);
            Assert.True(model.CanLoadLatest);
            Assert.False(model.CanSave);
            Assert.False(model.CanDelete);
            Assert.Null(model.PendingRequest);
            Assert.Single(f.Writes);
        }

        // 照合GET失敗でも拒否とは確定しない。
        f.FailPaymentMethods = true;
        Assert.Equal(TransferConflictReloadResult.Unchanged, await model.ReloadConflictAsync());
        AssertPreserved();
        Assert.Equal(expected, f.Reads.Skip(reads));
        reads = f.Reads.Count;
        f.FailPaymentMethods = false;

        // 200の最新マスタにも参照先がなければ、引き続き入力を保持する。
        Assert.Equal(TransferConflictReloadResult.Unchanged, await model.ReloadConflictAsync());
        AssertPreserved();
        Assert.Equal(expected, f.Reads.Skip(reads));
        reads = f.Reads.Count;

        f.IncludeNewPayment = true;
        f.RemovePayment = changesFrom ? f.From : f.To;
        Assert.Equal(TransferConflictReloadResult.Reloaded, await model.ReloadConflictAsync());
        Assert.Equal(expected, f.Reads.Skip(reads));
        Assert.Equal(latest.Revision, model.Editor.Revision);
        Assert.Equal(latest.Name, model.Editor.Draft.Name);
        Assert.Equal(latest.FromPaymentMethodId, model.Editor.Draft.From.PaymentMethodId);
        Assert.Equal(latest.ToPaymentMethodId, model.Editor.Draft.To.PaymentMethodId);
        Assert.True(model.CanSave);
        Assert.True(model.CanDelete);
        Assert.Single(f.Writes);
        Assert.Equal(0, f.PermissionReads);
    }

    [Fact]
    public async Task TransferOpenWithMissingPaymentRefreshesBeforeAdoptingDetail()
    {
        using var f = new Fixture();
        f.PaymentRole = "Editor";
        var api = f.Context.Api;
        api.Masters.ConfirmPermissions(api.Masters.Capture(), f.Context.LedgerId, new(LedgerRole.Editor, f.Person), default);
        await api.LoadTransferMastersAsync(f.Context.LedgerId, default);
        var latest = f.Saved with { Revision = Guid.NewGuid(), FromPaymentMethodId = f.NewPayment };
        f.TransferGet = () => Fixture.Json(latest);
        var ledgerPath = $"/ledgers/{f.Context.LedgerId:D}";
        var expected = new[] { $"{ledgerPath}/transfers/{f.Saved.TransferId:D}", $"{ledgerPath}/people", $"{ledgerPath}/payment-methods" };
        var reads = f.Reads.Count;

        await Assert.ThrowsAsync<ApiConnectionException>(() => TransferEditorViewModel.OpenAsync(f.Context, f.Saved.TransferId, default));
        Assert.Equal(expected, f.Reads.Skip(reads));
        reads = f.Reads.Count;
        f.IncludeNewPayment = true;
        var model = Assert.IsType<TransferEditorViewModel>(await TransferEditorViewModel.OpenAsync(f.Context, f.Saved.TransferId, default));
        Assert.Equal(expected, f.Reads.Skip(reads));
        Assert.Equal(latest.Revision, model.Editor.Revision);
        Assert.Equal(f.NewPayment, model.Editor.Draft.From.PaymentMethodId);
        Assert.True(model.CanSave);
        Assert.Empty(f.Writes);
        reads = f.Reads.Count;
        Assert.NotNull(await TransferEditorViewModel.OpenAsync(f.Context, f.Saved.TransferId, default));
        Assert.Equal(expected.Take(1), f.Reads.Skip(reads));
    }

    [Fact]
    public async Task TransferConflictRetainsInputOnReadFailureAndReloadsOnlyNewDetail()
    {
        using var f = new Fixture();
        var model = f.Transfer();
        var old = model.Editor.Revision;
        model.Editor.Draft.Name = "入力保持";
        model.Editor.RegisterConflict();
        Assert.Empty(f.Reads);
        f.TransferGet = () => new(HttpStatusCode.ServiceUnavailable);
        Assert.Equal(TransferConflictReloadResult.Unchanged, await model.ReloadConflictAsync());
        Assert.Equal(old, model.Editor.Revision);
        Assert.Equal("入力保持", model.Editor.Draft.Name);
        Assert.True(model.CanLoadLatest);
        Assert.False(model.CanSave);
        Assert.Empty(f.Writes);

        var current = f.Saved with { Name = "再読込内容", Revision = Guid.NewGuid() };
        f.TransferGet = () => Fixture.Json(current);
        f.FailMasters = true;
        Assert.Equal(TransferConflictReloadResult.Unchanged, await model.ReloadConflictAsync());
        Assert.Equal(old, model.Editor.Revision);
        Assert.Equal("入力保持", model.Editor.Draft.Name);
        Assert.True(model.CanLoadLatest);
        f.FailMasters = false;
        Assert.Equal(TransferConflictReloadResult.Reloaded, await model.ReloadConflictAsync());
        Assert.Equal(current.Revision, model.Editor.Revision);
        Assert.Equal(current.Name, model.Editor.Draft.Name);
        Assert.False(model.Editor.HasUnsavedChanges);
        Assert.True(model.CanSave);
        Assert.Equal(3, f.Reads.Count(path => path.EndsWith($"/transfers/{current.TransferId:D}")));
        Assert.Empty(f.Writes);
    }

    [Fact]
    public async Task SupersededTransferConflictReloadCannotApplyOldDetailAfterAuthentication()
    {
        using var f = new Fixture();
        var model = f.Transfer();
        model.Editor.Draft.Name = "入力保持";
        model.Editor.RegisterConflict();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var response = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        f.DelayTransfer = () =>
        {
            entered.TrySetResult();
            return response.Task;
        };
        var old = model.ReloadConflictAsync();
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(model.IsReloadingConflict);
        Assert.False(model.CanLoadLatest);
        Assert.Equal(TransferConflictReloadResult.Unchanged, await model.ReloadConflictAsync());
        model.SuspendForAuthentication();
        response.SetResult(Fixture.Json(f.Saved with { Name = "遅着", Revision = Guid.NewGuid() }));
        Assert.Equal(TransferConflictReloadResult.Unchanged, await old.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal("入力保持", model.Editor.Draft.Name);
        Assert.Equal(f.Saved.Revision, model.Editor.Revision);
        Assert.True(model.AwaitingLogin);
        Assert.Empty(f.Writes);
    }

    [Fact]
    public async Task TransferConflictMissingConfirmsMembershipAndCannotBecomeNewDraft()
    {
        using var f = new Fixture();
        var model = f.Transfer();
        model.Editor.Draft.Name = "入力保持";
        model.Editor.RegisterConflict();
        f.TransferGet = () => ManagementTestContext.IndividualFailure(HttpStatusCode.NotFound);
        Assert.Equal(TransferConflictReloadResult.Missing, await model.ReloadConflictAsync());
        Assert.Equal(1, f.PermissionReads);
        Assert.True(model.ConflictTargetMissing);
        Assert.True(model.Editor.IsExisting);
        Assert.Equal(f.Saved.Revision, model.Editor.Revision);
        Assert.False(model.CanSave);
        Assert.False(model.CanLoadLatest);
        Assert.Empty(f.Writes);
    }

    [Theory]
    [InlineData(false, HttpStatusCode.OK, "Editor", false)]
    [InlineData(true, HttpStatusCode.OK, "Editor", true)]
    [InlineData(true, HttpStatusCode.ServiceUnavailable, "Editor", true)]
    [InlineData(true, HttpStatusCode.OK, "Viewer", false)]
    [InlineData(true, HttpStatusCode.NotFound, "Editor", false)]
    public async Task TransferDenialAfterUnknownWriteUsesConfirmedReplayPermission(
        bool resultUnknown, HttpStatusCode confirmationStatus, string role, bool keepRequest)
    {
        using var f = new Fixture();
        var model = f.Transfer();
        model.PrepareWrite(f.Context.LedgerId, model.PrepareSave(false));
        var pending = model.PendingRequest;
        if (resultUnknown)
        {
            f.Write = _ => throw new HttpRequestException("cut");
            await model.SendPendingAsync();
        }
        f.PaymentRole = role;
        f.PaymentMapped = false;
        f.PermissionStatus = confirmationStatus;
        f.Write = _ => new(HttpStatusCode.Forbidden)
        {
            Content = JsonContent.Create(new
            {
                type = "https://github.com/k-o-a-b-c/monetail/blob/main/docs/specs/api/common/errors.md#forbidden",
                title = "権限不足", detail = "操作できません。", status = 403
            }, mediaType: new("application/problem+json"))
        };

        await model.SendPendingAsync();

        Assert.Equal(1, f.PermissionReads);
        Assert.Same(keepRequest ? pending : null, model.PendingRequest);
        Assert.Equal(keepRequest, model.HasUnknownWrite);
        if (confirmationStatus == HttpStatusCode.ServiceUnavailable)
        {
            Assert.False(model.CanRetryPendingWrite);
            await model.SendPendingAsync();
            Assert.Equal(2, f.Writes.Count);
            f.PermissionStatus = HttpStatusCode.OK;
            await f.Context.Api.GetLedgerAsync(f.Context.LedgerId);
            Assert.Equal(2, f.Writes.Count);
        }
        if (keepRequest)
        {
            Assert.True(model.CanRetryPendingWrite);
            if (confirmationStatus == HttpStatusCode.ServiceUnavailable)
                Assert.Equal(2, f.PermissionReads);
            f.Write = _ => new(HttpStatusCode.NoContent);
            Assert.Same(pending, (await model.SendPendingAsync()).Completion!.Request);
            Assert.All(f.Writes, body => Assert.Equal(f.Writes[0], body));
        }
        else
        {
            Assert.False(model.CanRetryPendingWrite);
        }
    }

    [Theory]
    [InlineData(false, "Admin")]
    [InlineData(true, "Admin")]
    [InlineData(true, "Viewer")]
    public async Task TransferNotFoundSurvivesAuthenticationLossDuringPermissionCheck(bool previouslyUnknown, string role)
    {
        using var f = new Fixture();
        var model = f.Transfer();
        model.Editor.Draft.Name = "未保存";
        var draft = model.Editor.Draft;
        var revision = model.Editor.Revision;
        model.PrepareWrite(f.Context.LedgerId, model.PrepareSave(false));
        var pending = model.PendingRequest;
        if (previouslyUnknown)
        {
            f.Write = _ => throw new HttpRequestException("応答なし");
            await model.SendPendingAsync();
        }
        model.AuthenticationRequired += model.SuspendForAuthentication;
        f.PermissionStatus = HttpStatusCode.Unauthorized;
        f.Write = _ => ManagementTestContext.IndividualFailure(HttpStatusCode.NotFound);

        await model.SendPendingAsync();

        Assert.Equal(TransferReadOnlyReason.NotFound, model.Editor.ReadOnlyReason);
        Assert.True(model.AwaitingLogin);
        Assert.Equal(previouslyUnknown, model.HasUnknownWrite);
        Assert.Same(pending, model.PendingRequest);
        Assert.False(model.CanRetryPendingWrite);
        var writes = previouslyUnknown ? 2 : 1;
        Assert.Equal(writes, f.Writes.Count);

        using var restored = f.NewApi();
        model.Context!.Rebind(restored);
        f.PermissionStatus = HttpStatusCode.OK;
        f.PaymentRole = role;
        await restored.GetLedgerAsync(f.Context.LedgerId);
        Assert.True(await model.LoadRecoveryMastersAsync(default));

        Assert.Same(draft, model.Editor.Draft);
        Assert.Equal("未保存", model.Editor.Draft.Name);
        Assert.Equal(revision, model.Editor.Revision);
        Assert.Equal(TransferReadOnlyReason.NotFound, model.Editor.ReadOnlyReason);
        Assert.Null(model.PendingRequest);
        Assert.False(model.CanRetryPendingWrite);
        Assert.Equal("← 一覧に戻る", model.BackText);
        Assert.Contains("振替が削除されたか、アクセスできなくなりました。", model.NoticeMessage);
        Assert.Equal(previouslyUnknown, model.NoticeMessage.Contains("保存結果を確認できませんでした", StringComparison.Ordinal));
        Assert.Null((await model.SendPendingAsync()).Completion);
        Assert.Equal(writes, f.Writes.Count);
    }

    [Theory]
    [InlineData(false, "fromPaymentMethodId")] [InlineData(false, "toPaymentMethodId")]
    [InlineData(true, "fromPaymentMethodId")] [InlineData(true, "toPaymentMethodId")]
    public async Task MasterChangeRefreshesOnlyRelatedMastersAndNeverReplaysTheWrite(bool previouslyUnknown, string field)
    {
        using var f = new Fixture();
        var model = f.Transfer();
        model.Editor.Draft.Name = "修正前の入力";
        model.PrepareWrite(f.Context.LedgerId, model.PrepareSave(false));
        var original = Assert.IsType<TransferWriteRequest>(model.PendingRequest);
        var snapshot = model.PendingSnapshot;
        if (previouslyUnknown)
        {
            f.Write = _ => throw new HttpRequestException("応答なし");
            Assert.False((await model.SendPendingAsync()).RefreshMasters);
            Assert.True(model.HasUnknownWrite);
        }
        f.Write = _ => new(HttpStatusCode.BadRequest)
        {
            Content = JsonContent.Create(new { type = "https://github.com/k-o-a-b-c/monetail/blob/main/docs/specs/api/common/errors.md#master_changed",
                status = 400, title = "マスタ変更", detail = "参照を確認してください。", field },
                new System.Net.Http.Headers.MediaTypeHeaderValue("application/problem+json"))
        };
        var refusal = await model.SendPendingAsync();
        Assert.Equal(field, refusal.Field); Assert.True(refusal.RefreshMasters);
        Assert.True(model.RecoveryBlocked); Assert.Empty(f.Reads);
        f.FailMasters = true;
        Assert.False(await model.LoadRecoveryMastersAsync(default));
        Assert.True(model.IsFrozen); Assert.False(model.CanSave); Assert.True(model.CanRetryMasters);
        Assert.False(model.CanRetryPendingWrite);
        f.FailMasters = false;
        Assert.True(await model.LoadRecoveryMastersAsync(default));
        Assert.False(model.RecoveryBlocked); Assert.False(model.NeedsChangedMasterRecovery);
        Assert.Equal("修正前の入力", model.Editor.Draft.Name);
        Assert.Equal(f.From, model.Editor.Draft.From.PaymentMethodId); Assert.Equal(f.To, model.Editor.Draft.To.PaymentMethodId);
        Assert.Equal(0, f.PermissionReads);
        Assert.Equal(new[] { "people", "people", "payment-methods" }, f.Reads.Select(path => path.Split('/')[^1]));
        Assert.Equal(previouslyUnknown ? 2 : 1, f.Writes.Count);
        if (previouslyUnknown)
        {
            Assert.Same(original, model.PendingRequest); Assert.Same(snapshot, model.PendingSnapshot);
            Assert.True(model.HasUnknownWrite); Assert.True(model.CanRetryPendingWrite);
            f.Write = _ => new(HttpStatusCode.NoContent);
            Assert.Same(original, (await model.SendPendingAsync()).Completion!.Request);
            Assert.All(f.Writes, write => Assert.Equal(f.Writes[0], write));
        }
        else
        {
            Assert.False(model.IsFrozen); Assert.Null(model.PendingRequest);
            model.PrepareWrite(f.Context.LedgerId, model.PrepareSave(false));
            Assert.NotEqual(original.RequestId, model.PendingRequest!.RequestId);
        }
    }

    [Theory]
    [InlineData("Admin")]
    [InlineData("Viewer")]
    public async Task TransferAutofillDenialRefreshesAccessWithoutResendingOrLosingDraft(string role)
    {
        using var f = new Fixture();
        var model = f.Transfer();
        model.Editor.Draft.Name = "未保存";
        f.PaymentRole = role;
        model.RequireAutofillPermissionRecovery();

        Assert.True(await model.LoadRecoveryMastersAsync(default));

        Assert.Equal(1, f.PermissionReads);
        Assert.Equal("未保存", model.Editor.Draft.Name);
        Assert.Equal(role == "Viewer", model.Editor.IsReadOnly);
        Assert.Equal(role == "Viewer" ? 0 : 2, f.Reads.Count);
        Assert.Empty(f.Writes);
        Assert.False(model.NeedsAutofillPermissionRecovery);
    }

    [Fact]
    public async Task AuthenticationRecoveryRetainsTheSameDraftAndRequestWithoutResending()
    {
        using var f = new Fixture();
        var model = f.Transfer();
        model.PrepareWrite(f.Context.LedgerId, model.PrepareSave(false));
        var request = model.PendingRequest;
        var draft = model.Editor.Draft;
        var revision = model.Editor.Revision;
        model.SuspendForAuthentication();
        Assert.True(model.AwaitingLogin);
        await model.LoadRecoveryMastersAsync(default);
        Assert.False(model.RecoveryBlocked);
        Assert.Same(request, model.PendingRequest);
        Assert.Same(draft, model.Editor.Draft);
        Assert.Equal(revision, model.Editor.Revision);
        Assert.True(model.CanRetryPendingWrite);
        Assert.Empty(f.Writes);
        Assert.DoesNotContain(f.Reads, p => p.Contains("/transfers/"));
        model.Release();
        model.Release();
        Assert.Null(model.PendingRequest);
        Assert.Null(model.Context);
    }

    [Theory]
    [InlineData("Editor", true)]
    [InlineData("Viewer", false)]
    public async Task ContextChangeDuringWriteKeepsTheRequestOnlyWhileReplayIsAuthorized(string role, bool canReplay)
    {
        using var f = new Fixture();
        var model = f.Transfer();
        model.AuthenticationRequired += model.SuspendForAuthentication;
        f.Write = _ => throw new AuthenticationContextChangedException();
        model.PrepareWrite(f.Context.LedgerId, model.PrepareSave(false));
        var request = model.PendingRequest;

        Assert.Null((await model.SendPendingAsync()).Completion);
        Assert.True(model.AwaitingLogin);
        Assert.True(model.HasUnknownWrite);
        Assert.False(model.CanRetryPendingWrite);
        f.PaymentRole = role;
        f.PaymentMapped = false;
        await f.Context.Api.GetLedgerAsync(f.Context.LedgerId);
        Assert.True(await model.LoadRecoveryMastersAsync(default));

        Assert.True(model.Editor.IsReadOnly);
        Assert.Equal(canReplay, model.CanRetryPendingWrite);
        Assert.Same(canReplay ? request : null, model.PendingRequest);
        Assert.Single(f.Writes);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReceiptRecoveryFailureAndRetryKeepTheSameUnappliedInputAndOldRevision(bool commonTaxFailure)
    {
        using var f = new Fixture();
        var model = await ReceiptEditorViewModel.OpenAsync(f.Context, null, default);
        model.Editor.AddCategory(f.Category);
        model.LoadDetailInput();
        var input = model.DetailInput;
        var draft = model.Editor.Draft;
        model.UpdateHeader("2026/", "9:", "店", "", "保持", f.From, 0, TaxRoundingMode.Floor, "", "Month", false);
        Assert.Null(model.ConfirmedDate);
        var reads = f.Reads.Count;
        model.SuspendForAuthentication();
        if (commonTaxFailure)
            f.DelayTax = () => Task.FromResult(new HttpResponseMessage(HttpStatusCode.Forbidden));
        else
            f.FailMasters = true;
        await model.LoadRecoveryMastersAsync(default);
        Assert.True(model.IsReadOnly);
        Assert.True(model.ShowRetryMasters);
        Assert.Equal("マスタ情報を取得できませんでした", model.RecoveryMessage);
        Assert.Same(input, model.DetailInput);
        f.DelayTax = null;
        f.FailMasters = false;
        await model.LoadRecoveryMastersAsync(default);
        Assert.False(model.IsReadOnly);
        Assert.Same(draft, model.Editor.Draft);
        Assert.Same(input, model.DetailInput);
        Assert.Equal("保持", model.Editor.Header.Memo);
        Assert.Null(model.ConfirmedDate);
        Assert.DoesNotContain(f.Reads.Skip(reads), p => p.Contains("/receipts/"));
        Assert.Empty(f.Writes);
        model.Discard();
        model.Discard();
        Assert.Null(model.Context);
        Assert.Null(model.DetailInput);
    }

    [Theory]
    [InlineData(false, "category", "groups[1].categoryId")]
    [InlineData(true, "category", "groups[1].categoryId")]
    [InlineData(false, "person", "groups[1].details[0].personIds[0]")]
    [InlineData(true, "person", "groups[1].details[0].personIds[0]")]
    [InlineData(false, "tax", "groups[1].details[0].taxRate")]
    [InlineData(true, "tax", "groups[1].details[0].taxRate")]
    public async Task OpenedReceiptChecksUnselectedRowsWithoutChangingSelectionOrRevision(
        bool existing, string expiring, string field)
    {
        using var f = new Fixture();
        var extraCategory = Guid.NewGuid();
        var end = new DateOnly(2026, 11, 22);
        var saved = new ReceiptInfo(Guid.NewGuid(), end.ToDateTime(TimeOnly.MinValue), "店", null, f.From, false,
            TaxInclusionMode.Inclusive, TaxRoundingMode.Floor, null, null, null, Guid.NewGuid(),
            [new(Guid.NewGuid(), f.Category, null,
                [new(Guid.NewGuid(), 0, "選択行", 100, 1, 0, 0m, null, ExpenseType.Variable, OccurrenceType.Irregular, null, [])])]);
        f.ReceiptRead = path => path switch
        {
            _ when path.EndsWith($"/receipts/{saved.ReceiptId:D}") => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(RecordPayloadJson.Serialize(saved)) { Headers = { ContentType = new("application/json") } }
            },
            _ when path.EndsWith("/categories") => Fixture.Json(new CategoriesInfo([
                new(f.Category, "通常", IncomeExpenseKind.Expense, "Exempt", null, null, Guid.NewGuid()),
                new(extraCategory, "別科目", IncomeExpenseKind.Expense, "Exempt", null, expiring == "category" ? end : null, Guid.NewGuid())
            ], Guid.NewGuid())),
            _ when path.EndsWith("/people") => Fixture.Json(new PeopleInfo([
                new(f.Person, "所有者", null, null, Guid.NewGuid()), new(f.OtherPerson, "対象人物", null, end, Guid.NewGuid())
            ], Guid.NewGuid())),
            "/tax-rates" => Fixture.Json(new { rates = new[] { new { taxCategoryCode = "Standard", validFrom = end, validTo = end, rate = "0" } } }),
            _ => null
        };

        var model = await ReceiptEditorViewModel.OpenAsync(f.Context, existing ? saved.ReceiptId : null, default);
        var editor = model.Editor;
        var kind = existing ? ReceiptSaveKind.Update : ReceiptSaveKind.Register;
        var reads = f.Reads.Count;
        var permissionReads = f.PermissionReads;
        void SetDay(string day) => model.UpdateHeader(day, "00:00:00", "店", "", "", f.From,
            TaxInclusionMode.Inclusive, TaxRoundingMode.Floor, "", null, false);
        SetDay("2026/11/22");
        if (!existing)
        {
            editor.AddCategory(f.Category);
            editor.Draft!.Name = "選択行";
            editor.Draft.UnitPrice = 100;
            editor.ApplyDraft();
        }
        editor.AddCategory(extraCategory);
        var target = editor.Draft!;
        target.Name = "未選択行";
        target.UnitPrice = 200;
        if (expiring == "person")
            target.PersonIds.Add(f.OtherPerson);
        if (expiring == "tax")
            target.Tax = ReceiptTaxSelection.Taxed(0m);
        editor.ApplyDraft();

        var selectedGroup = editor.Groups[0];
        var selectedDetail = Assert.Single(selectedGroup.Details);
        editor.SelectGroup(selectedGroup.Key);
        editor.SelectDetail(selectedDetail.Key);
        SetDay("2026/11/23");
        Assert.Equal(field, Assert.Throws<ReceiptInputException>(() => editor.PrepareSave(kind)).Field);
        Assert.Equal(selectedGroup.Key, editor.SelectedGroupKey);
        Assert.Equal(selectedDetail.Key, editor.SelectedDetailKey);
        Assert.Equal(existing ? saved.Revision : (Guid?)null, editor.Revision);

        SetDay("2026/11/22");
        var prepared = editor.PrepareSave(kind);
        Assert.Equal(existing ? saved.Revision : (Guid?)null, prepared.Revision);
        Assert.Equal("未選択行", Assert.Single(prepared.Snapshot.Groups[1].Details).Name);
        Assert.Equal(reads, f.Reads.Count);
        Assert.Equal(permissionReads, f.PermissionReads);
        Assert.Empty(f.Writes);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ReceiptConflictWithUncachedPaymentConfirmsOwnerBeforeDiscardingOldInput(bool available)
    {
        using var f = new Fixture();
        f.PaymentRole = "Editor";
        var ledger = f.Context.LedgerId;
        var api = f.Context.Api;
        api.Masters.ConfirmPermissions(api.Masters.Capture(), ledger, new(LedgerRole.Editor, f.Person), default);
        var saved = new ReceiptInfo(Guid.NewGuid(), new DateTime(2026, 11, 22), "保存済み", null, f.From, false,
            TaxInclusionMode.Inclusive, TaxRoundingMode.Floor, null, null, null, Guid.NewGuid(),
            [new(Guid.NewGuid(), f.Category, null,
                [new(Guid.NewGuid(), 0, "行", 10, 1, 0, 0, null, ExpenseType.Variable, OccurrenceType.Irregular, null, [])])]);
        f.ReceiptRead = path => path.EndsWith($"/receipts/{saved.ReceiptId:D}") ? new(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(RecordPayloadJson.Serialize(saved)) { Headers = { ContentType = new("application/json") } }
        } : null;
        var original = await ReceiptEditorViewModel.OpenAsync(f.Context, saved.ReceiptId, default);
        original.Editor.Header.ShopName = "旧入力";
        original.PrepareDeleteWrite(ledger);
        f.Write = _ => ManagementTestContext.RevisionProblem();
        await original.SendPendingAsync();
        Assert.True(original.CanLoadLatest);
        var before = f.Reads.Count;
        saved = saved with { PaymentMethodId = f.NewPayment, Revision = Guid.NewGuid() };
        f.IncludeNewPayment = available;

        var latest = await original.ReloadConflictAsync();

        Assert.Equal("旧入力", original.Editor.Header.ShopName);
        Assert.True(original.CanLoadLatest);
        if (available)
        {
            Assert.NotNull(latest);
            Assert.False(latest.IsReadOnly);
            Assert.Equal(saved.Revision, latest.Editor.Revision);
            Assert.Equal(f.NewPayment, latest.Editor.Header.PaymentMethodId);
            Assert.Null(latest.Editor.SelectedGroupKey);
        }
        else
        {
            Assert.Null(latest);
            Assert.Contains("入力を保持", original.NoticeMessage);
        }
        Assert.Equal(new[] { $"/ledgers/{ledger:D}/receipts/{saved.ReceiptId:D}", $"/ledgers/{ledger:D}/people", $"/ledgers/{ledger:D}/payment-methods" },
            f.Reads.Skip(before));
        Assert.Single(f.Writes);
    }

    [Fact]
    public async Task ReceiptWithConfirmedPermissionLossStaysReadOnlyAfterAnotherLogin()
    {
        using var f = new Fixture();
        var model = await ReceiptEditorViewModel.OpenAsync(f.Context, null, default);
        var api = f.Context.Api;
        var ledger = f.Context.LedgerId;
        api.Masters.ConfirmPermissions(api.Masters.Capture(), ledger, new(LedgerRole.Viewer, f.Person), default);
        model.RefreshPermissions(api.CachedPayments(ledger));
        Assert.True(model.IsReadOnly);

        model.SuspendForAuthentication();
        api.Masters.ConfirmPermissions(api.Masters.Capture(), ledger, new(LedgerRole.Admin, f.Person), default);
        Assert.True(await model.LoadRecoveryMastersAsync(default));
        Assert.True(model.IsReadOnly);
        Assert.Equal("編集権限がなくなったため、保存できません", model.RecoveryMessage);
        Assert.Empty(f.Writes);
    }

    [Fact]
    public async Task SupersededReceiptRecoveryDoesNotNotifyOrCompleteTheCurrentRecovery()
    {
        using var f = new Fixture();
        var model = await ReceiptEditorViewModel.OpenAsync(f.Context, null, default);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var response = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        f.DelayTax = () =>
        {
            entered.TrySetResult();
            return response.Task;
        };
        model.SuspendForAuthentication();
        var old = model.LoadRecoveryMastersAsync(default);
        await await Task.WhenAny(entered.Task, old).WaitAsync(TestContext.Current.CancellationToken);
        Assert.True(entered.Task.IsCompletedSuccessfully);
        var notifications = 0;
        model.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(model.RecoveryMessage))
                Interlocked.Increment(ref notifications);
        };
        model.SuspendForAuthentication();

        Assert.False(await old);
        Assert.Equal(1, notifications);
        Assert.True(model.AwaitingLogin);
        Assert.Null(model.TaxHistory);
        f.DelayTax = null;
        response.SetResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
        var api = f.NewApi();
        api.Masters.ConfirmPermissions(api.Masters.Capture(), f.Context.LedgerId, new(LedgerRole.Admin, f.Person), default);
        f.Context.Rebind(api);
        Assert.True(await model.LoadRecoveryMastersAsync(default));
        Assert.False(model.IsReadOnly);
        Assert.NotNull(model.TaxHistory);
    }

    [Theory]
    [InlineData("Viewer", true)]
    [InlineData("Editor", false)]
    public async Task RecoveryUsesConfirmedLedgerPermissionsWithoutAnExtraGetForMasters(string role, bool mapped)
    {
        using var f = new Fixture();
        var receipt = await ReceiptEditorViewModel.OpenAsync(f.Context, null, default);
        var transfer = f.Transfer();
        receipt.SuspendForAuthentication();
        transfer.SuspendForAuthentication();
        f.PaymentRole = role;
        f.PaymentMapped = mapped;
        await f.Context.Api.GetLedgerAsync(f.Context.LedgerId);

        await receipt.LoadRecoveryMastersAsync(default);
        await transfer.LoadRecoveryMastersAsync(default);

        Assert.True(receipt.IsReadOnly);
        Assert.True(transfer.Editor.IsReadOnly);
        Assert.Equal(role, f.Context.Api.LedgerPermissions(f.Context.LedgerId)?.CurrentRole?.ToString());
        Assert.Equal(mapped ? f.Person : (Guid?)null, f.Context.Api.LedgerPermissions(f.Context.LedgerId)?.MyPersonId);
        Assert.Equal(1, f.PermissionReads);
    }

    private sealed class Fixture : IDisposable
    {
        private readonly HttpClient http;
        private readonly ApiEndpoint endpoint = ApiEndpoint.Parse("https://synthetic.example");
        internal RecordEditorContext Context
        {
            get;
        }
        internal Guid Person = Guid.NewGuid(), From = Guid.NewGuid(), To = Guid.NewGuid(), Category = Guid.NewGuid();
        internal TransferInfo Saved
        {
            get;
        }
        internal List<string> Reads { get; } = [];
        internal List<string> Writes { get; } = [];
        internal Func<HttpRequestMessage, HttpResponseMessage>? Write;
        internal Func<HttpResponseMessage>? TransferGet;
        internal Func<string, HttpResponseMessage?>? ReceiptRead;
        internal Func<HttpRequestMessage, Task<HttpResponseMessage>?>? DelayHistory;
        internal int PermissionReads;
        internal HttpStatusCode PermissionStatus = HttpStatusCode.OK;
        internal bool FailMasters;
        internal Func<Task<HttpResponseMessage>>? DelayTax, DelayTransfer;
        internal string PaymentRole = "Admin";
        internal bool PaymentMapped = true;
        internal bool IncludeOtherPayment, IncludeNewPayment, FailPaymentMethods;
        internal Guid NewPayment = Guid.NewGuid();
        internal Guid? RemovePayment;
        internal Guid OtherPerson = Guid.NewGuid(), OtherPayment = Guid.NewGuid();
        internal Fixture()
        {
            var ledger = Guid.NewGuid();
            Saved = new(Guid.CreateVersion7(), new(2026, 11, 22, 12, 0, 0), "振替", From, To, 100, null, Guid.NewGuid());
            http = new(new Handler(request =>
            {
                var path = request.RequestUri!.AbsolutePath;
                if (path == "/connect/token")
                    return new(HttpStatusCode.BadRequest) { Content = JsonContent.Create(new { error = "invalid_grant" }) };
                if (request.Method != HttpMethod.Get)
                {
                    if (request.Method == HttpMethod.Delete)
                    {
                        Assert.Null(request.Content);
                        Writes.Add(request.RequestUri.Query + "\n" + request.Headers.GetValues("Idempotency-Key").Single());
                    }
                    else
                        Writes.Add(request.Content!.ReadAsStringAsync().GetAwaiter().GetResult() + "\n" + request.Headers.GetValues("Idempotency-Key").Single());
                    if (Write is not null)
                        return Write(request);
                    var response = new HttpResponseMessage(request.Method == HttpMethod.Post ? HttpStatusCode.Created : HttpStatusCode.NoContent);
                    if (request.Method == HttpMethod.Post)
                        response.Headers.Location = new($"/ledgers/{ledger:D}/transfers/{Saved.TransferId:D}", UriKind.Relative);
                    return response;
                }
                if (path == $"/ledgers/{ledger:D}")
                {
                    PermissionReads++;
                    return PermissionStatus == HttpStatusCode.OK
                        ? Json(new LedgerInfo(ledger, "家計簿", Enum.Parse<LedgerRole>(PaymentRole), Guid.NewGuid(), PaymentMapped ? Person : null))
                        : ManagementTestContext.IndividualFailure(PermissionStatus);
                }
                Reads.Add(path);
                if (ReceiptRead?.Invoke(path) is { } receiptResponse)
                    return receiptResponse;
                if (path.EndsWith($"/transfers/{Saved.TransferId:D}"))
                    return TransferGet?.Invoke() ?? Json(Saved);
                if (FailMasters)
                    return new(HttpStatusCode.ServiceUnavailable);
                if (path.EndsWith("/people"))
                    return Json(People());
                if (path.EndsWith("/payment-methods"))
                    return FailPaymentMethods ? new(HttpStatusCode.ServiceUnavailable) : Json(Payments());
                if (path.EndsWith("/categories"))
                    return Json(new CategoriesInfo([new(Category, "科目", IncomeExpenseKind.Expense, "Exempt", null, null, Guid.NewGuid())], Guid.NewGuid()));
                if (path == "/tax-rates")
                    return Json(new
                    {
                        rates = Array.Empty<object>()
                    });
                throw new InvalidOperationException(path);
            }, () => DelayTax, () => DelayTransfer, request => DelayHistory?.Invoke(request)));
            var api = NewApi();
            api.Masters.ConfirmPermissions(api.Masters.Capture(), ledger, new(LedgerRole.Admin, Person), default);
            Context = new(api, ledger, Guid.NewGuid(), endpoint.Value, default);
        }
        internal MonetailApiClient NewApi() =>
            new(new(new AuthenticationApiClient(endpoint, http, "monetail-windows"), endpoint, new Tokens()), http);

        private PeopleInfo People() => new(IncludeOtherPayment
            ? [new(Person, "本人", null, null, Guid.NewGuid()), new(OtherPerson, "他人", null, null, Guid.NewGuid())]
            : [new(Person, "本人", null, null, Guid.NewGuid())], Guid.NewGuid());
        private PaymentMethodsInfo Payments()
        {
            List<PaymentMethodInfo> payments = [new(From, Person, "現金", null, null, Guid.NewGuid()), new(To, Person, "銀行", null, null, Guid.NewGuid())];
            List<PaymentOwnerOrderInfo> orders = [new(Person, Guid.NewGuid())];
            if (RemovePayment is Guid removed)
                payments.RemoveAll(payment => payment.PaymentMethodId == removed);
            if (IncludeNewPayment)
                payments.Add(new(NewPayment, Person, "新しい現金", null, null, Guid.NewGuid()));
            if (IncludeOtherPayment)
            {
                payments.Add(new(OtherPayment, OtherPerson, "他人の現金", null, null, Guid.NewGuid()));
                orders.Add(new(OtherPerson, Guid.NewGuid()));
            }
            return new(payments.ToArray(), orders.ToArray());
        }
        internal TransferEditorViewModel Transfer()
        {
            var model = new TransferEditorViewModel(TransferEditorState.Edit(Saved), static () => new(false, false, false, false, true),
                _ => "支払方法", (_, _) => throw new InvalidOperationException(), (_, _) => throw new InvalidOperationException())
            {
                Context = Context
            };
            model.UpdateMasters(People(), Payments());
            return model;
        }
        internal static HttpResponseMessage Json(object value) => new(HttpStatusCode.OK) { Content = JsonContent.Create(value, options: ManagementTestContext.BusinessJson) };
        public void Dispose() => http.Dispose();
        private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> send,
            Func<Func<Task<HttpResponseMessage>>?> delayTax, Func<Func<Task<HttpResponseMessage>>?> delayTransfer,
            Func<HttpRequestMessage, Task<HttpResponseMessage>?> delayHistory) : HttpMessageHandler
        {
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
            {
                var path = request.RequestUri!.AbsolutePath;
                if (path.Contains("/receipts/", StringComparison.Ordinal) && delayHistory(request) is { } history)
                    return history;
                if (path == "/tax-rates" && delayTax() is { } wait)
                    return wait();
                if (request.Method == HttpMethod.Get && path.Contains("/transfers/", StringComparison.Ordinal) && delayTransfer() is { } transfer)
                    return transfer();
                return Task.FromResult(send(request));
            }
        }
        private sealed class Tokens : ITokenStore
        {
            private TokenSet? current = new("access", "refresh", DateTimeOffset.UtcNow.AddMinutes(10));
            public TokenSet? Load(ApiEndpoint endpoint) => current;
            public void Save(ApiEndpoint endpoint, TokenSet value) => current = value;
            public void Clear() => current = null;
        }
    }
}
