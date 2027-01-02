using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Xunit;
using static Monetail.Api.Tests.RecordApiTestData;
using static Monetail.Api.Tests.AuthDatabaseFixture;

namespace Monetail.Api.Tests;

internal sealed class RecordApiFixture : IAsyncDisposable
{
    public LoginTestApp App = null!; public HttpClient Client = null!;
    public string Ledger = "", Owner = "", Other = "", Payment = "", OtherPayment = "", Category = "", OtherCategory = "";
    public string Root => $"/ledgers/{D(Ledger)}/receipts";
    public static async Task<RecordApiFixture> Create()
    {
        var f = new RecordApiFixture { App = await LoginTestApp.CreateAsync() }; f.Client = f.App.Client();
        await f.App.LoginAsync(f.Client); await LoginTestApp.CsrfAsync(f.Client);
        async Task<JsonObject> Send(string path, object input)
        {
            using var response = await f.Client.PostBusinessAsync(path, input); Assert.Equal(201, (int)response.StatusCode);
            return (await response.Content.ReadFromJsonAsync<JsonObject>())!;
        }
        f.Ledger = await f.Client.CreateLedgerIdAsync("家計簿");
        async Task<string> Person(string name) => (await Send($"/ledgers/{f.Ledger}/people", new { requestId = Guid.NewGuid(), name }))["people"]!.AsArray().Single(p => p!["name"]!.GetValue<string>() == name)!["personId"]!.GetValue<string>();
        f.Owner = await Person("父"); f.Other = await Person("母");
        async Task<string> Payment(string owner) => (await Send($"/ledgers/{f.Ledger}/payment-methods", new { requestId = Guid.NewGuid(), ownerPersonId = owner, name = "現金" }))["paymentMethods"]!.AsArray().Single(row => row!["ownerPersonId"]!.GetValue<string>() == owner)!["paymentMethodId"]!.GetValue<string>();
        f.Payment = await Payment(f.Owner); f.OtherPayment = await Payment(f.Other);
        async Task<string> Category(string name) => (await Send($"/ledgers/{f.Ledger}/categories", new { requestId = Guid.NewGuid(), name, incomeExpense = "Expense", taxCategoryCode = "Standard" }))["categories"]!.AsArray().Single(row => row!["name"]!.GetValue<string>() == name)!["categoryId"]!.GetValue<string>();
        f.Category = await Category("食費"); f.OtherCategory = await Category("日用品");
        f.App.Database.Execute($"INSERT INTO tax_rate_history(id,tax_category_code,valid_from,rate,revision) VALUES('{DbUuid(Guid.NewGuid())}','Standard','2026-01-01','10','{DbUuid(Guid.NewGuid())}')");
        return f;
    }
    public JsonObject Input() => JsonSerializer.SerializeToNode(new
    {
        requestId = Guid.NewGuid().ToString("D"), transactionAt = "2026-11-10T12:34:56", shopName = "店舗", isProvisional = false, shopLocation = (string?)null,
        paymentMethodId = D(Payment), taxInclusionMode = "Exclusive", taxRoundingMode = "Floor", recurrenceInterval = (int?)null, recurrenceUnit = (string?)null, memo = (string?)null,
        groups = new[] { new { categoryId = D(Category), memo = (string?)null, details = new[] { new {
            displayOrder = 0, name = "明細", unitPrice = 100, quantity = 1, discountAmount = 0, discountRate = "0", taxRate = "10",
            expenseType = "Variable", occurrenceType = "Irregular", memo = (string?)null, personIds = new[] { D(Other), D(Owner) }
        } } } }
    })!.AsObject();
    public JsonObject Update(JsonObject detail)
    {
        var result = detail.DeepClone().AsObject();
        result.Remove("receiptId");
        result.Remove("totalAmount");
        result["requestId"] = Guid.NewGuid().ToString("D");
        return result;
    }
    public async Task<string> CreateReceipt(JsonObject input)
    {
        using var response = await Client.PostBusinessAsync(Root, input);
        var body = await response.Content.ReadAsStringAsync(); Assert.True(response.StatusCode == HttpStatusCode.Created, body);
        Assert.Empty(body);
        var location = response.Headers.Location!.OriginalString;
        var id = Guid.Parse(location.Split('/').Last());
        Assert.Equal($"{Root}/{id:D}", location);
        return id.ToString("D");
    }
    public async Task<JsonObject> Get(string id) => (await Call("GET", null, 200, "/" + id))!;
    public async Task<JsonObject?> Call(string method, JsonObject? input, int expected, string suffix = "")
    {
        using var request = BusinessRequest.Create(method, Root + suffix, input);
        using var response = await Client.SendAsync(request); var body = await response.Content.ReadAsStringAsync();
        Assert.True((int)response.StatusCode == expected, $"Expected {expected}, got {(int)response.StatusCode}: {body}");
        if (expected is 201 or 204) { Assert.Empty(body); return null; }
        var result = JsonNode.Parse(body)!.AsObject();
        if (expected == 404) NotFoundAssertions.AssertResponse(response, result);
        if (expected == 403) ForbiddenAssertions.AssertResponse(response, result);
        return result;
    }
    public string Snapshot() => App.Database.Snapshot(App.Database.Tables());
    public string BusinessSnapshot() => App.Database.Snapshot(new[] { "ledger_receipts", "ledger_receipt_groups", "ledger_receipt_details", "ledger_receipt_detail_people" });
    public void Role(string role, string? person = null) => App.Database.Execute($"UPDATE ledger_members SET role='{role}',person_id={(person is null ? "NULL" : "'" + DbUuid(person) + "'")} WHERE ledger_id='{DbUuid(Ledger)}' AND auth_user_id='{App.UserId}'");
    public async ValueTask DisposeAsync() { Client.Dispose(); await App.DisposeAsync(); }
}
