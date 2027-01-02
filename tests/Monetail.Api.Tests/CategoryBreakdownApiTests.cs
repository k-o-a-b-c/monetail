using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Xunit;
using static Monetail.Api.Tests.AuthDatabaseFixture;
using static Monetail.Api.Tests.RecordApiTestData;

namespace Monetail.Api.Tests;

public sealed class CategoryBreakdownApiTests
{
    private static string Path(RecordApiFixture f, bool cashFlow = false) =>
        $"/ledgers/{f.Ledger}/reports/{(cashFlow ? "cash-flow" : "categories")}/breakdown";

    private static async Task<JsonObject> Read(RecordApiFixture f, string query = "", int expected = 200, HttpClient? client = null, bool cashFlow = false)
    {
        using var response = await (client ?? f.Client).GetAsync(Path(f, cashFlow) + "?year=2026" + query);
        var body = await response.Content.ReadAsStringAsync();
        Assert.True((int)response.StatusCode == expected, $"{response.StatusCode}: {body}");
        var result = JsonNode.Parse(body)!.AsObject();
        if (expected == 200)
        {
            Keys(result, "rows", "nextCursor");
            foreach (var row in Rows(result))
                Keys(row!.AsObject(), "receiptId", "groupId", "categoryId", "transactionAt", "shopName", "shopLocation",
                    "paymentMethodId", "ownerPersonId", "ownerName", "paymentMethodName", "receiptMemo", "categoryName",
                    "groupMemo", "isProvisional", "referenceAmount", "detailId", "name", "quantity", "detailMemo");
        }
        return result;
    }

    private static JsonArray Rows(JsonObject page) => page["rows"]!.AsArray();
    private static string?[] Amounts(JsonObject page) => Rows(page).Select(r => (string?)r!["referenceAmount"]).ToArray();

    [Fact]
    public async Task CashFlowUsesCategoryKindForRefundsAndSelectedCellSignAfterTax()
    {
        await using var f = await RecordApiFixture.Create();
        using var response = await f.Client.PostBusinessAsync($"/ledgers/{f.Ledger}/categories",
            new { requestId = Guid.NewGuid(), name = "給与", incomeExpense = "Income", taxCategoryCode = "Standard" });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var categories = (await response.Content.ReadFromJsonAsync<JsonObject>())!["categories"]!.AsArray();
        var incomeId = (string)categories.Single(c => (string?)c!["name"] == "給与")!["categoryId"]!;
        var receipt = f.Input();
        receipt["isProvisional"] = true;
        var groups = receipt["groups"]!.AsArray();
        var expense = groups[0]!;
        expense["details"]![0]!["unitPrice"] = 5;
        var income = expense.DeepClone();
        income["categoryId"] = incomeId;
        income["details"]![0]!["unitPrice"] = -15;
        income["details"]![0]!["expenseType"] = "Excluded";
        groups.Add(income);
        await f.CreateReceipt(receipt);
        receipt["requestId"] = Guid.NewGuid().ToString("D");
        receipt["paymentMethodId"] = f.OtherPayment;
        receipt["transactionAt"] = "2026-12-01T12:00:00";
        expense["details"]![0]!["unitPrice"] = -5;
        income["details"]![0]!["unitPrice"] = 15;
        await f.CreateReceipt(receipt);
        SeedTransferList(f, 1);
        // 保存後に科目の有効期間が変わっても、収支表と同じ取引を対象にする。
        f.App.Database.Execute($"UPDATE ledger_categories SET valid_to='2025-12-31' WHERE id='{DbUuid(incomeId)}'");
        Task<JsonObject> Page(string q) => Read(f, q, cashFlow: true);
        Assert.Equal(["-16", "17"], Amounts(await Page("&kind=income")));
        Assert.Equal(["-6", "5"], Amounts(await Page("&kind=expense")));
        // 差引は区分別に並べ直さず、新しいレシート順→レシート内の科目順。
        Assert.Equal(["6", "-16", "-5", "17"], Amounts(await Page("&kind=net")));
        var november = await Page($"&kind=net&month=11&ownerPersonId={f.Owner}&details=true");
        Assert.Equal(["-5", "17"], Amounts(november));
        Assert.All(Rows(november), row =>
        {
            Assert.True((bool?)row!["isProvisional"]);
            Assert.NotNull(row["detailId"]);
        });
        Assert.Empty(Rows(await Page($"&kind=net&month=11&ownerPersonId={f.Other}")));
    }

    [Fact]
    public async Task CashFlowAuthorizesBeforeValidatingKindAndDoesNotAcceptCategoryOnlyFilters()
    {
        await using var f = await RecordApiFixture.Create();
        using var anonymous = f.App.Client();
        using var unauthorized = await anonymous.GetAsync(Path(f, true));
        Assert.Equal(HttpStatusCode.Unauthorized, unauthorized.StatusCode);
        foreach (var role in new[] { "Admin", "Editor", "Viewer" })
        {
            f.Role(role);
            Assert.Empty(Rows(await Read(f, "&kind=net", cashFlow: true)));
        }
        foreach (var (q, field) in new[] { ("", "kind"), ("&kind=unknown", "kind"), ("&kind=net&kind=income", "kind"),
            ("&kind=net&onePerson=false", "onePerson"), ("&kind=net&categoryId=x", "categoryId"), ("&kind=net&month=0", "month") })
            Assert.Equal(field, InvalidInputAssertions.ReadField(await Read(f, q, 400, cashFlow: true)));
        f.App.Database.Execute("DELETE FROM ledger_members");
        using var denied = await f.Client.GetAsync(Path(f, true) + "?year=bad&kind=bad");
        Assert.Equal(HttpStatusCode.NotFound, denied.StatusCode);
    }

    [Fact]
    public async Task FiltersBeforeRoundingAndReturnsOnlyTheChosenRowAmount()
    {
        await using var f = await RecordApiFixture.Create();
        var receipt = f.Input();
        receipt["memo"] = "レシートメモ";
        receipt["shopLocation"] = "所在地";
        receipt["isProvisional"] = true;
        var groups = receipt["groups"]!.AsArray();
        groups[0]!["memo"] = "科目メモ";
        var lines = groups[0]!["details"]!.AsArray();
        lines[0]!["unitPrice"] = 5;
        lines[0]!["memo"] = "購入メモ";
        var other = lines[0]!.DeepClone();
        other["displayOrder"] = 1;
        other["name"] = "品目2";
        lines.Add(other);
        var exactEmpty = groups[0]!.DeepClone();
        exactEmpty["categoryId"] = f.OtherCategory;
        var zero = exactEmpty["details"]!.AsArray();
        zero.RemoveAt(1);
        zero[0]!["personIds"] = new JsonArray();
        zero[0]!["unitPrice"] = 0;
        groups.Add(exactEmpty);
        var receiptId = await f.CreateReceipt(receipt);

        var page = await Read(f, $"&month=11&categoryId={f.Category}&ownerPersonId={f.Owner}");
        var group = Assert.Single(Rows(page))!;
        Assert.Equal(receiptId, (string?)group["receiptId"]);
        Assert.Equal("レシートメモ", (string?)group["receiptMemo"]);
        Assert.Equal("科目メモ", (string?)group["groupMemo"]);
        Assert.Equal("所在地", (string?)group["shopLocation"]);
        Assert.Equal("父", (string?)group["ownerName"]);
        Assert.Equal("食費", (string?)group["categoryName"]);
        Assert.True((bool?)group["isProvisional"]);
        Assert.Null(group["detailId"]);
        Assert.Null(group["name"]);
        Assert.Null(group["quantity"]);
        Assert.Null(group["detailMemo"]);
        Assert.Equal(["11"], Amounts(page));

        var query = $"&categoryId={f.Category}&personIds={f.Other}";
        var detailPage = await Read(f, query + "&details=true");
        Assert.Equal(["5", "5"], Amounts(detailPage));
        Assert.Equal(["明細", "品目2"], Rows(detailPage).Select(r => (string?)r!["name"]));
        Assert.All(Rows(detailPage), r =>
        {
            Assert.Equal("科目メモ", (string?)r!["groupMemo"]);
            Assert.Equal("購入メモ", (string?)r["detailMemo"]);
            Assert.Equal(1, (int?)r["quantity"]);
            Assert.NotNull(r["detailId"]);
        });
        Assert.Equal(["5"], Amounts(await Read(f, query + "&onePerson=true")));
        Assert.Equal(["2", "2"], Amounts(await Read(f, query + "&onePerson=true&details=true")));
        Assert.Equal(["0"], Amounts(await Read(f, "&exactMatch=true")));
        Assert.Empty(Rows(await Read(f, query + "&exactMatch=true")));
        Assert.Empty(Rows(await Read(f, "&month=12")));
        Assert.Empty(Rows(await Read(f, $"&ownerPersonId={f.Other}")));
        Assert.Empty(Rows(await Read(f, $"&categoryId={Guid.NewGuid()}")));
        Assert.Equal(["11"], Amounts(await Read(f, $"&personIds={Guid.NewGuid()},{f.Owner}")));
    }

    [Fact]
    public async Task ShowsNegativeAndOffsettingRowsEvenWhenGroupAmountIsZero()
    {
        await using var f = await RecordApiFixture.Create();
        var receipt = f.Input();
        receipt["taxInclusionMode"] = "Inclusive";
        receipt["taxRoundingMode"] = "HalfUp";
        var lines = receipt["groups"]![0]!["details"]!.AsArray();
        lines[0]!["unitPrice"] = 5;
        var other = lines[0]!.DeepClone();
        other["displayOrder"] = 1;
        other["unitPrice"] = -5;
        lines.Add(other);
        await f.CreateReceipt(receipt);
        var q = $"&personIds={f.Other}&onePerson=true";
        Assert.Equal(["0"], Amounts(await Read(f, q)));
        Assert.Equal(["3", "-3"], Amounts(await Read(f, q + "&details=true")));
    }

    [Fact]
    public async Task PagesByDisplayRowAndBindsTheCursorToTheAppliedConditions()
    {
        await using var f = await RecordApiFixture.Create();
        var receipt = f.Input();
        var id = await f.CreateReceipt(receipt);
        var group = (await f.Get(id))["groups"]![0]!;
        var groupId = (string)group["groupId"]!;
        var firstId = (string)group["details"]![0]!["detailId"]!;
        // 先頭のレシート内に100行を超える実際の保存明細を用意する。
        for (var i = 1; i <= 100; i++)
            f.App.Database.Execute($"""
                INSERT INTO ledger_receipt_details (ledger_id,id,group_id,display_order,name,unit_price,quantity,discount_amount,discount_rate,tax_rate,expense_type,occurrence_type)
                SELECT ledger_id,'{DbUuid(Guid.NewGuid())}',group_id,{i},'品目{i}',unit_price,quantity,discount_amount,discount_rate,tax_rate,expense_type,occurrence_type
                FROM ledger_receipt_details WHERE group_id='{DbUuid(groupId)}' AND id='{DbUuid(firstId)}'
                """);
        var q = $"&categoryId={f.Category}&details=true";
        var page = await Read(f, q);
        Assert.Equal(100, Rows(page).Count);
        var tail = Rows(page)[99]!;
        Assert.Equal("品目99", (string?)tail["name"]);
        var cursor = "&cursor=" + Uri.EscapeDataString((string)page["nextCursor"]!);
        AssertInvalidCursor(await Read(f, cursor, 400));
        AssertInvalidCursor(await Read(f, q + cursor + "&month=11", 400));
        AssertInvalidCursor(await Read(f, q + cursor + $"&personIds={f.Owner}", 400));
        var cashQuery = "&kind=net&details=true";
        var cash = await Read(f, cashQuery, cashFlow: true);
        Assert.Equal(100, Rows(cash).Count);
        Assert.Equal(Amounts(page).Select(n => "-" + n), Amounts(cash));
        var cashCursor = "&cursor=" + Uri.EscapeDataString((string)cash["nextCursor"]!);
        AssertInvalidCursor(await Read(f, "&kind=expense&details=true" + cashCursor, 400, cashFlow: true));
        AssertInvalidCursor(await Read(f, cashQuery + cursor, 400, cashFlow: true));
        AssertInvalidCursor(await Read(f, q + cashCursor, 400));
        f.App.Database.Execute($"DELETE FROM ledger_receipt_details WHERE id='{DbUuid((string)tail["detailId"]!)}'");
        var last = await Read(f, $"&DETAILS=True&categoryId={f.Category.ToUpperInvariant()}" + cursor);
        Assert.Equal("品目100", (string?)Assert.Single(Rows(last))!["name"]);
        var cashLast = await Read(f, cashQuery + cashCursor, cashFlow: true);
        Assert.Equal("品目100", (string?)Assert.Single(Rows(cashLast))!["name"]);
        Assert.Null(cashLast["nextCursor"]);
        Assert.Null(last["nextCursor"]);
        Assert.Null((await Read(f))["nextCursor"]);
    }

    [Fact]
    public async Task GroupCursorContinuesAtTheNextCategoryWithinTheSameReceipt()
    {
        await using var f = await RecordApiFixture.Create();
        var id = await f.CreateReceipt(f.Input());
        var group = (await f.Get(id))["groups"]![0]!;
        var groupId = DbUuid((string)group["groupId"]!);
        for (var i = 1; i <= 100; i++)
        {
            var category = DbUuid(Guid.NewGuid());
            var newGroup = DbUuid(Guid.NewGuid());
            f.App.Database.Execute($"""
                INSERT INTO ledger_categories (ledger_id,id,name,income_expense,tax_category_code,display_order,revision)
                SELECT ledger_id,'{category}','科目{i}',income_expense,tax_category_code,{i},revision FROM ledger_categories WHERE id='{DbUuid(f.Category)}';
                INSERT INTO ledger_receipt_groups (ledger_id,id,receipt_id,category_id) VALUES ('{DbUuid(f.Ledger)}','{newGroup}','{DbUuid(id)}','{category}');
                INSERT INTO ledger_receipt_details (ledger_id,id,group_id,display_order,name,unit_price,quantity,discount_amount,discount_rate,tax_rate,expense_type,occurrence_type)
                SELECT ledger_id,'{DbUuid(Guid.NewGuid())}','{newGroup}',0,name,unit_price,quantity,discount_amount,discount_rate,tax_rate,expense_type,occurrence_type
                FROM ledger_receipt_details WHERE group_id='{groupId}';
                """);
        }
        var page = await Read(f);
        Assert.Equal(100, Rows(page).Count);
        var next = await Read(f, "&cursor=" + Uri.EscapeDataString((string)page["nextCursor"]!));
        Assert.Equal("科目100", (string?)Assert.Single(Rows(next))!["categoryName"]);
        Assert.Null(next["nextCursor"]);
    }

    [Fact]
    public async Task OutOfRangeReferenceDoesNotHideTheOtherRows()
    {
        await using var f = await RecordApiFixture.Create();
        var receipt = f.Input();
        receipt["taxInclusionMode"] = "Inclusive";
        var group = receipt["groups"]![0]!;
        var second = group.DeepClone();
        second["categoryId"] = f.OtherCategory;
        receipt["groups"]!.AsArray().Add(second);
        var lines = group["details"]!.AsArray();
        for (var i = 1; i <= 2; i++)
        {
            var line = lines[0]!.DeepClone();
            line["displayOrder"] = i;
            lines.Add(line);
        }
        var id = await f.CreateReceipt(receipt);
        f.App.Database.Execute($"""
            UPDATE ledger_receipt_details SET unit_price=2147483647, quantity=2147483647
            WHERE group_id IN (SELECT id FROM ledger_receipt_groups
                WHERE receipt_id='{DbUuid(id)}' AND category_id='{DbUuid(f.Category)}')
            """);
        var rows = Rows(await Read(f));
        Assert.Null(rows.Single(r => (string?)r!["categoryId"] == f.Category)!["referenceAmount"]);
        Assert.Equal("100", (string?)rows.Single(r => (string?)r!["categoryId"] == f.OtherCategory)!["referenceAmount"]);
    }

    [Fact]
    public async Task ChecksMembershipBeforeParametersAndUsesTheSameSnapshotForNamesAndAmounts()
    {
        await using var f = await RecordApiFixture.Create();
        using var anonymous = f.App.Client();
        using var unauthorized = await anonymous.GetAsync(Path(f));
        Assert.Equal(HttpStatusCode.Unauthorized, unauthorized.StatusCode);
        await f.CreateReceipt(f.Input());
        foreach (var role in new[] { "Admin", "Editor", "Viewer" })
        {
            f.Role(role);
            Assert.Single(Rows(await Read(f)));
        }
        foreach (var (suffix, field) in new[]
        {
            ("&month=0", "month"), ("&month=13", "month"), ("&details=1", "details"),
            ("&details=true&DETAILS=false", "details"), ("&categoryId=", "categoryId"), ("&onePerson=true", "onePerson")
        })
            Assert.Equal(field, InvalidInputAssertions.ReadField(await Read(f, suffix, 400)), ignoreCase: true);
        AssertInvalidCursor(await Read(f, "&cursor=", 400));
        var mutation = new CommitBeforeRecordRead("JOIN \"ledger_receipt_groups\"", f.App.Database,
            $"UPDATE ledger_categories SET name='新しい名称' WHERE id='{DbUuid(f.Category)}'");
        using var factory = HistoryHost(f, mutation);
        using var reader = f.App.Client(factory);
        await f.App.LoginAsync(reader);
        Assert.Equal("食費", (string?)Assert.Single(Rows(await Read(f, client: reader)))!["categoryName"]);
        Assert.True(mutation.Committed);
        Assert.Equal("新しい名称", (string?)Assert.Single(Rows(await Read(f)))!["categoryName"]);
        f.App.Database.Execute("DELETE FROM ledger_members");
        using var denied = await f.Client.GetAsync(Path(f) + "?month=0&cursor=bad");
        Assert.Equal(HttpStatusCode.NotFound, denied.StatusCode);
    }
}
