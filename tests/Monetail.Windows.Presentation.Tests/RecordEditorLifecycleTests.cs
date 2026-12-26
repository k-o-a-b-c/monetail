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

public sealed class RecordEditorLifecycleTests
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
        var latest = f.Saved with
        {
            Name = "最新",
            Revision = Guid.NewGuid()
        };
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
            : new(HttpStatusCode.Conflict)
            {
                Content = JsonContent.Create(new
                {
                    type = "https://github.com/k-o-a-b-c/monetail/blob/main/docs/specs/api/common/errors.md#revision_conflict",
                    title = "版競合", status = 409, detail = "最新の内容を確認してください。", latest
                }, new System.Net.Http.Headers.MediaTypeHeaderValue("application/problem+json"))
            };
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
            // 409で否定された元の版の200は正常な再読込として採用できない。
            f.TransferGet = () => Fixture.Json(f.Saved);
            Assert.Equal(TransferConflictReloadResult.Unchanged, await model.ReloadConflictAsync());
            Assert.Equal(TransferReadOnlyReason.Conflict, model.Editor.ReadOnlyReason);
            Assert.Equal("未保存", model.Editor.Draft.Name);
            Assert.Equal(revision, model.Editor.Revision);
            Assert.False(model.CanSave);
            Assert.False(model.CanDelete);
            Assert.True(model.CanLoadLatest);
            Assert.Equal(previouslyUnknown ? 2 : 1, f.Writes.Count);
            var current = latest with { Revision = Guid.NewGuid(), Name = "再読込結果" };
            f.TransferGet = () => Fixture.Json(current);
            Assert.Equal(TransferConflictReloadResult.Reloaded, await model.ReloadConflictAsync());
            Assert.Equal(current.Revision, model.Editor.Revision);
            Assert.Equal(current.Name, model.Editor.Draft.Name);
            Assert.True(model.CanSave);
            Assert.Equal(previouslyUnknown ? 2 : 1, f.Writes.Count);
            Assert.Equal(2, f.Reads.Count(path => path.EndsWith($"/transfers/{current.TransferId:D}")));
        }
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task RepeatedTransferConflictsRejectPreviouslyRejectedDetailRevision(bool previouslyUnknown)
    {
        using var f = new Fixture();
        var model = f.Transfer();
        var first = f.Saved;
        var second = first with { Revision = Guid.NewGuid(), Name = "二版目" };
        var third = second with { Revision = Guid.NewGuid(), Name = "三版目" };
        async Task Conflict(TransferInfo latest)
        {
            model.PrepareWrite(f.Context.LedgerId, model.PrepareSave(false));
            var request = model.PendingRequest;
            if (previouslyUnknown)
            {
                f.Write = _ => throw new HttpRequestException("応答なし");
                Assert.Null((await model.SendPendingAsync()).Completion);
                Assert.Same(request, model.PendingRequest);
            }
            f.Write = _ => new(HttpStatusCode.Conflict)
            {
                Content = JsonContent.Create(new
                {
                    type = "https://github.com/k-o-a-b-c/monetail/blob/main/docs/specs/api/common/errors.md#revision_conflict",
                    title = "版競合", status = 409, detail = "最新の内容を確認してください。", latest
                }, new System.Net.Http.Headers.MediaTypeHeaderValue("application/problem+json"))
            };
            var reads = f.Reads.Count;
            Assert.Null((await model.SendPendingAsync()).Completion);
            Assert.Null(model.PendingRequest);
            Assert.Equal(reads, f.Reads.Count);
            Assert.True(model.CanLoadLatest);
        }

        model.Editor.Draft.Name = "初回入力";
        await Conflict(second);
        f.TransferGet = () => Fixture.Json(second);
        Assert.Equal(TransferConflictReloadResult.Reloaded, await model.ReloadConflictAsync());
        model.Editor.Draft.Name = "二回目入力";
        await Conflict(third);
        var writes = f.Writes.Count;

        f.TransferGet = () => Fixture.Json(first);
        Assert.Equal(TransferConflictReloadResult.Unchanged, await model.ReloadConflictAsync());
        Assert.Equal("二回目入力", model.Editor.Draft.Name);
        Assert.Equal(second.Revision, model.Editor.Revision);
        Assert.False(model.CanSave);
        Assert.False(model.CanDelete);
        Assert.True(model.CanLoadLatest);
        Assert.Equal(writes, f.Writes.Count);

        f.TransferGet = () => Fixture.Json(third);
        Assert.Equal(TransferConflictReloadResult.Reloaded, await model.ReloadConflictAsync());
        Assert.Equal(third.Revision, model.Editor.Revision);
        Assert.Equal(third.Name, model.Editor.Draft.Name);
        Assert.True(model.CanSave);
        Assert.Equal(writes, f.Writes.Count);
    }

    [Fact]
    public async Task TransferReopenDoesNotPermitPreviouslyRejectedRevision()
    {
        using var f = new Fixture();
        var model = Assert.IsType<TransferEditorViewModel>(await TransferEditorViewModel.OpenAsync(f.Context, f.Saved.TransferId, default));
        var first = f.Saved;
        var second = first with { Revision = Guid.NewGuid(), Name = "第二版" };
        var third = second with { Revision = Guid.NewGuid(), Name = "第三版" };

        async Task Conflict(TransferEditorViewModel editor, TransferInfo latest)
        {
            editor.Editor.Draft.Name = "入力中";
            editor.PrepareWrite(f.Context.LedgerId, editor.PrepareSave(false));
            f.Write = _ => new(HttpStatusCode.Conflict)
            {
                Content = JsonContent.Create(new
                {
                    type = "https://github.com/k-o-a-b-c/monetail/blob/main/docs/specs/api/common/errors.md#revision_conflict",
                    title = "版競合", status = 409, detail = "最新の内容を確認してください。", latest
                }, new System.Net.Http.Headers.MediaTypeHeaderValue("application/problem+json"))
            };
            var reads = f.Reads.Count;
            Assert.Null((await editor.SendPendingAsync()).Completion);
            Assert.Equal(reads, f.Reads.Count);
            Assert.True(editor.CanLoadLatest);
        }

        await Conflict(model, second);
        model.Release();
        var reads = f.Reads.Count;
        f.TransferGet = () => Fixture.Json(first);
        var reopened = Assert.IsType<TransferEditorViewModel>(await TransferEditorViewModel.OpenAsync(f.Context, first.TransferId, default));
        Assert.Equal(reads + 1, f.Reads.Count);
        Assert.Equal(first.Revision, reopened.Editor.Revision);
        Assert.Equal(TransferReadOnlyReason.Conflict, reopened.Editor.ReadOnlyReason);
        Assert.True(reopened.CanLoadLatest);
        Assert.False(reopened.CanSave);
        Assert.False(reopened.CanDelete);

        f.TransferGet = () => Fixture.Json(second);
        Assert.Equal(TransferConflictReloadResult.Reloaded, await reopened.ReloadConflictAsync());
        await Conflict(reopened, third);
        reopened.Release();

        // 一つ前だけでなく、過去に否定された版を開き直しても再送しない。
        f.TransferGet = () => Fixture.Json(first);
        reopened = Assert.IsType<TransferEditorViewModel>(await TransferEditorViewModel.OpenAsync(f.Context, first.TransferId, default));
        Assert.False(reopened.CanSave);
        f.TransferGet = () => Fixture.Json(second);
        Assert.Equal(TransferConflictReloadResult.Unchanged, await reopened.ReloadConflictAsync());
        Assert.True(reopened.CanLoadLatest);
        Assert.False(reopened.CanSave);
        f.TransferGet = () => new(HttpStatusCode.ServiceUnavailable);
        Assert.Equal(TransferConflictReloadResult.Unchanged, await reopened.ReloadConflictAsync());
        Assert.True(reopened.CanLoadLatest);
        f.TransferGet = () => Fixture.Json(third);
        Assert.Equal(TransferConflictReloadResult.Reloaded, await reopened.ReloadConflictAsync());
        Assert.Equal(third.Revision, reopened.Editor.Revision);
        Assert.True(reopened.CanSave);
        Assert.Equal(2, f.Writes.Count);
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
        f.Write = _ => new(HttpStatusCode.Conflict)
        {
            Content = JsonContent.Create(new
            {
                type = "https://github.com/k-o-a-b-c/monetail/blob/main/docs/specs/api/common/errors.md#revision_conflict",
                title = "版競合", status = 409, detail = "最新の内容を確認してください。", latest
            }, new System.Net.Http.Headers.MediaTypeHeaderValue("application/problem+json"))
        };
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
        f.Write = _ => new(HttpStatusCode.Conflict)
        {
            Content = JsonContent.Create(new
            {
                type = "https://github.com/k-o-a-b-c/monetail/blob/main/docs/specs/api/common/errors.md#revision_conflict",
                title = "版競合", status = 409, detail = "最新の内容を確認してください。", latest
            }, new System.Net.Http.Headers.MediaTypeHeaderValue("application/problem+json"))
        };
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
        var conflict = f.Saved with { Name = "競合応答", Revision = Guid.NewGuid() };
        model.Editor.RegisterConflict(conflict);
        Assert.Empty(f.Reads);
        f.TransferGet = () => new(HttpStatusCode.ServiceUnavailable);
        Assert.Equal(TransferConflictReloadResult.Unchanged, await model.ReloadConflictAsync());
        Assert.Equal(old, model.Editor.Revision);
        Assert.Equal("入力保持", model.Editor.Draft.Name);
        Assert.True(model.CanLoadLatest);
        Assert.False(model.CanSave);
        Assert.Empty(f.Writes);

        var current = conflict with { Name = "再読込内容", Revision = Guid.NewGuid() };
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
        model.Editor.RegisterConflict(f.Saved with { Revision = Guid.NewGuid() });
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
        model.Editor.RegisterConflict(f.Saved with { Revision = Guid.NewGuid() });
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
        model.UpdateHeader("2026/", "9:", "店", "", "保持", f.From, 0, TaxRoundingMode.Floor, "", "Month");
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
    public async Task RecoveryConfirmsMismatchingPaymentPermissionsThroughLedgerGet(string role, bool mapped)
    {
        using var f = new Fixture();
        var receipt = await ReceiptEditorViewModel.OpenAsync(f.Context, null, default);
        var transfer = f.Transfer();
        receipt.SuspendForAuthentication();
        transfer.SuspendForAuthentication();
        f.PaymentRole = role;
        f.PaymentMapped = mapped;

        await receipt.LoadRecoveryMastersAsync(default);
        await transfer.LoadRecoveryMastersAsync(default);

        Assert.True(receipt.IsReadOnly);
        Assert.True(transfer.Editor.IsReadOnly);
        Assert.Equal(role, f.Context.Api.LedgerPermissions(f.Context.LedgerId)?.CurrentRole?.ToString());
        Assert.Equal(mapped ? f.Person : (Guid?)null, f.Context.Api.LedgerPermissions(f.Context.LedgerId)?.MyPersonId);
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
                if (path.EndsWith($"/transfers/{Saved.TransferId:D}"))
                    return TransferGet?.Invoke() ?? Json(Saved);
                if (FailMasters)
                    return new(HttpStatusCode.ServiceUnavailable);
                if (path.EndsWith("/people"))
                    return Json(People());
                if (path.EndsWith("/payment-methods"))
                    return FailPaymentMethods ? new(HttpStatusCode.ServiceUnavailable) : Json(Payments());
                if (path.EndsWith("/categories"))
                    return Json(new CategoriesInfo([new(Category, "科目", IncomeExpenseKind.Expense, "Exempt", null, null, Guid.NewGuid())], Guid.NewGuid(), Enum.Parse<LedgerRole>(PaymentRole)));
                if (path == "/tax-rates")
                    return Json(new
                    {
                        rates = Array.Empty<object>()
                    });
                throw new InvalidOperationException(path);
            }, () => DelayTax, () => DelayTransfer));
            var api = NewApi();
            api.Masters.ConfirmPermissions(api.Masters.Capture(), ledger, new(LedgerRole.Admin, Person), default);
            Context = new(api, ledger, Guid.NewGuid(), endpoint.Value, default);
        }
        internal MonetailApiClient NewApi() =>
            new(new(new AuthenticationApiClient(endpoint, http, "monetail-windows"), endpoint, new Tokens()), http);

        private PeopleInfo People() => new(IncludeOtherPayment
            ? [new(Person, "本人", null, null, Guid.NewGuid()), new(OtherPerson, "他人", null, null, Guid.NewGuid())]
            : [new(Person, "本人", null, null, Guid.NewGuid())], PaymentMapped ? Person : null, Enum.Parse<LedgerRole>(PaymentRole), Guid.NewGuid());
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
            return new(payments.ToArray(), orders.ToArray(), PaymentMapped ? Person : null, Enum.Parse<LedgerRole>(PaymentRole));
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
            Func<Func<Task<HttpResponseMessage>>?> delayTax, Func<Func<Task<HttpResponseMessage>>?> delayTransfer) : HttpMessageHandler
        {
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
            {
                var path = request.RequestUri!.AbsolutePath;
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
