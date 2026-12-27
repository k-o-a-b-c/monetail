using System.Net;
using Xunit;
using static Monetail.Api.Tests.RecordApiTestData;

namespace Monetail.Api.Tests;

public sealed partial class TransferAutofillApiTests
{
    [Theory]
    [InlineData("Viewer", true)] [InlineData("Editor", false)]
    public async Task TransferAutofillChecksViewerAndUnmappedEditorBeforeReadingHistory(string role, bool mapped)
    {
        await using var f = await RecordApiFixture.Create(); TransferCandidate(f, 1, "振替"); f.Role(role, mapped ? f.Owner : null); var capture = new TransferListCommandCapture();
        using var host = HistoryHost(f, capture); using var client = f.App.Client(host); await f.App.LoginAsync(client); var before = f.Snapshot();
        var error = await TransferAutofill(f, status: mapped ? 403 : 200, client: client);
        if (!mapped)
        {
            AssertTransferPair(error, null, null);
            Assert.Null(capture.Sql);
            Assert.Equal(before, f.Snapshot());
            return;
        }
        ForbiddenAssertions.AssertBody(error);
        Assert.Null(capture.Sql);
        Assert.Equal(before, f.Snapshot());
    }

    [Fact]
    public async Task TransferAutofillSpecifiedSourceRequiresCurrentEditorOwnershipEvenWithoutHistory()
    {
        await using var f = await RecordApiFixture.Create(); f.Role("Editor", f.Owner); var before = f.Snapshot();
        var error = await TransferAutofill(f, TransferAutofillQuery(from: D(f.OtherPayment)), 403);
        ForbiddenAssertions.AssertBody(error);
        Assert.Equal(before, f.Snapshot());
    }

    [Theory]
    [InlineData("anonymous", 401)] [InlineData("expired", 401)] [InlineData("member", 404)] [InlineData("unknown-ledger", 404)]
    public async Task TransferAutofillRequiresCurrentAuthenticationAndLedgerParticipation(string change, int status)
    {
        await using var f = await RecordApiFixture.Create(); TransferCandidate(f, 1, "振替"); using var anonymous = f.App.Client();
        if (change == "expired") f.App.Time.Advance(TimeSpan.FromDays(15)); if (change == "member") f.App.Database.Execute("DELETE FROM ledger_members"); var before = f.Snapshot();
        using var response = await (change == "anonymous" ? anonymous : f.Client).GetAsync($"/ledgers/{(change == "unknown-ledger" ? Guid.NewGuid().ToString("D") : D(f.Ledger))}/transfers/autofill?" + TransferAutofillQuery());
        Assert.Equal(status, (int)response.StatusCode); var text = await response.Content.ReadAsStringAsync(); Assert.DoesNotContain("\"fromPaymentMethodId\"", text); Assert.DoesNotContain("\"toPaymentMethodId\"", text); Assert.Equal(before, f.Snapshot());
    }

    [Theory]
    [InlineData("Editor")] [InlineData("Viewer")] [InlineData("unmapped")]
    public async Task TransferAutofillDoesNotReuseThePreviousRequestsRoleOrPerson(string change)
    {
        await using var f = await RecordApiFixture.Create();
        f.Role("Admin", f.Owner); TransferCandidate(f, 1, "振替");
        AssertTransferPair(await TransferAutofill(f), f.Payment, f.OtherPayment);

        f.Role(change == "unmapped" ? "Admin" : change, change == "unmapped" ? null : f.Owner);
        if (change == "Viewer")
            ForbiddenAssertions.AssertBody(await TransferAutofill(f, status: 403));
        else
            AssertTransferPair(await TransferAutofill(f), null, null);
    }

    [Fact]
    public async Task TransferAutofillReadFailureDoesNotDiscloseCandidateOrWrite()
    {
        await using var f = await RecordApiFixture.Create(); f.Role("Admin", f.Owner);
        var failure = new FailRecordQuery("FROM ledger_transfers t");
        using var host = HistoryHost(f, failure); using var client = f.App.Client(host); await f.App.LoginAsync(client);
        var before = f.Snapshot();
        var error = await TransferAutofill(f, status: 500, client: client);
        Assert.True(failure.Triggered); StoreProblemAssertions.AssertInternalError(error);
        Assert.False(error.ContainsKey("fromPaymentMethodId")); Assert.Equal(before, f.Snapshot());
    }

    [Fact]
    public async Task TransferAutofillSharesReadLimitWithSuggestionsAndOtherLedgerReads()
    {
        await using var f = await RecordApiFixture.Create(); var before = f.Snapshot();
        for (var i = 0; i < 60; i++) { await TransferAutofill(f); await TransferSuggestions(f); }
        using var fill = await f.Client.GetAsync($"/ledgers/{D(f.Ledger)}/transfers/autofill?" + TransferAutofillQuery()); Assert.Equal(HttpStatusCode.TooManyRequests, fill.StatusCode);
        using var list = await f.Client.GetAsync(TransferRoot(f) + "?month=all"); Assert.Equal(HttpStatusCode.TooManyRequests, list.StatusCode); Assert.Equal(before, f.Snapshot());
    }
}
