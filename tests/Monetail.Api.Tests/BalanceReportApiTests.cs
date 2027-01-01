using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Xunit;
using static Monetail.Api.Tests.AuthDatabaseFixture;
using static Monetail.Api.Tests.RecordApiTestData;

namespace Monetail.Api.Tests;

public sealed class BalanceReportApiTests
{
    private static string Path(RecordApiFixture f) => $"/ledgers/{f.Ledger}/reports/balances";

    private static async Task<JsonObject> Read(RecordApiFixture f, string query, HttpClient? client = null)
    {
        using var response = await (client ?? f.Client).GetAsync(Path(f) + "?" + query);
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{response.StatusCode}: {body}");
        var report = JsonNode.Parse(body)!.AsObject();
        Keys(report, "comparisonMonth", "paymentMethods", "total");
        Keys(report["total"]!.AsObject(), "months", "yearOverYear");
        foreach (var row in report["paymentMethods"]!.AsArray())
        {
            Keys(row!.AsObject(), "paymentMethodId", "ownerPersonId", "ownerName", "name", "months", "yearOverYear");
            AssertD(row["ownerPersonId"]!);
            AssertD(row["paymentMethodId"]!);
        }
        foreach (var row in report["paymentMethods"]!.AsArray().Append(report["total"]))
        {
            var months = row!["months"]!.AsArray();
            Assert.Equal(12, months.Count);
            foreach (var cell in months.Append(row["yearOverYear"]))
                Keys(cell!.AsObject(), "amount", "source");
        }
        return report;
    }

    private static JsonNode Row(JsonObject report, string payment) =>
        report["paymentMethods"]!.AsArray().Single(r => r!["paymentMethodId"]!.GetValue<string>() == payment)!;

    private static void Cell(JsonNode? cell, string? amount, string? source)
    {
        Assert.Equal(amount, cell!["amount"]?.GetValue<string>());
        Assert.Equal(source, cell["source"]?.GetValue<string>());
    }

    private static void Register(RecordApiFixture f, string payment, string date, long? amount, long? valuation = null)
    {
        static string Number(long? value) => value?.ToString(CultureInfo.InvariantCulture) ?? "NULL";
        f.App.Database.Execute($"""
            INSERT INTO ledger_balances(ledger_id,id,date,payment_method_id,balance,valuation_amount,revision,
                created_by_auth_user_id,created_at_utc,updated_by_auth_user_id,updated_at_utc)
            VALUES('{DbUuid(f.Ledger)}','{DbUuid(Guid.CreateVersion7())}','{date}','{DbUuid(payment)}',
                {Number(amount)},{Number(valuation)},'{DbUuid(Guid.NewGuid())}','{f.App.UserId}','2026-01-01','{f.App.UserId}','2026-01-01');
            """);
    }

    [Fact]
    public async Task OpenMonthCanShowRecordedOrEstimatedValuesAndFutureMonthsOnlyRecordedValues()
    {
        await using var f = await RecordApiFixture.Create();
        // Cookieの有効期限は実時刻より未来にし、月末当日はまだ比較対象にしない。
        const int year = 2040;
        f.App.Time.Set(new DateTimeOffset(new DateTime(year, 3, 30, 23, 59, 59, DateTimeKind.Local)));
        using var reader = f.App.Client();
        await f.App.LoginAsync(reader);

        f.App.Database.Execute($"UPDATE ledger_payment_methods SET has_valuation=1 WHERE id='{DbUuid(f.Payment)}'");
        Register(f, f.Payment, $"{year - 1}-12-15", 200, 50);
        Register(f, f.Payment, $"{year - 1}-12-28", null, 70);
        Register(f, f.OtherPayment, $"{year - 1}-12-10", 100);
        Register(f, f.Payment, $"{year}-02-29", 0, 0);
        Register(f, f.Payment, $"{year}-03-31", 0);
        SeedTransferList(f, 1, at: $"{year}-03-31T23:59:59");
        Register(f, f.Payment, $"{year}-04-30", 20, 0);
        Register(f, f.Payment, $"{year}-05-03", 99, 99);

        var normal = await Read(f, $"year={year}", reader);
        Assert.Equal(2, normal["comparisonMonth"]!.GetValue<int>());
        var first = Row(normal, f.Payment);
        var second = Row(normal, f.OtherPayment);
        Cell(first["months"]![2], "0", "recorded");
        Cell(second["months"]![2], "101", "estimated");
        Cell(normal["total"]!["months"]![2], "101", "estimated");
        Cell(first["months"]![3], "20", "recorded");
        Cell(second["months"]![3], null, null);
        Cell(normal["total"]!["months"]![3], null, null);
        Cell(first["months"]![4], null, null);
        Cell(first["yearOverYear"], "-200", "recorded");

        var valued = await Read(f, $"year={year}&valuation=true", reader);
        var v = Row(valued, f.Payment);
        Cell(v["months"]![2], "0", "carried");
        Cell(v["months"]![3], "0", "recorded");
        Cell(v["months"]![4], null, null);
        Cell(valued["total"]!["months"]![2], "101", "estimated_and_carried");
        Cell(v["yearOverYear"], "-70", "recorded");

        // 翌月に入ると、月次の値は変えずに前年比の共通比較月だけが進む。
        f.App.Time.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(2, (await Read(f, $"year={year}", reader))["comparisonMonth"]!.GetValue<int>());
        f.App.Time.Advance(TimeSpan.FromDays(1));
        using var tomorrow = f.App.Client();
        await f.App.LoginAsync(tomorrow);
        var next = await Read(f, $"year={year}", tomorrow);
        Assert.Equal(3, next["comparisonMonth"]!.GetValue<int>());
        Cell(Row(next, f.Payment)["yearOverYear"], "-200", "recorded");
        Cell(next["total"]!["yearOverYear"], "-199", "estimated");
    }

    [Fact]
    public async Task OverlappingYearRowsOnlyContributeAtActiveMonthEndsAndMissingIsNotZero()
    {
        await using var f = await RecordApiFixture.Create();
        f.App.Database.Execute($"""
            UPDATE ledger_people SET display_order=5 WHERE id='{DbUuid(f.Owner)}';
            UPDATE ledger_people SET valid_from='2024-02-29',valid_to='2024-06-15' WHERE id='{DbUuid(f.Other)}';
            UPDATE ledger_payment_methods SET valid_from='2024-02-01',valid_to='2024-05-31' WHERE id='{DbUuid(f.OtherPayment)}';
            """);
        Register(f, f.Payment, "2023-12-31", 5);
        Register(f, f.Payment, "2024-01-31", 0);
        Register(f, f.OtherPayment, "2024-03-31", 10);
        var report = await Read(f, "year=2024");
        Assert.Equal(new[] { f.OtherPayment, f.Payment },
            report["paymentMethods"]!.AsArray().Select(r => r!["paymentMethodId"]!.GetValue<string>()));
        Assert.Equal("父", Row(report, f.Payment)["ownerName"]!.GetValue<string>());
        Assert.Equal("母", Row(report, f.OtherPayment)["ownerName"]!.GetValue<string>());
        Assert.Equal("現金", Row(report, f.OtherPayment)["name"]!.GetValue<string>());
        var total = report["total"]!;
        Cell(total["months"]![0], "0", "recorded"); // 他方は月末対象外。
        Cell(total["months"]![1], null, null); // 2/29から対象だが、登録も取引もない。
        Cell(total["months"]![2], "10", "estimated");
        Cell(total["months"]![5], "0", "estimated");
        Assert.Equal(12, report["comparisonMonth"]!.GetValue<int>());
        Cell(total["yearOverYear"], "-5", "estimated"); // 比較月の対象外行は合計から除く。

        // 双方が別々に対象年と重なるだけで、有効期間の共通部分がない。
        f.App.Database.Execute($"UPDATE ledger_payment_methods SET valid_from='2024-07-01', valid_to=NULL WHERE id='{DbUuid(f.OtherPayment)}'");
        var none = await Read(f, $"year=2024&ownerPersonId={f.Other}");
        Assert.Empty(none["paymentMethods"]!.AsArray());
        Cell(none["total"]!["months"]![6], null, null);
    }

    [Fact]
    public async Task YearEndArithmeticUsesTheChosenDecemberColumnAndIndependentInt64Results()
    {
        await using var f = await RecordApiFixture.Create();
        Register(f, f.Payment, "2023-12-15", long.MaxValue - 1);
        Register(f, f.OtherPayment, "2023-12-31", 1);
        Register(f, f.Payment, "2024-12-31", long.MaxValue);
        Register(f, f.OtherPayment, "2024-12-31", 1);
        var report = await Read(f, "year=2024");
        Cell(report["total"]!["months"]![11], null, null);
        Cell(report["total"]!["yearOverYear"], "1", "recorded");

        f.App.Database.Execute("UPDATE ledger_balances SET balance=-1 WHERE date='2023-12-15'");
        report = await Read(f, "year=2024");
        Cell(Row(report, f.Payment)["yearOverYear"], null, null);
        Cell(report["total"]!["yearOverYear"], null, null);

        // 推算途中でオーバーフローした月だけが欠測。後日の実登録で計算を再開。
        Register(f, f.Payment, "2023-12-31", long.MaxValue);
        SeedList(f, 1, at: "2024-01-01T00:00:00"); // 保存額−100のため入金。
        Register(f, f.Payment, "2024-02-02", 30);
        report = await Read(f, "year=2024");
        Cell(Row(report, f.Payment)["months"]![0], null, null);
        Cell(Row(report, f.Payment)["months"]![1], "30", "estimated");
    }

    [Fact]
    public async Task ValuationBeforePreviousDecemberCarriesForwardButCannotBeTheComparisonBasis()
    {
        await using var f = await RecordApiFixture.Create();
        f.App.Database.Execute($"UPDATE ledger_payment_methods SET has_valuation=1 WHERE id='{DbUuid(f.Payment)}'");
        Register(f, f.Payment, "2023-10-31", null, 300);
        Register(f, f.Payment, "2023-11-07", null, 450);
        Register(f, f.Payment, "2023-12-31", 125); // 評価額列の基準にはならない。
        Register(f, f.Payment, "2024-06-30", null, 0);

        var report = await Read(f, $"year=2024&ownerPersonId={f.Owner}&valuation=true");
        Assert.Equal(12, report["comparisonMonth"]!.GetValue<int>());
        var row = Row(report, f.Payment);
        Cell(row["months"]![0], "450", "carried");
        Cell(row["months"]![4], "450", "carried");
        Cell(row["months"]![5], "0", "recorded");
        Cell(row["months"]![11], "0", "carried");
        Cell(row["yearOverYear"], null, null);
        Cell(report["total"]!["yearOverYear"], null, null);
    }

    [Fact]
    public async Task CalendarEndpointsAndMissingDecemberDoNotRollBackToAnotherYearOrMonth()
    {
        await using var f = await RecordApiFixture.Create();
        Register(f, f.Payment, "0001-12-31", 0);
        Register(f, f.Payment, "9999-12-31", 150);
        var first = await Read(f, "year=0001");
        Assert.Equal(12, first["comparisonMonth"]!.GetValue<int>());
        Cell(Row(first, f.Payment)["months"]![11], "0", "recorded");
        Cell(Row(first, f.Payment)["yearOverYear"], null, null);
        var last = await Read(f, "year=9999");
        Assert.Null(last["comparisonMonth"]);
        Cell(Row(last, f.Payment)["months"]![11], "150", "recorded");
        Cell(Row(last, f.Payment)["months"]![0], null, null);

        f.App.Database.Execute("UPDATE ledger_payment_methods SET valid_to='2024-11-30'");
        var past = await Read(f, "year=2024");
        Assert.Equal(12, past["comparisonMonth"]!.GetValue<int>());
        Cell(Row(past, f.Payment)["months"]![10], "0", "estimated");
        Cell(past["total"]!["months"]![11], null, null);
        Cell(past["total"]!["yearOverYear"], null, null);
    }

    [Fact]
    public async Task VerifiesMembershipBeforeConditionsAndAcceptsAllParticipantRoles()
    {
        await using var f = await RecordApiFixture.Create();
        foreach (var role in new[] { "Admin", "Editor", "Viewer" })
        {
            f.Role(role);
            Assert.Single((await Read(f, $"year=2024&ownerPersonId={f.Other}&valuation=FALSE"))["paymentMethods"]!.AsArray());
        }
        foreach (var (query, field) in new[] {
            ("", "year"), ("year=002", "year"), ("year=0000", "year"),
            ("year=2024&YEAR=2025", "year"), ("year=2024&ownerPersonId=bad", "ownerPersonId"),
            ("year=2024&valuation=1", "valuation"), ("year=2024&valuation=", "valuation"),
            ("year=2024&valuation=true&VALUATION=false", "valuation"), ("year=2024&month=1", "month") })
        {
            using var invalid = await f.Client.GetAsync(Path(f) + "?" + query);
            Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
            Assert.Equal(field, InvalidInputAssertions.ReadField(await invalid.Content.ReadFromJsonAsync<JsonObject>()), ignoreCase: true);
        }
        Assert.Empty((await Read(f, $"year=2024&ownerPersonId={Guid.NewGuid()}"))["paymentMethods"]!.AsArray());
        using var anonymous = f.App.Client();
        using var unauthenticated = await anonymous.GetAsync(Path(f) + "?year=bad");
        Assert.Equal(HttpStatusCode.Unauthorized, unauthenticated.StatusCode);
        f.App.Database.Execute("DELETE FROM ledger_members");
        using var denied = await f.Client.GetAsync(Path(f) + "?year=bad");
        await NotFoundAssertions.AssertResponseAsync(denied);
    }

    [Fact]
    public async Task ConcurrentMasterBalanceAndTransactionChangesAffectOnlyTheNextRequest()
    {
        await using var f = await RecordApiFixture.Create();
        Register(f, f.Payment, "2023-12-31", 15);
        Register(f, f.OtherPayment, "2023-12-31", 25);
        SeedTransferList(f, 1, at: "2024-01-01T12:00:00");
        var mutation = new CommitBeforeRecordRead("ledger_payment_methods", f.App.Database, $"""
            BEGIN;
            UPDATE ledger_balances SET balance=30 WHERE payment_method_id='{DbUuid(f.Payment)}';
            UPDATE ledger_people SET name='更新済み' WHERE id='{DbUuid(f.Owner)}';
            UPDATE ledger_transfers SET amount=2;
            COMMIT;
            """);
        using var factory = HistoryHost(f, mutation);
        using var reader = f.App.Client(factory);
        reader.DefaultRequestHeaders.Add("Cookie", f.App.SessionCookie);
        var old = await Read(f, "year=2024", reader);
        Assert.True(mutation.Committed);
        Assert.Equal("父", Row(old, f.Payment)["ownerName"]!.GetValue<string>());
        Cell(Row(old, f.Payment)["months"]![0], "14", "estimated");
        Cell(old["total"]!["months"]![0], "40", "estimated");
        var current = await Read(f, "year=2024", reader);
        Assert.Equal("更新済み", Row(current, f.Payment)["ownerName"]!.GetValue<string>());
        Cell(Row(current, f.Payment)["months"]![0], "28", "estimated");
        Cell(current["total"]!["months"]![0], "55", "estimated");
    }
}
