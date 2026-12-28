using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Xunit;
using static Monetail.Api.Tests.AuthDatabaseFixture;
using static Monetail.Api.Tests.RecordApiTestData;

namespace Monetail.Api.Tests;

public sealed partial class BalanceBatchTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task OwnerAndPaymentPeriodsIncludeBalanceDatesAndPreferStartDateAcrossRecordKinds(bool owner)
    {
        await using var f = await RecordApiFixture.Create();
        await Send(f, Guid.NewGuid(), 204, Row(f.Payment, "0", "2026-02-01"));
        await CreateTransfer(f, TransferInput(f)); // 振替は11月。開始側は残高だけで抵触する。
        var resource = owner ? "people" : "payment-methods";
        var table = owner ? "ledger_people" : "ledger_payment_methods";
        var id = owner ? f.Owner : f.Payment;
        var revision = (string)f.App.Database.Scalar($"SELECT revision FROM {table} WHERE id='{DbUuid(id)}'")!;
        var url = $"/ledgers/{f.Ledger}/{resource}/{id}";
        var before = f.Snapshot();
        using var both = await f.Client.PatchAsJsonAsync(url, new { revision, validFrom = "2026-05-01", validTo = "2026-05-31" });
        await MasterConflictAssertions.AssertResponseAsync(both, "period_conflict", "validFrom");
        using var to = await f.Client.PatchAsJsonAsync(url, new { revision, validTo = "2026-01-31" });
        await MasterConflictAssertions.AssertResponseAsync(to, "period_conflict", "validTo");
        Assert.Equal(before, f.Snapshot());
        using var boundary = await f.Client.PatchAsJsonAsync(url, new { revision, validFrom = "2026-02-01", validTo = "2026-11-10" });
        Assert.Equal(HttpStatusCode.OK, boundary.StatusCode);
    }

    [Fact]
    public async Task ZeroValuationBlocksOnlyItsPaymentMethodAndPrecedesPeriodConflict()
    {
        await using var f = await RecordApiFixture.Create();
        string Revision(string payment) => (string)f.App.Database.Scalar($"SELECT revision FROM ledger_payment_methods WHERE id='{DbUuid(payment)}'")!;
        string Url(string payment) => $"/ledgers/{f.Ledger}/payment-methods/{payment}";
        foreach (var payment in new[] { f.Payment, f.OtherPayment })
        {
            using var enable = await f.Client.PatchAsJsonAsync(Url(payment), new { revision = Revision(payment), hasValuation = true });
            Assert.Equal(HttpStatusCode.OK, enable.StatusCode);
        }
        var valuation = Row(f.Payment, null);
        valuation["valuationAmount"] = "0";
        await Send(f, Guid.NewGuid(), 204, valuation, Row(f.OtherPayment));
        var before = f.Snapshot();
        using var stale = await f.Client.PatchAsJsonAsync(Url(f.Payment), new { revision = Guid.NewGuid(), hasValuation = false });
        await MasterConflictAssertions.AssertResponseAsync(stale, "revision_conflict");
        using var both = await f.Client.PatchAsJsonAsync(Url(f.Payment), new { revision = Revision(f.Payment), hasValuation = false, validFrom = "2026-11-11" });
        await MasterConflictAssertions.AssertResponseAsync(both, "payment_method_valuation_conflict", "hasValuation");
        Assert.Equal(before, f.Snapshot());
        using var other = await f.Client.PatchAsJsonAsync(Url(f.OtherPayment), new { revision = Revision(f.OtherPayment), hasValuation = false });
        Assert.Equal(HttpStatusCode.OK, other.StatusCode);
    }

    [Theory]
    [InlineData("valuation")]
    [InlineData("paymentPeriod")]
    [InlineData("ownerPeriod")]
    public async Task MasterChangeAndIncompatibleBalanceCannotBothCommit(string change)
    {
        await using var f = await RecordApiFixture.Create();
        var owner = change == "ownerPeriod";
        var table = owner ? "ledger_people" : "ledger_payment_methods";
        var id = owner ? f.Owner : f.Payment;
        var resource = owner ? "people" : "payment-methods";
        var route = $"/ledgers/{f.Ledger}/{resource}/{id}";
        string Revision() => (string)f.App.Database.Scalar($"SELECT revision FROM {table} WHERE id='{DbUuid(id)}'")!;
        var input = Row(f.Payment);
        var valuation = change == "valuation";
        if (valuation)
        {
            using var enable = await f.Client.PatchAsJsonAsync(route, new { revision = Revision(), hasValuation = true });
            Assert.Equal(HttpStatusCode.OK, enable.StatusCode);
            input["valuationAmount"] = "0";
        }

        var patch = new JsonObject { ["revision"] = Revision() };
        if (valuation)
            patch["hasValuation"] = false;
        else
            patch["validFrom"] = "2026-11-11";
        using var save = BusinessRequest.Create("PATCH", Path(f), new { balances = new[] { input } });
        save.Headers.TryAddWithoutValidation("Idempotency-Key", $"\"{Guid.NewGuid():D}\"");
        var saving = f.Client.SendAsync(save);
        var changing = f.Client.PatchAsJsonAsync(route, patch);
        using var saved = await saving;
        using var changed = await changing;
        if (saved.StatusCode == HttpStatusCode.NoContent)
        {
            await MasterConflictAssertions.AssertResponseAsync(changed, valuation ? "payment_method_valuation_conflict" : "period_conflict",
                valuation ? "hasValuation" : "validFrom");
            Assert.Single(await Stored(f));
        }
        else
        {
            Assert.Equal(HttpStatusCode.OK, changed.StatusCode);
            Assert.Equal(HttpStatusCode.BadRequest, saved.StatusCode);
            Assert.Equal(valuation ? "balances[0].valuationAmount" : "balances[0].paymentMethodId",
                InvalidInputAssertions.ReadField(await saved.Content.ReadFromJsonAsync<JsonObject>()));
            Assert.Empty(await Stored(f));
        }
    }

    [Fact]
    public async Task BalanceProtectsItsLedgerPaymentAndOwner()
    {
        await using var f = await RecordApiFixture.Create();
        await Send(f, Guid.NewGuid(), 204, Row(f.Payment));
        var ledgerRevision = (string)f.App.Database.Scalar($"SELECT revision FROM ledgers WHERE id='{DbUuid(f.Ledger)}'")!;
        var paymentRevision = (string)f.App.Database.Scalar($"SELECT revision FROM ledger_payment_methods WHERE id='{DbUuid(f.Payment)}'")!;
        var ownerRevision = (string)f.App.Database.Scalar($"SELECT revision FROM ledger_people WHERE id='{DbUuid(f.Owner)}'")!;
        var before = f.Snapshot();
        using var ledger = await f.Client.DeleteAsync($"/ledgers/{f.Ledger}?revision={ledgerRevision}");
        await MasterConflictAssertions.AssertResponseAsync(ledger, "referenced");
        using var payment = await f.Client.DeleteAsync($"/ledgers/{f.Ledger}/payment-methods/{f.Payment}?revision={paymentRevision}");
        await MasterConflictAssertions.AssertResponseAsync(payment, "referenced");
        using var owner = await f.Client.DeleteAsync($"/ledgers/{f.Ledger}/people/{f.Owner}?revision={ownerRevision}");
        await MasterConflictAssertions.AssertResponseAsync(owner, "referenced");
        Assert.Equal(before, f.Snapshot());
    }
}
