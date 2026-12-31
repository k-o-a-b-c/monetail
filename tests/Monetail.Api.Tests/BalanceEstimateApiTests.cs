using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;
using Xunit;
using static Monetail.Api.Tests.AuthDatabaseFixture;
using static Monetail.Api.Tests.RecordApiTestData;

namespace Monetail.Api.Tests;

public sealed class BalanceEstimateApiTests
{
    private const string ReadMarker = "WITH targets AS";

    private static string Path(RecordApiFixture f) => $"/ledgers/{f.Ledger}/balances/estimates";

    // 配列の順序は契約外。重複ID・欠落キー・JSON数値への変更も見逃さない。
    private static async Task<Dictionary<string, (string Status, string? Amount)>> Read(
        RecordApiFixture f, string date, HttpClient? client = null)
    {
        using var response = await (client ?? f.Client).GetAsync($"{Path(f)}?date={date}");
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{response.StatusCode}: {body}");
        var result = JsonNode.Parse(body)!.AsObject();
        Keys(result, "date", "estimates");
        Assert.Equal(date, result["date"]!.GetValue<string>());
        return result["estimates"]!.AsArray().Select(row => row!.AsObject()).ToDictionary(row =>
        {
            Keys(row, "paymentMethodId", "status", "amount");
            AssertD(row["paymentMethodId"]!);
            return row["paymentMethodId"]!.GetValue<string>();
        }, row => (row["status"]!.GetValue<string>(), row["amount"]?.GetValue<string>()));
    }

    private static void Balance(RecordApiFixture f, string payment, string date, long? amount, string? ledger = null)
    {
        var balance = amount?.ToString(CultureInfo.InvariantCulture) ?? "NULL";
        var valuation = amount is null ? "0" : "NULL";
        f.App.Database.Execute($"""
            INSERT INTO ledger_balances(ledger_id,id,date,payment_method_id,balance,valuation_amount,revision,
                created_by_auth_user_id,created_at_utc,updated_by_auth_user_id,updated_at_utc)
            VALUES('{DbUuid(ledger ?? f.Ledger)}','{DbUuid(Guid.CreateVersion7())}','{date}','{DbUuid(payment)}',
                {balance},{valuation},'{DbUuid(Guid.NewGuid())}','{f.App.UserId}','2026-01-01','{f.App.UserId}','2026-01-01');
            """);
    }

    private static string Receipt(RecordApiFixture f, int id, string at, int total, bool provisional = false,
        string? storedId = null)
    {
        var key = DbUuid(SeedList(f, 1, at: at, start: id - 1)[0]);
        var idToStore = storedId is null ? key : DbUuid(storedId);
        f.App.Database.Execute($"""
            UPDATE ledger_receipts SET id='{idToStore}',total_amount={total},is_provisional={(provisional ? 1 : 0)}
            WHERE ledger_id='{DbUuid(f.Ledger)}' AND id='{key}';
            """);
        return idToStore;
    }

    [Fact]
    public async Task UsesIndependentLatestPriorNonNullBasesAndSavedSignedTransactionsThroughEndOfDay()
    {
        await using var f = await RecordApiFixture.Create();
        f.App.Database.Execute("UPDATE ledger_payment_methods SET has_valuation=1");
        Balance(f, f.Payment, "2025-12-31", 400);
        Balance(f, f.Payment, "2026-01-01", 1000);
        Balance(f, f.Payment, "2026-01-02", null);
        Balance(f, f.Payment, "2026-01-03", 9999);
        Balance(f, f.OtherPayment, "2026-01-02", 0);
        Receipt(f, 1, "2026-01-01T23:59:59", 200);
        Receipt(f, 2, "2026-01-02T00:00:00", 5);
        Receipt(f, 3, "2026-01-03T23:59:59", -12, provisional: true);
        Receipt(f, 4, "2026-01-04T00:00:00", 80);
        SeedTransferList(f, 1, at: "2026-01-02T12:00:00");
        SeedTransferList(f, 1, from: f.OtherPayment, to: f.Payment, at: "2026-01-03T12:00:00", start: 1);
        var before = f.Snapshot();
        var rows = await Read(f, "2026-01-03");
        Assert.Equal(2, rows.Count);
        Assert.Equal(("calculated", "1007"), rows[f.Payment]); // 1000 − 5 + 12 − 1 + 1
        Assert.Equal(("calculated", "-1"), rows[f.OtherPayment]); // 基準日以前の入金は含まない
        Assert.Equal(before, f.Snapshot());
    }

    [Fact]
    public async Task CalendarEndsDistinguishMissingZeroAndBaseOnly()
    {
        await using var f = await RecordApiFixture.Create();
        Balance(f, f.OtherPayment, "0001-01-01", 0);
        Receipt(f, 1, "0001-01-01T00:00:00", 0);
        var first = await Read(f, "0001-01-01");
        Assert.Equal(("calculated", "0"), first[f.Payment]);
        Assert.Equal(("no_data", (string?)null), first[f.OtherPayment]);
        Receipt(f, 2, "9999-12-31T23:59:59", int.MinValue);
        var last = await Read(f, "9999-12-31");
        Assert.Equal(("calculated", "2147483648"), last[f.Payment]);
        Assert.Equal(("calculated", "0"), last[f.OtherPayment]);
    }

    [Theory]
    [InlineData("receipt-id")]
    [InlineData("transfer-id")]
    [InlineData("receipt-before-transfer")]
    public async Task OrderedIntermediateOverflowIsIsolatedAndNotCancelledByNextEvent(string order)
    {
        await using var f = await RecordApiFixture.Create();
        Balance(f, f.Payment, "2026-01-01", long.MaxValue);
        const string at = "2026-01-02T12:00:00";
        // 先に出金・次に入金を挿入し、同日時ではIDまたは種類で入金が先になるデータ。
        if (order == "receipt-id")
            Receipt(f, 2, at, 1, storedId: "80000000-0000-4000-8000-000000000002");
        else
            SeedTransferList(f, 1, at: at, start: order == "transfer-id" ? 1 : 0);
        string table;
        string id;
        if (order == "transfer-id")
        {
            table = "ledger_transfers";
            id = DbUuid(SeedTransferList(f, 1, from: f.OtherPayment, to: f.Payment, at: at)[0]);
        }
        else
        {
            table = "ledger_receipts";
            id = order == "receipt-id"
                ? Receipt(f, 1, at, -1, storedId: "7fffffff-0000-4000-8000-000000000001")
                : Receipt(f, 2, at, -1);
        }
        var rows = await Read(f, "2026-01-02");
        Assert.Equal(("overflow", (string?)null), rows[f.Payment]);
        Assert.Equal(order == "receipt-id" ? ("no_data", (string?)null) :
            ("calculated", order == "transfer-id" ? "0" : "1"), rows[f.OtherPayment]);

        f.App.Database.Execute($"UPDATE {table} SET transaction_at='2026-01-02 12:00:01' WHERE id='{id}'");
        Assert.Equal(("calculated", "9223372036854775807"), (await Read(f, "2026-01-02"))[f.Payment]);
    }

    [Fact]
    public async Task AllRolesSeeOnlyMethodsWhoseOwnerAndMethodAreActiveInThisLedger()
    {
        await using var f = await RecordApiFixture.Create();
        var other = DbUuid(await f.Client.CreateLedgerIdAsync("別家計簿"));
        // 同じIDの人物・支払方法・基準・取引が別家計簿に存在しても値を混ぜない。
        f.App.Database.Execute($"""
            INSERT INTO ledger_people(ledger_id,id,name,display_order,revision,payment_order_revision)
            SELECT '{other}',id,name,display_order,revision,payment_order_revision FROM ledger_people WHERE ledger_id='{DbUuid(f.Ledger)}';
            INSERT INTO ledger_payment_methods(ledger_id,id,owner_person_id,name,display_order,revision,has_valuation)
            SELECT '{other}',id,owner_person_id,name,display_order,revision,has_valuation FROM ledger_payment_methods WHERE ledger_id='{DbUuid(f.Ledger)}';
            UPDATE ledger_people SET valid_from='2026-01-02',valid_to='2026-01-02' WHERE ledger_id='{DbUuid(f.Ledger)}' AND id='{DbUuid(f.Owner)}';
            UPDATE ledger_payment_methods SET valid_from='2026-01-03',valid_to='2026-01-03' WHERE ledger_id='{DbUuid(f.Ledger)}' AND id='{DbUuid(f.OtherPayment)}';
            """);
        Balance(f, f.Payment, "2026-01-01", 123, other);
        SeedTransferList(f, 1, at: "2026-01-02T12:00:00", ledger: other);
        foreach (var role in new[] { "Admin", "Editor", "Viewer" })
        {
            f.Role(role);
            var a = Assert.Single(await Read(f, "2026-01-02"));
            Assert.Equal(f.Payment, a.Key);
            Assert.Equal(("no_data", (string?)null), a.Value);
            Assert.Equal(f.OtherPayment, Assert.Single(await Read(f, "2026-01-03")).Key);
            Assert.Empty(await Read(f, "2026-01-04"));
        }
    }

    [Fact]
    public async Task ChecksMembershipBeforeValidatingTheSingleRequiredDate()
    {
        await using var f = await RecordApiFixture.Create();
        foreach (var (query, field) in new[]
        {
            ("", "date"), ("date=", "date"), ("date=2026-02-29", "date"), ("date=2026-2-1", "date"),
            ("date=2026-01-01&DATE=2026-01-01", "date"), ("date=2026-01-01&cursor=x", "cursor")
        })
        {
            using var response = await f.Client.GetAsync(Path(f) + "?" + query);
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
            var problem = JsonNode.Parse(await response.Content.ReadAsStringAsync())!.AsObject();
            Assert.Equal(field, InvalidInputAssertions.ReadField(problem), ignoreCase: true);
        }
        f.App.Database.Execute("DELETE FROM ledger_members");
        using var missing = await f.Client.GetAsync(Path(f) + "?date=bad");
        await NotFoundAssertions.AssertResponseAsync(missing);
        using var anonymous = f.App.Client();
        using var unauthenticated = await anonymous.GetAsync(Path(f) + "?date=bad");
        Assert.Equal(HttpStatusCode.Unauthorized, unauthenticated.StatusCode);
    }

    [Fact]
    public async Task MembershipAndEveryEstimateUseTheSameSnapshot()
    {
        await using var f = await RecordApiFixture.Create();
        Balance(f, f.Payment, "2026-01-01", 10);
        var change = new CommitBeforeRecordRead(ReadMarker, f.App.Database, $"""
            BEGIN;
            UPDATE ledger_balances SET balance=20;
            UPDATE ledger_people SET valid_to='2026-01-01' WHERE id='{DbUuid(f.Other)}';
            COMMIT;
            """);
        using var host = HistoryHost(f, change);
        using var client = f.App.Client(host);
        client.DefaultRequestHeaders.Add("Cookie", f.App.SessionCookie);
        var current = await Read(f, "2026-01-02", client);
        Assert.True(change.Committed);
        Assert.Equal(2, current.Count);
        Assert.Equal(("calculated", "10"), current[f.Payment]);
        var later = Assert.Single(await Read(f, "2026-01-02", client));
        Assert.Equal(f.Payment, later.Key);
        Assert.Equal(("calculated", "20"), later.Value);
    }

    [Fact]
    public async Task StoreFailureIsNotAnEmptyListOrAnEstimateStatus()
    {
        await using var f = await RecordApiFixture.Create();
        var failure = new FailRecordQuery(ReadMarker);
        using var host = HistoryHost(f, failure);
        using var client = f.App.Client(host);
        client.DefaultRequestHeaders.Add("Cookie", f.App.SessionCookie);
        using var response = await client.GetAsync(Path(f) + "?date=2026-01-01");
        Assert.True(failure.Triggered);
        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        var body = await response.Content.ReadAsStringAsync();
        Assert.DoesNotContain("synthetic-store-secret", body);
        var problem = JsonNode.Parse(body)!.AsObject();
        StoreProblemAssertions.AssertInternalError(problem);
        Assert.False(problem.ContainsKey("estimates"));
    }
}
