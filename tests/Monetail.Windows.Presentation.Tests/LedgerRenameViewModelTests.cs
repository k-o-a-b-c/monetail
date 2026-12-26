using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Monetail.Domain.Ledgers;
using Monetail.Windows.Authentication;
using Monetail.Windows.Client.Transport;
using Monetail.Windows.Presentation.Management;
using Xunit;
using static Monetail.Windows.Presentation.Tests.ManagementTestContext;

namespace Monetail.Windows.Presentation.Tests;

public sealed class LedgerRenameViewModelTests
{
    private readonly LedgerChoiceState memberships = new();
    private readonly LedgerInfo target = new(Guid.NewGuid(), "家庭", LedgerRole.Admin, Guid.NewGuid(), null);
    private readonly LedgerInfo other = new(Guid.NewGuid(), "仕事", LedgerRole.Admin, Guid.NewGuid(), null);

    private LedgerList Saved(string name) => new([other, target with { Name = name, Revision = Guid.NewGuid() }], Guid.NewGuid());

    [Fact]
    public async Task SaveNormalizesNameAndTargetsOnlySelectedLedgerWithoutOpeningIt()
    {
        var model = new LedgerRenameViewModel(memberships, target) { Name = "   " };
        using var fixture = new ManagementTestContext(_ => Json(Saved(other.Name)));
        Assert.Null(await model.SaveAsync(fixture.Context.Api));
        Assert.True(model.HasNameError);
        Assert.Empty(fixture.Requests);
        model.Name = " 仕\r\n事 ";
        Assert.False(model.HasNameError);
        var saved = await model.SaveAsync(fixture.Context.Api);
        Assert.NotNull(saved);
        Assert.Equal(other.Name, saved.Ledgers[1].Name);
        var request = Assert.Single(fixture.Requests);
        Assert.Equal(HttpMethod.Patch, request.Method);
        Assert.Equal($"/ledgers/{target.LedgerId:D}", request.Path);
        Assert.Null(request.Key);
        using var body = JsonDocument.Parse(request.Body!);
        Assert.Equal(other.Name, body.RootElement.GetProperty("name").GetString());
        Assert.Equal(target.Revision, body.RootElement.GetProperty("revision").GetGuid());
        Assert.Equal(0, fixture.PermissionReads);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OnlyTheTargetsActualNameChangeMayAdvanceItsRevision(bool rename)
    {
        var requested = rename ? "新名" : target.Name;
        var model = new LedgerRenameViewModel(memberships, target) { Name = $" {requested} " };
        var updatedRevision = Guid.NewGuid();
        var changedOther = other with { Name = "同時変更", Revision = Guid.NewGuid() };
        var attempts = 0;
        using var fixture = new ManagementTestContext(_ =>
        {
            // 初回も明示再送も、送信名は正しいが対象行版だけが矛盾している。
            var valid = ++attempts == 3;
            var revision = rename == valid ? updatedRevision : target.Revision;
            return Json(new LedgerList([changedOther, target with { Name = requested, Revision = revision }], Guid.NewGuid()));
        });

        for (var i = 1; i <= 2; i++)
        {
            Assert.Null(await model.SaveAsync(fixture.Context.Api));
            Assert.Equal(i, fixture.Requests.Count);
            Assert.True(model.IsResultUnknown);
            Assert.True(model.IsReadOnly);
            Assert.True(model.CanSave);
            Assert.False(model.IsConflicted);
            model.Name = "別の入力";
            Assert.Equal($" {requested} ", model.Name);
            Assert.Equal(target, model.Target);
        }

        var saved = await model.SaveAsync(fixture.Context.Api);
        Assert.NotNull(saved);
        Assert.False(model.IsResultUnknown);
        Assert.Equal(changedOther, saved.Ledgers[0]);
        Assert.Equal(rename ? updatedRevision : target.Revision, saved.Ledgers[1].Revision);
        Assert.Equal(3, fixture.Requests.Count);
        Assert.All(fixture.Requests, request =>
        {
            Assert.Equal(HttpMethod.Patch, request.Method);
            Assert.Equal(fixture.Requests[0].Body, request.Body);
        });
    }

    [Fact]
    public async Task NonAdminCannotEditOrSaveEvenThoughOtherLedgerIsAdmin()
    {
        var model = new LedgerRenameViewModel(memberships, target with { Role = LedgerRole.Viewer });
        using var fixture = new ManagementTestContext(_ => throw new InvalidOperationException());
        model.Name = "書き換え";
        Assert.Equal(target.Name, model.Name);
        Assert.True(model.IsReadOnly);
        Assert.False(model.CanSave);
        Assert.Null(await model.SaveAsync(fixture.Context.Api));
        Assert.Empty(fixture.Requests);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ConflictLocksTheOriginalUntilExplicitIndividualGetSucceeds(bool afterUnknown)
    {
        var conflict = target with { Name = "409の名前", Revision = Guid.NewGuid() };
        var fresh = target with { Name = "再読込した名前", Revision = Guid.NewGuid() };
        var model = new LedgerRenameViewModel(memberships, target) { Name = " 未保存 " };
        var reads = 0;
        var writes = 0;
        using var fixture = new ManagementTestContext(request =>
        {
            if (request.Method == HttpMethod.Get)
                return ++reads == 1 ? StoreUnavailable() : Json(fresh);
            if (afterUnknown && writes++ == 0)
                return Json(new { invalid = true });
            return model.Target == target ? RevisionProblem(conflict) : Json(Saved("次"));
        });
        var api = fixture.Context.Api;
        if (afterUnknown)
        {
            Assert.Null(await model.SaveAsync(api));
            Assert.True(model.IsResultUnknown);
        }
        Assert.Null(await model.SaveAsync(api));
        var requests = fixture.Requests.Count;
        Assert.Equal(afterUnknown, model.Notice!.Contains("前回の保存結果は未確認"));
        Assert.False(model.IsResultUnknown);
        Assert.True(model.IsConflicted);
        Assert.True(model.IsReadOnly);
        Assert.False(model.CanSave);
        Assert.True(model.CanReload);
        model.Name = "別の入力";
        Assert.Equal(" 未保存 ", model.Name);
        Assert.Equal(target, model.Target);
        Assert.Null(await model.SaveAsync(api));
        Assert.Equal(requests, fixture.Requests.Count);
        Assert.Equal(0, reads);

        await Assert.ThrowsAsync<LedgerRequestException>(() =>
            api.ReadLedgerRenameTargetAsync(target.LedgerId, fixture.Context.LedgerId));
        model.ReloadFailed();
        // 別経路で権限確認が成功しても、入力破棄への同意の代用にしない。
        model.ApplyPermission(fresh);
        Assert.True(model.IsReadOnly);
        Assert.True(model.CanReload);
        Assert.Equal(" 未保存 ", model.Name);
        Assert.Equal(target, model.Target);
        Assert.Equal(requests + 1, fixture.Requests.Count);
        model.ReloadVerified(await api.ReadLedgerRenameTargetAsync(target.LedgerId, fixture.Context.LedgerId));
        Assert.Equal(fresh, model.Target);
        Assert.Equal(fresh.Name, model.Name);
        Assert.False(model.IsConflicted);
        Assert.False(model.IsReadOnly);
        Assert.False(model.HasNotice);
        Assert.Equal(2, reads);
        Assert.Equal(requests + 2, fixture.Requests.Count);
        model.Name = "次";
        Assert.NotNull(await model.SaveAsync(api));
        using var body = JsonDocument.Parse(fixture.Requests[^1].Body!);
        Assert.Equal(fresh.Revision, body.RootElement.GetProperty("revision").GetGuid());
        Assert.All(fixture.Requests, request => Assert.Equal($"/ledgers/{target.LedgerId:D}", request.Path));
        Assert.Equal(0, fixture.PermissionReads);
    }

    [Fact]
    public async Task RejectedRowVersionSurvivesClosingTheEditorAndCannotBeReinstalledByGet()
    {
        var unaffected = other with { Revision = target.Revision };
        var current = target with { Name = "取得した名前", Revision = Guid.NewGuid() };
        memberships.AcceptList(new([target, unaffected], Guid.NewGuid()));
        var editor = new LedgerRenameViewModel(memberships, target) { Name = "元の入力" };
        var reads = 0;
        using var fixture = new ManagementTestContext(request => request.Method == HttpMethod.Patch
            ? RevisionProblem(current) : Json(++reads == 1 ? target : current));
        var api = fixture.Context.Api;
        Assert.Null(await editor.SaveAsync(api));
        var stale = await api.ReadLedgerRenameTargetAsync(target.LedgerId, null);
        editor.ReloadVerified(stale);
        memberships.AcceptPermission(stale);
        Assert.Equal("元の入力", editor.Name);
        Assert.Equal(target, editor.Target);
        Assert.True(editor.CanReload);
        Assert.False(editor.CanSave);
        Assert.Null(await editor.SaveAsync(api));

        var reopened = new LedgerRenameViewModel(memberships, memberships.List!.Ledgers[0]);
        Assert.True(reopened.IsReadOnly);
        Assert.True(reopened.CanReload);
        Assert.Null(await reopened.SaveAsync(api));
        Assert.True(new LedgerRenameViewModel(memberships, unaffected).CanSave);
        Assert.True(new LedgerOrderViewModel(memberships).CanSave);

        var verified = await api.ReadLedgerRenameTargetAsync(target.LedgerId, null);
        memberships.AcceptPermission(verified);
        reopened.ReloadVerified(verified);
        Assert.Equal(current.Name, reopened.Name);
        Assert.True(reopened.CanSave);
        Assert.True(new LedgerRenameViewModel(memberships, memberships.List!.Ledgers[0]).CanSave);
        Assert.False(new LedgerRenameViewModel(memberships, target).CanSave);
        Assert.Equal(new[] { HttpMethod.Patch, HttpMethod.Get, HttpMethod.Get }, fixture.Requests.Select(r => r.Method));

        memberships.ClearList();
        Assert.False(new LedgerRenameViewModel(memberships, target).CanSave);
        memberships.Clear();
        Assert.True(new LedgerRenameViewModel(memberships, target).CanSave);
    }

    [Fact]
    public async Task UnknownRetainsInputAndExactRequestAcrossBoundariesAndConfirmedAuthenticationFailure()
    {
        var model = new LedgerRenameViewModel(memberships, target) { Name = " 新\n名 " };
        var replies = new Queue<Func<HttpResponseMessage>>([
            () => Json(new { invalid = true }),
            () => new(HttpStatusCode.TooManyRequests),
            StoreUnavailable,
            () => new(HttpStatusCode.Unauthorized),
            () => Json(Saved("新名"))]);
        using var fixture = new ManagementTestContext(_ => replies.Dequeue()()) { RejectPermissionAuthentication = true };
        for (var i = 0; i < 3; i++)
        {
            Assert.Null(await model.SaveAsync(fixture.Context.Api));
            Assert.True(model.IsResultUnknown);
            Assert.True(model.IsReadOnly);
            Assert.True(model.CanSave);
            Assert.Equal("再試行", model.SaveLabel);
            model.Name = "別名";
            Assert.Equal(" 新\n名 ", model.Name);
        }
        await Assert.ThrowsAsync<AuthenticationRejectedException>(() => model.SaveAsync(fixture.Context.Api));
        var count = fixture.Requests.Count;
        fixture.RestoreAuthentication();
        model.ApplyPermission(target with { Name = "別の端末の名前", Revision = Guid.NewGuid() });
        Assert.Equal(count, fixture.Requests.Count);
        Assert.True(model.IsResultUnknown);
        Assert.Equal(target, model.Target);
        Assert.NotNull(await model.SaveAsync(fixture.Context.Api));
        Assert.All(fixture.Requests, request =>
        {
            Assert.Equal(HttpMethod.Patch, request.Method);
            Assert.Equal(fixture.Requests[0].Body, request.Body);
            Assert.Null(request.Key);
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PermissionMustBeVerifiedForTheTargetBeforeAnotherSave(bool afterUnknown)
    {
        var model = new LedgerRenameViewModel(memberships, target) { Name = "入力" };
        var count = 0;
        using var fixture = new ManagementTestContext(_ => afterUnknown && count++ == 0
            ? Json(new { invalid = true }) : IndividualFailure(HttpStatusCode.NotFound));
        if (afterUnknown)
            Assert.Null(await model.SaveAsync(fixture.Context.Api));
        var denied = await Assert.ThrowsAsync<LedgerRequestException>(() => model.SaveAsync(fixture.Context.Api));
        Assert.Equal(HttpStatusCode.NotFound, denied.StatusCode);
        Assert.True(model.NeedsPermissionCheck);
        var sent = fixture.Requests.Count;
        model.PermissionCheckFailed();
        Assert.False(model.CanSave);
        Assert.True(model.IsReadOnly);
        Assert.Null(await model.SaveAsync(fixture.Context.Api));
        model.ApplyPermission(other);
        Assert.False(model.CanSave);
        model.ApplyPermission(target with { Revision = Guid.NewGuid() });
        Assert.True(model.CanSave);
        Assert.Equal(afterUnknown, model.IsResultUnknown);
        Assert.Equal(target, model.Target);
        Assert.Equal("入力", model.Name);
        Assert.Contains("拒否", model.Notice);
        model.ApplyPermission(target with { Role = LedgerRole.Editor });
        Assert.False(model.CanSave);
        Assert.True(model.IsReadOnly);
        model.Name = "別名";
        Assert.Equal("入力", model.Name);
        model.ApplyPermission(target);
        Assert.False(model.CanSave);
        Assert.Equal(sent, fixture.Requests.Count);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CapacityBlocksRejectedOrLargerPayloadAndNeverUnlocksUnknownEdit(bool afterUnknown)
    {
        var model = new LedgerRenameViewModel(memberships, target) { Name = "abc" };
        var replies = new Queue<Func<HttpResponseMessage>>();
        if (afterUnknown)
            replies.Enqueue(() => Json(new { invalid = true }));
        replies.Enqueue(() => new(HttpStatusCode.RequestEntityTooLarge));
        replies.Enqueue(() => Json(Saved("ab")));
        using var fixture = new ManagementTestContext(_ => replies.Dequeue()());
        if (afterUnknown)
            Assert.Null(await model.SaveAsync(fixture.Context.Api));
        Assert.Null(await model.SaveAsync(fixture.Context.Api));
        var count = fixture.Requests.Count;
        Assert.Contains("上限", model.Notice);
        Assert.False(model.CanSave);
        Assert.Equal(afterUnknown, model.IsResultUnknown);
        model.ApplyPermission(target);
        Assert.False(model.CanSave);
        model.Name = "xyz";
        Assert.False(model.CanSave);
        model.Name = "界";
        Assert.False(model.CanSave);
        Assert.Null(await model.SaveAsync(fixture.Context.Api));
        Assert.Equal(count, fixture.Requests.Count);
        model.Name = "ab";
        if (afterUnknown)
        {
            Assert.False(model.CanSave);
            Assert.Equal("abc", model.Name);
        }
        else
        {
            Assert.True(model.CanSave);
            Assert.NotNull(await model.SaveAsync(fixture.Context.Api));
        }
    }

    [Fact]
    public async Task ServerNameErrorIsFieldLocalAndClearsOnCorrection()
    {
        var model = new LedgerRenameViewModel(memberships, target) { Name = "変更" };
        using var fixture = new ManagementTestContext(_ => new(HttpStatusCode.BadRequest)
        {
            Content = JsonContent.Create(new
            {
                type = "https://github.com/k-o-a-b-c/monetail/blob/main/docs/specs/api/common/errors.md#invalid_input",
                title = "入力不備", detail = "入力を確認してください。", status = 400,
                errors = new Dictionary<string, string[]> { ["name"] = ["非公開の文言"] }
            }, mediaType: new("application/problem+json"))
        });
        Assert.Null(await model.SaveAsync(fixture.Context.Api));
        Assert.True(model.HasNameError);
        Assert.False(model.HasNotice);
        Assert.Equal("変更", model.Name);
        model.Name = "変更2";
        Assert.False(model.HasNameError);
        Assert.Single(fixture.Requests);
    }
}
