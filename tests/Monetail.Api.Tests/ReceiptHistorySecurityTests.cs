using System.Net;
using Xunit;
using static Monetail.Api.Tests.AuthDatabaseFixture;
using static Monetail.Api.Tests.RecordApiTestData;

namespace Monetail.Api.Tests;

public sealed partial class ReceiptSuggestionsApiTests
{
    [Theory]
    [InlineData("person")]
    [InlineData("role")]
    [InlineData("payment")]
    public async Task HistoryAutofillUsesOneSnapshotAcrossConcurrentChanges(string change)
    {
        await using var f = await RecordApiFixture.Create();
        await AddOtherLedgerAdmin(f);
        f.Role("Editor", f.Owner);
        var receipt = HistoryReceipt(f, 1, "店舗", location: "本人の支店", updated: "2026-11-10 12:00:00");
        HistoryReceipt(f, 2, "店舗", f.OtherPayment, location: "別人の支店", updated: "2026-11-09 12:00:00");

        var ledger = DbUuid(f.Ledger);
        var member = $"ledger_id='{ledger}' AND auth_user_id='{f.App.UserId}'";
        var target = $"ledger_id='{ledger}' AND id='{DbUuid(receipt)}'";
        var revision = DbUuid(Guid.NewGuid());
        var mutation = change switch
        {
            "person" => $"UPDATE ledger_members SET person_id='{DbUuid(f.Other)}',revision='{revision}' WHERE {member}",
            "role" => $"UPDATE ledger_members SET role='Viewer',revision='{revision}' WHERE {member}",
            // 支払方法の所有者は不変。レシートを他人所有の支払方法に付け替えて所有範囲を変える。
            "payment" => $"UPDATE ledger_receipts SET payment_method_id='{DbUuid(f.OtherPayment)}' WHERE {target}",
            _ => throw new ArgumentOutOfRangeException(nameof(change))
        };
        // 所属・税設定の取得後、本人所有の履歴を読む直前に、別接続の変更をまとめて確定する。
        var probe = new CommitBeforeRecordRead("AS ShopLocation,r.payment_method_id AS PaymentMethodId",
            f.App.Database, $"""
                BEGIN;
                {mutation};
                UPDATE ledger_receipts SET shop_location='変更後の支店', tax_inclusion_mode='Exclusive',revision='{revision}' WHERE {target};
                COMMIT;
                """);
        using var host = HistoryHost(f, probe); using var client = f.App.Client(host); await f.App.LoginAsync(client);
        var current = await HistoryGet(f, "autofill", AutofillQuery(), client: client);
        Assert.True(probe.Committed);
        Assert.Equal(D(f.Payment), current["paymentMethodId"]?.GetValue<string>());
        Assert.Equal("本人の支店", current["shopLocation"]?.GetValue<string>());
        Assert.Equal("Inclusive", current["taxInclusionMode"]!.GetValue<string>());

        var next = await HistoryGet(f, "autofill", AutofillQuery(), client: client);
        Assert.Equal(change == "person" ? D(f.OtherPayment) : null, next["paymentMethodId"]?.GetValue<string>());
        Assert.Equal(change switch { "person" => "別人の支店", "role" => "変更後の支店", _ => null },
            next["shopLocation"]?.GetValue<string>());
        Assert.Equal("Exclusive", next["taxInclusionMode"]!.GetValue<string>());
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
