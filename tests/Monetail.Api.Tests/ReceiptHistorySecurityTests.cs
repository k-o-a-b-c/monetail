using System.Net;
using Xunit;
using static Monetail.Api.Tests.RecordApiTestData;

namespace Monetail.Api.Tests;

public sealed partial class ReceiptSuggestionsApiTests
{
    [Fact]
    public async Task HistoryAutofillUsesTheCurrentPersonAndRoleForEachRequest()
    {
        await using var f = await RecordApiFixture.Create();
        HistoryReceipt(f, 1, "店舗", location: "本人");
        HistoryReceipt(f, 2, "店舗", f.OtherPayment, location: "別人", inclusion: 1, rounding: "half_up");
        f.Role("Editor", f.Owner);
        var first = await HistoryGet(f, "autofill", AutofillQuery());
        Assert.Equal(D(f.Payment), first["paymentMethodId"]?.GetValue<string>());
        Assert.Equal("本人", first["shopLocation"]?.GetValue<string>());

        f.Role("Viewer", f.Other);
        var next = await HistoryGet(f, "autofill", AutofillQuery());
        Assert.Null(next["paymentMethodId"]);
        Assert.Equal("別人", next["shopLocation"]?.GetValue<string>());
        Assert.Equal(1, next["taxInclusionMode"]!.GetValue<int>());
    }

    [Theory]
    [InlineData("suggestions")] [InlineData("autofill")]
    public async Task HistoryUsesCommonStoreFailureAndDoesNotWrite(string operation)
    {
        await using var f = await RecordApiFixture.Create(); f.Role("Editor", f.Owner); HistoryReceipt(f, 1, "店舗");
        var failure = new FailRecordQuery(operation == "suggestions" ? "AS Value FROM ledger_receipts r" : "AS TaxInclusionMode");
        using var host = HistoryHost(f, failure); using var client = f.App.Client(host); await f.App.LoginAsync(client);
        var before = f.Snapshot(); var error = await HistoryGet(f, operation, operation == "suggestions" ? "kind=shopName" : AutofillQuery(), 500, client);
        Assert.True(failure.Triggered); StoreProblemAssertions.AssertInternalError(error);
        Assert.Equal(before, f.Snapshot());
    }

    [Theory]
    [InlineData("Admin")] [InlineData("Editor")] [InlineData("Viewer")]
    public async Task HistoryAllMembersCanReadCandidatesWithoutAnOwnerMapping(string role)
    {
        await using var f = await RecordApiFixture.Create(); f.Role(role); HistoryReceipt(f, 1, "店舗");
        Assert.Equal(new[] { "店舗" }, Names(await HistoryGet(f, "suggestions", "kind=shopName")));
    }

    [Fact]
    public async Task HistoryAnonymousExpiredAndNonmemberCannotReadEitherEndpoint()
    {
        await using var f = await RecordApiFixture.Create(); HistoryReceipt(f, 1, "店舗"); using var anonymous = f.App.Client();
        foreach (var suffix in new[] { "receipts/suggestions?kind=shopName", "receipts/autofill?" + AutofillQuery() })
        { using var denied = await anonymous.GetAsync($"/ledgers/{D(f.Ledger)}/" + suffix); Assert.Equal(HttpStatusCode.Unauthorized, denied.StatusCode); }
        f.App.Database.Execute("DELETE FROM ledger_members");
        foreach (var (operation, query) in new[] { ("suggestions", "kind=shopName"), ("autofill", AutofillQuery()) })
        { var result = await HistoryGet(f, operation, query, 404); Assert.False(result.ContainsKey("suggestions")); Assert.False(result.ContainsKey("taxInclusionMode")); }
        f.App.Time.Advance(TimeSpan.FromDays(15)); using var expired = await f.Client.GetAsync($"/ledgers/{D(f.Ledger)}/receipts/autofill?" + AutofillQuery()); Assert.Equal(HttpStatusCode.Unauthorized, expired.StatusCode);
    }

    [Fact]
    public async Task HistorySharesReadQuotaAcrossSuggestionsAutofillAndList()
    {
        await using var f = await RecordApiFixture.Create();
        for (var i = 0; i < 60; i++) { await HistoryGet(f, "suggestions", "kind=shopName"); await HistoryGet(f, "autofill", AutofillQuery()); }
        using var response = await f.Client.GetAsync(f.Root + "?month=all"); Assert.Equal(HttpStatusCode.TooManyRequests, response.StatusCode);
    }
}
