using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json.Nodes;
using Xunit;
using static Monetail.Api.Tests.AuthDatabaseFixture;
using static Monetail.Api.Tests.RecordApiTestData;

namespace Monetail.Api.Tests;

public sealed class ReceiptPreviewTests
{
    private static JsonObject Group(JsonObject receipt) => receipt["groups"]![0]!.AsObject();
    private static JsonObject Line(JsonObject receipt) => Group(receipt)["details"]![0]!.AsObject();

    [Theory]
    [InlineData("Floor", 5, 11)]
    [InlineData("HalfUp", -5, -11)]
    [InlineData("Floor", 0, 0)]
    public async Task PreviewWithoutRequestKeyReturnsOnlyTheSavedAccountingTotal(string rounding, int net, int expected)
    {
        await using var f = await RecordApiFixture.Create();
        var input = f.Input();
        input.Remove("requestId");
        input["taxRoundingMode"] = rounding;
        Line(input)["unitPrice"] = net + 1;
        Line(input)["discountAmount"] = 1;
        var second = Group(input).DeepClone().AsObject();
        second["categoryId"] = D(f.OtherCategory);
        input["groups"]!.AsArray().Add(second);
        var before = f.Snapshot();

        using var calculated = await f.Client.PostAsJsonAsync(f.Root + "/preview", input);
        Assert.Equal(HttpStatusCode.OK, calculated.StatusCode);
        Assert.True(calculated.Headers.CacheControl?.NoStore);
        Assert.Null(calculated.Headers.Location);
        var result = (await calculated.Content.ReadFromJsonAsync<JsonObject>())!;
        Keys(result, "totalAmount");
        Assert.Equal(expected, result["totalAmount"]!.GetValue<int>());
        Assert.Equal(before, f.Snapshot());

        input["requestId"] = D(Guid.NewGuid());
        var id = await f.CreateReceipt(input);
        Assert.Equal(id, await f.CreateReceipt(input));
        Assert.Equal((long)expected, f.App.Database.Scalar("SELECT total_amount FROM ledger_receipts"));
        Assert.Equal(1L, f.App.Database.Scalar("SELECT COUNT(*) FROM operation_requests WHERE operation_type='receipt.create'"));
    }

    [Fact]
    public async Task PreviewUsesSavedValidationForTaxAndOverflowWithoutChangingData()
    {
        await using var f = await RecordApiFixture.Create();
        var input = f.Input();
        input.Remove("requestId");
        Line(input)["taxRate"] = null;
        var before = f.Snapshot();

        Assert.Equal(100, (await f.Call("POST", input, 200, "/preview"))!["totalAmount"]!.GetValue<int>());
        Line(input)["taxRate"] = "0";
        var absentRate = await f.Call("POST", input, 400, "/preview");
        Assert.Equal("groups[0].details[0].taxRate", InvalidInputAssertions.ReadField(absentRate));
        Line(input)["taxRate"] = "10";
        Line(input)["unitPrice"] = int.MaxValue;
        var overflow = await f.Call("POST", input, 400, "/preview");
        Assert.Equal("groups[0].details[0]", InvalidInputAssertions.ReadField(overflow));
        Assert.Equal(before, f.Snapshot());
    }

    [Theory]
    [InlineData("Admin", false, 200)]
    [InlineData("Editor", true, 200)]
    [InlineData("Editor", false, 403)]
    [InlineData("Viewer", true, 403)]
    public async Task PreviewRequiresPermissionToCreateForPaymentOwner(string role, bool mapped, int expected)
    {
        await using var f = await RecordApiFixture.Create();
        f.Role(role, mapped ? f.Owner : null);
        var input = f.Input();
        input.Remove("requestId");
        var before = f.Snapshot();
        await f.Call("POST", input, expected, "/preview");
        input["paymentMethodId"] = D(f.OtherPayment);
        await f.Call("POST", input, role == "Admin" ? 200 : 403, "/preview");
        Assert.Equal(before, f.Snapshot());
    }

    [Fact]
    public async Task PreviewChecksPermissionAndMastersFromOneReadSnapshot()
    {
        await using var f = await RecordApiFixture.Create();
        var input = f.Input();
        input.Remove("requestId");
        var probe = new CommitBeforeRecordRead("FROM \"ledger_payment_methods\"", f.App.Database,
            $"UPDATE ledger_payment_methods SET valid_to='2026-11-09' WHERE id='{DbUuid(f.Payment)}'");
        using var host = HistoryHost(f, probe);
        using var client = f.App.Client(host);
        await f.App.LoginAsync(client);
        await LoginTestApp.CsrfAsync(client);

        using var admitted = await client.PostAsJsonAsync(f.Root + "/preview", input);
        Assert.True(probe.Committed);
        Assert.Equal(HttpStatusCode.OK, admitted.StatusCode);
        Assert.Equal(110, (await admitted.Content.ReadFromJsonAsync<JsonObject>())!["totalAmount"]!.GetValue<int>());
        using var next = await client.PostAsJsonAsync(f.Root + "/preview", input);
        Assert.Equal(HttpStatusCode.BadRequest, next.StatusCode);
        Assert.Equal("paymentMethodId", InvalidInputAssertions.ReadField(await next.Content.ReadFromJsonAsync<JsonObject>()));
    }

    [Theory]
    [InlineData("anonymous", 401)]
    [InlineData("csrf", 400)]
    [InlineData("origin", 403)]
    [InlineData("nonmember", 404)]
    [InlineData("duplicate", 400)]
    [InlineData("tooLarge", 413)]
    public async Task PreviewRetainsCommonPostBoundaries(string kind, int expected)
    {
        await using var f = await RecordApiFixture.Create();
        using var anonymous = f.App.Client();
        var client = kind == "anonymous" ? anonymous : f.Client;
        if (kind == "csrf")
            client.DefaultRequestHeaders.Remove("X-CSRF-TOKEN");
        if (kind == "origin")
            client.DefaultRequestHeaders.Add("Sec-Fetch-Site", "cross-site");
        if (kind == "nonmember")
            f.App.Database.Execute("DELETE FROM ledger_members");
        var input = f.Input();
        input.Remove("requestId");
        var body = input.ToJsonString();
        if (kind == "duplicate")
            body = "{\"isProvisional\":false," + body[1..];
        if (kind == "tooLarge")
            body += new string(' ', 65536);
        var before = f.Snapshot();
        using var content = new StringContent(body, Encoding.UTF8, "application/json");
        using var response = await client.PostAsync(f.Root + "/preview", content);
        Assert.Equal(expected, (int)response.StatusCode);
        Assert.Equal(before, f.Snapshot());
    }

    [Fact]
    public async Task PreviewAndListsShareReadQuotaButCreateStillUsesWriteQuota()
    {
        await using var f = await RecordApiFixture.Create();
        var input = f.Input();
        input.Remove("requestId");
        await ListPage(f, "month=2026-11");
        for (var i = 0; i < 119; i++)
        {
            using var calculation = await f.Client.PostAsJsonAsync(f.Root + "/preview", input);
            Assert.Equal(HttpStatusCode.OK, calculation.StatusCode);
        }
        using var limited = await f.Client.PostAsJsonAsync(f.Root + "/preview", input);
        Assert.Equal(HttpStatusCode.TooManyRequests, limited.StatusCode);
        await f.CreateReceipt(f.Input());
    }
}
