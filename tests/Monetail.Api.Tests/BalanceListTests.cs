using System.Net;
using System.Text.Json.Nodes;
using Xunit;
using static Monetail.Api.Tests.AuthDatabaseFixture;
using static Monetail.Api.Tests.RecordApiTestData;

namespace Monetail.Api.Tests;

public sealed class BalanceListTests
{
    internal static void SeedDays(RecordApiFixture f, int days, string first = "2020-01-01")
    {
        // 1日につき異なる所有者の2行。日数と件数が異なるfixtureで、同日の境界を検証する。
        f.App.Database.Execute($"""
            UPDATE ledger_payment_methods SET has_valuation=1 WHERE ledger_id='{DbUuid(f.Ledger)}';
            WITH RECURSIVE days(n) AS (VALUES(0) UNION ALL SELECT n+1 FROM days WHERE n+1 < {days}),
                 methods(m,payment) AS (VALUES(0,'{DbUuid(f.Payment)}'),(1,'{DbUuid(f.OtherPayment)}'))
            INSERT INTO ledger_balances(ledger_id,id,date,payment_method_id,balance,valuation_amount,memo,revision,
                   created_by_auth_user_id,created_at_utc,updated_by_auth_user_id,updated_at_utc)
            SELECT '{DbUuid(f.Ledger)}', printf('01234567-89AB-7CDE-AAAA-%012X',2*n+m), date('{first}','+'||n||' days'), payment,
                   CASE WHEN m=0 THEN NULL ELSE -9223372036854775808 END,
                   CASE WHEN m=0 THEN 0 ELSE 9223372036854775807 END, CASE WHEN m=1 THEN 'メモ' END,
                   '{DbUuid(Guid.NewGuid())}','{f.App.UserId}','2026-01-01','{f.App.UserId}','2026-01-01'
            FROM days CROSS JOIN methods;
            """);
    }

    internal static async Task<JsonObject> Page(RecordApiFixture f, string query, int status = 200,
        HttpClient? client = null, string? ledger = null)
    {
        using var response = await (client ?? f.Client).GetAsync($"/ledgers/{ledger ?? f.Ledger}/balances?{query}");
        var body = await response.Content.ReadAsStringAsync();
        Assert.True((int)response.StatusCode == status, $"{response.StatusCode}: {body}");
        var page = JsonNode.Parse(body)!.AsObject();
        if (status == 200)
            Keys(page, "balances", "nextCursor");
        else
            Assert.False(page.ContainsKey("balances"));
        return page;
    }

    [Fact]
    public async Task BoundariesDatesAndMonthlyFiltersReturnOnlyStoredValues()
    {
        await using var f = await RecordApiFixture.Create();
        SeedDays(f, 35, "2024-01-30");
        f.Role("Viewer"); // 本人対応のない参照者にも全参加者と同じ内容。
        var month = await Page(f, "month=2024-02");
        Assert.Null(month["nextCursor"]);
        var rows = month["balances"]!.AsArray();
        Assert.Equal(58, rows.Count);
        Assert.Equal("2024-02-29", rows[0]!["date"]!.GetValue<string>());
        Assert.Equal("2024-02-01", rows[^1]!["date"]!.GetValue<string>());

        var day = await Page(f, "date=2024-02-29");
        var single = day["balances"]!.AsArray();
        Assert.Equal(2, single.Count);
        Assert.True(JsonNode.DeepEquals(rows[0], single[0]));
        Assert.True(JsonNode.DeepEquals(rows[1], single[1]));
        Assert.Null(day["nextCursor"]);
        var a = single[0]!.AsObject();
        Keys(a, "balanceId", "date", "paymentMethodId", "balance", "valuationAmount", "memo", "revision");
        Assert.True(string.CompareOrdinal(a["balanceId"]!.GetValue<string>(), single[1]!["balanceId"]!.GetValue<string>()) > 0);
        Assert.Equal("-9223372036854775808", a["balance"]!.GetValue<string>());
        Assert.Equal("9223372036854775807", a["valuationAmount"]!.GetValue<string>());
        Assert.Equal("メモ", a["memo"]!.GetValue<string>());
        Assert.Null(single[1]!["balance"]);
        Assert.Equal("0", single[1]!["valuationAmount"]!.GetValue<string>());
        Assert.Null(single[1]!["memo"]);
        Assert.Equal(29, (await Page(f, $"month=2024-02&ownerPersonId={f.Owner}"))["balances"]!.AsArray().Count);
        Assert.Empty((await Page(f, $"month=all&ownerPersonId={f.Other}&paymentMethodId={f.Payment}"))["balances"]!.AsArray());
        Assert.Empty((await Page(f, $"month=all&paymentMethodId={Guid.NewGuid()}"))["balances"]!.AsArray());
        foreach (var empty in new[] { "month=0001-01", "month=9999-12", "date=0001-01-01", "date=9999-12-31" })
        {
            var page = await Page(f, empty);
            Assert.Empty(page["balances"]!.AsArray());
            Assert.Null(page["nextCursor"]);
        }
    }

    [Theory]
    [InlineData("", "month")]
    [InlineData("month=2024-13", "month")]
    [InlineData("date=2023-02-29", "date")]
    [InlineData("date=2024-01-01&month=all", "month")]
    [InlineData("date=2024-01-01&ownerPersonId=", "ownerPersonId")]
    [InlineData("date=2024-01-01&paymentMethodId=", "paymentMethodId")]
    [InlineData("date=2024-01-01&cursor=", "cursor")]
    [InlineData("month=2024-01&cursor=", "cursor")]
    [InlineData("MONTH=all&month=all", "MONTH")]
    [InlineData("month=all&q=x", "q")]
    [InlineData("month=all&ownerPersonId=bad&cursor=bad", "ownerPersonId")]
    [InlineData("month=all&paymentMethodId=00000000-0000-0000-0000-000000000000", "paymentMethodId")]
    public async Task InvalidQueryReportsFieldAfterMembership(string query, string field)
    {
        await using var f = await RecordApiFixture.Create();
        Assert.Equal(field, InvalidInputAssertions.ReadField(await Page(f, query, 400)), ignoreCase: true);
    }

    [Fact]
    public async Task AllHistoryReturnsWholeDaysAndContinuesFromDeletedBoundaryAcrossRestart()
    {
        await using var f = await RecordApiFixture.Create();
        SeedDays(f, 101);
        var first = await Page(f, "month=all");
        var rows = first["balances"]!.AsArray();
        Assert.Equal(200, rows.Count);
        Assert.Equal(100, rows.Select(r => r!["date"]!.GetValue<string>()).Distinct().Count());
        Assert.Equal("2020-01-02", rows[^1]!["date"]!.GetValue<string>());
        var cursor = Uri.EscapeDataString(first["nextCursor"]!.GetValue<string>());
        f.App.Database.Execute("DELETE FROM ledger_balances WHERE date='2020-01-02'");
        using var host = f.App.NewFactory();
        using var client = f.App.Client(host);
        await f.App.LoginAsync(client);
        var next = await Page(f, "cursor=" + cursor + "&MONTH=all", client: client);
        Assert.Equal(2, next["balances"]!.AsArray().Count);
        Assert.All(next["balances"]!.AsArray(), row => Assert.Equal("2020-01-01", row!["date"]!.GetValue<string>()));
        Assert.Null(next["nextCursor"]);

        var full = await Page(f, $"month=all&ownerPersonId={f.Owner}&paymentMethodId={f.Payment}");
        Assert.Equal(100, full["balances"]!.AsArray().Count);
        Assert.Null(full["nextCursor"]); // 丁度100登録日、後続なし。
    }

    [Fact]
    public async Task ContinuationIsBoundToTheLedgerOperationAndParsedFilterValues()
    {
        await using var f = await RecordApiFixture.Create();
        SeedDays(f, 103);
        // フィルターに一致しない最新日を先に数えない。
        f.App.Database.Execute($"DELETE FROM ledger_balances WHERE payment_method_id='{DbUuid(f.Payment)}' AND date>'2020-04-10'");
        var filter = $"month=all&ownerPersonId={f.Owner}&paymentMethodId={f.Payment}";
        var first = await Page(f, filter);
        Assert.Equal(100, first["balances"]!.AsArray().Count);
        var c = Uri.EscapeDataString(first["nextCursor"]!.GetValue<string>());
        var reformat = $"OWNERPERSONID={Guid.Parse(f.Owner):N}&PaymentMethodId={Guid.Parse(f.Payment):D}&MONTH=all&cursor={c}";
        Assert.Single((await Page(f, reformat))["balances"]!.AsArray());
        AssertInvalidCursor(await Page(f, $"month=all&ownerPersonId={f.Other}&paymentMethodId={f.Payment}&cursor={c}", 400));
        AssertInvalidCursor(await Page(f, $"month=all&ownerPersonId={f.Owner}&paymentMethodId={f.OtherPayment}&cursor={c}", 400));
        var other = await f.Client.CreateLedgerIdAsync("別家計簿");
        AssertInvalidCursor(await Page(f, filter + "&cursor=" + c, 400, ledger: other));
        AssertInvalidCursor(await TransferPage(f, "month=all&cursor=" + c, 400));
        AssertInvalidCursor(await Page(f, filter + "&cursor=", 400));
        AssertInvalidCursor(await Page(f, filter + "&cursor=broken", 400));
        f.App.Database.Execute($"DELETE FROM ledger_members WHERE ledger_id='{DbUuid(f.Ledger)}'");
        await Page(f, "month=all&cursor=broken", 404);
        using var anonymous = f.App.Client();
        using var response = await anonymous.GetAsync($"/ledgers/{f.Ledger}/balances?date=bad");
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task RecordsAndContinuationUseTheSnapshotFromBeforeConcurrentDeletion()
    {
        await using var f = await RecordApiFixture.Create();
        SeedDays(f, 101);
        // 日付一覧を取得した後、7列の本体SELECT直前に、独立した接続の削除を完了させる。
        var probe = new CommitBeforeRecordRead("\"valuation_amount\"", f.App.Database, "DELETE FROM ledger_balances");
        using var host = HistoryHost(f, probe);
        using var client = f.App.Client(host);
        client.DefaultRequestHeaders.Add("Cookie", f.App.SessionCookie);
        var page = await Page(f, "month=all", client: client);
        Assert.True(probe.Committed);
        Assert.Equal(200, page["balances"]!.AsArray().Count);
        Assert.NotNull(page["nextCursor"]);
        var nextRequest = await Page(f, "month=all", client: client);
        Assert.Empty(nextRequest["balances"]!.AsArray());
        Assert.Null(nextRequest["nextCursor"]);
    }
}
