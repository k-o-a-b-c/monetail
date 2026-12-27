using System.Net;
using System.Text.Json.Nodes;
using Xunit;
using static Monetail.Api.Tests.RecordApiTestData;

namespace Monetail.Api.Tests;

public sealed class RecordListQueryNameTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task NamesIgnoreCaseForFilteringFocusAndContinuation(bool transfer)
    {
        await using var f = await RecordApiFixture.Create();
        var ids = transfer ? SeedTransferList(f, 102, name: "ABC") : SeedList(f, 101, shop: "ABC");
        var records = transfer ? "transfers" : "receipts";
        var idName = transfer ? "transferId" : "receiptId";
        var target = D(ids[100]);
        var focusQuery = transfer ? $"&focusTransferId={target}" : "";
        var common = $"month=all&ownerPersonId={D(f.Owner)}&paymentMethodId={D(f.Payment)}&q=abc";
        var mixed = $"MoNtH=all&OwNeRpErSoNiD={D(f.Owner)}&PAYMENTMETHODID={D(f.Payment)}&Q=abc";
        Task<JsonObject> Page(string query, int status = 200) =>
            transfer ? TransferPage(f, query, status) : ListPage(f, query, status);
        f.Role("Viewer");
        var before = f.Snapshot();

        var original = await Page(common + focusQuery);
        var same = await Page(mixed + focusQuery.ToUpperInvariant());
        Assert.True(JsonNode.DeepEquals(original[records], same[records]));
        Assert.Equal(target, same[records]![0]![idName]!.GetValue<string>());
        var cursor = Uri.EscapeDataString(original["nextCursor"]!.GetValue<string>());
        var next = await Page($"{mixed}&CuRsOr={cursor}");
        Assert.Equal(D(ids[0]), Assert.Single(next[records]!.AsArray())![idName]!.GetValue<string>());
        Assert.Null(next["nextCursor"]);

        foreach (var exclusion in new[] { "MONTH=2027-01", $"MONTH=all&OWNERPERSONID={Guid.NewGuid():D}",
            $"MONTH=all&PAYMENTMETHODID={Guid.NewGuid():D}", "MONTH=all&Q=xyz" })
        {
            if (transfer)
                await Page($"{exclusion}{focusQuery.ToUpperInvariant()}", 404);
            else
                Assert.Empty((await Page(exclusion))[records]!.AsArray());
        }

        Assert.Equal(before, f.Snapshot());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task NamesIgnoreCaseWithoutAllowingExtraValuesOrBypassingMembership(bool transfer)
    {
        await using var f = await RecordApiFixture.Create();
        var focus = transfer ? "focusTransferId" : "focusReceiptId";
        var foreignFocus = transfer ? "FOCUSRECEIPTID" : "FOCUSTRANSFERID";
        var id = Guid.NewGuid().ToString("D");
        Task<JsonObject> Page(string query, int status) =>
            transfer ? TransferPage(f, query, status) : ListPage(f, query, status);
        var before = f.Snapshot();

        foreach (var (query, field) in new (string, string)[]
        {
            ("month=all&MoNtH=all", "month"),
            ("MONTH=all&q=old&Q=new", "q"),
            ("MONTH=all&cursor=same&CURSOR=same", "cursor"),
            ($"MONTH=all&{focus}={id}&{focus.ToUpperInvariant()}={id}", focus),
            ($"MONTH=all&{focus.ToUpperInvariant()}={id}&CuRsOr=", focus),
            ($"MONTH=all&{foreignFocus}={id}", foreignFocus),
            ("MONTH=all&Other=1", "Other"),
            ("MONTH=ALL", "month")
        })
        {
            var error = await Page(query, 400);
            Assert.Equal(field, InvalidInputAssertions.ReadField(error), ignoreCase: true);
        }
        Assert.Equal(before, f.Snapshot());

        const string invalid = "month=all&MONTH=all";
        using var anonymous = f.App.Client();
        using var unauthenticated = await anonymous.GetAsync((transfer ? TransferRoot(f) : f.Root) + "?" + invalid);
        Assert.Equal(HttpStatusCode.Unauthorized, unauthenticated.StatusCode);
        f.App.Database.Execute("DELETE FROM ledger_members");
        var afterRemoval = f.Snapshot();
        await Page(invalid, 404);
        Assert.Equal(afterRemoval, f.Snapshot());
    }
}
