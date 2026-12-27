using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using static Monetail.Api.Tests.RecordApiTestData;
using static Monetail.Api.Tests.AuthDatabaseFixture;

namespace Monetail.Api.Tests;

public sealed partial class ReceiptListApiTests
{
    [Theory]
    [InlineData("month")] [InlineData("owner")] [InlineData("payment")] [InlineData("q")]
    public async Task ListCursorCannotBeReusedWithDifferentSearchConditions(string change)
    {
        await using var f = await RecordApiFixture.Create(); SeedList(f, 101, shop: "スーパーABC");
        var initial = "month=all&ownerPersonId=" + D(f.Owner) + "&paymentMethodId=" + D(f.Payment) + "&q=ABC";
        var cursor = (await ListPage(f, initial))["nextCursor"]!.GetValue<string>();
        var next = change switch
        {
            "month" => initial.Replace("month=all", "month=2026-11"),
            "owner" => initial.Replace(D(f.Owner), D(f.Other)),
            "payment" => initial.Replace(D(f.Payment), D(f.OtherPayment)),
            _ => initial.Replace("q=ABC", "q=other")
        };
        var error = await ListPage(f, next + "&cursor=" + Uri.EscapeDataString(cursor), 400);
        if (change == "month")
            Assert.Equal("cursor", InvalidInputAssertions.ReadField(error));
        else
            AssertInvalidCursor(error);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task V1CursorMatchesFilterUuidValuesRatherThanTheirQuerySpelling(bool transfer)
    {
        await using var f = await RecordApiFixture.Create();
        var ids = transfer ? SeedTransferList(f, 2) : SeedList(f, 2);
        var ledger = Guid.Parse(f.Ledger);
        var owner = Guid.Parse(f.Owner);
        var payment = Guid.Parse(f.Payment);

        // 旧版の位置と条件をその版の形式で組み立てる。現行の Next を使うと同時変更を検出できない。
        var conditions = new JsonObject();
        if (transfer)
            conditions["LedgerId"] = ledger.ToString("N");
        conditions["Month"] = "all";
        conditions["OwnerPersonId"] = owner.ToString("N");
        conditions["PaymentMethodId"] = payment.ToString("N");
        conditions["Search"] = null;
        var hash = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(conditions.ToJsonString()));
        var position = new JsonObject
        {
            ["LedgerId"] = ledger.ToString("N"),
            ["Conditions"] = Convert.ToHexString(hash),
            ["TransactionAt"] = "2026-11-10T12:34:56",
            [transfer ? "TransferId" : "ReceiptId"] = ids[1]
        };
        var purpose = transfer ? "Monetail.TransferList.Cursor.v1" : "Monetail.ReceiptList.Cursor.v1";
        var protector = f.App.Factory.Services.GetRequiredService<IDataProtectionProvider>().CreateProtector(purpose);
        var cursor = Uri.EscapeDataString(protector.Protect(position.ToJsonString()));
        var before = f.Snapshot();
        var ownerText = owner.ToString("N").ToUpperInvariant();
        var query = $"month=all&ownerPersonId={ownerText}&paymentMethodId={Uri.EscapeDataString(payment.ToString("B"))}&cursor={cursor}";

        var next = transfer ? await TransferPage(f, query) : await ListPage(f, query);
        var row = Assert.Single(next[transfer ? "transfers" : "receipts"]!.AsArray());
        Assert.Equal(D(ids[0]), row![transfer ? "transferId" : "receiptId"]!.GetValue<string>());
        Assert.Null(next["nextCursor"]);
        var changed = query.Replace(ownerText, D(f.Other), StringComparison.Ordinal);
        AssertInvalidCursor(transfer ? await TransferPage(f, changed, 400) : await ListPage(f, changed, 400));
        Assert.Equal(before, f.Snapshot());
    }

    [Fact]
    public async Task ReceiptListCursorAcceptsEquivalentNormalizedSearch()
    {
        await using var f = await RecordApiFixture.Create();
        SeedList(f, 101, shop: "ｶﾞｽ①Ａ");
        var first = await ListPage(f, "month=all&q=" + Uri.EscapeDataString("ガス①Ａ"));
        var cursor = first["nextCursor"]!.GetValue<string>();

        var next = await ListPage(f, "month=all&q=" + Uri.EscapeDataString("がす1a") + "&cursor=" + Uri.EscapeDataString(cursor));

        Assert.Single(next["receipts"]!.AsArray());
        Assert.Null(next["nextCursor"]);
    }

    [Theory]
    [InlineData("")] [InlineData("invalid")] [InlineData("%00")] [InlineData("eyJpZCI6MX0")]
    public async Task ListRejectsMalformedCursorWithoutLeakingData(string cursor)
    {
        await using var f = await RecordApiFixture.Create(); SeedList(f, 1);
        var error = await ListPage(f, "month=all&cursor=" + cursor, 400);
        AssertInvalidCursor(error);
        Assert.False(error.ContainsKey("receipts"));
    }

    [Theory]
    [InlineData("tamper")] [InlineData("date")] [InlineData("id")] [InlineData("json")] [InlineData("purpose")] [InlineData("keys")]
    public async Task ListRejectsTamperingAndUnverifiableProtectedPayloads(string change)
    {
        await using var f = await RecordApiFixture.Create(); SeedList(f, 101);
        var cursor = (await ListPage(f, "month=all"))["nextCursor"]!.GetValue<string>();
        var provider = f.App.Factory.Services.GetRequiredService<IDataProtectionProvider>(); var protector = provider.CreateProtector("Monetail.ReceiptList.Cursor.v1");
        if (change == "tamper") cursor = cursor[..(cursor.Length / 2)] + (cursor[cursor.Length / 2] == 'A' ? 'B' : 'A') + cursor[(cursor.Length / 2 + 1)..];
        else if (change == "json") cursor = protector.Protect("{broken");
        else if (change == "purpose") cursor = provider.CreateProtector("other-purpose").Protect("{}");
        else if (change == "keys") cursor = new EphemeralDataProtectionProvider().CreateProtector("Monetail.ReceiptList.Cursor.v1").Protect("{}");
        else
        {
            var payload = JsonNode.Parse(protector.Unprotect(cursor))!.AsObject(); payload[change == "date" ? "TransactionAt" : "ReceiptId"] = "bad";
            cursor = protector.Protect(payload.ToJsonString());
        }
        AssertInvalidCursor(await ListPage(f, "month=all&cursor=" + Uri.EscapeDataString(cursor), 400));
    }

    [Fact]
    public async Task ListCursorSurvivesHostRestartAndBoundaryDeletionWithoutOffset()
    {
        await using var f = await RecordApiFixture.Create(); var ids = SeedList(f, 101); var page = await ListPage(f, "month=all");
        var cursor = page["nextCursor"]!.GetValue<string>();
        f.App.Database.Execute($"DELETE FROM ledger_receipts WHERE id='{DbUuid(ids[1])}'"); // 前ページの末尾が消えても、位置自体で続ける。
        using var host = f.App.NewFactory(); using var client = f.App.Client(host); await f.App.LoginAsync(client);
        var next = await ListPage(f, "month=all&cursor=" + Uri.EscapeDataString(cursor), client: client);
        Assert.Single(next["receipts"]!.AsArray()); Assert.Equal(D(ids[0]), next["receipts"]![0]!["receiptId"]!.GetValue<string>()); Assert.Null(next["nextCursor"]);
    }

    [Fact]
    public async Task ListCursorIsBoundToLedgerAndDoesNotExposeAnotherLedger()
    {
        await using var f = await RecordApiFixture.Create(); SeedList(f, 101);
        var cursor = (await ListPage(f, "month=all"))["nextCursor"]!.GetValue<string>();
        using var create = await f.Client.PostBusinessAsync("/ledgers", new { requestId = Guid.NewGuid(), name = "別家計簿" });
        var other = (await create.ReadCreatedLedgerAsync()).LedgerId.ToString("D");
        using var response = await f.Client.GetAsync($"/ledgers/{D(other)}/receipts?month=all&cursor={Uri.EscapeDataString(cursor)}");
        Assert.Equal(400, (int)response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        AssertInvalidCursor((await response.Content.ReadFromJsonAsync<JsonObject>())!);
        using var plain = await f.Client.GetAsync($"/ledgers/{D(other)}/receipts?month=all");
        Assert.Empty((await plain.Content.ReadFromJsonAsync<JsonObject>())!["receipts"]!.AsArray());
    }
}
