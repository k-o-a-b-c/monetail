using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Xunit;
using static Monetail.Api.Tests.AuthDatabaseFixture;
using static Monetail.Api.Tests.RecordApiTestData;

namespace Monetail.Api.Tests;

public sealed class CashFlowApiTests
{
    private static string Path(RecordApiFixture f) => $"/ledgers/{f.Ledger}/reports/cash-flow";

    private static async Task<JsonObject> Read(RecordApiFixture f, string query, HttpClient? client = null)
    {
        using var response = await (client ?? f.Client).GetAsync(Path(f) + "?" + query);
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{response.StatusCode}: {text}");
        var result = JsonNode.Parse(text)!.AsObject();
        Keys(result, "months", "annual");
        Assert.Equal(12, result["months"]!.AsArray().Count);
        return result;
    }

    private static void Amounts(JsonNode? node, string income, string expense, string net)
    {
        var row = node!.AsObject();
        Keys(row, "income", "expense", "net");
        Assert.Equal(income, row["income"]!.GetValue<string>());
        Assert.Equal(expense, row["expense"]!.GetValue<string>());
        Assert.Equal(net, row["net"]!.GetValue<string>());
    }

    [Fact]
    public async Task UsesSavedReceiptsAndOwnerNotDetailPeopleAndRoundsEachKindWithinEachReceipt()
    {
        await using var f = await RecordApiFixture.Create();
        using var categoryResponse = await f.Client.PostBusinessAsync($"/ledgers/{f.Ledger}/categories",
            new { requestId = Guid.NewGuid(), name = "収入", incomeExpense = "Income", taxCategoryCode = "Standard" });
        Assert.Equal(HttpStatusCode.Created, categoryResponse.StatusCode);
        var categories = (await categoryResponse.Content.ReadFromJsonAsync<JsonObject>())!["categories"]!.AsArray();
        var income = categories.Single(row => row!["name"]!.GetValue<string>() == "収入")!["categoryId"]!.GetValue<string>();

        var receipt = f.Input();
        receipt["transactionAt"] = "2026-01-01T00:00:00";
        receipt["isProvisional"] = true;
        var groups = receipt["groups"]!.AsArray();
        var food = groups[0]!;
        var detail = food["details"]![0]!;
        detail["unitPrice"] = 22;
        detail["discountAmount"] = 1;
        detail["discountRate"] = "9"; // 21 - ceil(21 * 9%) = 19
        var other = food.DeepClone();
        other["categoryId"] = f.OtherCategory;
        groups.Add(other);
        var salary = food.DeepClone();
        salary["categoryId"] = income;
        var salaryLine = salary["details"]![0]!;
        salaryLine["unitPrice"] = -1;
        salaryLine["discountAmount"] = 0;
        salaryLine["discountRate"] = "0";
        salaryLine["expenseType"] = "Excluded";
        groups.Add(salary);
        await f.CreateReceipt(receipt); // 支出: floor(38*1.1)=41、収入: -floor(-1.1)=2
        var separate = f.Input();
        separate["transactionAt"] = "2026-01-01T00:00:00";
        separate["groups"]![0]!["details"]![0]!["unitPrice"] = 19;
        await f.CreateReceipt(separate); // 同じ月・同じ日時でもレシートをまたいで丸めない。
        var refund = f.Input();
        refund["transactionAt"] = "2026-12-31T23:59:59";
        refund["paymentMethodId"] = f.OtherPayment;
        refund["taxInclusionMode"] = "Inclusive";
        refund["groups"]![0]!["details"]![0]!["unitPrice"] = -5;
        await f.CreateReceipt(refund);
        SeedTransferList(f, 1);
        var all = await Read(f, "year=2026");
        var months = all["months"]!.AsArray();
        Amounts(months[0], "2", "61", "-59");
        Assert.All(months.Skip(1).Take(10), m => Amounts(m, "0", "0", "0"));
        Amounts(months[11], "0", "-5", "5");
        Amounts(all["annual"], "2", "56", "-54");
        Amounts((await Read(f, "Year=2026&OWNERPERSONID=" + f.Owner))["annual"], "2", "61", "-59");
        Amounts((await Read(f, "year=2026&ownerPersonId=" + f.Other))["annual"], "0", "-5", "5");
        using var otherLedger = await f.Client.PostBusinessAsync("/ledgers", new { requestId = Guid.NewGuid(), name = "別家計簿" });
        var otherId = (await otherLedger.ReadCreatedLedgerAsync()).LedgerId;
        using var person = await f.Client.PostBusinessAsync($"/ledgers/{otherId}/people", new { requestId = Guid.NewGuid(), name = "別人物" });
        var foreign = (await person.Content.ReadFromJsonAsync<JsonObject>())!["people"]![0]!["personId"]!.GetValue<string>();
        foreach (var missing in new[] { Guid.NewGuid().ToString(), foreign })
            Amounts((await Read(f, "year=2026&ownerPersonId=" + missing))["annual"], "0", "0", "0");
    }

    [Fact]
    public async Task IncludesBothCalendarEndpointsAndConsultsOnlyTheRequestedYear()
    {
        await using var f = await RecordApiFixture.Create();
        var id = await f.CreateReceipt(f.Input());
        foreach (var (at, year, month) in new[] { ("0001-01-01 00:00:00", "0001", 0), ("9999-12-31 23:59:59", "9999", 11) })
        {
            f.App.Database.Execute($"UPDATE ledger_receipts SET transaction_at='{at}' WHERE id='{DbUuid(id)}'");
            var report = await Read(f, "year=" + year);
            Amounts(report["months"]![month], "0", "110", "-110");
            Amounts(report["annual"], "0", "110", "-110");
            Amounts((await Read(f, "year=2026"))["annual"], "0", "0", "0");
        }
    }

    [Fact]
    public async Task VerifiesMembershipBeforeQueryAndRejectsAmbiguousOrMalformedFilters()
    {
        await using var f = await RecordApiFixture.Create();
        using var anonymous = f.App.Client();
        using var notLoggedIn = await anonymous.GetAsync(Path(f));
        Assert.Equal(HttpStatusCode.Unauthorized, notLoggedIn.StatusCode);
        foreach (var role in new[] { "Admin", "Editor", "Viewer" })
        {
            f.Role(role);
            Amounts((await Read(f, "year=2026"))["annual"], "0", "0", "0");
        }
        foreach (var (query, field) in new[] { ("", "year"), ("year=1", "year"), ("year=0000", "year"),
            ("year=10000", "year"), ("year=+026", "year"), ("year=２０２６", "year"), ("year=2026&YEAR=2026", "year"),
            ("year=2026&ownerPersonId=", "ownerPersonId"), ("year=2026&ownerPersonId=invalid", "ownerPersonId"),
            ("year=2026&ownerPersonId=a&OwnerPersonId=b", "ownerPersonId"), ("year=2026&month=2", "month") })
        {
            using var response = await f.Client.GetAsync(Path(f) + "?" + query);
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            Assert.Equal(field, InvalidInputAssertions.ReadField(await response.Content.ReadFromJsonAsync<JsonObject>()), ignoreCase: true);
        }
        f.App.Database.Execute("DELETE FROM ledger_members");
        using var denied = await f.Client.GetAsync(Path(f) + "?year=invalid");
        Assert.Equal(HttpStatusCode.NotFound, denied.StatusCode);
        NotFoundAssertions.AssertResponse(denied, (await denied.Content.ReadFromJsonAsync<JsonObject>())!);
    }

    [Fact]
    public async Task MembershipAndReportRowsUseOneReadSnapshot()
    {
        await using var f = await RecordApiFixture.Create();
        var id = await f.CreateReceipt(f.Input());
        var mutation = new CommitBeforeRecordRead("JOIN \"ledger_receipt_groups\"", f.App.Database,
            $"UPDATE ledger_receipts SET transaction_at='2027-01-01 01:00:00' WHERE id='{DbUuid(id)}'");
        using var factory = HistoryHost(f, mutation);
        using var reader = f.App.Client(factory);
        await f.App.LoginAsync(reader);
        Amounts((await Read(f, "year=2026", reader))["annual"], "0", "110", "-110");
        Assert.True(mutation.Committed);
        Amounts((await Read(f, "year=2026", reader))["annual"], "0", "0", "0");
    }
}
