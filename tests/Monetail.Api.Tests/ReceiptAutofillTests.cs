using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Xunit;
using static Monetail.Api.Tests.RecordApiTestData;
using static Monetail.Api.Tests.AuthDatabaseFixture;

namespace Monetail.Api.Tests;

public sealed partial class ReceiptSuggestionsApiTests
{
    [Theory]
    [InlineData("Admin", "owner")] [InlineData("Editor", "owner")] [InlineData("Viewer", "owner")]
    [InlineData("Admin", "other")] [InlineData("Editor", "other")] [InlineData("Viewer", "other")]
    [InlineData("Admin", "none")] [InlineData("Editor", "none")] [InlineData("Viewer", "none")]
    public async Task HistoryAutofillRestrictsPaymentToCurrentPersonAndSaveRole(string role, string mapping)
    {
        await using var f = await RecordApiFixture.Create(); f.Role(role, mapping == "owner" ? f.Owner : mapping == "other" ? f.Other : null);
        HistoryReceipt(f, 1, "店舗", location: "本人"); HistoryReceipt(f, 2, "店舗", f.OtherPayment, location: "別人", inclusion: 1, rounding: "half_up");
        var result = await HistoryGet(f, "autofill", AutofillQuery());
        Assert.Equal(role == "Viewer" || mapping == "none" ? null : D(mapping == "owner" ? f.Payment : f.OtherPayment), result["paymentMethodId"]?.GetValue<string>());
        Assert.Equal(mapping == "none" ? null : mapping == "owner" ? "本人" : "別人", result["shopLocation"]?.GetValue<string>());
        Assert.Equal("Exclusive", result["taxInclusionMode"]!.GetValue<string>()); Assert.Equal("HalfUp", result["taxRoundingMode"]!.GetValue<string>());
    }

    [Theory]
    [InlineData("payment")]
    [InlineData("person")]
    public async Task HistoryAutofillReturnsLatestEvenOutsideValidityPeriod(string target)
    {
        await using var f = await RecordApiFixture.Create();
        f.Role("Editor", f.Owner);
        HistoryReceipt(f, 1, "店舗");
        var table = target == "person" ? "ledger_people" : "ledger_payment_methods";
        f.App.Database.Execute($"UPDATE {table} SET valid_from='2026-04-01',valid_to='2026-09-30'");

        var result = await HistoryGet(f, "autofill", AutofillQuery());

        Assert.Equal(D(f.Payment), result["paymentMethodId"]?.GetValue<string>());
        Assert.Equal("Inclusive", result["taxInclusionMode"]!.GetValue<string>());
    }

    [Theory]
    [InlineData("abc")] [InlineData("ＡＢＣ")] [InlineData("ABC支店")] [InlineData(" ABC")]
    public async Task HistoryAutofillHasNoNormalizedOrPartialFallback(string shop)
    {
        await using var f = await RecordApiFixture.Create(); f.Role("Editor", f.Owner); HistoryReceipt(f, 1, "ABC");
        var result = await HistoryGet(f, "autofill", "shopName=" + Uri.EscapeDataString(shop));
        Keys(result, "shopLocation", "paymentMethodId", "taxInclusionMode", "taxRoundingMode"); Assert.All(result, pair => Assert.Null(pair.Value));
    }

    [Fact]
    public async Task HistoryAutofillUsesUpdatedUtcThenBinaryIdWithoutFallingBackToOlderPayment()
    {
        await using var f = await RecordApiFixture.Create(); f.Role("Editor", f.Owner);
        using var created = await f.Client.PostBusinessAsync($"/ledgers/{f.Ledger}/payment-methods", new { requestId = Guid.NewGuid(), ownerPersonId = f.Owner, name = "もう一つ" });
        var second = PaymentIdNamed((await created.Content.ReadFromJsonAsync<JsonObject>())!, "もう一つ");
        HistoryReceipt(f, 1, "店舗", second); HistoryReceipt(f, 2, "店舗", inclusion: 1, rounding: "half_up");
        var initial = await HistoryGet(f, "autofill", AutofillQuery()); Assert.Equal(D(f.Payment), initial["paymentMethodId"]!.GetValue<string>()); Assert.Equal("Exclusive", initial["taxInclusionMode"]!.GetValue<string>());
        f.App.Database.Execute($"UPDATE ledger_payment_methods SET valid_to='2025-01-01' WHERE id='{DbUuid(f.Payment)}'; UPDATE ledger_receipts SET transaction_at='2024-01-01 00:00:00' WHERE payment_method_id='{DbUuid(f.Payment)}'");
        var older = await HistoryGet(f, "autofill", AutofillQuery()); Assert.Equal(D(f.Payment), older["paymentMethodId"]!.GetValue<string>()); Assert.Equal("Exclusive", older["taxInclusionMode"]!.GetValue<string>());
        f.App.Database.Execute("UPDATE ledger_receipts SET updated_at_utc='2026-11-11 00:00:00',transaction_at='2020-01-01 00:00:00' WHERE id='00000000-0000-0000-0000-000000000001'");
        Assert.Equal("Inclusive", (await HistoryGet(f, "autofill", AutofillQuery()))["taxInclusionMode"]!.GetValue<string>());
    }

    private static string AutofillQuery() => "shopName=" + Uri.EscapeDataString("店舗");
}
