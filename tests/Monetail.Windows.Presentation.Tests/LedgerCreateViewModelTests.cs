using System.Net;
using Monetail.Windows.Presentation.Management;
using Xunit;

namespace Monetail.Windows.Presentation.Tests;

public sealed class LedgerCreateViewModelTests
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task TerminalRefusalKeepsInputAndEndsOriginalRequest(bool replay, bool notFound)
    {
        var first = true;
        using var fixture = new ManagementTestContext(_ =>
        {
            if (replay && first)
            {
                first = false;
                throw new HttpRequestException("合成の受信中断");
            }
            return notFound ? ManagementTestContext.IndividualFailure(HttpStatusCode.NotFound) :
                new HttpResponseMessage(HttpStatusCode.UnprocessableEntity)
                {
                    Content = new StringContent("""{"type":"https://github.com/k-o-a-b-c/monetail/blob/main/docs/specs/api/common/errors.md#request_conflict","title":"要求の競合","status":422,"detail":"要求を確認してください。"}""",
                        System.Text.Encoding.UTF8, "application/problem+json")
                };
        });
        var editor = new LedgerCreateViewModel { Name = "  入力  " };
        Assert.Null(editor.Draft);
        Assert.True(editor.CanSubmit);
        editor.PrepareSubmission();
        if (replay)
        {
            Assert.Null(await editor.SubmitPreparedAsync(fixture.Context.Api, default));
            Assert.NotNull(editor.Draft);
            Assert.Equal("入力", editor.Draft.Name);
            Assert.True(editor.CanSubmit);
            editor.Name = "変更しない";
        }
        Assert.Null(await editor.SubmitPreparedAsync(fixture.Context.Api, default));
        Assert.True(editor.IsReadOnly);
        Assert.False(editor.CanSubmit);
        Assert.Equal(!notFound, editor.IsRejected);
        Assert.Equal(notFound, editor.NeedsMembership);
        Assert.Equal("  入力  ", editor.Name);
        Assert.Null(editor.Draft);
        editor.Resume();
        Assert.Null(await editor.SubmitPreparedAsync(fixture.Context.Api, default));
        Assert.Equal(replay ? 2 : 1, fixture.Requests.Count);
        Assert.All(fixture.Requests, request =>
        {
            Assert.Equal(HttpMethod.Post, request.Method);
            Assert.Equal("/ledgers", request.Path);
            Assert.NotNull(request.Key);
            Assert.Equal(fixture.Requests[0].Key, request.Key);
            Assert.Equal(fixture.Requests[0].Body, request.Body);
        });
        if (notFound)
        {
            editor.MembershipRead();
            Assert.False(editor.NeedsMembership);
            Assert.False(editor.CanSubmit);
            Assert.False(editor.IsRejected);
        }
    }
}
