using System.Net.Http.Json;
using System.Data.Common;
using System.Net;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Xunit;
using static Monetail.Api.Tests.RecordApiTestData;

namespace Monetail.Api.Tests;

public sealed partial class ReceiptListApiTests
{
    [Theory]
    [InlineData("Admin")] [InlineData("Editor")] [InlineData("Viewer")]
    public async Task ListAllowsEveryCurrentMemberWithoutOwnerMapping(string role)
    {
        await using var f = await RecordApiFixture.Create(); SeedList(f, 1); f.Role(role);
        Assert.Single((await ListPage(f, "month=all"))["receipts"]!.AsArray());
    }

    [Fact]
    public async Task ListDoesNotExposeReceiptsToAnonymousExpiredOrRemovedMembers()
    {
        await using var f = await RecordApiFixture.Create(); SeedList(f, 101); var cursor = (await ListPage(f, "month=all"))["nextCursor"]!.GetValue<string>();
        using var anonymous = f.App.Client(); using var denied = await anonymous.GetAsync(f.Root + "?month=all"); Assert.Equal(HttpStatusCode.Unauthorized, denied.StatusCode);
        // 全体Adminでも家計簿非参加なら404。カーソルの妥当性も先に公開しない。
        f.App.Database.Execute("DELETE FROM ledger_members");
        foreach (var value in new[] { cursor, "broken" })
        {
            var error = await ListPage(f, "month=all&cursor=" + Uri.EscapeDataString(value), 404); Assert.Null(error["latest"]); Assert.False(error.ContainsKey("receipts"));
        }
        f.App.Time.Advance(TimeSpan.FromDays(15));
        using var expired = await f.Client.GetAsync(f.Root + "?month=all"); Assert.Equal(HttpStatusCode.Unauthorized, expired.StatusCode);
    }

    [Fact]
    public async Task MonthlyListDoesNotReturnPartialRowsOnReadFailure()
    {
        await using var f = await RecordApiFixture.Create();
        SeedList(f, 1);
        var failure = new FailRecordQuery("FROM ledger_receipts r");
        using var host = HistoryHost(f, failure);
        using var client = f.App.Client(host);
        await f.App.LoginAsync(client);
        var before = f.Snapshot();

        var error = await ListPage(f, "month=2026-11", 500, client);
        Assert.True(failure.Triggered);
        StoreProblemAssertions.AssertInternalError(error);
        Assert.False(error.ContainsKey("receipts"));
        Assert.Equal(before, f.Snapshot());
    }

    [Fact]
    public async Task ListUsesTheAcceptedSessionUntilTheNextRequest()
    {
        await using var f = await RecordApiFixture.Create(); SeedList(f, 101);
        var expiry = new ExpireAfterPageRead(f.App.Time);
        using var host = HistoryHost(f, expiry); using var client = f.App.Client(host); await f.App.LoginAsync(client);

        expiry.Armed = true;
        var page = await ListPage(f, "month=all", client: client);
        Assert.False(expiry.Armed); Assert.Equal(100, page["receipts"]!.AsArray().Count);

        using var next = await client.GetAsync(f.Root + "?month=all");
        Assert.Equal(HttpStatusCode.Unauthorized, next.StatusCode);
        Assert.DoesNotContain("receiptId", await next.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task ListSharesReadRateLimitWithExistingLedgerEndpoints()
    {
        await using var f = await RecordApiFixture.Create();
        for (var i = 0; i < 120; i++) await ListPage(f, "month=all");
        using var response = await f.Client.GetAsync($"/ledgers/{f.Ledger}/people"); Assert.Equal(HttpStatusCode.TooManyRequests, response.StatusCode);
    }

    [Fact]
    public async Task ListKeepsSameReceiptIdsAndForeignMasterFiltersIsolatedByLedger()
    {
        await using var f = await RecordApiFixture.Create(); SeedList(f, 1);
        using var create = await f.Client.PostBusinessAsync("/ledgers", new { requestId = Guid.NewGuid(), name = "別家計簿" });
        var otherLedger = (await create.ReadCreatedLedgerAsync()).LedgerId.ToString("D");
        using var person = await f.Client.PostBusinessAsync($"/ledgers/{otherLedger}/people", new { requestId = Guid.NewGuid(), name = "別の人物" });
        var otherPerson = (await person.Content.ReadFromJsonAsync<System.Text.Json.Nodes.JsonObject>())!["people"]![0]!["personId"]!.GetValue<string>();
        using var payment = await f.Client.PostBusinessAsync($"/ledgers/{otherLedger}/payment-methods", new { requestId = Guid.NewGuid(), ownerPersonId = otherPerson, name = "別の支払方法" });
        var otherPayment = (await payment.Content.ReadFromJsonAsync<System.Text.Json.Nodes.JsonObject>())!["paymentMethods"]!.AsArray().Single()!["paymentMethodId"]!.GetValue<string>();
        var originalLedger = f.Ledger; f.Ledger = otherLedger; SeedList(f, 1, otherPayment, shop: "非公開の店"); f.Ledger = originalLedger;
        var page = await ListPage(f, "month=all"); Assert.Single(page["receipts"]!.AsArray()); Assert.Equal("店舗", page["receipts"]![0]!["shopName"]!.GetValue<string>());
        Assert.Empty((await ListPage(f, "month=all&ownerPersonId=" + D(otherPerson)))["receipts"]!.AsArray());
        Assert.Empty((await ListPage(f, "month=all&paymentMethodId=" + D(otherPayment)))["receipts"]!.AsArray());
    }

    private sealed class ExpireAfterPageRead(LoginTestApp.LoginTime clock) : DbCommandInterceptor
    {
        public bool Armed { get; set; }
        public override ValueTask<DbDataReader> ReaderExecutedAsync(DbCommand command, CommandExecutedEventData eventData,
            DbDataReader result, CancellationToken cancellationToken = default)
        {
            if (Armed && command.CommandText.Contains("FROM ledger_receipts r", StringComparison.Ordinal))
            {
                Armed = false;
                clock.Advance(TimeSpan.FromDays(15));
            }
            return ValueTask.FromResult(result);
        }
    }
}
