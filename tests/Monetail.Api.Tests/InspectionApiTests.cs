using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;
using Xunit;
using static Monetail.Api.Tests.AuthDatabaseFixture;
using static Monetail.Api.Tests.RecordApiTestData;

namespace Monetail.Api.Tests;

public sealed class InspectionApiTests
{
    private static string Path(RecordApiFixture f, string kind) => $"/ledgers/{f.Ledger}/inspections/{kind}";

    private static async Task<JsonObject> Read(RecordApiFixture f, string kind, string query = "", int expected = 200,
        HttpClient? client = null)
    {
        using var response = await (client ?? f.Client).GetAsync(Path(f, kind) + query);
        var body = await response.Content.ReadAsStringAsync();
        Assert.True((int)response.StatusCode == expected, $"{response.StatusCode}: {body}");
        var result = JsonNode.Parse(body)!.AsObject();
        if (expected == 200)
        {
            Keys(result, "rows", "nextCursor");
            foreach (var row in Rows(result))
            {
                if (kind == "receipts")
                    Keys(row!.AsObject(), "receiptId", "transactionAt", "shopName", "shopLocation", "paymentMethodId",
                        "totalAmount", "memo", "isProvisional", "ownerPersonId", "ownerName", "paymentMethodName", "hasUnassignedDetail");
                else
                    Keys(row!.AsObject(), "date", "paymentMethodId", "ownerPersonId", "ownerName", "paymentMethodName",
                        "balance", "estimatedBalance");
            }
        }
        return result;
    }

    private static JsonArray Rows(JsonObject page) => page["rows"]!.AsArray();

    private static string Next(JsonObject page) => "?cursor=" + Uri.EscapeDataString((string)page["nextCursor"]!);

    [Fact]
    public async Task InspectsOneReceiptOnceWithBothReasonsAndKeepsTheOrdinarySummary()
    {
        await using var f = await RecordApiFixture.Create();
        var normal = f.Input();
        await f.CreateReceipt(normal);
        var provisional = f.Input();
        provisional["isProvisional"] = true;
        provisional["transactionAt"] = "2026-11-11T12:34:56";
        var provisionalId = await f.CreateReceipt(provisional);
        var unassigned = f.Input();
        unassigned["groups"]![0]!["details"]![0]!["personIds"] = new JsonArray();
        unassigned["transactionAt"] = "2026-11-12T12:34:56";
        var unassignedId = await f.CreateReceipt(unassigned);
        var both = f.Input();
        both["groups"]![0]!["details"]![0]!["personIds"] = new JsonArray();
        var other = both["groups"]![0]!["details"]![0]!.DeepClone();
        other["displayOrder"] = 1;
        both["groups"]![0]!["details"]!.AsArray().Add(other);
        both["isProvisional"] = true;
        both["shopLocation"] = "所在地";
        both["memo"] = "メモ";
        both["transactionAt"] = "2026-11-13T12:34:56";
        var bothId = await f.CreateReceipt(both);
        foreach (var role in new[] { "Admin", "Editor", "Viewer" })
        {
            f.Role(role);
            var result = await Read(f, "receipts");
            var rows = Rows(result);
            Assert.Equal(new[] { bothId, unassignedId, provisionalId }, rows.Select(r => (string?)r!["receiptId"]));
            Assert.Equal(new[] { true, false, true }, rows.Select(r => (bool)r!["isProvisional"]!));
            Assert.Equal(new[] { true, true, false }, rows.Select(r => (bool)r!["hasUnassignedDetail"]!));
            var first = rows[0]!;
            Assert.Equal(220, (int)first["totalAmount"]!);
            Assert.Equal("所在地", (string?)first["shopLocation"]);
            Assert.Equal("メモ", (string?)first["memo"]);
            Assert.Equal(f.Payment, (string?)first["paymentMethodId"]);
            Assert.Equal(f.Owner, (string?)first["ownerPersonId"]);
            Assert.Equal("父", (string?)first["ownerName"]);
            Assert.Equal("現金", (string?)first["paymentMethodName"]);
            Assert.Null(result["nextCursor"]);
        }
    }

    [Fact]
    public async Task ReceiptPagesUseDisplayedRowsAndProtectTheCursor()
    {
        await using var f = await RecordApiFixture.Create();
        var ids = SeedList(f, 1001);
        f.App.Database.Execute($"UPDATE ledger_receipts SET is_provisional=1 WHERE id<='{DbUuid(ids[101])}'");
        var first = await Read(f, "receipts");
        Assert.Equal(ids.Take(102).Reverse().Take(100).Select(D),
            Rows(first).Select(r => (string?)r!["receiptId"]));
        // 継続位置の行がなくなってもそのキーから続けられる。
        f.App.Database.Execute($"DELETE FROM ledger_receipts WHERE id='{DbUuid(ids[2])}'");
        var second = await Read(f, "receipts", Next(first));
        Assert.Equal(ids.Take(2).Reverse().Select(D), Rows(second).Select(r => (string?)r!["receiptId"]));
        Assert.Null(second["nextCursor"]);
        AssertInvalidCursor(await Read(f, "balances", Next(first), 400));
        AssertInvalidCursor(await Read(f, "receipts", "?cursor=", 400));
        AssertInvalidCursor(await Read(f, "receipts", Next(first) + "bad", 400));
        var another = await f.Client.CreateLedgerIdAsync("別家計簿");
        using var otherResponse = await f.Client.GetAsync($"/ledgers/{another}/inspections/receipts" + Next(first));
        Assert.Equal(HttpStatusCode.BadRequest, otherResponse.StatusCode);
        AssertInvalidCursor(JsonNode.Parse(await otherResponse.Content.ReadAsStringAsync())!.AsObject());
    }

    private static void Balance(RecordApiFixture f, string payment, string date, long? amount, string? id = null)
    {
        f.App.Database.Execute($"""
            INSERT INTO ledger_balances(ledger_id,id,date,payment_method_id,balance,valuation_amount,revision,
                created_by_auth_user_id,created_at_utc,updated_by_auth_user_id,updated_at_utc)
            VALUES('{DbUuid(f.Ledger)}','{DbUuid(id ?? Guid.NewGuid().ToString())}','{date}','{DbUuid(payment)}',
                {amount?.ToString(CultureInfo.InvariantCulture) ?? "NULL"},{(amount is null ? "0" : "NULL")},
                '{DbUuid(Guid.NewGuid())}','{f.App.UserId}','2026-01-01','{f.App.UserId}','2026-01-01');
            """);
    }

    private static void Receipt(RecordApiFixture f, int index, string date, int amount, bool provisional = false)
    {
        var id = SeedList(f, 1, at: date, start: index)[0];
        f.App.Database.Execute($"UPDATE ledger_receipts SET total_amount={amount},is_provisional={(provisional ? 1 : 0)} WHERE id='{DbUuid(id)}'");
    }

    [Fact]
    public async Task ComparesBeforeResetAndUsesTheSameAmountsAsOneDayEstimates()
    {
        await using var f = await RecordApiFixture.Create();
        f.App.Database.Execute("UPDATE ledger_payment_methods SET has_valuation=1");
        Receipt(f, 0, "2026-01-01T12:00:00", -50);
        Balance(f, f.Payment, "2026-01-01", 1000); // 初回推算50
        Balance(f, f.OtherPayment, "2026-01-01", 0); // 取引も過去残高もなく対象外
        Receipt(f, 1, "2026-01-01T23:59:59", 0);
        Balance(f, f.Payment, "2026-01-02", null); // 評価額のみは基準にしない
        Receipt(f, 2, "2026-01-02T00:00:00", 5);
        Receipt(f, 3, "2026-01-03T23:59:59", -12, provisional: true);
        SeedTransferList(f, 1, at: "2026-01-02T12:00:00");
        SeedTransferList(f, 1, from: f.OtherPayment, to: f.Payment, at: "2026-01-03T12:00:00", start: 1);
        Balance(f, f.Payment, "2026-01-03", 900);
        Balance(f, f.OtherPayment, "2026-01-03", 0); // 一致
        Balance(f, f.Payment, "2026-01-04", 900); // 実残高リセット後は一致
        var snapshot = f.Snapshot();
        var result = await Read(f, "balances");
        var rows = Rows(result);
        Assert.Equal(new[] { "2026-01-03", "2026-01-01" }, rows.Select(r => (string?)r!["date"]));
        Assert.Equal(new[] { "1007", "50" }, rows.Select(r => (string?)r!["estimatedBalance"]));
        Assert.Equal(new[] { "900", "1000" }, rows.Select(r => (string?)r!["balance"]));
        foreach (var row in rows)
        {
            Assert.Equal(f.Payment, (string?)row!["paymentMethodId"]);
            using var response = await f.Client.GetAsync($"/ledgers/{f.Ledger}/balances/estimates?date={row["date"]}");
            response.EnsureSuccessStatusCode();
            var estimates = JsonNode.Parse(await response.Content.ReadAsStringAsync())!["estimates"]!.AsArray();
            var estimate = estimates.Single(e => (string?)e!["paymentMethodId"] == f.Payment);
            Assert.Equal((string?)estimate!["amount"], (string?)row["estimatedBalance"]);
        }
        Assert.Equal(snapshot, f.Snapshot());
    }

    [Fact]
    public async Task OverflowIsNotADifferenceButTheFollowingRegistrationStartsAFreshBasis()
    {
        await using var f = await RecordApiFixture.Create();
        Balance(f, f.Payment, "2026-01-01", long.MaxValue);
        Receipt(f, 0, "2026-01-02T12:00:00", -1);
        Receipt(f, 1, "2026-01-02T12:00:00", 1);
        Balance(f, f.Payment, "2026-01-02", long.MinValue); // 途中overflowがあったので非表示
        Balance(f, f.Payment, "2026-01-03", long.MaxValue); // 差額だけがInt64範囲外でも表示
        Balance(f, f.Payment, "2026-01-04", 0);
        var result = await Read(f, "balances");
        Assert.Equal(new[] { "2026-01-04", "2026-01-03" }, Rows(result).Select(r => (string?)r!["date"]));
        Assert.Equal(long.MinValue.ToString(CultureInfo.InvariantCulture), (string?)Rows(result)[1]!["estimatedBalance"]);
        Assert.Equal(long.MaxValue.ToString(CultureInfo.InvariantCulture), (string?)Rows(result)[1]!["balance"]);
    }

    [Fact]
    public async Task SparseBalancePagesContinueAcrossSameDayAndDoNotCountNonDifferences()
    {
        await using var f = await RecordApiFixture.Create();
        var day = new DateOnly(2025, 1, 1);
        // 先頭100件以上は一致。後方に同日2件の差異が101件あり、途中の同日でページが切れる。
        for (var i = 0; i <= 170; i++)
        {
            var date = day.AddDays(i).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            Balance(f, f.Payment, date, Math.Min(i, 52), $"80000000-0000-4000-8000-{i + 1:X12}");
            Balance(f, f.OtherPayment, date, Math.Min(i, 51), $"7fffffff-0000-4000-8000-{i + 1:X12}");
        }
        var first = await Read(f, "balances");
        Assert.Equal(100, Rows(first).Count);
        Assert.Equal(f.Payment, (string?)Rows(first)[0]!["paymentMethodId"]);
        Assert.Equal(f.Payment, (string?)Rows(first)[99]!["paymentMethodId"]);
        var second = await Read(f, "balances", Next(first));
        Assert.Equal(3, Rows(second).Count);
        Assert.Equal((string?)Rows(first)[99]!["date"], (string?)Rows(second)[0]!["date"]);
        Assert.Equal(f.OtherPayment, (string?)Rows(second)[0]!["paymentMethodId"]);
        Assert.Null(second["nextCursor"]);
        AssertInvalidCursor(await Read(f, "receipts", Next(first), 400));
        AssertInvalidCursor(await Read(f, "balances", "?cursor=invalid", 400));
    }

    [Fact]
    public async Task BalanceInspectionSharesMembershipAndAllReadDataSnapshot()
    {
        await using var f = await RecordApiFixture.Create();
        Balance(f, f.Payment, "2026-01-01", 10);
        Balance(f, f.Payment, "2026-01-02", 11);
        var change = new CommitBeforeRecordRead("WITH targets AS", f.App.Database, $"""
            BEGIN;
            UPDATE ledger_balances SET balance=11 WHERE date='2026-01-01';
            UPDATE ledger_people SET name='変更後' WHERE id='{DbUuid(f.Owner)}';
            COMMIT;
            """);
        using var host = HistoryHost(f, change);
        using var client = f.App.Client(host);
        client.DefaultRequestHeaders.Add("Cookie", f.App.SessionCookie);
        var initial = Assert.Single(Rows(await Read(f, "balances", client: client)))!;
        Assert.True(change.Committed);
        Assert.Equal("10", (string?)initial["estimatedBalance"]);
        Assert.Equal("父", (string?)initial["ownerName"]);
        Assert.Empty(Rows(await Read(f, "balances", client: client)));
    }

    [Theory]
    [InlineData("receipts", "FROM ledger_receipts r")]
    [InlineData("balances", "WITH targets AS")]
    public async Task StoreFailureIsNotAnEmptyInspection(string kind, string marker)
    {
        await using var f = await RecordApiFixture.Create();
        Balance(f, f.Payment, "2026-01-01", 10);
        var failure = new FailRecordQuery(marker);
        using var host = HistoryHost(f, failure);
        using var client = f.App.Client(host);
        client.DefaultRequestHeaders.Add("Cookie", f.App.SessionCookie);
        var error = await Read(f, kind, expected: 500, client: client);
        Assert.True(failure.Triggered);
        StoreProblemAssertions.AssertInternalError(error);
        Assert.False(error.ContainsKey("rows"));
    }

    [Theory]
    [InlineData("receipts")]
    [InlineData("balances")]
    public async Task AuthorizationPrecedesQueryValidationAndAllParticipantsCanRead(string kind)
    {
        await using var f = await RecordApiFixture.Create();
        using var anonymous = f.App.Client();
        using var unauthorized = await anonymous.GetAsync(Path(f, kind));
        Assert.Equal(HttpStatusCode.Unauthorized, unauthorized.StatusCode);
        foreach (var role in new[] { "Admin", "Editor", "Viewer" })
        {
            f.Role(role);
            Assert.Empty(Rows(await Read(f, kind)));
        }
        Assert.Equal("month", InvalidInputAssertions.ReadField(await Read(f, kind, "?month=all", 400)));
        Assert.Equal("cursor", InvalidInputAssertions.ReadField(await Read(f, kind, "?cursor=1&cursor=2", 400)));
        f.App.Database.Execute("DELETE FROM ledger_members");
        using var denied = await f.Client.GetAsync(Path(f, kind) + "?month=bad");
        Assert.Equal(HttpStatusCode.NotFound, denied.StatusCode);
    }
}
