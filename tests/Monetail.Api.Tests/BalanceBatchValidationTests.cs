using System.Net.Http.Json;
using System.Text;
using System.Text.Json.Nodes;
using Xunit;

namespace Monetail.Api.Tests;

public sealed partial class BalanceBatchTests
{
    private static async Task<(int Status, JsonObject? Problem)> Patch(RecordApiFixture f, string body,
        string? key, string? path = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Patch, path ?? Path(f))
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json")
        };
        if (key is not null)
            request.Headers.TryAddWithoutValidation("Idempotency-Key", key);
        using var response = await f.Client.SendAsync(request);
        return ((int)response.StatusCode, response.Content.Headers.ContentType?.MediaType == "application/problem+json" ?
            await response.Content.ReadFromJsonAsync<JsonObject>() : null);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public async Task BodyShapeAndAllSevenRequiredKeysAreCheckedBeforeReplay(int group)
    {
        await using var f = await RecordApiFixture.Create();
        var key = Guid.NewGuid();
        var row = Row(f.Payment);
        await Send(f, key, 204, row);
        string Json(JsonObject r) => "{\"balances\":[" + r.ToJsonString() + "]}";
        var cases = new List<(string Json, string? Field, string? Path)>();
        void Invalid(string json, string? field, string? path = null) => cases.Add((json, field, path));
        var snapshot = f.App.Database.Snapshot(["ledger_balances", "operation_requests"]);
        Invalid("[]", null);
        Invalid("{}", "balances");
        Invalid("{\"balances\":null}", "balances");
        Invalid("{\"balances\":[0]}", "balances[0]");
        Invalid("{\"balances\":[{\"memo\":null,\"memo\":null}]}", null);
        var extra = row.DeepClone().AsObject();
        extra["extra"] = false;
        Invalid(Json(extra), null);
        Invalid(Json(row), "unused", Path(f) + "?unused=1");
        foreach (var name in row.Select(kv => kv.Key))
        {
            var item = row.DeepClone().AsObject();
            item.Remove(name);
            Invalid(Json(item), "balances[0]." + name);
        }
        foreach (var (name, value) in new (string, JsonNode?)[]
        {
            ("balanceId", Guid.Empty.ToString("D")), ("paymentMethodId", null), ("revision", 42),
            ("date", "2026-02-29"), ("date", "2026-1-01"), ("balance", 2), ("valuationAmount", true),
            ("memo", 10), ("balance", "9223372036854775808"), ("valuationAmount", "-9223372036854775809"),
            ("balance", "3\0"), ("balance", " 3"), ("balance", "1,000"), ("balance", "2.5"),
            ("balance", "1e1"), ("balance", "１")
        })
        {
            var item = row.DeepClone().AsObject();
            item[name] = value;
            Invalid(Json(item), "balances[0]." + name);
        }
        var pair = row.DeepClone().AsObject();
        pair["balanceId"] = Guid.NewGuid().ToString("D");
        Invalid(Json(pair), "balances[0].revision");
        pair["balanceId"] = null;
        pair["revision"] = Guid.NewGuid().ToString("D");
        Invalid(Json(pair), "balances[0].balanceId");
        // 共有書込枠を変更せず、各ホストの要求を20回以下に分ける。
        foreach (var (json, field, path) in cases.Chunk(9).ElementAt(group))
        {
            var actual = await Patch(f, json, $"\"{key:D}\"", path);
            Assert.Equal(400, actual.Status);
            Assert.Equal(field, InvalidInputAssertions.ReadField(actual.Problem));
        }
        Assert.Equal(snapshot, f.App.Database.Snapshot(["ledger_balances", "operation_requests"]));
    }

    [Fact]
    public async Task MissingKeyAndEmptyArrayFollowBasicAuthorizationAndReplayPrecedence()
    {
        await using var f = await RecordApiFixture.Create();
        var row = Row(f.Payment);
        var key = Guid.NewGuid();
        await Send(f, key, 204, row);
        var snapshot = f.App.Database.Snapshot(["ledger_balances", "operation_requests"]);
        var wrongKey = await Patch(f, "{\"balances\":[" + row.ToJsonString() + "]}", null);
        Assert.Equal(400, wrongKey.Status);
        Assert.Equal("Idempotency-Key", InvalidInputAssertions.ReadField(wrongKey.Problem));
        Assert.Equal(422, (await Patch(f, "{\"balances\":[]}", $"\"{key:D}\"")).Status);
        Assert.Equal("balances", InvalidInputAssertions.ReadField(await Send(f, Guid.NewGuid(), 400)));
        Assert.Equal(snapshot, f.App.Database.Snapshot(["ledger_balances", "operation_requests"]));
        f.Role("Viewer");
        Assert.Equal(403, (await Patch(f, "bad", null)).Status);
        Assert.Equal(404, (await Patch(f, "bad", null, $"/ledgers/{Guid.NewGuid()}/balances")).Status);
    }

    [Fact]
    public async Task InvalidReferenceTargetAndDuplicateIdUseDistinctValidationStages()
    {
        await using var f = await RecordApiFixture.Create();
        var a = Row(f.Payment);
        await Send(f, Guid.NewGuid(), 204, a);
        var row = Assert.Single(await Stored(f));
        Identify(a, row);
        var b = Row(Guid.NewGuid().ToString("D"), "50");
        var before = f.App.Database.Snapshot(["ledger_balances", "operation_requests"]);
        a["revision"] = Guid.NewGuid().ToString("D");
        Assert.Equal("balances[1].balanceId", InvalidInputAssertions.ReadField(await Send(f, Guid.NewGuid(), 400, a, a)));
        Conflict(await Send(f, Guid.NewGuid(), 409, b, a), "revision_conflict", "balances[1].revision");
        Identify(a, row);
        Assert.Equal("balances[1].paymentMethodId", InvalidInputAssertions.ReadField(await Send(f, Guid.NewGuid(), 400, a, b)));
        b["balanceId"] = Guid.NewGuid().ToString("D");
        b["revision"] = Guid.NewGuid().ToString("D");
        await Send(f, Guid.NewGuid(), 404, a, b);
        foreach (var (table, id) in new[] { ("ledger_people", f.Owner), ("ledger_payment_methods", f.Payment) })
        {
            var uuid = AuthDatabaseFixture.DbUuid(id);
            f.App.Database.Execute($"UPDATE {table} SET valid_to='2026-11-10' WHERE id='{uuid}'");
            a["date"] = "2026-11-11";
            Assert.Equal("balances[0].paymentMethodId", InvalidInputAssertions.ReadField(await Send(f, Guid.NewGuid(), 400, a)));
            f.App.Database.Execute($"UPDATE {table} SET valid_to=NULL WHERE id='{uuid}'");
        }
        Assert.Equal(before, f.App.Database.Snapshot(["ledger_balances", "operation_requests"]));
    }

    [Fact]
    public async Task ParallelWritesReplayOnceAndCompareOnlyTheEditedRow()
    {
        await using var f = await RecordApiFixture.Create();
        async Task<(int Status, JsonObject? Problem)> Write(Guid key, JsonObject row) =>
            await Patch(f, "{\"balances\":[" + row.ToJsonString() + "]}", $"\"{key:D}\"");
        var a = Row(f.Payment);
        var b = Row(f.OtherPayment);
        var key = Guid.NewGuid();
        var replay = await Task.WhenAll(Write(key, a), Write(key, a));
        Assert.All(replay, r => Assert.Equal(204, r.Status));
        var competing = await Task.WhenAll(Write(Guid.NewGuid(), b), Write(Guid.NewGuid(), b));
        Assert.Equal(new[] {204, 409}, competing.Select(r => r.Status).Order().ToArray());
        Conflict(competing.Single(r => r.Status == 409).Problem, "duplicate_balance", "balances[0]");
        var saved = await Stored(f);
        Identify(a, saved.Single(r => r.PaymentMethodId == Guid.Parse(f.Payment)));
        Identify(b, saved.Single(r => r.PaymentMethodId == Guid.Parse(f.OtherPayment)));
        a["balance"] = "10";
        b["balance"] = "20";
        var independent = await Task.WhenAll(Write(Guid.NewGuid(), a), Write(Guid.NewGuid(), b));
        Assert.All(independent, r => Assert.Equal(204, r.Status));
        Identify(a, (await Stored(f)).Single(r => r.PaymentMethodId == Guid.Parse(f.Payment)));
        a["balance"] = "30";
        var simultaneous = await Task.WhenAll(Write(Guid.NewGuid(), a), Write(Guid.NewGuid(), a));
        Assert.Equal(new[] {204, 409}, simultaneous.Select(r => r.Status).Order().ToArray());
        Conflict(simultaneous.Single(r => r.Status == 409).Problem, "revision_conflict", "balances[0].revision");
        Assert.Equal(5L, f.App.Database.Scalar("SELECT COUNT(*) FROM operation_requests WHERE operation_type='balance.batch'"));
    }
}
