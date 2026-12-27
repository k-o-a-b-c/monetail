using System.Net;
using Xunit;
using static Monetail.Api.Tests.AuthDatabaseFixture;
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
    [InlineData("person")]
    [InlineData("viewer")]
    [InlineData("editor")]
    [InlineData("unmapped")]
    [InlineData("from-owner")]
    [InlineData("to-owner")]
    public async Task TransferAutofillKeepsOneSnapshotWhenScopeChangesBeforeReadingHistory(string change)
    {
        await using var f = await RecordApiFixture.Create();
        var own = await OwnTransferPayment(f);
        // Adminだけが選べる一組の履歴も含め、Editorへの降格をViewerと区別する。
        var to = change == "editor" ? f.OtherPayment : own;
        var transfer = AutofillTransfer(f, 1, f.Payment, to);
        await AddOtherLedgerAdmin(f);
        f.Role(change is "editor" or "unmapped" ? "Admin" : "Editor", f.Owner);

        var member = $"WHERE ledger_id='{DbUuid(f.Ledger)}' AND auth_user_id='{f.App.UserId}'";
        var row = $"WHERE ledger_id='{DbUuid(f.Ledger)}' AND id='{DbUuid(transfer)}'";
        var revision = DbUuid(Guid.NewGuid());
        // 支払方法の所有者は不変。履歴の振替元または振替先を別人物の支払方法に更新する。
        var sql = change switch
        {
            "person" => $"UPDATE ledger_members SET person_id='{DbUuid(f.Other)}',revision='{revision}' {member}",
            "editor" => $"UPDATE ledger_members SET role='Editor',revision='{revision}' {member}",
            "unmapped" => $"UPDATE ledger_members SET person_id=NULL,revision='{revision}' {member}",
            "viewer" => $"UPDATE ledger_members SET role='Viewer',revision='{revision}' {member}",
            "from-owner" => $"UPDATE ledger_transfers SET from_payment_method_id='{DbUuid(f.OtherPayment)}',revision='{revision}' {row}",
            "to-owner" => $"UPDATE ledger_transfers SET to_payment_method_id='{DbUuid(f.OtherPayment)}',revision='{revision}' {row}",
            _ => throw new ArgumentOutOfRangeException(nameof(change))
        };
        var probe = new CommitBeforeRecordRead("FROM ledger_transfers t", f.App.Database, sql);
        using var host = HistoryHost(f, probe); using var client = f.App.Client(host);
        client.DefaultRequestHeaders.Add("Cookie", f.App.SessionCookie);

        AssertTransferPair(await TransferAutofill(f, client: client), f.Payment, to);
        Assert.True(probe.Committed);
        if (change == "viewer")
            ForbiddenAssertions.AssertBody(await TransferAutofill(f, status: 403, client: client));
        else
            AssertTransferPair(await TransferAutofill(f, client: client), null, null);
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
