using System.Net;
using System.Text;
using Monetail.Windows.Presentation.Management;
using Xunit;

namespace Monetail.Windows.Presentation.Tests;

public sealed class InvitationRequestConflictTests
{
    [Theory]
    [InlineData("empty")]
    [InlineData("old")]
    [InlineData("unknown")]
    public async Task UnrecognizedConflictKeepsOriginalInvitationUntilExplicitRetry(string variant)
    {
        using var fixture = new ManagementTestContext(_ => variant switch
        {
            "empty" => new HttpResponseMessage(HttpStatusCode.Conflict),
            "old" => ManagementTestContext.Json(new { code = "old_conflict" }, HttpStatusCode.Conflict),
            _ => new HttpResponseMessage(HttpStatusCode.Conflict)
            {
                Content = new StringContent("""{"type":"urn:unknown","title":"競合","detail":"競合","status":409}""",
                    Encoding.UTF8, "application/problem+json")
            }
        });
        using var model = new ParticipantsManagementViewModel(fixture.Context);

        await model.IssueCommand.ExecuteAsync(null);
        var draft = model.InvitationDraft;
        Assert.NotNull(draft);
        Assert.Single(fixture.Requests);
        Assert.Equal($"\"{draft.RequestId:D}\"", fixture.Requests[0].Key);
        Assert.Equal("{}", fixture.Requests[0].Body);
        Assert.Equal("再試行", model.IssueText);

        await model.IssueCommand.ExecuteAsync(null);
        Assert.Same(draft, model.InvitationDraft);
        Assert.Equal(2, fixture.Requests.Count);
        Assert.Equal(fixture.Requests[0], fixture.Requests[1]);
        Assert.Equal(0, fixture.PermissionReads);
    }

    [Theory]
    [InlineData(413, false)]
    [InlineData(415, false)]
    [InlineData(413, true)]
    [InlineData(415, true)]
    public async Task InvitationBoundaryRefusalBlocksUnshrinkableRequestsWithoutLosingPreviousUncertainty(int status, bool unknown)
    {
        var writes = 0;
        using var fixture = new ManagementTestContext(_ => new HttpResponseMessage(
            ++writes == 1 && unknown ? HttpStatusCode.BadGateway : (HttpStatusCode)status));
        using var model = new ParticipantsManagementViewModel(fixture.Context);
        await model.IssueCommand.ExecuteAsync(null);
        if (unknown)
        {
            var draft = model.InvitationDraft;
            Assert.NotNull(draft);
            Assert.True(model.ShowInvitationDraftNotice);
            await model.IssueCommand.ExecuteAsync(null);
            Assert.Same(draft, model.InvitationDraft);
            Assert.Equal(fixture.Requests[0], fixture.Requests[1]);
            Assert.Contains("元の要求を保持", model.InvitationNotice);
        }
        else
        {
            Assert.Null(model.InvitationDraft);
        }
        Assert.Contains(status == 413 ? "上限" : "形式", model.InvitationNotice);
        Assert.Equal(status != 413, model.IssueCommand.CanExecute(null));
        Assert.Equal(unknown && status != 413, model.ShowInvitationDraftNotice);
        if (status == 413)
            await model.IssueCommand.ExecuteAsync(null);
        Assert.Equal(unknown ? 2 : 1, fixture.Requests.Count);
        Assert.Equal(0, fixture.PermissionReads);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task StoreFailureDistinguishesFirstRefusalFromUnknownPreviousRequest(bool wasUnknown)
    {
        var sends = 0;
        using var fixture = new ManagementTestContext(_ => ++sends == 1 && wasUnknown
            ? new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)
            : ManagementTestContext.StoreUnavailable());
        using var model = new ParticipantsManagementViewModel(fixture.Context);
        await model.IssueCommand.ExecuteAsync(null);
        if (wasUnknown)
        {
            var draft = model.InvitationDraft;
            Assert.NotNull(draft);
            await model.IssueCommand.ExecuteAsync(null);
            Assert.Same(draft, model.InvitationDraft);
            Assert.Equal(fixture.Requests[0], fixture.Requests[1]);
            Assert.Equal("再試行", model.IssueText);
            Assert.Contains("元の要求を保持", model.InvitationNotice);
        }
        else
        {
            Assert.Null(model.InvitationDraft);
            Assert.True(model.IssueCommand.CanExecute(null));
        }
        Assert.Equal(wasUnknown ? 2 : 1, fixture.Requests.Count);
        Assert.Equal(wasUnknown, model.InvitationNotice!.StartsWith("招待の発行結果を確認できませんでした。", StringComparison.Ordinal));
        Assert.Contains("一時的に利用できません", model.InvitationNotice);
        Assert.DoesNotContain("非公開", model.InvitationNotice);
        Assert.Equal(0, fixture.PermissionReads);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task InvitationConflictEndsOldRequestAndNewIssueRequiresExplicitAction(bool wasUnknown)
    {
        var writes = 0;
        using var fixture = new ManagementTestContext(_ =>
        {
            writes++;
            if (writes == (wasUnknown ? 2 : 1))
                return new HttpResponseMessage(HttpStatusCode.UnprocessableEntity)
                {
                    Content = new StringContent("""{"type":"https://github.com/k-o-a-b-c/monetail/blob/main/docs/specs/api/common/errors.md#request_conflict","title":"要求IDが使用済みです。","status":422,"detail":"別の操作で使用済みです。"}""",
                        Encoding.UTF8, "application/problem+json")
                };
            return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
        });
        using var model = new ParticipantsManagementViewModel(fixture.Context);

        await model.IssueCommand.ExecuteAsync(null);
        if (wasUnknown)
        {
            Assert.NotNull(model.InvitationDraft);
            Assert.Equal("再試行", model.IssueText);
            await model.IssueCommand.ExecuteAsync(null);
            Assert.Equal(fixture.Requests[0].Key, fixture.Requests[1].Key);
        }
        var oldRequests = wasUnknown ? 2 : 1;
        Assert.Equal(oldRequests, fixture.Requests.Count);
        Assert.Null(model.InvitationDraft);
        Assert.Equal("新しい招待リンクを発行", model.IssueText);
        Assert.Contains("終了", model.InvitationNotice);
        Assert.Equal(wasUnknown, model.InvitationNotice!.Contains("未確認", StringComparison.Ordinal));
        Assert.True(model.IssueCommand.CanExecute(null));
        var oldKey = fixture.Requests[0].Key;

        await model.IssueCommand.ExecuteAsync(null);
        Assert.Equal(oldRequests + 1, fixture.Requests.Count);
        Assert.All(fixture.Requests, request => Assert.Equal("{}", request.Body));
        Assert.All(fixture.Requests, request => Assert.NotNull(request.Key));
        Assert.NotEqual(oldKey, fixture.Requests.Last().Key);
    }
}
