using System.Net.Http.Json;
using System.Net;
using Xunit;
using static Monetail.Api.Tests.RecordApiTestData;
using static Monetail.Api.Tests.AuthDatabaseFixture;

namespace Monetail.Api.Tests;

public sealed partial class TransferListApiTests
{
    [Theory]
    [InlineData("Admin")] [InlineData("Editor")] [InlineData("Viewer")]
    public async Task TransferListAllowsEveryCurrentMemberWithoutOwnerMapping(string role)
    {
        await using var f = await RecordApiFixture.Create(); SeedTransferList(f, 1); f.Role(role);
        Assert.Single((await TransferPage(f, "month=all"))["transfers"]!.AsArray());
    }

    [Fact]
    public async Task TransferListDoesNotExposeTransfersToAnonymousExpiredOrRemovedMembers()
    {
        await using var f = await RecordApiFixture.Create(); SeedTransferList(f, 101); var cursor = (await TransferPage(f, "month=all"))["nextCursor"]!.GetValue<string>();
        using var anonymous = f.App.Client(); using var denied = await anonymous.GetAsync(TransferRoot(f) + "?month=all"); Assert.Equal(HttpStatusCode.Unauthorized, denied.StatusCode);
        // 全体Adminでも家計簿非参加なら404。カーソルの妥当性も先に公開しない。
        f.App.Database.Execute("DELETE FROM ledger_members");
        foreach (var value in new[] { cursor, "broken" })
        {
            var error = await TransferPage(f, "month=all&cursor=" + Uri.EscapeDataString(value), 404); Assert.Null(error["latest"]); Assert.False(error.ContainsKey("transfers"));
        }
        f.App.Time.Advance(TimeSpan.FromDays(15));
        using var expired = await f.Client.GetAsync(TransferRoot(f) + "?month=all"); Assert.Equal(HttpStatusCode.Unauthorized, expired.StatusCode);
    }

    [Fact]
    public async Task TransferListDoesNotExposeDataOnReadFailure()
    {
        await using var f = await RecordApiFixture.Create(); SeedTransferList(f, 1);
        var failure = new FailRecordQuery("FROM ledger_transfers t");
        using var host = HistoryHost(f, failure); using var client = f.App.Client(host); await f.App.LoginAsync(client);
        var before = f.Snapshot(); var error = await TransferPage(f, "month=all", 500, client);
        Assert.True(failure.Triggered); StoreProblemAssertions.AssertInternalError(error);
        Assert.False(error.ContainsKey("transfers")); Assert.Equal(before, f.Snapshot());
    }

    [Fact]
    public async Task TransferListSharesReadRateLimitWithExistingLedgerEndpoints()
    {
        await using var f = await RecordApiFixture.Create();
        for (var i = 0; i < 120; i++) await TransferPage(f, "month=all");
        using var response = await f.Client.GetAsync($"/ledgers/{f.Ledger}/people"); Assert.Equal(HttpStatusCode.TooManyRequests, response.StatusCode);
    }

    [Fact]
    public async Task TransferListSeparatesSameIdsAndForeignMasterFiltersByLedger()
    {
        await using var f = await RecordApiFixture.Create(); SeedTransferList(f, 1);
        using var create = await f.Client.PostBusinessAsync("/ledgers", new { requestId = Guid.NewGuid(), name = "別家計簿" }); Assert.Equal(HttpStatusCode.Created, create.StatusCode);
        var otherLedger = (await create.ReadCreatedLedgerAsync()).LedgerId.ToString("D");
        using var person = await f.Client.PostBusinessAsync($"/ledgers/{otherLedger}/people", new { requestId = Guid.NewGuid(), name = "別人物" }); Assert.Equal(HttpStatusCode.Created, person.StatusCode);
        var otherPerson = (await person.Content.ReadFromJsonAsync<System.Text.Json.Nodes.JsonObject>())!["people"]![0]!["personId"]!.GetValue<string>();
        var payments = new List<string>();
        foreach (var name in new[] { "別元", "別先" })
        {
            using var payment = await f.Client.PostBusinessAsync($"/ledgers/{otherLedger}/payment-methods", new { requestId = Guid.NewGuid(), ownerPersonId = otherPerson, name }); Assert.Equal(HttpStatusCode.Created, payment.StatusCode);
            payments.Add(PaymentIdNamed((await payment.Content.ReadFromJsonAsync<System.Text.Json.Nodes.JsonObject>())!, name));
        }
        // 支払方法IDも家計簿間で同じ値を許す。EXISTSの家計簿条件が欠けると、この別所有者が漏れる。
        f.App.Database.Execute($"INSERT INTO ledger_payment_methods(ledger_id,id,owner_person_id,name,display_order,has_valuation,revision) VALUES('{DbUuid(otherLedger)}','{DbUuid(f.Payment)}','{DbUuid(otherPerson)}','同一ID別所有',2,0,'{DbUuid(Guid.NewGuid())}')");
        SeedTransferList(f, 1, payments[0], payments[1], name: "別家計簿の非公開名", ledger: otherLedger); var before = f.Snapshot();
        var page = await TransferPage(f, "month=all"); Assert.Equal("振替", Assert.Single(page["transfers"]!.AsArray())!["name"]!.GetValue<string>());
        Assert.Empty((await TransferPage(f, "month=all&ownerPersonId=" + D(otherPerson)))["transfers"]!.AsArray());
        Assert.Empty((await TransferPage(f, "month=all&paymentMethodId=" + D(payments[0])))["transfers"]!.AsArray());
        Assert.Equal(before, f.Snapshot());
    }
}
