using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Xunit;
using static Monetail.Api.Tests.AuthDatabaseFixture;

namespace Monetail.Api.Tests;

public sealed partial class LedgerAccountStateTests
{
    [Fact]
    public async Task PaymentMemoSurvivesMasterPeriodChangesAndPreventsDeletionUntilCleared()
    {
        await using var f = await RecordApiFixture.Create();
        var db = f.App.Database;
        string Revision(string table, string id) =>
            (string)db.Scalar($"SELECT revision FROM {table} WHERE id='{DbUuid(id)}'")!;
        var ledgerPath = $"/ledgers/{f.Ledger}";
        var paymentPath = $"{ledgerPath}/payment-methods/{f.Payment}";
        var memosPath = $"{ledgerPath}/payment-memos";
        async Task<JsonArray> SaveMemo(string? checkDate, string? revision)
        {
            var body = new { paymentMemos = new[] { new { paymentMethodId = f.Payment, checkDate, memo = (string?)null, revision } } };
            using var request = BusinessRequest.Create("PATCH", memosPath, body);
            request.Headers.TryAddWithoutValidation("Idempotency-Key", $"\"{Guid.NewGuid():D}\"");
            using var response = await f.Client.SendAsync(request);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            return (await response.Content.ReadFromJsonAsync<JsonObject>())!["paymentMemos"]!.AsArray();
        }
        var saved = Assert.Single(await SaveMemo("2099-01-01", null))!;
        var memoBefore = db.Snapshot(["ledger_payment_memos"]);
        using var ownerChanged = await f.Client.PatchAsJsonAsync($"{ledgerPath}/people/{f.Owner}",
            new { revision = Revision("ledger_people", f.Owner), validTo = "2020-01-01" });
        Assert.Equal(HttpStatusCode.OK, ownerChanged.StatusCode);
        using var paymentChanged = await f.Client.PatchAsJsonAsync(paymentPath,
            new { revision = Revision("ledger_payment_methods", f.Payment), validTo = "2020-01-01" });
        Assert.Equal(HttpStatusCode.OK, paymentChanged.StatusCode);
        Assert.Equal(memoBefore, db.Snapshot(["ledger_payment_memos"]));
        var list = (await f.Client.GetFromJsonAsync<JsonObject>(memosPath))!["paymentMemos"]!.AsArray();
        Assert.True(JsonNode.DeepEquals(saved, Assert.Single(list)));

        var ledgerDelete = $"{ledgerPath}?revision={Revision("ledgers", f.Ledger)}";
        var paymentDelete = $"{paymentPath}?revision={Revision("ledger_payment_methods", f.Payment)}";
        var before = f.Snapshot();
        using var blockedLedger = await f.Client.DeleteAsync(ledgerDelete);
        await MasterConflictAssertions.AssertResponseAsync(blockedLedger, "referenced");
        using var blockedPayment = await f.Client.DeleteAsync(paymentDelete);
        await MasterConflictAssertions.AssertResponseAsync(blockedPayment, "referenced");
        Assert.Equal(before, f.Snapshot());

        Assert.Empty(await SaveMemo(null, saved["revision"]!.GetValue<string>()));
        using var deletedPayment = await f.Client.DeleteAsync(paymentDelete);
        Assert.Equal(HttpStatusCode.OK, deletedPayment.StatusCode);
        using var deletedLedger = await f.Client.DeleteAsync(ledgerDelete);
        Assert.Equal(HttpStatusCode.OK, deletedLedger.StatusCode);
    }
}
