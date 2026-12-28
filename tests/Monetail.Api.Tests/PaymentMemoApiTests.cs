using System.Data.Common;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Monetail.Api.Features.Monetail.PaymentMemos;
using Monetail.Api.Persistence;
using Xunit;
using static Monetail.Api.Tests.AuthDatabaseFixture;
using static Monetail.Api.Tests.RecordApiTestData;

namespace Monetail.Api.Tests;

public sealed class PaymentMemoApiTests
{
    private static string Path(RecordApiFixture f) => $"/ledgers/{f.Ledger}/payment-memos";

    private static JsonObject Row(string payment, string? date = null, string? memo = null, string? revision = null) => new()
    {
        ["paymentMethodId"] = payment,
        ["checkDate"] = date,
        ["memo"] = memo,
        ["revision"] = revision
    };

    private static string Body(params JsonObject[] rows) => JsonSerializer.Serialize(new { paymentMemos = rows });

    private static Task<JsonObject> Patch(RecordApiFixture f, int status, Guid key, params JsonObject[] rows) =>
        Raw(f, status, Body(rows), key);

    private static async Task<JsonObject> Raw(RecordApiFixture f, int status, string? body = null, Guid? key = null,
        string? path = null, HttpClient? client = null)
    {
        using var request = new HttpRequestMessage(body is null ? HttpMethod.Get : HttpMethod.Patch, path ?? Path(f));
        if (body is not null)
            request.Content = new StringContent(body, Encoding.UTF8, "application/json");
        if (key is not null)
            request.Headers.TryAddWithoutValidation("Idempotency-Key", $"\"{key:D}\"");
        using var response = await (client ?? f.Client).SendAsync(request);
        var text = await response.Content.ReadAsStringAsync();
        Assert.True((int)response.StatusCode == status, $"Expected {status}, got {(int)response.StatusCode}: {text}");
        var result = JsonNode.Parse(text)!.AsObject();
        if (status == 200)
        {
            Keys(result, "paymentMemos");
            foreach (var row in result["paymentMemos"]!.AsArray())
            {
                Keys(row!.AsObject(), "paymentMethodId", "checkDate", "memo", "revision");
                AssertD(row["paymentMethodId"]!);
                AssertD(row["revision"]!, '4');
            }
        }
        else
        {
            Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
            Assert.Equal(status, result["status"]!.GetValue<int>());
            Assert.False(result.ContainsKey("paymentMemos"));
            Assert.False(result.ContainsKey("latest"));
        }
        return result;
    }

    private static JsonNode Find(JsonObject list, string payment) =>
        list["paymentMemos"]!.AsArray().Single(e => e!["paymentMethodId"]!.GetValue<string>() == D(payment))!;

    private static async Task<LedgerPaymentMemo> Stored(RecordApiFixture f, string payment)
    {
        await using var services = f.App.Database.CreateServices();
        await using var scope = services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<ApiDbContext>().Set<LedgerPaymentMemo>().AsNoTracking()
            .SingleAsync(x => x.LedgerId == Guid.Parse(f.Ledger) && x.PaymentMethodId == Guid.Parse(payment));
    }

    private static string State(RecordApiFixture f) => f.App.Database.Snapshot(["ledger_payment_memos", "operation_requests"]);

    [Fact]
    public async Task SavesOnlySpecifiedRowsAndChangesAuditOnlyWhenActualValuesChange()
    {
        await using var f = await RecordApiFixture.Create();
        var db = f.App.Database;
        db.Execute($"UPDATE ledger_payment_methods SET valid_to='2026-11-10' WHERE id='{DbUuid(f.Payment)}'");
        db.Execute($"UPDATE ledger_people SET valid_to='2026-11-10' WHERE id='{DbUuid(f.Owner)}'");
        var untouched = db.Tables().Where(t => t.StartsWith("ledger", StringComparison.Ordinal) && t != "ledger_payment_memos").ToArray();
        var before = db.Snapshot(untouched);
        Assert.Empty((await Raw(f, 200))["paymentMemos"]!.AsArray());
        var created = await Patch(f, 200, Guid.NewGuid(), Row(f.Payment, "9999-12-31", "  支\r\n払  "), Row(f.OtherPayment, memo: "別のメモ"));
        var a = Find(created, f.Payment);
        var b = Find(created, f.OtherPayment);
        Assert.Equal(2, created["paymentMemos"]!.AsArray().Count);
        Assert.Equal("9999-12-31", a["checkDate"]!.GetValue<string>());
        Assert.Equal("支払", a["memo"]!.GetValue<string>());
        Assert.Null(b["checkDate"]);
        var old = await Stored(f, f.Payment);
        Assert.Equal(f.App.UserId, old.CreatedByAuthUserId);
        Assert.Equal(old.CreatedByAuthUserId, old.UpdatedByAuthUserId);
        Assert.Equal(old.CreatedAtUtc, old.UpdatedAtUtc);
        var revision = a["revision"]!.GetValue<string>();
        f.App.Time.Advance(TimeSpan.FromMinutes(1));
        var equal = await Patch(f, 200, Guid.NewGuid(), Row(f.Payment, "9999-12-31", " 支払 ", revision));
        Assert.True(JsonNode.DeepEquals(a, Find(equal, f.Payment)));
        Assert.Equal(old.UpdatedAtUtc, (await Stored(f, f.Payment)).UpdatedAtUtc);
        var changed = await Patch(f, 200, Guid.NewGuid(), Row(f.Payment, "0001-01-01", "\r\n", revision));
        var updated = await Stored(f, f.Payment);
        Assert.Equal(new DateOnly(1, 1, 1), updated.CheckDate);
        Assert.Null(updated.Memo);
        Assert.NotEqual(old.Revision, updated.Revision);
        Assert.Equal(old.CreatedAtUtc, updated.CreatedAtUtc);
        Assert.Equal(f.App.Time.GetUtcNow().UtcDateTime, updated.UpdatedAtUtc);
        Assert.True(JsonNode.DeepEquals(b, Find(changed, f.OtherPayment)));
        var deleted = await Patch(f, 200, Guid.NewGuid(), Row(f.Payment, revision: updated.Revision.ToString("D")));
        Assert.True(JsonNode.DeepEquals(b, Assert.Single(deleted["paymentMemos"]!.AsArray())));
        var recreated = await Patch(f, 200, Guid.NewGuid(), Row(f.Payment, memo: "支払"));
        Assert.NotEqual(updated.Revision.ToString("D"), Find(recreated, f.Payment)["revision"]!.GetValue<string>());
        Assert.Equal(before, db.Snapshot(untouched));
    }

    [Fact]
    public async Task SuccessfulReplayReturnsCurrentListWithoutReapplyingOrRequiringOriginalTarget()
    {
        await using var f = await RecordApiFixture.Create();
        var key = Guid.NewGuid();
        var a = Row(f.Payment, memo: "  支\n払 ");
        var b = Row(f.OtherPayment);
        var created = await Patch(f, 200, key, a, b);
        var rev = Find(created, f.Payment)["revision"]!.GetValue<string>();
        await Patch(f, 200, Guid.NewGuid(), Row(f.Payment, revision: rev), Row(f.OtherPayment, "2024-02-29"));
        f.App.Database.Execute($"DELETE FROM ledger_payment_methods WHERE id='{DbUuid(f.Payment)}'");
        f.Role("Editor"); // 本人対応のないEditorも、成功済み同一要求には書込ロールだけを確認。
        var before = State(f);
        a = new JsonObject
        {
            ["memo"] = "支払", ["revision"] = null, ["checkDate"] = null,
            ["paymentMethodId"] = D(f.Payment).ToUpperInvariant()
        };
        var replay = await Patch(f, 200, key, a, b);
        Assert.Equal(D(f.OtherPayment), Assert.Single(replay["paymentMemos"]!.AsArray())!["paymentMethodId"]!.GetValue<string>());
        Assert.Equal("2024-02-29", Find(replay, f.OtherPayment)["checkDate"]!.GetValue<string>());
        Assert.EndsWith("#request_conflict", (await Patch(f, 422, key, b, a))["type"]!.GetValue<string>());
        await Patch(f, 403, Guid.NewGuid(), a, b);
        f.Role("Viewer");
        await Patch(f, 403, key, a, b);
        f.App.Database.Execute($"DELETE FROM ledger_members WHERE ledger_id='{DbUuid(f.Ledger)}'");
        await Patch(f, 404, key, a, b);
        Assert.Equal(before, State(f));
    }

    [Fact]
    public async Task AllTargetsPrecedeValuesAndAllVersionsPrecedeCommit()
    {
        await using var f = await RecordApiFixture.Create();
        var current = await Patch(f, 200, Guid.NewGuid(), Row(f.Payment, memo: "旧"));
        var revision = Find(current, f.Payment)["revision"]!.GetValue<string>();
        var before = State(f);
        f.Role("Editor", f.Owner);
        var mine = Row(f.Payment, memo: new string('x', 101), revision: Guid.NewGuid().ToString("D"));
        await Patch(f, 403, Guid.NewGuid(), mine, Row(f.OtherPayment)); // 他所有者の無変更対象も認可が必要。
        await Patch(f, 404, Guid.NewGuid(), mine, Row(Guid.NewGuid().ToString("D")));
        Assert.Equal("paymentMemos[0].memo", InvalidInputAssertions.ReadField(await Patch(f, 400, Guid.NewGuid(), mine)));
        mine["memo"] = null;
        Assert.Equal("paymentMemos[1].paymentMethodId", InvalidInputAssertions.ReadField(await Patch(f, 400, Guid.NewGuid(), mine,
            Row(D(f.Payment).ToUpperInvariant()))));
        var conflict = await Patch(f, 409, Guid.NewGuid(), Row(f.Payment)); // 既存行を無版・未設定で削除できない。
        Assert.EndsWith("#revision_conflict", conflict["type"]!.GetValue<string>());
        Assert.Equal("paymentMemos[0].revision", conflict["field"]!.GetValue<string>());
        f.Role("Admin");
        var change = Row(f.Payment, memo: "新", revision: revision);
        var absent = Row(f.OtherPayment, memo: "新規", revision: Guid.NewGuid().ToString());
        Assert.Equal("paymentMemos[1].revision", (await Patch(f, 409, Guid.NewGuid(), change, absent))["field"]!.GetValue<string>());
        Assert.Equal(before, State(f));

        var key = Guid.NewGuid();
        f.App.Database.Execute("CREATE TRIGGER fail_memo_replay BEFORE INSERT ON operation_requests BEGIN SELECT RAISE(ABORT,'synthetic failure'); END");
        await Patch(f, 500, key, change, Row(f.OtherPayment, memo: "新規"));
        f.App.Database.Execute("DROP TRIGGER fail_memo_replay");
        Assert.Equal(before, State(f));
        var success = await Patch(f, 200, key, change, Row(f.OtherPayment, memo: "新規"));
        Assert.Equal("新", Find(success, f.Payment)["memo"]!.GetValue<string>());
        Assert.Equal("新規", Find(success, f.OtherPayment)["memo"]!.GetValue<string>());
    }

    [Fact]
    public async Task SeparatePaymentMethodsCanCommitIndependentlyButTheSameRowCannotUseAStaleRevision()
    {
        await using var f = await RecordApiFixture.Create();
        var initial = await Patch(f, 200, Guid.NewGuid(), Row(f.Payment, memo: "A"), Row(f.OtherPayment, memo: "B"));
        var a = Find(initial, f.Payment)["revision"]!.GetValue<string>();
        var b = Find(initial, f.OtherPayment)["revision"]!.GetValue<string>();
        var first = Row(f.Payment, "2026-01-01", "A", a);
        var second = Row(f.OtherPayment, memo: "B2", revision: b);
        await Task.WhenAll(Patch(f, 200, Guid.NewGuid(), first), Patch(f, 200, Guid.NewGuid(), second));
        var current = await Raw(f, 200);
        Assert.Equal("2026-01-01", Find(current, f.Payment)["checkDate"]!.GetValue<string>());
        Assert.Equal("B2", Find(current, f.OtherPayment)["memo"]!.GetValue<string>());
        f.Role("Editor", f.Owner);
        var conflict = await Patch(f, 409, Guid.NewGuid(), Row(f.Payment, memo: "A2", revision: a));
        Assert.Equal("paymentMemos[0].revision", conflict["field"]!.GetValue<string>());
        await Patch(f, 200, Guid.NewGuid(), Row(f.Payment, memo: "A2", revision: Find(current, f.Payment)["revision"]!.GetValue<string>()));
    }

    [Fact]
    public async Task EmptyNormalizedUnregisteredRowStillRecordsSuccessAndChecksOwner()
    {
        await using var f = await RecordApiFixture.Create();
        f.Role("Editor", f.Owner);
        var key = Guid.NewGuid();
        var empty = Row(f.Payment, memo: " \r\n ");
        var ok = await Patch(f, 200, key, empty);
        Assert.Empty(ok["paymentMemos"]!.AsArray());
        Assert.Equal(DbUuid(f.Ledger), f.App.Database.Scalar("SELECT result_id FROM operation_requests WHERE operation_type='payment_memo.batch'"));
        var before = State(f);
        await Patch(f, 200, key, Row(f.Payment));
        await Patch(f, 403, Guid.NewGuid(), Row(f.OtherPayment));
        Assert.Equal(before, State(f));
    }

    [Fact]
    public async Task SnapshotAndLedgerScopeApplyToAllReadersAndDoNotCreateReplayRecords()
    {
        await using var f = await RecordApiFixture.Create();
        var created = await Patch(f, 200, Guid.NewGuid(), Row(f.Payment, memo: "旧"));
        var otherLedger = await f.Client.CreateLedgerIdAsync("別家計簿");
        Assert.Empty((await Raw(f, 200, path: $"/ledgers/{otherLedger}/payment-memos"))["paymentMemos"]!.AsArray());
        await Raw(f, 404, Body(Row(f.Payment)), Guid.NewGuid(), $"/ledgers/{otherLedger}/payment-memos");
        f.Role("Viewer");
        var requests = f.App.Database.Snapshot(["operation_requests"]);
        var probe = new CommitBeforeRecordRead("ledger_payment_memos", f.App.Database, "DELETE FROM ledger_payment_memos");
        using var host = HistoryHost(f, probe);
        using var client = f.App.Client(host);
        client.DefaultRequestHeaders.Add("Cookie", f.App.SessionCookie);
        var snapshot = await Raw(f, 200, client: client);
        Assert.True(probe.Committed);
        Assert.True(JsonNode.DeepEquals(created, snapshot));
        Assert.Empty((await Raw(f, 200))["paymentMemos"]!.AsArray());
        Assert.Equal(requests, f.App.Database.Snapshot(["operation_requests"]));
        Assert.Equal("extra", InvalidInputAssertions.ReadField(await Raw(f, 400, path: Path(f) + "?extra=1")));
        await Raw(f, 404, path: $"/ledgers/{Guid.NewGuid()}/payment-memos?extra=1");
        using var anonymous = f.App.Client();
        using var denied = await anonymous.GetAsync(Path(f));
        Assert.Equal(HttpStatusCode.Unauthorized, denied.StatusCode);
    }

    [Fact]
    public async Task FailureReadingTheSuccessListRollsBackSavedRowsAndAllowsTheSameRequest()
    {
        await using var f = await RecordApiFixture.Create();
        var key = Guid.NewGuid();
        var failure = new FailPaymentMemoList(key);
        using var host = HistoryHost(f, failure);
        using var client = f.App.Client(host);
        await f.App.LoginWithCsrfAsync(client);
        var before = State(f);
        await Raw(f, 500, client: client); // 空一覧として成功させない。
        Assert.False(failure.SawPendingWrite);
        var batch = Body(Row(f.Payment, memo: "A"), Row(f.OtherPayment, memo: "B"));
        await Raw(f, 500, batch, key, client: client);
        Assert.True(failure.SawPendingWrite);
        Assert.Equal(before, State(f));
        failure.Enabled = false;
        Assert.Empty((await Raw(f, 200, client: client))["paymentMemos"]!.AsArray());
        var saved = await Raw(f, 200, batch, key, client: client);
        Assert.Equal("A", Find(saved, f.Payment)["memo"]!.GetValue<string>());
        Assert.Equal("B", Find(saved, f.OtherPayment)["memo"]!.GetValue<string>());
    }

    private sealed class FailPaymentMemoList(Guid key) : DbCommandInterceptor
    {
        public bool Enabled { get; set; } = true;
        public bool SawPendingWrite { get; private set; }

        public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken token = default)
        {
            // 監査列を含む保存行の取得ではなく、公開項目を返す一覧だけを失敗させる。
            if (!Enabled || !command.CommandText.StartsWith("SELECT", StringComparison.OrdinalIgnoreCase)
                || !command.CommandText.Contains("ledger_payment_memos", StringComparison.Ordinal)
                || command.CommandText.Contains("created_at_utc", StringComparison.Ordinal))
                return result;
            using var probe = command.Connection!.CreateCommand();
            probe.Transaction = command.Transaction;
            probe.CommandText = $"SELECT COUNT(*) FROM operation_requests WHERE request_id='{DbUuid(key)}'";
            SawPendingWrite = Convert.ToInt64(await probe.ExecuteScalarAsync(token)) == 1;
            throw new InvalidOperationException("synthetic list failure");
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public async Task ChecksShapeBeforeReplayButBusinessValuesAfterReplay(int group)
    {
        await using var f = await RecordApiFixture.Create();
        var key = Guid.NewGuid();
        var row = Row(f.Payment, memo: new string('x', 100));
        await Patch(f, 200, key, row);
        var before = State(f);
        if (group == 0)
        {
            foreach (var name in row.Select(p => p.Key))
            {
                var incomplete = row.DeepClone().AsObject();
                incomplete.Remove(name);
                Assert.Equal("paymentMemos[0]." + name, InvalidInputAssertions.ReadField(await Patch(f, 400, key, incomplete)));
            }
            foreach (var (name, value) in new (string, JsonNode?)[] { ("paymentMethodId", null), ("revision", Guid.Empty.ToString()),
                ("checkDate", "2023-02-29"), ("checkDate", "2024-2-29"), ("memo", 7) })
            {
                var invalid = row.DeepClone().AsObject();
                invalid[name] = value;
                Assert.Equal("paymentMemos[0]." + name, InvalidInputAssertions.ReadField(await Patch(f, 400, key, invalid)));
            }
        }
        else
        {
            Assert.Equal("paymentMemos", InvalidInputAssertions.ReadField(await Raw(f, 400, "{}", key)));
            Assert.Equal("paymentMemos[0]", InvalidInputAssertions.ReadField(await Raw(f, 400, "{\"paymentMemos\":[null]}", key)));
            Assert.Null(InvalidInputAssertions.ReadField(await Raw(f, 400, "{\"paymentMemos\":[{\"memo\":null,\"memo\":null}]}", key)));
            var unknown = row.DeepClone().AsObject();
            unknown["unknown"] = true;
            Assert.Null(InvalidInputAssertions.ReadField(await Patch(f, 400, key, unknown)));
            Assert.Equal("extra", InvalidInputAssertions.ReadField(await Raw(f, 400, Body(row), key, Path(f) + "?extra=1")));
            Assert.Equal("Idempotency-Key", InvalidInputAssertions.ReadField(await Raw(f, 400, Body(row))));
            Assert.Equal("paymentMemos", InvalidInputAssertions.ReadField(await Patch(f, 400, Guid.NewGuid())));
            await Patch(f, 422, key); // 配列件数は同一性が異なる再送より後で検証。
            f.Role("Viewer");
            await Raw(f, 403, "{");
            await Raw(f, 404, "{", path: $"/ledgers/{Guid.NewGuid()}/payment-memos");
        }
        Assert.Equal(before, State(f));
    }
}
