using System.Net;
using System.Text;
using Monetail.Windows.Presentation.Management;
using Xunit;

namespace Monetail.Windows.Presentation.Tests;

public sealed class InvitationRequestConflictTests
{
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
