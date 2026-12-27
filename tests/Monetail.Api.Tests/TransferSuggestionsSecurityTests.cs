using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Xunit;
using static Monetail.Api.Tests.RecordApiTestData;
using static Monetail.Api.Tests.AuthDatabaseFixture;

namespace Monetail.Api.Tests;

public sealed partial class TransferSuggestionsApiTests
{
    [Theory]
    [InlineData("Admin")] [InlineData("Editor")] [InlineData("Viewer")]
    public async Task TransferSuggestionsAllMembersCanReadOtherOwnersWithoutPersonMapping(string role)
    {
        await using var f = await RecordApiFixture.Create(); TransferCandidate(f, 1, "候補"); f.Role(role); var before = f.Snapshot();
        Assert.Equal(new[] { "候補" }, Names(await TransferSuggestions(f))); Assert.Equal(before, f.Snapshot());
    }

    [Theory]
    [InlineData("anonymous", 401)] [InlineData("expired", 401)] [InlineData("removed", 404)] [InlineData("unknown-ledger", 404)]
    public async Task TransferSuggestionsDoNotExposeHistoryWithoutCurrentAuthenticationAndMembership(string kind, int status)
    {
        await using var f = await RecordApiFixture.Create(); TransferCandidate(f, 1, "非公開の候補"); using var anonymous = f.App.Client();
        if (kind == "expired") f.App.Time.Advance(TimeSpan.FromDays(15)); if (kind == "removed") f.App.Database.Execute("DELETE FROM ledger_members"); var before = f.Snapshot();
        using var response = await (kind == "anonymous" ? anonymous : f.Client).GetAsync($"/ledgers/{(kind == "unknown-ledger" ? Guid.NewGuid().ToString("D") : D(f.Ledger))}/transfers/suggestions");
        Assert.Equal(status, (int)response.StatusCode); var text = await response.Content.ReadAsStringAsync(); Assert.DoesNotContain("非公開の候補", text); Assert.DoesNotContain("\"suggestions\"", text); Assert.Equal(before, f.Snapshot());
    }

    [Fact]
    public async Task TransferSuggestionsDoesNotExposeDataOnReadFailure()
    {
        await using var f = await RecordApiFixture.Create(); TransferCandidate(f, 1, "候補");
        var failure = new FailRecordQuery("AS Value FROM ledger_transfers t");
        using var host = HistoryHost(f, failure); using var client = f.App.Client(host); await f.App.LoginAsync(client);
        var before = f.Snapshot(); var error = await TransferSuggestions(f, status: 500, client: client);
        Assert.True(failure.Triggered); StoreProblemAssertions.AssertInternalError(error);
        Assert.False(error.ContainsKey("suggestions")); Assert.Equal(before, f.Snapshot());
    }

    [Fact]
    public async Task TransferSuggestionsShareTheOneHundredTwentyReadQuotaWithTransferListAndPeople()
    {
        await using var f = await RecordApiFixture.Create(); var before = f.Snapshot();
        for (var i = 0; i < 60; i++) { await TransferSuggestions(f); await TransferPage(f, "month=all"); }
        using var candidate = await f.Client.GetAsync($"/ledgers/{D(f.Ledger)}/transfers/suggestions"); Assert.Equal(HttpStatusCode.TooManyRequests, candidate.StatusCode);
        using var people = await f.Client.GetAsync($"/ledgers/{D(f.Ledger)}/people"); Assert.Equal(HttpStatusCode.TooManyRequests, people.StatusCode); Assert.Equal(before, f.Snapshot());
    }

    [Fact]
    public async Task TransferSuggestionsSeparateHouseholdsEvenWithSameTransferIds()
    {
        await using var f = await RecordApiFixture.Create(); TransferCandidate(f, 1, "公開名");
        using var ledger = await f.Client.PostBusinessAsync("/ledgers", new { requestId = Guid.NewGuid(), name = "別家計簿" }); Assert.Equal(HttpStatusCode.Created, ledger.StatusCode);
        var other = (await ledger.ReadCreatedLedgerAsync()).LedgerId.ToString("D");
        using var person = await f.Client.PostBusinessAsync($"/ledgers/{D(other)}/people", new { requestId = Guid.NewGuid(), name = "別人物" }); Assert.Equal(HttpStatusCode.Created, person.StatusCode);
        var owner = (await person.Content.ReadFromJsonAsync<JsonObject>())!["people"]![0]!["personId"]!.GetValue<string>(); var payments = new List<string>();
        foreach (var name in new[] { "振替元", "振替先" })
        {
            using var payment = await f.Client.PostBusinessAsync($"/ledgers/{D(other)}/payment-methods", new { requestId = Guid.NewGuid(), ownerPersonId = D(owner), name }); Assert.Equal(HttpStatusCode.Created, payment.StatusCode);
            payments.Add(PaymentIdNamed((await payment.Content.ReadFromJsonAsync<JsonObject>())!, name));
        }
        SeedTransferList(f, 1, payments[0], payments[1], name: "別家計簿の名前", ledger: other); var before = f.Snapshot();
        Assert.Equal(new[] { "公開名" }, Names(await TransferSuggestions(f))); Assert.Equal(new[] { "別家計簿の名前" }, Names(await TransferSuggestions(f, ledger: other)));
        Assert.Empty(Names(await TransferSuggestions(f, "q=" + Uri.EscapeDataString("別家計簿")))); Assert.Equal(before, f.Snapshot());
        f.App.Database.Execute($"DELETE FROM ledger_members WHERE ledger_id='{DbUuid(other)}'"); before = f.Snapshot();
        var denied = await TransferSuggestions(f, status: 404, ledger: other); Assert.False(denied.ContainsKey("suggestions")); Assert.Equal(before, f.Snapshot());
    }

    [Fact]
    public async Task TransferSuggestionsConcurrentSearchesKeepTheirOwnParametersAndDoNotWrite()
    {
        await using var f = await RecordApiFixture.Create(); for (var i = 1; i <= 8; i++) TransferCandidate(f, i, "候補" + i); var before = f.Snapshot();
        await Task.WhenAll(Enumerable.Range(1, 8).Select(async i => Assert.Equal(new[] { "候補" + i }, Names(await TransferSuggestions(f, "q=" + i))))); Assert.Equal(before, f.Snapshot());
    }
}
