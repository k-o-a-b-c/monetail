using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Xunit;
using static Monetail.Api.Tests.AuthDatabaseFixture;

namespace Monetail.Api.Tests;

public sealed partial class PaymentMethodApiTests
{
    private static string PaymentId(JsonElement row) => row.GetProperty("paymentMethodId").GetString()!;
    private static Task<JsonElement> Order(Fixture f, string[] ids, string? revision = null, int status = 200, string? owner = null) =>
        f.Call("PUT", new { ownerPersonId = owner ?? f.Owner, revision = revision ?? f.OwnerVersion(owner), paymentMethodIds = ids }, status, "/order");

    [Fact]
    public async Task OrderRenumbersAllDatesAndKeepsOtherVersionsIndependent()
    {
        await using var f = await Fixture.Create();
        var first = await f.Payment("現金"); var second = await f.Payment("カード");
        await f.Call("PATCH", new { revision = Revision(first), validTo = "2000-01-01" }, suffix: Path(first));
        await f.Call("POST", new { requestId = Guid.NewGuid(), ownerPersonId = f.Other, name = "他人" }, 201);
        f.App.Database.Execute($"UPDATE ledger_payment_methods SET display_order=display_order+7 WHERE owner_person_id='{DbUuid(f.Owner)}'");
        f.App.Database.Execute($"UPDATE ledger_payment_methods SET display_order=9 WHERE owner_person_id='{DbUuid(f.Other)}'");
        var before = f.OwnerVersion(); var other = f.OwnerVersion(f.Other);
        var personData = f.App.Database.Scalar("SELECT group_concat(revision || ':' || payment_order_revision) FROM ledger_people WHERE id='" + DbUuid(f.Other) + "'");
        var personRevision = f.App.Database.Scalar($"SELECT revision FROM ledger_people WHERE id='{DbUuid(f.Owner)}'");
        var peopleOrder = f.App.Database.Scalar($"SELECT people_order_revision FROM ledgers WHERE id='{DbUuid(f.Ledger)}'");
        var paymentData = f.App.Database.Scalar("SELECT group_concat(id || ':' || revision || ':' || name || ':' || coalesce(valid_to,'')) FROM ledger_payment_methods");
        var result = await Order(f, [PaymentId(second), PaymentId(first)]);
        var rows = result.GetProperty("paymentMethods").EnumerateArray().Where(r => r.GetProperty("ownerPersonId").GetString() == f.Owner).ToArray();
        Assert.Equal(new[] { PaymentId(second), PaymentId(first) }, rows.Select(PaymentId));
        Assert.Equal(new[] { 0, 1 }, rows.Select(r => r.GetProperty("displayOrder").GetInt32()));
        Assert.Equal("2000-01-01", rows[1].GetProperty("validTo").GetString());
        Assert.NotEqual(before, f.OwnerVersion()); Assert.Equal(other, f.OwnerVersion(f.Other));
        Assert.Equal(9, result.GetProperty("paymentMethods").EnumerateArray().Single(r => r.GetProperty("ownerPersonId").GetString() == f.Other).GetProperty("displayOrder").GetInt32());
        Assert.Equal(personRevision, f.App.Database.Scalar($"SELECT revision FROM ledger_people WHERE id='{DbUuid(f.Owner)}'"));
        Assert.Equal(peopleOrder, f.App.Database.Scalar($"SELECT people_order_revision FROM ledgers WHERE id='{DbUuid(f.Ledger)}'"));
        Assert.Equal(personData, f.App.Database.Scalar("SELECT group_concat(revision || ':' || payment_order_revision) FROM ledger_people WHERE id='" + DbUuid(f.Other) + "'"));
        Assert.Equal(paymentData, f.App.Database.Scalar("SELECT group_concat(id || ':' || revision || ':' || name || ':' || coalesce(valid_to,'')) FROM ledger_payment_methods"));
        Assert.Equal(f.OwnerVersion(), result.GetProperty("ownerOrderRevisions").EnumerateArray().Single(p => p.GetProperty("ownerPersonId").GetString() == f.Owner).GetProperty("orderRevision").GetString());
    }

    [Theory]
    [InlineData("Admin", false, 200)] [InlineData("Editor", true, 200)]
    [InlineData("Editor", false, 403)] [InlineData("Viewer", true, 403)]
    public async Task OrderPermissions(string role, bool own, int status)
    {
        await using var f = await Fixture.Create(); var row = await f.Payment(); f.Role(role, own); var before = f.Snapshot();
        await Order(f, [PaymentId(row)], status: status);
        if (status != 200) Assert.Equal(before, f.Snapshot());
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(1, false)]
    [InlineData(3, false)]
    [InlineData(3, true)]
    public async Task OrderSameSequenceIncludingEmptyPreservesPositionsAndEveryVersion(int count, bool ties)
    {
        await using var f = await Fixture.Create();
        for (var i = 0; i < count; i++)
            await f.Payment("方法" + i);

        var position = ties ? "7" : "display_order * 2 + 7";
        f.App.Database.Execute($"UPDATE ledger_payment_methods SET display_order={position} WHERE owner_person_id='{DbUuid(f.Owner)}'");
        var state = await f.Call("GET");
        var ids = state.GetProperty("paymentMethods").EnumerateArray().Select(PaymentId).ToArray();
        Assert.Equal(count, ids.Length);
        var before = f.Snapshot();
        var version = f.OwnerVersion();

        await Order(f, ids, version);
        Assert.Equal(before, f.Snapshot());

        var stale = await Order(f, ids, Guid.NewGuid().ToString("N"), 409);
        AssertOrderLatest(stale, f.Owner, version, ids);
        Assert.Equal(before, f.Snapshot());
    }

    [Theory]
    [InlineData("duplicate")] [InlineData("normalizedDuplicate")] [InlineData("missing")]
    [InlineData("otherOwner")] [InlineData("otherLedger")] [InlineData("unknown")]
    [InlineData("uuid")] [InlineData("emptyUuid")] [InlineData("number")]
    [InlineData("null")] [InlineData("object")] [InlineData("absent")]
    public async Task OrderRejectsInvalidFullCollectionWithoutWrites(string kind)
    {
        await using var f = await Fixture.Create(); var first = await f.Payment(); var second = await f.Payment("カード");
        var a = PaymentId(first); var b = PaymentId(second); var revision = f.OwnerVersion();
        var other = await f.Call("POST", new { requestId = Guid.NewGuid(), ownerPersonId = f.Other, name = "他人" }, 201);
        var foreign = Guid.NewGuid().ToString("N");
        if (kind == "otherLedger")
        {
            var ledger = (await Send(f.Client, "POST", "/ledgers", new { requestId = Guid.NewGuid(), name = "別家計簿" }, 201)).GetProperty("ledgerId").GetString();
            var people = await Send(f.Client, "POST", $"/ledgers/{ledger}/people", new { requestId = Guid.NewGuid(), name = "別人物" }, 201);
            var person = people.GetProperty("people")[0].GetProperty("personId").GetString();
            foreign = (await Send(f.Client, "POST", $"/ledgers/{ledger}/payment-methods", new { requestId = Guid.NewGuid(), ownerPersonId = person, name = "別方法" }, 201)).GetProperty("paymentMethodId").GetString()!;
        }
        object? ids = kind switch {
            "duplicate" => new[] { a, a }, "normalizedDuplicate" => new[] { a, Guid.Parse(a).ToString("D").ToUpperInvariant() },
            "missing" => new[] { a }, "otherOwner" => new[] { a, other.GetProperty("paymentMethodId").GetString() },
            "otherLedger" => new[] { a, foreign }, "unknown" => new[] { a, Guid.NewGuid().ToString() },
            "uuid" => new[] { a, "bad" }, "emptyUuid" => new[] { a, Guid.Empty.ToString() }, "number" => new object[] { a, 1 },
            "null" => null, "object" => new { a, b }, _ => new[] { a, b }
        };
        var before = f.Snapshot();
        object input = kind == "absent" ? new { ownerPersonId = f.Owner, revision } : new { ownerPersonId = f.Owner, revision, paymentMethodIds = ids };
        var result = await f.Call("PUT", input, 400, "/order"); Assert.Equal("invalid_input", result.GetProperty("code").GetString()); Assert.Equal(before, f.Snapshot());
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task OrderUnknownOrForeignOwnerIsNotFound(bool foreign)
    {
        await using var f = await Fixture.Create(); var owner = Guid.NewGuid().ToString();
        if (foreign)
        {
            var ledger = (await Send(f.Client, "POST", "/ledgers", new { requestId = Guid.NewGuid(), name = "別" }, 201)).GetProperty("ledgerId").GetString();
            owner = (await Send(f.Client, "POST", $"/ledgers/{ledger}/people", new { requestId = Guid.NewGuid(), name = "別人" }, 201)).GetProperty("people")[0].GetProperty("personId").GetString()!;
        }
        var before = f.Snapshot(); await Order(f, [], Guid.NewGuid().ToString(), 404, owner); Assert.Equal(before, f.Snapshot());
    }

    [Fact]
    public async Task OrderStaleVersionReturnsOnlyTargetLatestIncludingExpiredAndAddedRows()
    {
        await using var f = await Fixture.Create(); var first = await f.Payment(); var old = f.OwnerVersion(); var second = await f.Payment("追加");
        await f.Call("POST", new { requestId = Guid.NewGuid(), ownerPersonId = f.Other, name = "応答に含めない他人物" }, 201);
        var current = await f.Call("PATCH", new { revision = Revision(first), validTo = "2000-01-01" }, suffix: Path(first));
        var expected = current.GetProperty("paymentMethods").EnumerateArray().Where(r => r.GetProperty("ownerPersonId").GetString() == f.Owner).Select(r => r.GetRawText()).ToArray();
        var before = f.Snapshot(); var conflict = await Order(f, [PaymentId(first)], old, 409);
        AssertOrderLatest(conflict, f.Owner, f.OwnerVersion(), [PaymentId(first), PaymentId(second)]);
        Assert.Equal(expected, conflict.GetProperty("latest").GetProperty("paymentMethods").EnumerateArray().Select(r => r.GetRawText()));
        Assert.Equal(before, f.Snapshot());
    }

    [Fact]
    public async Task OrderConcurrentOldVersionOnlyOneSucceeds()
    {
        await using var f = await Fixture.Create();
        var a = PaymentId(await f.Payment());
        var b = PaymentId(await f.Payment("カード"));
        var c = PaymentId(await f.Payment("電子マネー"));
        var revision = f.OwnerVersion();
        var inputs = new[] { new[] { a, c, b }, new[] { b, a, c } };
        var responses = await Task.WhenAll(inputs.Select(ids => f.Client.PutBusinessAsync(f.Root + "/order", new { ownerPersonId = f.Owner, revision, paymentMethodIds = ids })));
        try
        {
            Assert.Single(responses, r => r.StatusCode == HttpStatusCode.OK); Assert.Single(responses, r => r.StatusCode == HttpStatusCode.Conflict);
            var winner = Array.FindIndex(responses, r => r.StatusCode == HttpStatusCode.OK);
            var conflict = await responses[1 - winner].Content.ReadFromJsonAsync<JsonElement>();
            AssertOrderLatest(conflict, f.Owner, f.OwnerVersion(), inputs[winner]);
            var rows = (await f.Call("GET")).GetProperty("paymentMethods").EnumerateArray().ToArray();
            Assert.Equal(inputs[winner], rows.Select(PaymentId));
        }
        finally { foreach (var response in responses) response.Dispose(); }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task OrderSerializesWithCompositionChangeForTheSameOwner(bool add)
    {
        await using var f = await Fixture.Create();
        var first = await f.Payment();
        var a = PaymentId(first);
        var b = PaymentId(await f.Payment("カード"));
        var c = PaymentId(await f.Payment("電子マネー"));
        var revision = f.OwnerVersion();
        var otherVersion = f.OwnerVersion(f.Other);
        var order = f.Client.PutBusinessAsync(f.Root + "/order", new { ownerPersonId = f.Owner, revision, paymentMethodIds = new[] { c, a, b } });
        var composition = add
            ? f.Call("POST", new { requestId = Guid.NewGuid(), ownerPersonId = f.Owner, name = "銀行" }, 201)
            : f.Call("DELETE", new { revision = Revision(first) }, suffix: Path(first));
        var updated = await composition;
        using var ordered = await order;
        Assert.True(ordered.StatusCode is HttpStatusCode.OK or HttpStatusCode.Conflict);
        var reordered = ordered.StatusCode == HttpStatusCode.OK;
        var state = await f.Call("GET");
        var actual = state.GetProperty("paymentMethods").EnumerateArray().Select(PaymentId).ToArray();
        if (add)
        {
            var added = updated.GetProperty("paymentMethodId").GetString()!;
            Assert.Equal(reordered ? new[] { c, a, b, added } : new[] { a, b, c, added }, actual);
        }
        else
        {
            Assert.Equal(reordered ? new[] { c, b } : new[] { b, c }, actual);
        }
        Assert.NotEqual(revision, f.OwnerVersion());
        Assert.Equal(otherVersion, f.OwnerVersion(f.Other));
        await Order(f, actual, revision, 409);
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public async Task OrderAndCompositionRespectTheFirstCommittedRequest(bool add, bool orderFirst)
    {
        await using var f = await Fixture.Create();
        var first = await f.Payment();
        var second = await f.Payment("カード");
        var third = await f.Payment("電子マネー");
        var a = PaymentId(first);
        var b = PaymentId(second);
        var c = PaymentId(third);
        var createdOther = await f.Call("POST", new { requestId = Guid.NewGuid(), ownerPersonId = f.Other, name = "他の人の口座" }, 201);
        var otherId = createdOther.GetProperty("paymentMethodId").GetString()!;
        var other = createdOther.GetProperty("paymentMethods").EnumerateArray().Single(row => PaymentId(row) == otherId);
        var revision = f.OwnerVersion();
        var otherVersion = f.OwnerVersion(f.Other);

        if (orderFirst)
        {
            await Order(f, [c, a, b], revision);
            Assert.NotEqual(revision, f.OwnerVersion());
        }

        var beforeComposition = f.OwnerVersion();
        var composition = add
            ? await f.Call("POST", new { requestId = Guid.NewGuid(), ownerPersonId = f.Owner, name = "銀行" }, 201)
            : await f.Call("DELETE", new { revision = Revision(first) }, suffix: Path(first));
        Assert.NotEqual(beforeComposition, f.OwnerVersion());
        var desired = orderFirst ? new[] { c, a, b } : new[] { a, b, c };
        var expected = add
            ? desired.Append(composition.GetProperty("paymentMethodId").GetString()!).ToArray()
            : desired.Where(id => id != a).ToArray();

        if (!orderFirst)
        {
            var beforeRejectedOrder = f.Snapshot();
            var conflict = await Order(f, [c, a, b], revision, 409);
            AssertOrderLatest(conflict, f.Owner, f.OwnerVersion(), expected);
            Assert.Equal(beforeRejectedOrder, f.Snapshot());
        }

        var rows = (await f.Call("GET")).GetProperty("paymentMethods").EnumerateArray().ToArray();
        var own = rows.Where(row => PaymentId(row) != otherId).ToArray();
        Assert.Equal(expected, own.Select(PaymentId));
        var positions = add ? new[] { 0, 1, 2, 3 } : orderFirst ? new[] { 0, 2 } : new[] { 1, 2 };
        Assert.Equal(positions, own.Select(row => row.GetProperty("displayOrder").GetInt32()));
        foreach (var prior in new[] { first, second, third }.Where(row => add || PaymentId(row) != a))
            Assert.Equal(Revision(prior), Revision(own.Single(row => PaymentId(row) == PaymentId(prior))));

        Assert.Equal(other.GetRawText(), rows.Single(row => PaymentId(row) == otherId).GetRawText());
        Assert.Equal(otherVersion, f.OwnerVersion(f.Other));
    }

    [Fact]
    public async Task OrderDbConditionRejectsWriteEvenWhenLoadedVersionMatched()
    {
        await using var f = await Fixture.Create();
        var a = PaymentId(await f.Payment());
        var b = PaymentId(await f.Payment("カード"));
        f.App.Database.Execute("CREATE TRIGGER stop_order BEFORE UPDATE OF payment_order_revision ON ledger_people BEGIN SELECT RAISE(IGNORE); END");
        var before = f.Snapshot();
        var result = await Order(f, [b, a], status: 409);
        AssertOrderLatest(result, f.Owner, f.OwnerVersion(), [a, b]);
        Assert.Equal(before, f.Snapshot());
    }

    [Fact]
    public async Task OrderFailureDuringSecondRowRollsBackEarlierRowAndVersion()
    {
        await using var f = await Fixture.Create(); var a = PaymentId(await f.Payment()); var b = PaymentId(await f.Payment("カード"));
        f.App.Database.Execute("CREATE TABLE test_order_writes(value INTEGER); CREATE TRIGGER fail_order BEFORE UPDATE OF display_order ON ledger_payment_methods BEGIN INSERT INTO test_order_writes VALUES(1); SELECT CASE WHEN (SELECT COUNT(*) FROM test_order_writes)=2 THEN RAISE(ABORT,'synthetic') END; END");
        var before = f.Snapshot(); await Order(f, [b, a], status: 503); Assert.Equal(before, f.Snapshot());
    }

    [Theory]
    [InlineData("role")] [InlineData("person")] [InlineData("session")] [InlineData("membership")]
    public async Task OrderFinalAuthorizationRecheckRollsBackChanges(string change)
    {
        await using var f = await Fixture.Create(); var a = PaymentId(await f.Payment()); var b = PaymentId(await f.Payment("カード")); f.Role("Editor", true);
        var mutation = change switch { "role" => "UPDATE ledger_members SET role='Viewer'", "person" => $"UPDATE ledger_members SET person_id='{DbUuid(f.Other)}'", "session" => "UPDATE auth_sessions SET revoked_at_utc=created_at_utc", _ => "DELETE FROM ledger_members" };
        f.App.Database.Execute($"CREATE TRIGGER change_actor AFTER UPDATE OF payment_order_revision ON ledger_people BEGIN {mutation}; END");
        var before = f.Snapshot(); await Order(f, [b, a], status: change == "session" ? 401 : change == "membership" ? 404 : 403); Assert.Equal(before, f.Snapshot());
    }

    [Theory]
    [InlineData("anonymous", 401)] [InlineData("csrf", 400)] [InlineData("origin", 403)] [InlineData("notMember", 404)]
    public async Task OrderAuthenticationBoundaryDoesNotWrite(string kind, int status)
    {
        await using var f = await Fixture.Create(); using var anonymous = f.App.Client();
        var revision = f.OwnerVersion(); var client = kind == "anonymous" ? anonymous : f.Client;
        if (kind == "csrf") client.DefaultRequestHeaders.Remove("X-CSRF-TOKEN");
        if (kind == "origin") client.DefaultRequestHeaders.Add("Sec-Fetch-Site", "cross-site");
        if (kind == "notMember") f.App.Database.Execute("DELETE FROM ledger_members");
        var before = f.Snapshot(); using var response = await client.PutBusinessAsync(f.Root + "/order", new { ownerPersonId = f.Owner, revision, paymentMethodIds = Array.Empty<string>() });
        Assert.Equal((HttpStatusCode)status, response.StatusCode); Assert.Equal(before, f.Snapshot());
    }

    [Fact]
    public async Task OrderEditorCannotReorderAnotherMappedPerson()
    {
        await using var f = await Fixture.Create(); var row = await f.Payment();
        f.Role("Editor", false); f.App.Database.Execute($"UPDATE ledger_members SET person_id='{DbUuid(f.Other)}' WHERE ledger_id='{DbUuid(f.Ledger)}'");
        var before = f.Snapshot(); var result = await Order(f, [PaymentId(row)], status: 403);
        Assert.Equal(JsonValueKind.Null, result.GetProperty("latest").ValueKind); Assert.Equal(before, f.Snapshot());
    }

    [Fact]
    public async Task OrderDifferentOwnersCanSaveWithIndependentVersions()
    {
        await using var f = await Fixture.Create(); var a = PaymentId(await f.Payment()); var b = PaymentId(await f.Payment("カード"));
        var otherIds = new List<string>();
        foreach (var name in new[] { "他の現金", "他のカード" })
            otherIds.Add((await f.Call("POST", new { requestId = Guid.NewGuid(), ownerPersonId = f.Other, name }, 201)).GetProperty("paymentMethodId").GetString()!);
        var ownVersion = f.OwnerVersion(); var otherVersion = f.OwnerVersion(f.Other);
        await Task.WhenAll(Order(f, [b, a], ownVersion), Order(f, otherIds.AsEnumerable().Reverse().ToArray(), otherVersion, owner: f.Other));
        Assert.NotEqual(ownVersion, f.OwnerVersion()); Assert.NotEqual(otherVersion, f.OwnerVersion(f.Other));
        var rows = (await f.Call("GET")).GetProperty("paymentMethods").EnumerateArray().ToArray();
        Assert.Equal(new[] { b, a }, rows.Where(r => r.GetProperty("ownerPersonId").GetString() == f.Owner).Select(PaymentId));
        Assert.Equal(otherIds.AsEnumerable().Reverse(), rows.Where(r => r.GetProperty("ownerPersonId").GetString() == f.Other).Select(PaymentId));
    }

    [Theory]
    [InlineData("owner")] [InlineData("revision")] [InlineData("extra")]
    public async Task OrderRejectsInvalidEnvelope(string kind)
    {
        await using var f = await Fixture.Create(); var before = f.Snapshot();
        object input = kind switch {
            "owner" => new { ownerPersonId = "bad", revision = f.OwnerVersion(), paymentMethodIds = Array.Empty<string>() },
            "revision" => new { ownerPersonId = f.Owner, revision = "bad", paymentMethodIds = Array.Empty<string>() },
            _ => new { ownerPersonId = f.Owner, revision = f.OwnerVersion(), paymentMethodIds = Array.Empty<string>(), displayOrder = 0 }
        };
        await f.Call("PUT", input, 400, "/order"); Assert.Equal(before, f.Snapshot());
    }

    private static void AssertOrderLatest(JsonElement result, string owner, string revision, string[] ids)
    {
        Assert.Equal("revision_conflict", result.GetProperty("code").GetString()); var latest = result.GetProperty("latest");
        Assert.Equal(owner, latest.GetProperty("ownerPersonId").GetString()); Assert.Equal(revision, latest.GetProperty("orderRevision").GetString());
        Assert.Equal(new[] { "orderRevision", "ownerPersonId", "paymentMethods" },
            latest.EnumerateObject().Select(property => property.Name).Order(StringComparer.Ordinal));
        var rows = latest.GetProperty("paymentMethods").EnumerateArray().ToArray();
        Assert.Equal(ids, rows.Select(PaymentId));
        Assert.All(rows, row => { Assert.Equal(owner, row.GetProperty("ownerPersonId").GetString());
            Assert.False(string.IsNullOrWhiteSpace(row.GetProperty("name").GetString()));
            Assert.True(Guid.TryParse(Revision(row), out _));
            Assert.True(row.GetProperty("displayOrder").GetInt32() >= 0);
            Assert.True(row.TryGetProperty("validFrom", out _)); Assert.True(row.TryGetProperty("validTo", out _)); });
    }
}
