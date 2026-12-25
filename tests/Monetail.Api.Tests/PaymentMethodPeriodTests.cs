using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Xunit;
using static Monetail.Api.Tests.RecordApiTestData;
using static Monetail.Api.Tests.AuthDatabaseFixture;

namespace Monetail.Api.Tests;

public sealed partial class MasterPeriodApiTests
{
    [Theory]
    [InlineData("from", "validFrom", false)] [InlineData("to", "validFrom", false)]
    [InlineData("from", "validTo", false)] [InlineData("to", "validTo", false)]
    [InlineData("from", "validFrom", true)] [InlineData("to", "validFrom", true)]
    [InlineData("from", "validTo", true)] [InlineData("to", "validTo", true)]
    public async Task PaymentMethodPeriodChangeChecksExistingTransfersOnBothSides(string side, string field, bool boundary)
    {
        await using var f = await RecordApiFixture.Create();
        await CreateTransfer(f, TransferInput(f));
        var payment = side == "from" ? f.Payment : f.OtherPayment;
        var revision = (string)f.App.Database.Scalar($"SELECT revision FROM ledger_payment_methods WHERE id='{DbUuid(payment)}'")!;
        var date = boundary ? "2026-11-10" : field == "validFrom" ? "2026-11-11" : "2026-11-09";
        var input = new JsonObject { ["revision"] = revision, [field] = date };
        var before = f.Snapshot();
        using var response = await f.Client.PatchAsJsonAsync($"/ledgers/{D(f.Ledger)}/payment-methods/{D(payment)}", input);
        if (boundary)
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var body = (await response.Content.ReadFromJsonAsync<JsonObject>())!;
            var updated = body["paymentMethods"]!.AsArray().Single(row => row!["paymentMethodId"]!.GetValue<string>() == payment)!.AsObject();
            Assert.Equal(date, updated[field]!.GetValue<string>());
        }
        else
        {
            await MasterConflictAssertions.AssertResponseAsync(response, "period_conflict", field);
            Assert.Equal(before, f.Snapshot());
        }
    }

    [Theory]
    [InlineData("from")]
    [InlineData("to")]
    public async Task PaymentMethodReferencedByTransferCannotBeDeleted(string side)
    {
        await using var f = await RecordApiFixture.Create();
        await CreateTransfer(f, TransferInput(f));
        var payment = side == "from" ? f.Payment : f.OtherPayment;
        var revision = (string)f.App.Database.Scalar($"SELECT revision FROM ledger_payment_methods WHERE id='{DbUuid(payment)}'")!;
        var before = f.Snapshot();
        using var request = BusinessRequest.Create("DELETE", $"/ledgers/{D(f.Ledger)}/payment-methods/{D(payment)}", new { revision });
        using var response = await f.Client.SendAsync(request);
        await MasterConflictAssertions.AssertResponseAsync(response, "referenced");
        Assert.Equal(before, f.Snapshot());
    }

    [Fact]
    public async Task PaymentMethodPeriodChangeDoesNotConsiderUnrelatedTransfers()
    {
        await using var f = await RecordApiFixture.Create();
        await CreateTransfer(f, TransferInput(f));
        var payment = await OwnTransferPayment(f);
        var revision = (string)f.App.Database.Scalar($"SELECT revision FROM ledger_payment_methods WHERE id='{DbUuid(payment)}'")!;
        using var response = await f.Client.PatchAsJsonAsync($"/ledgers/{D(f.Ledger)}/payment-methods/{payment}",
            new { revision, validFrom = "2026-11-11" });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = (await response.Content.ReadFromJsonAsync<JsonObject>())!;
        var updated = body["paymentMethods"]!.AsArray().Single(row => row!["paymentMethodId"]!.GetValue<string>() == Guid.Parse(payment).ToString("D"))!.AsObject();
        Assert.Equal("2026-11-11", updated["validFrom"]!.GetValue<string>());
    }
}
