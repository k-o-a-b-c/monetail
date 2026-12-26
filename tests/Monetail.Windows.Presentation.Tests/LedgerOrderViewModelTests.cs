using System.Net;
using System.Text.Json;
using Monetail.Domain.Ledgers;
using Monetail.Windows.Authentication;
using Monetail.Windows.Client.Transport;
using Monetail.Windows.Presentation.Management;
using Xunit;
using static Monetail.Windows.Presentation.Tests.ManagementTestContext;

namespace Monetail.Windows.Presentation.Tests;

public sealed class LedgerOrderViewModelTests
{
    private readonly LedgerInfo a = Row("仕事");
    private readonly LedgerInfo b = Row("家庭");
    private readonly Guid originalRevision = Guid.NewGuid();

    private static LedgerInfo Row(string name) => new(Guid.NewGuid(), name, LedgerRole.Viewer, Guid.NewGuid(), null);
    private LedgerList Initial => new([a, b], originalRevision);

    private static LedgerChoiceState Verified(LedgerList list)
    {
        var state = new LedgerChoiceState();
        state.AcceptList(list);
        return state;
    }

    [Fact]
    public void MoveUsesAllRowsAndKeepsSelectionAndDirtyBaseline()
    {
        var model = new LedgerOrderViewModel(Verified(Initial));
        Assert.Null(model.Selected);
        Assert.True(model.CanSave);
        Assert.False(model.MoveUpCommand.CanExecute(null));
        Assert.False(model.MoveDownCommand.CanExecute(null));
        model.Selected = a;
        Assert.False(model.MoveUpCommand.CanExecute(null));
        Assert.True(model.MoveDownCommand.CanExecute(null));
        model.MoveDownCommand.Execute(null);
        Assert.Same(a, model.Selected);
        Assert.Equal(new[] { b, a }, model.Rows.ToArray());
        Assert.True(model.HasOrderChanges);
        Assert.False(model.MoveDownCommand.CanExecute(null));
        Assert.True(model.MoveUpCommand.CanExecute(null));
        model.MoveUpCommand.Execute(null);
        Assert.Equal(new[] { a, b }, model.Rows.ToArray());
        Assert.Same(a, model.Selected);
        Assert.False(model.HasOrderChanges);

        var single = new LedgerOrderViewModel(Verified(new([a], originalRevision))) { Selected = a };
        Assert.False(single.MoveUpCommand.CanExecute(null));
        Assert.False(single.MoveDownCommand.CanExecute(null));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task NormalSuccessReturnsReceivedListUnselectedWithoutOtherRequests(bool empty)
    {
        var model = new LedgerOrderViewModel(Verified(empty ? new([], originalRevision) : Initial));
        var saved = new LedgerList(empty ? [] : [b, a], Guid.NewGuid());
        using var fixture = new ManagementTestContext(_ => Json(saved), role: "Viewer");
        if (!empty)
        {
            model.Selected = a;
            model.MoveDownCommand.Execute(null);
        }

        var result = await model.SaveAsync(fixture.Context.Api);

        Assert.NotNull(result);
        Assert.Equal(saved.OrderRevision, result.OrderRevision);
        Assert.Equal(saved.Ledgers, result.Ledgers.ToArray());
        Assert.Same(result, model.Baseline);
        Assert.Null(model.Selected);
        Assert.False(model.HasOrderChanges);
        Assert.False(model.HasNotice);
        var request = Assert.Single(fixture.Requests);
        Assert.Equal(HttpMethod.Put, request.Method);
        Assert.Equal("/ledgers/order", request.Path);
        Assert.Null(request.Key);
        Assert.Equal(0, fixture.PermissionReads);
    }

    [Fact]
    public async Task BusyNotificationCannotStartAnotherSaveOrMove()
    {
        var model = new LedgerOrderViewModel(Verified(Initial)) { Selected = a };
        using var fixture = new ManagementTestContext(_ => Json(Initial));
        Task<LedgerList?>? duplicate = null;
        model.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName != nameof(model.IsSaving) || !model.IsSaving)
                return;
            Assert.False(model.CanSave);
            Assert.False(model.MoveDownCommand.CanExecute(null));
            model.MoveDownCommand.Execute(null);
            duplicate = model.SaveAsync(fixture.Context.Api);
        };

        Assert.NotNull(await model.SaveAsync(fixture.Context.Api));
        Assert.NotNull(duplicate);
        Assert.Null(await duplicate);
        Assert.Single(fixture.Requests);
        Assert.False(model.IsSaving);
        Assert.True(model.CanSave);
        Assert.Equal(new[] { a, b }, model.Rows.ToArray());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task UncertainSaveFreezesEditingAndExactReplaySurvivesLaterRejections(bool conflict)
    {
        var model = new LedgerOrderViewModel(Verified(Initial)) { Selected = a };
        model.MoveDownCommand.Execute(null);
        var latest = new LedgerList([], Guid.NewGuid());
        var saved = new LedgerList([b, a], Guid.NewGuid());
        var replies = new Queue<Func<HttpResponseMessage>>([
            () => Json(new { unexpected = true }),
            () => new(HttpStatusCode.TooManyRequests),
            StoreUnavailable,
            () => conflict ? RevisionProblem(latest) : Json(saved)]);
        using var fixture = new ManagementTestContext(_ => replies.Dequeue()(), role: "Viewer");

        Assert.Null(await model.SaveAsync(fixture.Context.Api));
        Assert.True(model.IsResultUnknown);
        Assert.True(model.HasNotice);
        Assert.Equal("再試行", model.SaveLabel);

        for (var i = 0; i < 2; i++)
        {
            Assert.False(model.MoveUpCommand.CanExecute(null));
            model.MoveUpCommand.Execute(null);
            Assert.Equal(new[] { b, a }, model.Rows.ToArray());
            Assert.Null(await model.SaveAsync(fixture.Context.Api));
            Assert.True(model.IsResultUnknown);
            Assert.Equal(originalRevision, model.Baseline.OrderRevision);
            Assert.Same(a, model.Selected);
            Assert.True(model.HasOrderChanges);
        }

        if (conflict)
            await Assert.ThrowsAsync<LedgerOrderConflictException>(() => model.SaveAsync(fixture.Context.Api));
        else
            Assert.NotNull(await model.SaveAsync(fixture.Context.Api));
        Assert.Equal(conflict ? originalRevision : saved.OrderRevision, model.Baseline.OrderRevision);
        Assert.Equal(conflict, model.HasNotice);
        Assert.False(model.IsResultUnknown);
        Assert.Equal(conflict, model.HasOrderChanges);
        Assert.Equal(conflict ? a : null, model.Selected);
        Assert.Equal(conflict, model.IsConflicted);
        Assert.Equal(!conflict, model.CanSave);
        Assert.Equal("保存", model.SaveLabel);
        Assert.Equal(2, model.Rows.Count);
        Assert.Equal(4, fixture.Requests.Count);
        using var document = JsonDocument.Parse(fixture.Requests[0].Body!);
        Assert.Equal(originalRevision, document.RootElement.GetProperty("revision").GetGuid());
        Assert.Equal(new[] { b.LedgerId, a.LedgerId }, document.RootElement.GetProperty("ledgerIds")
            .EnumerateArray().Select(id => id.GetGuid()).ToArray());
        Assert.All(fixture.Requests, request =>
        {
            Assert.Equal(HttpMethod.Put, request.Method);
            Assert.Equal("/ledgers/order", request.Path);
            Assert.Null(request.Key);
            Assert.Equal(fixture.Requests[0].Body, request.Body);
        });
        Assert.Equal(0, fixture.PermissionReads);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public async Task CapacityFailureStopsTheSameOrderUntilAFreshEdit(bool beforeSend, bool afterUnknown)
    {
        var initial = beforeSend
            ? new LedgerList(Enumerable.Range(0, 1700).Select(i => Row($"家計簿{i}")).ToArray(), originalRevision)
            : Initial;
        var memberships = Verified(initial);
        var model = new LedgerOrderViewModel(memberships) { Selected = initial.Ledgers[0] };
        model.MoveDownCommand.Execute(null);
        var fresh = new LedgerList([a], Guid.NewGuid());
        var replies = new Queue<Func<HttpResponseMessage>>();
        if (afterUnknown)
            replies.Enqueue(() => Json(new { unexpected = true }));
        if (!beforeSend)
            replies.Enqueue(() => new(HttpStatusCode.RequestEntityTooLarge));
        replies.Enqueue(() => Json(fresh));
        using var fixture = new ManagementTestContext(_ => replies.Dequeue()(), role: "Viewer");

        if (afterUnknown)
        {
            Assert.Null(await model.SaveAsync(fixture.Context.Api));
            Assert.True(model.CanSave);
            Assert.True(model.IsResultUnknown);
        }
        Assert.Null(await model.SaveAsync(fixture.Context.Api));
        var notice = model.Notice;
        Assert.Contains("上限", notice);
        Assert.Equal(afterUnknown, model.IsResultUnknown);
        Assert.False(model.CanSave);
        Assert.False(model.MoveUpCommand.CanExecute(null));
        Assert.True(model.HasOrderChanges);
        Assert.Equal(beforeSend ? 0 : afterUnknown ? 2 : 1, fixture.Requests.Count);
        var requests = fixture.Requests.Count;

        // 最新一覧が小さくなっても、認証復帰では元の版・送信内容が保持される。
        memberships.AcceptList(fresh);
        model.RefreshAvailability();
        model.Resume(fresh);
        Assert.Equal(notice, model.Notice);
        Assert.Equal(afterUnknown, model.IsResultUnknown);
        Assert.False(model.CanSave);
        Assert.Null(await model.SaveAsync(fixture.Context.Api));
        Assert.Equal(requests, fixture.Requests.Count);

        var newEdit = new LedgerOrderViewModel(memberships);
        Assert.True(newEdit.CanSave);
        Assert.NotNull(await newEdit.SaveAsync(fixture.Context.Api));
        Assert.Equal(requests + 1, fixture.Requests.Count);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ActiveOrderPausesDuringMembershipFailureWithoutLosingDraftOrRetry(bool unknown)
    {
        var memberships = Verified(Initial);
        var model = new LedgerOrderViewModel(memberships) { Selected = a };
        model.MoveDownCommand.Execute(null);
        var latest = new LedgerList([a, b, Row("ほかで参加")], Guid.NewGuid());
        var replies = new Queue<Func<HttpResponseMessage>>();
        if (unknown)
            replies.Enqueue(() => Json(new { unexpected = true }));
        replies.Enqueue(() => RevisionProblem(latest));
        using var fixture = new ManagementTestContext(_ => replies.Dequeue()(), role: "Viewer");
        if (unknown)
            Assert.Null(await model.SaveAsync(fixture.Context.Api));
        var initialRequests = fixture.Requests.Count;

        memberships.BeginRefresh();
        var moveNotified = false;
        model.MoveUpCommand.CanExecuteChanged += (_, _) => moveNotified = true;
        Assert.PropertyChanged(model, nameof(model.CanSave), model.RefreshAvailability);
        Assert.True(moveNotified);
        Assert.False(model.CanSave);
        memberships.FailRefresh();
        model.RefreshAvailability();
        Assert.False(model.MoveUpCommand.CanExecute(null));
        model.MoveUpCommand.Execute(null);
        Assert.Null(await model.SaveAsync(fixture.Context.Api));
        Assert.Equal(new[] { b, a }, model.Rows.ToArray());
        Assert.Same(a, model.Selected);
        Assert.True(model.HasOrderChanges);
        Assert.Equal(unknown, model.IsResultUnknown);
        Assert.Equal(originalRevision, model.Baseline.OrderRevision);
        Assert.Equal(initialRequests, fixture.Requests.Count);

        memberships.AcceptList(latest);
        model.RefreshAvailability();
        Assert.True(model.CanSave);
        Assert.Equal(!unknown, model.MoveUpCommand.CanExecute(null));
        Assert.Equal(initialRequests, fixture.Requests.Count);
        await Assert.ThrowsAsync<LedgerOrderConflictException>(() => model.SaveAsync(fixture.Context.Api)); // 元の版と順序で送る。
        Assert.Equal(initialRequests + 1, fixture.Requests.Count);
        using var body = JsonDocument.Parse(fixture.Requests[^1].Body!);
        Assert.Equal(originalRevision, body.RootElement.GetProperty("revision").GetGuid());
        Assert.Equal(new[] { b.LedgerId, a.LedgerId }, body.RootElement.GetProperty("ledgerIds")
            .EnumerateArray().Select(id => id.GetGuid()).ToArray());
        if (unknown)
            Assert.Equal(fixture.Requests[0].Body, fixture.Requests[^1].Body);
        Assert.Equal(originalRevision, model.Baseline.OrderRevision);
        Assert.True(model.IsConflicted);
        Assert.False(model.IsResultUnknown);
    }

    [Fact]
    public async Task ConflictReloadKeepsTheDraftThroughFailureAndOnlyUsesTheSubsequentList()
    {
        var memberships = Verified(Initial);
        var model = new LedgerOrderViewModel(memberships) { Selected = a };
        model.MoveDownCommand.Execute(null);
        var reported = new LedgerList([a], Guid.NewGuid());
        var fresh = new LedgerList([], Guid.NewGuid());
        var reads = 0;
        using var fixture = new ManagementTestContext(request => request.Method == HttpMethod.Put
            ? RevisionProblem(reported) : ++reads == 1 ? StoreUnavailable() : Json(fresh));
        var api = fixture.Context.Api;
        await Assert.ThrowsAsync<LedgerOrderConflictException>(() => model.SaveAsync(api));
        Assert.True(model.IsConflicted);
        Assert.False(model.CanSave);
        Assert.False(model.MoveUpCommand.CanExecute(null));
        model.MoveUpCommand.Execute(null);
        model.Resume(reported);
        Assert.Equal(originalRevision, model.Baseline.OrderRevision);
        Assert.Equal(new[] { b, a }, model.Rows.ToArray());
        Assert.Same(a, model.Selected);
        Assert.Null(await model.SaveAsync(api));
        Assert.Single(fixture.Requests);

        await Assert.ThrowsAsync<LedgerRequestException>(() => api.ListLedgersAsync());
        model.ReloadFailed();
        Assert.Same(a, model.Selected);
        Assert.True(model.HasOrderChanges);
        Assert.False(model.CanSave);
        Assert.Contains("再読込", model.Notice);
        var latest = await api.ListLedgersAsync();
        memberships.AcceptList(latest);
        model.ReloadVerified(latest);
        Assert.Equal(fresh.OrderRevision, model.Baseline.OrderRevision);
        Assert.Empty(model.Rows);
        Assert.Null(model.Selected);
        Assert.False(model.HasOrderChanges);
        Assert.False(model.HasNotice);
        Assert.False(model.IsConflicted);
        Assert.True(model.CanSave);
        Assert.Equal(new[] { HttpMethod.Put, HttpMethod.Get, HttpMethod.Get }, fixture.Requests.Select(r => r.Method));
    }

    [Fact]
    public async Task RejectedOrderVersionSurvivesClosingTheEditorAndCannotBeReinstalledByGet()
    {
        var admin = a with { Role = LedgerRole.Admin };
        var initial = new LedgerList([admin, b], originalRevision);
        var memberships = Verified(initial);
        var editor = new LedgerOrderViewModel(memberships) { Selected = admin };
        editor.MoveDownCommand.Execute(null);
        var fresh = initial with { OrderRevision = Guid.NewGuid() };
        var reads = 0;
        using var fixture = new ManagementTestContext(request => request.Method == HttpMethod.Put
            ? RevisionProblem(fresh) : Json(++reads == 1 ? initial : fresh));
        var api = fixture.Context.Api;
        await Assert.ThrowsAsync<LedgerOrderConflictException>(() => editor.SaveAsync(api));
        var stale = await api.ListLedgersAsync();
        memberships.AcceptList(stale);
        editor.ReloadVerified(stale);
        Assert.True(editor.IsConflicted);
        Assert.False(editor.CanSave);
        Assert.Equal(originalRevision, editor.Baseline.OrderRevision);
        Assert.Same(admin, editor.Selected);
        Assert.Equal(new[] { b, admin }, editor.Rows.ToArray());
        Assert.Null(await editor.SaveAsync(api));

        var reopened = new LedgerOrderViewModel(memberships) { Selected = admin };
        Assert.True(reopened.IsConflicted);
        Assert.False(reopened.MoveDownCommand.CanExecute(null));
        Assert.Null(await reopened.SaveAsync(api));
        Assert.True(new LedgerRenameViewModel(memberships, admin).CanSave);

        var verified = await api.ListLedgersAsync();
        memberships.AcceptList(verified);
        reopened.ReloadVerified(verified);
        Assert.True(reopened.CanSave);
        Assert.Null(reopened.Selected);
        Assert.Equal(fresh.OrderRevision, reopened.Baseline.OrderRevision);
        Assert.True(new LedgerOrderViewModel(memberships).CanSave);
        memberships.AcceptList(initial);
        Assert.False(new LedgerOrderViewModel(memberships).CanSave);
        Assert.Equal(new[] { HttpMethod.Put, HttpMethod.Get, HttpMethod.Get }, fixture.Requests.Select(r => r.Method));

        memberships.ClearList();
        memberships.AcceptList(initial);
        Assert.False(new LedgerOrderViewModel(memberships).CanSave);
        memberships.Clear();
        memberships.AcceptList(initial);
        Assert.True(new LedgerOrderViewModel(memberships).CanSave);
    }

    [Fact]
    public async Task FirstDefiniteFailureDoesNotLockEditing()
    {
        var model = new LedgerOrderViewModel(Verified(Initial)) { Selected = a };
        model.MoveDownCommand.Execute(null);
        using var fixture = new ManagementTestContext(_ => StoreUnavailable());
        Assert.Null(await model.SaveAsync(fixture.Context.Api));
        Assert.False(model.IsResultUnknown);
        Assert.True(model.HasNotice);
        Assert.True(model.MoveUpCommand.CanExecute(null));
        model.MoveUpCommand.Execute(null);
        Assert.False(model.HasOrderChanges);
        Assert.Single(fixture.Requests);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SameAccountResumeRetainsOriginalRevisionIdsSelectionAndUnknownState(bool unknown)
    {
        var model = new LedgerOrderViewModel(Verified(Initial)) { Selected = a };
        model.MoveDownCommand.Execute(null);
        var latestA = a with { Name = "新しい名称", Revision = Guid.NewGuid() };
        var latest = new LedgerList([latestA, Row("追加された家計簿")], Guid.NewGuid());
        var replies = new Queue<Func<HttpResponseMessage>>();
        if (unknown)
            replies.Enqueue(() => Json(new { unexpected = true }));
        replies.Enqueue(() => new(HttpStatusCode.Unauthorized));
        replies.Enqueue(() => RevisionProblem(latest));
        using var fixture = new ManagementTestContext(_ => replies.Dequeue()(), role: "Viewer")
        {
            RejectPermissionAuthentication = true
        };
        if (unknown)
            Assert.Null(await model.SaveAsync(fixture.Context.Api));
        await Assert.ThrowsAsync<AuthenticationRejectedException>(() => model.SaveAsync(fixture.Context.Api));
        var requestCount = fixture.Requests.Count;

        fixture.RestoreAuthentication();
        model.Resume(latest);

        Assert.Equal(requestCount, fixture.Requests.Count);
        Assert.Same(latest, model.Baseline);
        Assert.Equal(new[] { b, latestA }, model.Rows.ToArray());
        Assert.Same(latestA, model.Selected);
        Assert.True(model.HasOrderChanges);
        Assert.Equal(unknown, model.IsResultUnknown);
        Assert.Contains(unknown ? "保存結果" : "復元", model.Notice);
        await Assert.ThrowsAsync<LedgerOrderConflictException>(() => model.SaveAsync(fixture.Context.Api));
        Assert.Equal(fixture.Requests[0].Body, fixture.Requests[^1].Body);
        Assert.Equal(requestCount + 1, fixture.Requests.Count);
        Assert.Equal(new[] { b, latestA }, model.Rows.ToArray());
        Assert.Same(latestA, model.Selected);
        Assert.True(model.HasOrderChanges);
        Assert.True(model.IsConflicted);
        Assert.False(model.IsResultUnknown);
    }
}
