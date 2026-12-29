using System.Net;
using Monetail.Domain.Ledgers;
using Monetail.Windows.Client.Transport;
using Monetail.Windows.Presentation.Management;
using Xunit;
using static Monetail.Windows.Presentation.Tests.ManagementTestContext;

namespace Monetail.Windows.Presentation.Tests;

public sealed class LedgerRowActionsTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DeleteReadOnAnotherLedgerNeverRebindsOpenedLedgerOrResubmits(bool conflict)
    {
        var original = new LedgerInfo(Guid.NewGuid(), "対象B", LedgerRole.Admin, Guid.NewGuid(), null);
        var fresh = original with { Name = "変更後", Revision = Guid.NewGuid() };
        using var fixture = new ManagementTestContext(request => request.Method == HttpMethod.Get ? Json(fresh) :
            conflict ? RevisionProblem() : IndividualFailure(HttpStatusCode.NotFound));
        var choices = new LedgerChoiceState();
        choices.AcceptList(new([original], Guid.NewGuid()));
        var editor = new LedgerDeleteViewModel(original);
        Guid? selected = null;
        var actions = new LedgerRowActions(fixture.Context.Api, choices, fixture.Context.LedgerId, default,
            () => true, id => selected = id, _ => throw new InvalidOperationException("別の家計簿を反映した"));

        Assert.Null(await actions.DeleteAsync(editor));
        if (conflict)
        {
            Assert.Equal(LedgerDeleteViewModel.Read.Reload, editor.Retry);
            Assert.False(editor.CanDelete);
            Assert.False(choices.CanManageRow(original));
            Assert.Single(fixture.Requests);
            Assert.Null(await actions.DeleteAsync(editor));
        }
        Assert.Equal(new[] { HttpMethod.Delete, HttpMethod.Get }, fixture.Requests.Select(x => x.Method));
        Assert.Equal(original.LedgerId, selected);
        Assert.True(choices.CanManageRow(fresh));
        Assert.True(editor.CanDelete);
        // 明示再読込だけが削除の確認対象と元版を入れ替える。
        Assert.Equal(conflict ? fresh : original, editor.Target);
    }
}
