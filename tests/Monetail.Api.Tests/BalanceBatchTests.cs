using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Monetail.Api.Features.Monetail.Balances;
using Monetail.Api.Persistence;
using Xunit;
using static Monetail.Api.Tests.AuthDatabaseFixture;

namespace Monetail.Api.Tests;

public sealed partial class BalanceBatchTests
{
    private static string Path(RecordApiFixture f) => $"/ledgers/{f.Ledger}/balances";
    private static JsonObject Row(string payment, string? balance = "0", string date = "2026-11-10") => new()
    {
        ["balanceId"] = null, ["date"] = date, ["paymentMethodId"] = payment,
        ["balance"] = balance, ["valuationAmount"] = null, ["memo"] = null, ["revision"] = null
    };

    private static async Task<JsonObject?> Send(RecordApiFixture f, Guid key, int expected, params JsonObject[] rows)
    {
        using var request = new HttpRequestMessage(HttpMethod.Patch, Path(f))
        {
            Content = JsonContent.Create(new { balances = rows })
        };
        request.Headers.TryAddWithoutValidation("Idempotency-Key", $"\"{key:D}\"");
        using var response = await f.Client.SendAsync(request);
        var body = await response.Content.ReadAsStringAsync();
        Assert.True((int)response.StatusCode == expected, $"Expected {expected}, got {(int)response.StatusCode}: {body}");
        if (expected == 204)
        {
            Assert.Empty(body);
            return null;
        }
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        var problem = JsonNode.Parse(body)!.AsObject();
        Assert.Equal(expected, problem["status"]!.GetValue<int>());
        Assert.False(problem.ContainsKey("latest"));
        return problem;
    }

    private static async Task<LedgerBalance[]> Stored(RecordApiFixture f)
    {
        await using var services = f.App.Database.CreateServices();
        await using var scope = services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<ApiDbContext>().Set<LedgerBalance>()
            .AsNoTracking().Where(b => b.LedgerId == Guid.Parse(f.Ledger)).OrderBy(b => b.Date).ToArrayAsync();
    }

    private static void Identify(JsonObject row, LedgerBalance saved)
    {
        row["balanceId"] = saved.Id.ToString("D");
        row["revision"] = saved.Revision.ToString("D");
    }

    private static void Conflict(JsonObject? result, string type, string field)
    {
        Assert.NotNull(result);
        Assert.EndsWith("#" + type, result["type"]!.GetValue<string>());
        Assert.Equal(field, result["field"]!.GetValue<string>());
        Assert.False(result.ContainsKey("errors"));
    }

    [Fact]
    public async Task ChangesAndReplaysKeepIndependentBalancesAndOriginAudit()
    {
        await using var f = await RecordApiFixture.Create();
        var a = Row(f.Payment, "-9223372036854775808", "0001-01-01");
        var b = Row(f.OtherPayment, "9223372036854775807", "9999-12-31");
        b["memo"] = "  給\r\n料  ";
        var key = Guid.NewGuid();
        await Send(f, key, 204, a, b);
        var initial = await Stored(f);
        Assert.Equal(2, initial.Length);
        Assert.Equal(long.MinValue, initial[0].Balance);
        Assert.Equal(long.MaxValue, initial[1].Balance);
        Assert.Equal("給料", initial[1].Memo);
        Assert.All(initial, row =>
        {
            Assert.Equal(7, row.Id.Version);
            Assert.Equal(4, row.Revision.Version);
            Assert.Equal(f.App.UserId, row.CreatedByAuthUserId);
            Assert.Equal(row.CreatedByAuthUserId, row.UpdatedByAuthUserId);
            Assert.Equal(row.CreatedAtUtc, row.UpdatedAtUtc);
        });
        var before = f.App.Database.Snapshot(["ledger_balances", "operation_requests"]);
        b["memo"] = "給料";
        b["balance"] = "+09223372036854775807";
        b["paymentMethodId"] = f.OtherPayment.ToUpperInvariant();
        await Send(f, key, 204, a, b);
        Assert.Equal(before, f.App.Database.Snapshot(["ledger_balances", "operation_requests"]));
        await Send(f, key, 422, b, a); // 配列順も同一性の一部。
        Assert.Equal(before, f.App.Database.Snapshot(["ledger_balances", "operation_requests"]));

        Identify(b, initial[1]);
        await Send(f, Guid.NewGuid(), 204, b);
        var unchanged = (await Stored(f))[1];
        Assert.Equal(initial[1].Revision, unchanged.Revision);
        Assert.Equal(initial[1].UpdatedAtUtc, unchanged.UpdatedAtUtc);

        f.App.Time.Advance(TimeSpan.FromSeconds(2));
        b["date"] = "2026-11-20";
        b["paymentMethodId"] = f.Payment;
        b["balance"] = "-0";
        await Send(f, Guid.NewGuid(), 204, b);
        var changed = await Stored(f);
        Assert.Equal(initial[0].Revision, changed[0].Revision);
        Assert.Equal(initial[1].Id, changed[1].Id);
        Assert.Equal(0L, changed[1].Balance);
        Assert.Null(changed[1].ValuationAmount);
        Assert.Equal(Guid.Parse(f.Payment), changed[1].PaymentMethodId);
        Assert.Equal(new DateOnly(2026, 11, 20), changed[1].Date);
        Assert.NotEqual(initial[1].Revision, changed[1].Revision);
        Assert.Equal(initial[1].CreatedAtUtc, changed[1].CreatedAtUtc);
        Assert.Equal(f.App.Time.GetUtcNow().UtcDateTime, changed[1].UpdatedAtUtc);
    }

    [Fact]
    public async Task ApplyArrayInOrderAndRollBackEarlierChangesOnAnyFailure()
    {
        await using var f = await RecordApiFixture.Create();
        var input = Row(f.Payment, "25");
        await Send(f, Guid.NewGuid(), 204, input);
        var saved = Assert.Single(await Stored(f));
        var delete = Row(Guid.NewGuid().ToString("D"), null, "0001-01-01");
        Identify(delete, saved);
        var snapshot = f.App.Database.Snapshot(["ledger_balances", "operation_requests"]);
        var wrong = await Send(f, Guid.NewGuid(), 409, Row(f.OtherPayment), input, delete);
        Conflict(wrong, "duplicate_balance", "balances[1]");
        Assert.Equal(snapshot, f.App.Database.Snapshot(["ledger_balances", "operation_requests"]));

        f.App.Database.Execute("CREATE TRIGGER fail_balance_replay BEFORE INSERT ON operation_requests BEGIN SELECT RAISE(ABORT,'test failure'); END");
        await Send(f, Guid.NewGuid(), 500, delete, input);
        f.App.Database.Execute("DROP TRIGGER fail_balance_replay");
        Assert.Equal(snapshot, f.App.Database.Snapshot(["ledger_balances", "operation_requests"]));

        var key = Guid.NewGuid();
        await Send(f, key, 204, delete, input);
        var replacement = Assert.Single(await Stored(f));
        Assert.NotEqual(saved.Id, replacement.Id);
        Assert.NotEqual(saved.Revision, replacement.Revision);
        Assert.Equal(25L, replacement.Balance);
        f.Role("Editor");
        await Send(f, key, 204, delete, input); // 成功再送には本人対応・削除済み対象の再確認は不要。
        await Send(f, Guid.NewGuid(), 403, delete, input);
        f.Role("Viewer");
        await Send(f, key, 403, delete, input);
    }

    [Fact]
    public async Task AllTargetsAreAuthorizedBeforeValuesAndVersionsAndAllVersionsBeforeMasterRules()
    {
        await using var f = await RecordApiFixture.Create();
        await Send(f, Guid.NewGuid(), 204, Row(f.Payment), Row(f.OtherPayment, "10", "2026-11-11"));
        var saved = await Stored(f);
        var mine = Row(f.Payment);
        Identify(mine, saved[0]);
        var theirs = Row(f.OtherPayment, "10", "2026-11-11");
        Identify(theirs, saved[1]);
        f.Role("Editor", f.Owner);

        mine["revision"] = Guid.NewGuid().ToString("D");
        mine["memo"] = new string('x', 101);
        await Send(f, Guid.NewGuid(), 403, mine, theirs);
        var bad = await Send(f, Guid.NewGuid(), 400, mine);
        Assert.Equal("balances[0].memo", InvalidInputAssertions.ReadField(bad));
        mine["memo"] = null;
        mine["valuationAmount"] = "0";
        Conflict(await Send(f, Guid.NewGuid(), 409, mine), "revision_conflict", "balances[0].revision");
        Identify(mine, saved[0]);
        Assert.Equal("balances[0].valuationAmount", InvalidInputAssertions.ReadField(await Send(f, Guid.NewGuid(), 400, mine)));
        // 所有者を変更するには変更先にも権限が必要。
        mine["paymentMethodId"] = f.OtherPayment;
        await Send(f, Guid.NewGuid(), 403, mine);
        // 削除は送信側の支払方法ではなく保存済みの所有者を確認する。
        theirs["paymentMethodId"] = f.Payment;
        theirs["balance"] = null;
        await Send(f, Guid.NewGuid(), 403, theirs);

        f.Role("Editor", f.Other);
        await Send(f, Guid.NewGuid(), 204, theirs);
        f.Role("Editor", f.Owner);
        mine["paymentMethodId"] = f.Payment;
        mine["valuationAmount"] = null;
        mine["balance"] = "42";
        await Send(f, Guid.NewGuid(), 204, mine); // 他所有者の保存・削除とは競合しない。
        Assert.Equal(42L, Assert.Single(await Stored(f)).Balance);
    }

    [Fact]
    public async Task NoOperationStillRequiresMembershipAndRecordsTheSuccessfulBatch()
    {
        await using var f = await RecordApiFixture.Create();
        var empty = Row(Guid.NewGuid().ToString("D"), null);
        empty["memo"] = "\r\n ";
        f.Role("Editor");
        await Send(f, Guid.NewGuid(), 403, empty);
        f.Role("Editor", f.Owner);
        var key = Guid.NewGuid();
        await Send(f, key, 204, empty);
        Assert.Empty(await Stored(f));
        Assert.Equal(DbUuid(f.Ledger), f.App.Database.Scalar("SELECT result_id FROM operation_requests WHERE operation_type='balance.batch'"));
        empty["memo"] = "only";
        Assert.Equal("balances[0].memo", InvalidInputAssertions.ReadField(await Send(f, Guid.NewGuid(), 400, empty)));
        f.Role("Editor");
        await Send(f, key, 422, empty);
        empty["memo"] = null;
        await Send(f, key, 204, empty);
        Assert.Equal(1L, f.App.Database.Scalar("SELECT COUNT(*) FROM operation_requests WHERE operation_type='balance.batch'"));
    }
}
