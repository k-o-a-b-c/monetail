using System.Data.Common;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Monetail.Api.Persistence;
using Xunit;
using static Monetail.Api.Tests.RecordApiTestData;
using static Monetail.Api.Tests.AuthDatabaseFixture;

namespace Monetail.Api.Tests;

public sealed partial class ReceiptWriteApiTests
{
    [Theory]
    [InlineData("PUT")]
    [InlineData("DELETE")]
    public async Task StaleRevisionDoesNotReadReceiptChildrenOrResponseMasters(string method)
    {
        await using var f = await RecordApiFixture.Create();
        var id = await f.CreateReceipt(f.Input());
        var row = await f.Get(id);
        var input = method == "PUT" ? f.Update(row) : new JsonObject { ["requestId"] = Guid.NewGuid().ToString("D") };
        input["revision"] = Guid.NewGuid().ToString("D");
        var reads = new ConflictReceiptReads();
        using var host = f.App.NewFactory().WithWebHostBuilder(builder => builder.ConfigureServices(services =>
            services.AddDbContext<ApiDbContext>(options => options.AddInterceptors(reads))));
        using var client = f.App.Client(host);
        await f.App.LoginAsync(client);
        await LoginTestApp.CsrfAsync(client);
        var before = f.Snapshot();
        reads.Armed = true;
        using var response = await client.SendAsync(BusinessRequest.Create(method, $"/ledgers/{f.Ledger}/receipts/{id}", input));
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        RecordRevisionAssertions.Check((await response.Content.ReadFromJsonAsync<JsonObject>())!);
        Assert.True(reads.RootRead);
        Assert.Empty(reads.Unnecessary);
        Assert.Equal(before, f.Snapshot());
    }

    private sealed class ConflictReceiptReads : DbCommandInterceptor
    {
        public bool Armed { get; set; }
        public bool RootRead { get; private set; }
        public List<string> Unnecessary { get; } = [];
        public override ValueTask<DbDataReader> ReaderExecutedAsync(DbCommand command, CommandExecutedEventData eventData,
            DbDataReader result, CancellationToken cancellationToken = default)
        {
            if (Armed)
            {
                if (command.CommandText.Contains("FROM \"ledger_receipts\"", StringComparison.Ordinal))
                    RootRead = true;
                foreach (var table in new[] { "ledger_receipt_groups", "ledger_receipt_details", "ledger_receipt_detail_people", "ledger_categories", "ledger_people" })
                    if (command.CommandText.Contains($"FROM \"{table}\"", StringComparison.Ordinal))
                        Unnecessary.Add(table);
            }
            return ValueTask.FromResult(result);
        }
    }

    [Theory]
    [InlineData("tax", "POST")] [InlineData("category", "POST")] [InlineData("payment", "POST")] [InlineData("owner", "POST")] [InlineData("person", "POST")] [InlineData("expense", "POST")]
    [InlineData("tax", "same")] [InlineData("category", "same")] [InlineData("payment", "same")] [InlineData("owner", "same")] [InlineData("person", "same")] [InlineData("expense", "same")]
    [InlineData("tax", "date")] [InlineData("category", "date")] [InlineData("payment", "date")] [InlineData("owner", "date")] [InlineData("person", "date")] [InlineData("expense", "date")]
    [InlineData("tax", "value")] [InlineData("category", "value")] [InlineData("payment", "value")] [InlineData("owner", "value")] [InlineData("person", "value")] [InlineData("expense", "value")]
    public async Task MasterChangedRequiresSavedUnchangedDayAndRelevantValue(string kind, string mode)
    {
        await using var f = await RecordApiFixture.Create(); var id = await f.CreateReceipt(f.Input());
        var input = mode == "POST" ? f.Input() : f.Update(await f.Get(id));
        if (mode == "same") input["transactionAt"] = "2026-11-10T23:59:59";
        if (mode == "date") input["transactionAt"] = "2026-11-11T12:34:56";
        var payment = f.Payment; var person = kind == "person" ? f.Other : f.Owner; var category = f.Category;
        if (mode == "value")
        {
            switch (kind)
            {
                case "tax": Line(input)["taxRate"] = "8"; break;
                case "category": category = f.OtherCategory; Group(input)["categoryId"] = D(category); break;
                case "expense": Line(input)["expenseType"] = "Fixed"; break;
                case "person":
                    person = Guid.NewGuid().ToString("N");
                    f.App.Database.Execute($"INSERT INTO ledger_people(ledger_id,id,name,display_order,revision,payment_order_revision) VALUES('{DbUuid(f.Ledger)}','{DbUuid(person)}','子',2,'{DbUuid(Guid.NewGuid())}','{DbUuid(Guid.NewGuid())}')");
                    Line(input)["personIds"] = new JsonArray(D(person)); break;
                default: payment = f.OtherPayment; person = f.Other; input["paymentMethodId"] = D(payment); break;
            }
        }
        f.App.Database.Execute(kind switch
        {
            "tax" => "DELETE FROM tax_rate_history",
            "category" => $"UPDATE ledger_categories SET valid_to='2026-10-31' WHERE id='{DbUuid(category)}'",
            "payment" => $"UPDATE ledger_payment_methods SET valid_to='2026-10-31' WHERE id='{DbUuid(payment)}'",
            "expense" => $"UPDATE ledger_categories SET income_expense='Income' WHERE id='{DbUuid(category)}'",
            _ => $"UPDATE ledger_people SET valid_to='2026-10-31' WHERE id='{DbUuid(person)}'"
        });
        var before = f.Snapshot(); var error = (await f.Call(mode == "POST" ? "POST" : "PUT", input, 400, mode == "POST" ? "" : "/" + id))!;
        if (mode == "same")
        {
            var field = kind switch
            {
                "tax" => "groups[0].details[0].taxRate", "category" => "groups[0].categoryId",
                "expense" => "groups[0].details[0].expenseType",
                "person" => $"groups[0].details[0].personIds[{Line(input)["personIds"]!.AsArray().Select(x => x!.GetValue<string>()).ToList().IndexOf(D(person))}]",
                _ => "paymentMethodId"
            };
            MasterChangeAssertions.Field(error, field);
        }
        else
            Assert.NotNull(InvalidInputAssertions.ReadField(error));
        Assert.Equal(before, f.Snapshot());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SecondDetailTaxErrorPrecedesExpiredPersonAndUsesItsSavedValue(bool changeTax)
    {
        await using var f = await RecordApiFixture.Create();
        var input = f.Input();
        var first = Line(input);
        var second = (JsonObject)first.DeepClone();
        second["displayOrder"] = 1;
        first["taxRate"] = null;
        first["personIds"] = new JsonArray(D(f.Owner));
        ((JsonArray)Group(input)["details"]!).Add(second);
        var id = await f.CreateReceipt(input);

        var update = f.Update(await f.Get(id));
        if (changeTax)
            ((JsonArray)Group(update)["details"]!)[1]!["taxRate"] = "8";
        f.App.Database.Execute("DELETE FROM tax_rate_history");
        f.App.Database.Execute($"UPDATE ledger_people SET valid_to='2026-10-31' WHERE id='{DbUuid(f.Other)}'");

        var before = f.Snapshot();
        var error = (await f.Call("PUT", update, 400, "/" + id))!;
        if (changeTax)
            Assert.Equal("groups[0].details[1].taxRate", InvalidInputAssertions.ReadField(error));
        else
        {
            MasterChangeAssertions.Field(error, "groups[0].details[1].taxRate");
        }
        Assert.Equal("取引日に適用される税率を選択してください。", error["detail"]!.GetValue<string>());
        Assert.Equal(before, f.Snapshot());
    }

    [Fact]
    public async Task MalformedChangedTaxStringIsNormalInputErrorAndNotAnUnhandledMasterError()
    {
        await using var f = await RecordApiFixture.Create(); var id = await f.CreateReceipt(f.Input()); var input = f.Update(await f.Get(id));
        Line(input)["taxRate"] = "not-a-number"; var before = f.Snapshot();
        var error = (await f.Call("PUT", input, 400, "/" + id))!; Assert.Equal("groups[0].details[0].taxRate", InvalidInputAssertions.ReadField(error));
        Assert.False(error.ContainsKey("reason")); Assert.Equal(before, f.Snapshot());
    }

    [Theory]
    [InlineData("POST", "role")] [InlineData("PUT", "role")] [InlineData("DELETE", "role")]
    [InlineData("POST", "owner")] [InlineData("PUT", "owner")] [InlineData("DELETE", "owner")]
    [InlineData("POST", "session")] [InlineData("PUT", "session")] [InlineData("DELETE", "session")]
    [InlineData("POST", "member")] [InlineData("PUT", "member")] [InlineData("DELETE", "member")]
    public async Task AuthorizationChangesDuringSaveRollBackEntireTreeAndOperationRecord(string method, string change)
    {
        await using var f = await RecordApiFixture.Create(); string id = ""; var input = f.Input();
        if (method != "POST")
        {
            id = await f.CreateReceipt(input); var row = await f.Get(id);
            input = method == "PUT" ? f.Update(row) : new JsonObject { ["requestId"] = Guid.NewGuid().ToString("D"), ["revision"] = row["revision"]!.GetValue<string>() };
            if (method == "PUT") input["memo"] = "未保存";
        }
        f.Role("Editor", f.Owner);
        var mutation = change switch
        {
            "role" => "UPDATE ledger_members SET role='Viewer'", "owner" => $"UPDATE ledger_members SET person_id='{DbUuid(f.Other)}'",
            "member" => "DELETE FROM ledger_members", _ => "UPDATE auth_sessions SET revoked_at_utc=created_at_utc"
        };
        var action = method == "POST" ? "INSERT" : method == "PUT" ? "UPDATE" : "DELETE";
        f.App.Database.Execute($"CREATE TRIGGER mutate_actor AFTER {action} ON ledger_receipts BEGIN {mutation}; END");
        var before = f.Snapshot(); var status = change == "session" ? 401 : change == "member" ? 404 : 403;
        var result = await f.Call(method, input, status, method == "POST" ? "" : "/" + id);
        if (result is not null) { Assert.False(result.ContainsKey("reason")); Assert.Null(result["latest"]); }
        Assert.Equal(before, f.Snapshot());
    }

    [Theory]
    [InlineData("ledger_receipts")] [InlineData("ledger_receipt_groups")] [InlineData("ledger_receipt_details")]
    [InlineData("ledger_receipt_detail_people")] [InlineData("operation_requests")]
    public async Task CreateFailureAtEveryLayerLeavesNoPartialData(string table)
    {
        await using var f = await RecordApiFixture.Create();
        f.App.Database.Execute($"CREATE TRIGGER fail_write BEFORE INSERT ON {table} BEGIN SELECT RAISE(ABORT,'synthetic_failure'); END");
        var before = f.Snapshot(); var error = (await f.Call("POST", f.Input(), 500))!;
        StoreProblemAssertions.AssertInternalError(error);
        Assert.Equal(before, f.Snapshot());
    }

    [Theory]
    [InlineData("PUT", "detail")] [InlineData("PUT", "record")] [InlineData("DELETE", "detail")] [InlineData("DELETE", "record")]
    [InlineData("PUT", "ignore")] [InlineData("DELETE", "ignore")]
    public async Task UpdateDeleteFailuresAndCasIgnoreRestoreFullPreviousTree(string method, string kind)
    {
        await using var f = await RecordApiFixture.Create(); var id = await f.CreateReceipt(f.Input()); var row = await f.Get(id);
        var input = method == "PUT" ? f.Update(row) : new JsonObject { ["requestId"] = Guid.NewGuid().ToString("D"), ["revision"] = row["revision"]!.GetValue<string>() };
        if (method == "PUT") Line(input)["unitPrice"] = 200;
        var action = kind == "record" ? "INSERT" : method == "PUT" ? "UPDATE" : "DELETE";
        var table = kind == "record" ? "operation_requests" : kind == "ignore" ? "ledger_receipts" : "ledger_receipt_details";
        f.App.Database.Execute($"CREATE TRIGGER fail_write BEFORE {action} ON {table} BEGIN SELECT RAISE({(kind == "ignore" ? "IGNORE" : "ABORT,'synthetic_failure'")}); END");
        var before = f.Snapshot(); var error = (await f.Call(method, input, kind == "ignore" ? 409 : 500, "/" + id))!;
        if (kind == "ignore") { RecordRevisionAssertions.Check(error); Assert.True(JsonNode.DeepEquals(row, await f.Get(id))); }
        Assert.Equal(before, f.Snapshot());
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task MasterChangeAfterBusinessWritesIsRevalidatedBeforeCommit(bool update)
    {
        await using var f = await RecordApiFixture.Create();
        var id = update ? await f.CreateReceipt(f.Input()) : null;
        var input = id is null ? f.Input() : f.Update(await f.Get(id));
        input["memo"] = "未確定";
        var operation = update ? "receipt.update" : "receipt.create";
        f.App.Database.Execute($"CREATE TRIGGER change_rates AFTER INSERT ON operation_requests WHEN NEW.operation_type='{operation}' BEGIN DELETE FROM tax_rate_history; END");
        var before = f.Snapshot(); var error = (await f.Call(update ? "PUT" : "POST", input, 400, id is null ? "" : "/" + id))!;
        const string field = "groups[0].details[0].taxRate";
        if (update) MasterChangeAssertions.Field(error, field);
        else Assert.Equal(field, InvalidInputAssertions.ReadField(error));
        Assert.Equal(before, f.Snapshot());
    }

    [Fact]
    public async Task MasterMutationApisProtectReferencedPeoplePaymentsAndCategoryIncome()
    {
        await using var f = await RecordApiFixture.Create(); await f.CreateReceipt(f.Input());
        async Task Check(string route, JsonObject request, HttpStatusCode status, string? code = null, string? field = null)
        {
            var before = f.Snapshot();
            using var response = await f.Client.PatchAsJsonAsync(route, request);
            Assert.Equal(status, response.StatusCode);
            if (code is not null)
            {
                await MasterConflictAssertions.AssertResponseAsync(response, code, field);
            }
            Assert.Equal(before, f.Snapshot());
        }
        var personRevision = (string)f.App.Database.Scalar($"SELECT revision FROM ledger_people WHERE id='{DbUuid(f.Other)}'")!;
        await Check($"/ledgers/{f.Ledger}/people/{f.Other}", new JsonObject { ["revision"] = personRevision, ["validTo"] = "2026-10-31" },
            HttpStatusCode.Conflict, "period_conflict", "validTo");
        personRevision = (string)f.App.Database.Scalar($"SELECT revision FROM ledger_people WHERE id='{DbUuid(f.Owner)}'")!;
        await Check($"/ledgers/{f.Ledger}/people/{f.Owner}", new JsonObject { ["revision"] = personRevision, ["validFrom"] = "2026-11-11" },
            HttpStatusCode.Conflict, "period_conflict", "validFrom");
        var payRevision = (string)f.App.Database.Scalar($"SELECT revision FROM ledger_payment_methods WHERE id='{DbUuid(f.Payment)}'")!;
        await Check($"/ledgers/{f.Ledger}/payment-methods/{f.Payment}", new JsonObject { ["revision"] = payRevision, ["validTo"] = "2026-10-31" }, HttpStatusCode.Conflict, "period_conflict", "validTo");
        var catRevision = (string)f.App.Database.Scalar($"SELECT revision FROM ledger_categories WHERE id='{DbUuid(f.Category)}'")!;
        await Check($"/ledgers/{f.Ledger}/categories/{f.Category}", new JsonObject { ["revision"] = catRevision, ["incomeExpense"] = "Income" },
            HttpStatusCode.Conflict, "category_income_expense_conflict", "incomeExpense");
        await Check($"/ledgers/{f.Ledger}/categories/{f.Category}", new JsonObject { ["revision"] = catRevision, ["incomeExpense"] = "Income", ["validTo"] = "2026-11-09" },
            HttpStatusCode.Conflict, "category_income_expense_conflict", "incomeExpense");
        await Check($"/ledgers/{f.Ledger}/categories/{f.Category}", new JsonObject { ["revision"] = catRevision, ["incomeExpense"] = "Expense" }, HttpStatusCode.OK);
        await Check($"/ledgers/{f.Ledger}/categories/{f.Category}", new JsonObject { ["revision"] = catRevision, ["validTo"] = "2026-11-09" }, HttpStatusCode.Conflict, "period_conflict", "validTo");
        await Check($"/ledgers/{f.Ledger}/categories/{f.Category}", new JsonObject { ["revision"] = catRevision, ["validFrom"] = "2026-11-11" }, HttpStatusCode.Conflict, "period_conflict", "validFrom");
        using var rename = await f.Client.PatchAsJsonAsync($"/ledgers/{f.Ledger}/categories/{f.Category}",
            new { revision = catRevision, name = "使用済みの新名称", taxCategoryCode = "ReducedFood" });
        Assert.Equal(HttpStatusCode.OK, rename.StatusCode);
        var renamed = (await rename.Content.ReadFromJsonAsync<JsonObject>())!["categories"]!.AsArray()
            .Single(row => row!["categoryId"]!.GetValue<string>() == f.Category)!;
        Assert.Equal("使用済みの新名称", renamed["name"]!.GetValue<string>());
        Assert.Equal("ReducedFood", renamed["taxCategoryCode"]!.GetValue<string>());
        Assert.Equal("Expense", renamed["incomeExpense"]!.GetValue<string>());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CategoryIncomeChangeAndReceiptWriteCannotCommitAnIncompatibleGroup(bool updating)
    {
        await using var f = await RecordApiFixture.Create();
        var input = f.Input();
        var receiptRoute = f.Root;
        if (updating)
        {
            Group(input)["categoryId"] = D(f.OtherCategory);
            var id = await f.CreateReceipt(input);
            receiptRoute += "/" + id;
            input = f.Update(await f.Get(id));
            input["groups"]!.AsArray().Add(Group(f.Input()).DeepClone());
        }
        var key = DbUuid(f.Category);
        var revision = (string)f.App.Database.Scalar($"SELECT revision FROM ledger_categories WHERE id='{key}'")!;
        var receiptWrite = updating
            ? f.Client.PutBusinessAsync(receiptRoute, input)
            : f.Client.PostBusinessAsync(receiptRoute, input);
        var categoryWrite = f.Client.PatchAsJsonAsync($"/ledgers/{f.Ledger}/categories/{f.Category}", new { revision, incomeExpense = "Income" });
        await Task.WhenAll(receiptWrite, categoryWrite);
        using var receipt = await receiptWrite;
        using var category = await categoryWrite;
        var groupCount = f.App.Database.Scalar($"SELECT COUNT(*) FROM ledger_receipt_groups WHERE category_id='{key}'");
        var incomeExpense = f.App.Database.Scalar($"SELECT income_expense FROM ledger_categories WHERE id='{key}'");
        if (category.StatusCode == HttpStatusCode.OK)
        {
            Assert.Equal(HttpStatusCode.BadRequest, receipt.StatusCode);
            Assert.Equal("Income", incomeExpense);
            Assert.Equal(0L, groupCount);
        }
        else
        {
            await MasterConflictAssertions.AssertResponseAsync(category, "category_income_expense_conflict", "incomeExpense");
            Assert.Equal(updating ? HttpStatusCode.NoContent : HttpStatusCode.Created, receipt.StatusCode);
            Assert.Equal("Expense", incomeExpense);
            Assert.Equal(1L, groupCount);
        }
    }

    [Theory]
    [InlineData("people", "ledger_people")]
    [InlineData("categories", "ledger_categories")]
    [InlineData("payment-methods", "ledger_payment_methods")]
    public async Task ReferencedMasterDeletionAndPeriodChangeStillPreferStaleRevision(string collection, string table)
    {
        await using var f = await RecordApiFixture.Create();
        await f.CreateReceipt(f.Input());
        var target = collection switch
        {
            "people" => f.Other,
            "categories" => f.Category,
            _ => f.Payment
        };
        var route = $"/ledgers/{f.Ledger}/{collection}/{target}";
        var revision = (string)f.App.Database.Scalar($"SELECT revision FROM {table} WHERE id='{DbUuid(target)}'")!;
        var stale = Guid.NewGuid().ToString("D");
        var before = f.Snapshot();

        var changes = new JsonObject { ["revision"] = stale, ["validTo"] = "2026-11-09" };
        if (collection == "categories") changes["incomeExpense"] = "Income";
        using var stalePatch = await f.Client.PatchAsJsonAsync(route, changes);
        Assert.Equal(HttpStatusCode.Conflict, stalePatch.StatusCode);
        var patchError = (await stalePatch.Content.ReadFromJsonAsync<JsonObject>())!;
        Assert.Equal("application/problem+json", stalePatch.Content.Headers.ContentType?.MediaType);
        RecordRevisionAssertions.Check(patchError);
        Assert.Equal(before, f.Snapshot());

        using var staleRequest = BusinessRequest.Create("DELETE", route, new { revision = stale });
        using var staleDelete = await f.Client.SendAsync(staleRequest);
        Assert.Equal(HttpStatusCode.Conflict, staleDelete.StatusCode);
        var deleteError = (await staleDelete.Content.ReadFromJsonAsync<JsonObject>())!;
        Assert.Equal("application/problem+json", staleDelete.Content.Headers.ContentType?.MediaType);
        RecordRevisionAssertions.Check(deleteError);
        Assert.Equal(before, f.Snapshot());

        using var request = BusinessRequest.Create("DELETE", route, new { revision });
        using var response = await f.Client.SendAsync(request);
        await MasterConflictAssertions.AssertResponseAsync(response, "referenced");
        Assert.Equal(before, f.Snapshot());
    }

    [Fact]
    public async Task CategoryPeriodUsesInclusiveBoundsAndChecksTheWholePeriodWithoutDateChanges()
    {
        await using var f = await RecordApiFixture.Create();
        await f.CreateReceipt(f.Input());
        var category = DbUuid(f.Category);
        var route = $"/ledgers/{f.Ledger}/categories/{f.Category}";
        string CurrentRevision() => (string)f.App.Database.Scalar($"SELECT revision FROM ledger_categories WHERE id='{category}'")!;

        using var boundary = await f.Client.PatchAsJsonAsync(route,
            new { revision = CurrentRevision(), validFrom = "2026-11-10", validTo = "2026-11-10" });
        Assert.Equal(HttpStatusCode.OK, boundary.StatusCode);
        var revision = CurrentRevision();
        var before = f.Snapshot();
        using var unchanged = await f.Client.PatchAsJsonAsync(route, new { revision });
        Assert.Equal(HttpStatusCode.OK, unchanged.StatusCode);
        Assert.Equal(before, f.Snapshot());

        f.App.Database.Execute($"UPDATE ledger_categories SET valid_to='2026-11-09', valid_from=NULL WHERE id='{category}'");
        before = f.Snapshot();
        using var conflict = await f.Client.PatchAsJsonAsync(route, new { revision, name = "名称変更" });
        await MasterConflictAssertions.AssertResponseAsync(conflict, "period_conflict", "validTo");
        Assert.Equal(before, f.Snapshot());

        using var cleared = await f.Client.PatchAsJsonAsync(route, new { revision, validTo = (string?)null });
        Assert.Equal(HttpStatusCode.OK, cleared.StatusCode);
    }

    [Fact]
    public async Task ForeignLedgerInputReferencesAreInvalidWithoutExposingReceiptScope()
    {
        await using var f = await RecordApiFixture.Create(); var id = await f.CreateReceipt(f.Input());
        async Task<JsonObject> Post(string path, object body)
        {
            using var response = await f.Client.PostBusinessAsync(path, body); Assert.Equal(HttpStatusCode.Created, response.StatusCode);
            return (await response.Content.ReadFromJsonAsync<JsonObject>())!;
        }
        var ledger = await f.Client.CreateLedgerIdAsync("別家計簿");
        var person = (await Post($"/ledgers/{ledger}/people", new { requestId = Guid.NewGuid(), name = "別人物" }))["people"]![0]!["personId"]!.GetValue<string>();
        var payment = (await Post($"/ledgers/{ledger}/payment-methods", new { requestId = Guid.NewGuid(), ownerPersonId = person, name = "別口座" }))["paymentMethods"]!.AsArray().Single()!["paymentMethodId"]!.GetValue<string>();
        var category = (await Post($"/ledgers/{ledger}/categories", new { requestId = Guid.NewGuid(), name = "別科目", incomeExpense = "Expense", taxCategoryCode = "Standard" }))["categories"]!.AsArray().Single()!["categoryId"]!.GetValue<string>();
        foreach (var kind in new[] { "payment", "category", "person" })
        {
            var input = f.Input();
            if (kind == "payment") input["paymentMethodId"] = D(payment);
            else if (kind == "category") Group(input)["categoryId"] = D(category);
            else Line(input)["personIds"] = new JsonArray(D(person));
            var before = f.Snapshot(); var error = await f.Call("POST", input, 400);
            Assert.Equal(kind switch { "payment" => "paymentMethodId", "category" => "groups[0].categoryId", _ => "groups[0].details[0].personIds[0]" }, InvalidInputAssertions.ReadField(error));
            Assert.Equal(before, f.Snapshot());
        }
        using var get = await f.Client.GetAsync($"/ledgers/{D(ledger)}/receipts/{id}");
        await NotFoundAssertions.AssertResponseAsync(get);
    }

    [Fact]
    public async Task DifferentActorCannotReuseSuccessfulRequestId()
    {
        await using var f = await RecordApiFixture.Create(); var input = f.Input(); await f.CreateReceipt(input);
        var account = await f.App.AddAccountAsync();
        f.App.Database.Execute($"INSERT INTO ledger_members(ledger_id,auth_user_id, display_order,role,joined_at_utc,revision,person_id) VALUES('{DbUuid(f.Ledger)}','{account.UserId}', 0,'Admin','2026-11-10','{DbUuid(Guid.NewGuid())}',NULL)");
        using var other = f.App.Client(); var options = await f.App.BeginAsync(other);
        using var login = await f.App.VerifyAsync(other, f.App.AssertionFor(options, account.UserId, account.CredentialId)); Assert.Equal(HttpStatusCode.NoContent, login.StatusCode);
        await LoginTestApp.CsrfAsync(other); var before = f.Snapshot(); using var response = await other.PostBusinessAsync(f.Root, input);
        Assert.Equal((HttpStatusCode)422, response.StatusCode); Assert.Equal(BusinessRequest.ConflictType, (await response.Content.ReadFromJsonAsync<JsonObject>())!["type"]!.GetValue<string>());
        Assert.Equal(before, f.Snapshot());
    }

    [Fact]
    public async Task DetailOrderingExemptZeroAndEmptyPersonArraysFollowTheContract()
    {
        await using var f = await RecordApiFixture.Create();
        f.App.Database.Execute($"INSERT INTO tax_rate_history(id,tax_category_code,valid_from,rate,revision) VALUES('{DbUuid(Guid.NewGuid())}','ReducedFood','2026-01-01','0','{DbUuid(Guid.NewGuid())}')");
        var input = f.Input(); var line = Line(input); line["taxRate"] = null; line["personIds"] = new JsonArray(); line["displayOrder"] = 2;
        var zero = line.DeepClone().AsObject(); zero["taxRate"] = "0"; zero["displayOrder"] = 0; Group(input)["details"]!.AsArray().Add(zero);
        var second = Group(input).DeepClone().AsObject(); second["categoryId"] = D(f.OtherCategory); input["groups"]!.AsArray().Insert(0, second);
        var row = await f.Get(await f.CreateReceipt(input)); Assert.Equal(D(f.Category), Group(row)["categoryId"]!.GetValue<string>());
        Assert.Equal("0", Line(row)["taxRate"]!.GetValue<string>()); Assert.Null(Line(row, index: 1)["taxRate"]); Assert.Empty(Line(row)["personIds"]!.AsArray());
    }

    [Fact]
    public async Task CommonJsonValidationRejectsNestedUnknownDuplicateAndUnpairedSurrogates()
    {
        await using var f = await RecordApiFixture.Create();
        var input = f.Input();
        f.Client.DefaultRequestHeaders.Add("Idempotency-Key", $"\"{input["requestId"]!.GetValue<string>()}\"");
        input.Remove("requestId");
        Line(input)["name"] = "LINE_MARKER";
        input["shopName"] = "SHOP_MARKER";
        var text = input.ToJsonString();
        var before = f.Snapshot();
        var invalid = new[]
        {
            text.Replace("\"unitPrice\":", "\"unitPrice\":100,\"unitPrice\":"),
            text.Replace("\"unitPrice\":", "\"unknown\":true,\"unitPrice\":"),
            text.Replace("\"unitPrice\":", "\"\\uD800\":true,\"unitPrice\":"),
            text.Replace("LINE_MARKER", "\\uDC00"),
            text.Replace("SHOP_MARKER", "\\uD800")
        };
        foreach (var json in invalid)
        {
            using var content = new StringContent(json, Encoding.UTF8, "application/json");
            using var response = await f.Client.PostAsync(f.Root, content);
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            var error = await response.Content.ReadFromJsonAsync<JsonObject>();
            Assert.Null(InvalidInputAssertions.ReadField(error));
            Assert.Equal(before, f.Snapshot());
        }
    }

    [Fact]
    public async Task DuplicateJsonKeysAndInvalidUrlUuidsAreRejected()
    {
        await using var f = await RecordApiFixture.Create(); var text = f.Input().ToJsonString().Replace("\"shopName\":", "\"shopName\":\"duplicate\",\"shopName\":");
        var before = f.Snapshot(); using var content = new StringContent(text, Encoding.UTF8, "application/json");
        using var response = await f.Client.PostAsync(f.Root, content); Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        using var missing = await f.Client.GetAsync(f.Root + "/not-a-uuid");
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        Assert.Empty(await missing.Content.ReadAsStringAsync());
        Assert.Equal(before, f.Snapshot());
    }
}
