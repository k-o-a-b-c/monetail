using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Security.Cryptography;
using System.Text.Json;
using System.Data.Common;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Monetail.Api.Features.Monetail.Ledgers;
using Monetail.Api.Persistence;
using Xunit;
using static Monetail.Api.Tests.AuthDatabaseFixture;

namespace Monetail.Api.Tests;

/// <summary>実HTTPと隔離SQLiteで、人物・参加者・招待の権限と保存の原子性を確認する。</summary>
public sealed class LedgerManagementTests
{
    [Theory]
    [InlineData("Viewer", true)]
    [InlineData("Viewer", false)]
    public async Task ManagementWriteParticipationAndBasicRolePrecedeMalformedJson(string role, bool member)
    {
        await using var f = await RecordApiFixture.Create();
        if (member)
            f.Role(role);
        else
            f.App.Database.Execute("DELETE FROM ledger_members");
        var root = $"/ledgers/{f.Ledger}";
        var before = f.Snapshot();
        foreach (var (method, target) in new[]
        {
            (HttpMethod.Post, "/categories"),
            (HttpMethod.Put, "/categories/order"),
            (HttpMethod.Patch, $"/categories/{f.Category}"),
            (HttpMethod.Post, "/payment-methods"),
            (HttpMethod.Put, "/payment-methods/order"),
            (HttpMethod.Patch, $"/payment-methods/{f.Payment}"),
            (HttpMethod.Post, "/people"),
            (HttpMethod.Put, "/people/order"),
            (HttpMethod.Patch, $"/people/{f.Other}"),
            (HttpMethod.Patch, $"/members/{f.App.UserId}"),
            (HttpMethod.Post, "/invitations")
        })
        {
            using var request = new HttpRequestMessage(method, root + target)
            {
                Content = new StringContent("{", Encoding.UTF8, "application/json")
            };
            using var response = await f.Client.SendAsync(request);
            var expected = !member ? 404 : target == $"/people/{f.Other}" ? 400 : 403;
            Assert.Equal(expected, (int)response.StatusCode);
            if (expected == 404) await NotFoundAssertions.AssertResponseAsync(response);
            if (expected == 403) await ForbiddenAssertions.AssertResponseAsync(response);
            Assert.Equal(before, f.Snapshot());
        }
    }

    [Theory]
    [InlineData("people", "personIds", "people")]
    [InlineData("categories", "categoryIds", "categories")]
    [InlineData("payment-methods", "paymentMethodIds", "paymentMethods")]
    public async Task MasterOrderChecksInputBeforeVersionAndFullSetAfterVersion(string resource, string field, string collection)
    {
        await using var f = await RecordApiFixture.Create();
        var path = $"/ledgers/{f.Ledger}/{resource}";
        var state = await Call(f.Client, "GET", path);
        var payment = resource == "payment-methods";
        var revision = payment
            ? state.GetProperty("ownerOrderRevisions").EnumerateArray().Single(r => r.GetProperty("ownerPersonId").GetString() == f.Owner).GetProperty("orderRevision").GetGuid()
            : state.GetProperty("orderRevision").GetGuid();
        var rows = state.GetProperty(collection).EnumerateArray()
            .Where(r => !payment || r.GetProperty("ownerPersonId").GetString() == f.Owner)
            .ToArray();
        Assert.NotEmpty(rows);
        var before = f.Snapshot();
        var stale = Guid.NewGuid();
        async Task<JsonElement> Put(Guid version, object ids, HttpStatusCode expected)
        {
            var body = new Dictionary<string, object> { ["revision"] = version, [field] = ids };
            if (payment)
                body["ownerPersonId"] = f.Owner;
            var result = await Call(f.Client, "PUT", path + "/order", body, expected);
            Assert.Equal(before, f.Snapshot());
            return result;
        }

        // 表記が違っても同じUUIDなので、現在の集合に含まれない場合も重複が版より先になる。
        const string duplicate = "abcdef00-abcd-4abc-89ab-abcdefabcdef";
        foreach (var invalid in new object[]
        {
            "not an array", new[] { 1 }, new[] { stale.ToString("N") }, new[] { Guid.Empty },
            new[] { duplicate, duplicate.ToUpperInvariant() }
        })
        {
            var problem = await Put(stale, invalid, HttpStatusCode.BadRequest);
            Assert.Equal(field, InvalidInputAssertions.ReadField(problem));
        }

        // 型・重複は正しいが現在の集合と異なる。不足・余分とも比較は版照合の後。
        foreach (var different in new[] { Array.Empty<Guid>(), new[] { Guid.NewGuid() } })
        {
            var conflict = await Put(stale, different, HttpStatusCode.Conflict);
            RecordRevisionAssertions.Check(conflict);
            Assert.True(JsonElement.DeepEquals(state, await Call(f.Client, "GET", path)));

            var problem = await Put(revision, different, HttpStatusCode.BadRequest);
            Assert.Equal(field, InvalidInputAssertions.ReadField(problem));
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PaymentOrderChecksFormatBeforeOwnerAndDuplicatesAfterOwner(bool otherOwner)
    {
        await using var f = await RecordApiFixture.Create();
        var owner = otherOwner ? f.Other : Guid.NewGuid().ToString("D");
        if (otherOwner)
            f.Role("Editor", f.Owner);
        var path = $"/ledgers/{f.Ledger}/payment-methods/order";
        var before = f.Snapshot();
        async Task<JsonElement> Put(object version, object[] ids, HttpStatusCode status)
        {
            var result = await Call(f.Client, "PUT", path, new { ownerPersonId = owner, revision = version, paymentMethodIds = ids }, status);
            Assert.Equal(before, f.Snapshot());
            return result;
        }

        var stale = Guid.NewGuid();
        object[] duplicates = [f.Payment, f.Payment];
        var invalidVersion = await Put(0, duplicates, HttpStatusCode.BadRequest);
        Assert.Equal("revision", InvalidInputAssertions.ReadField(invalidVersion));
        // 重複の後の不正要素まで読み切ってから個別認可・対象存在を判断する。
        var invalidItem = await Put(stale, [.. duplicates, 1], HttpStatusCode.BadRequest);
        Assert.Equal("paymentMethodIds", InvalidInputAssertions.ReadField(invalidItem));
        await Put(stale, duplicates, otherOwner ? HttpStatusCode.Forbidden : HttpStatusCode.NotFound);
    }

    [Theory]
    [InlineData(401)]
    [InlineData(403)]
    [InlineData(404)]
    public async Task ManagementAuthorizationPrecedesJsonKeysAndCharset(int expected)
    {
        await using var f = await RecordApiFixture.Create();
        if (expected == 403)
            f.Role("Viewer");
        else if (expected == 404)
            f.App.Database.Execute("DELETE FROM ledger_members");
        using var anonymous = f.App.Client();
        var client = expected == 401 ? anonymous : f.Client;
        var path = $"/ledgers/{f.Ledger}/people";
        var before = f.Snapshot();
        foreach (var (json, charset) in new[] { ("{", "utf-8"), ("{\"unknown\":true}", "utf-8"), ("{}", "utf-16") })
        {
            using var content = new ByteArrayContent(Encoding.UTF8.GetBytes(json));
            content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/json") { CharSet = charset };
            using var response = await client.PostAsync(path, content);
            Assert.Equal(expected, (int)response.StatusCode);
            if (expected == 404) await NotFoundAssertions.AssertResponseAsync(response);
            if (expected == 403) await ForbiddenAssertions.AssertResponseAsync(response);
            Assert.Equal(before, f.Snapshot());
        }
    }

    [Fact]
    public async Task GeneralForbiddenDoesNotDiscloseOperationOrPermissionData()
    {
        await using var f = await RecordApiFixture.Create();
        f.Role("Viewer");
        var root = $"/ledgers/{Guid.Parse(f.Ledger):D}";
        var before = f.Snapshot();
        using var reference = await f.Client.GetAsync(root + "/invitations");
        await ForbiddenAssertions.AssertResponseAsync(reference);
        var problem = await reference.Content.ReadAsStringAsync();
        foreach (var path in new[]
        {
            "/members", "/transfers/autofill?name=transfer"
        })
        {
            using var response = await f.Client.GetAsync(root + path);
            await ForbiddenAssertions.AssertResponseAsync(response);
            Assert.Equal(problem, await response.Content.ReadAsStringAsync());
        }
        // 一覧・家計簿個別GETはViewerにも許可される。
        foreach (var path in new[] { "", "/people", "/categories", "/payment-methods" })
        {
            using var response = await f.Client.GetAsync(root + path);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }
        Assert.Equal(before, f.Snapshot());
    }

    [Fact]
    public async Task BusinessReadNotFoundDoesNotDistinguishParticipationOrTargetExistence()
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var owner = await LoginAsync(app);
        var ledger = Guid.Parse(await LedgerAsync(owner)).ToString("D");
        var guestAccount = await app.AddAccountAsync();
        using var guest = await LoginAsync(app, guestAccount);
        var missingLedger = Guid.NewGuid().ToString("D");
        var missingTarget = Guid.NewGuid().ToString("D");
        var before = app.Database.Snapshot(app.Database.Tables());

        using var reference = await guest.GetAsync($"/ledgers/{missingLedger}");
        await NotFoundAssertions.AssertResponseAsync(reference);
        var problem = await reference.Content.ReadAsStringAsync();
        foreach (var path in new[]
        {
            "", "/categories", "/payment-methods", "/people", "/members",
            "/invitations", "/receipts?month=all", $"/receipts/{missingTarget}",
            $"/receipts?month=all&focusReceiptId={missingTarget}", "/receipts/suggestions?kind=shopName",
            "/receipts/autofill?shopName=shop", "/transfers?month=all", $"/transfers/{missingTarget}",
            $"/transfers?month=all&focusTransferId={missingTarget}", "/transfers/suggestions?q=transfer",
            "/transfers/autofill?name=transfer"
        })
        {
            foreach (var id in new[] { ledger, missingLedger })
            {
                using var response = await guest.GetAsync($"/ledgers/{id}{path}");
                await NotFoundAssertions.AssertResponseAsync(response);
                Assert.Equal(problem, await response.Content.ReadAsStringAsync());
            }
        }

        foreach (var path in new[]
        {
            $"/receipts/{missingTarget}", $"/transfers/{missingTarget}",
            $"/receipts?month=all&focusReceiptId={missingTarget}",
            $"/transfers?month=all&focusTransferId={missingTarget}"
        })
        {
            using var response = await owner.GetAsync($"/ledgers/{ledger}{path}");
            await NotFoundAssertions.AssertResponseAsync(response);
            Assert.Equal(problem, await response.Content.ReadAsStringAsync());
        }
        Assert.Equal(before, app.Database.Snapshot(app.Database.Tables()));
    }

    [Fact]
    public async Task PersonReplaySurvivesRenameAndDeletionWithoutRecreation()
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var client = await LoginAsync(app);
        var id = await LedgerAsync(client);
        var requestId = Guid.NewGuid();
        var input = new { requestId, name = "  \r父\u2029  ", validFrom = "2026-04-01", validTo = (string?)null };
        var first = await Call(client, "POST", $"/ledgers/{id}/people", input, HttpStatusCode.Created);
        var person = first.GetProperty("people")[0];
        Assert.Equal("父", person.GetProperty("name").GetString());
        Assert.Equal("2026-04-01", person.GetProperty("validFrom").GetString());
        var key = person.GetProperty("personId").GetString();
        var changed = await Call(client, "PATCH", $"/ledgers/{id}/people/{key}", new { revision = Revision(person), name = "お父さん" });
        var replay = await Call(client, "POST", $"/ledgers/{id}/people", input with { name = "父" });
        Assert.Single(replay.GetProperty("people").EnumerateArray());
        Assert.Equal("お父さん", replay.GetProperty("people")[0].GetProperty("name").GetString());
        await Call(client, "POST", $"/ledgers/{id}/people", new { requestId, name = "別内容" }, (HttpStatusCode)422);
        await Call(client, "DELETE", $"/ledgers/{id}/people/{key}", new { revision = Revision(changed.GetProperty("people")[0]) });
        var deleted = await Call(client, "POST", $"/ledgers/{id}/people", input, HttpStatusCode.Conflict);
        MasterConflictAssertions.AssertBody(deleted, "created_result_deleted");
        Assert.Equal(0L, app.Database.Scalar("SELECT COUNT(*) FROM ledger_people"));
        Assert.Equal(2L, app.Database.Scalar("SELECT COUNT(*) FROM operation_requests"));
    }

    [Fact]
    public async Task PersonAppendAllowsLastPositionAndReplayButRejectsNewCreationAtCapacity()
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var client = await LoginAsync(app);
        var ledger = await LedgerAsync(client);
        var path = $"/ledgers/{ledger}/people";
        await PersonAsync(client, ledger, "最初");
        app.Database.Execute($"UPDATE ledger_people SET display_order={int.MaxValue - 1} WHERE ledger_id='{DbUuid(ledger)}'");

        var input = new { requestId = Guid.NewGuid(), name = "末尾" };
        var created = await Call(client, "POST", path, input, HttpStatusCode.Created);
        Assert.Equal(int.MaxValue, StoredPersonOrder(app, ledger, created.GetProperty("people")[1]));
        var before = app.Database.Snapshot(app.Database.Tables());

        using var refused = await client.PostBusinessAsync(path, new { requestId = Guid.NewGuid(), name = "上限超過" });
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        Assert.Equal("application/problem+json", refused.Content.Headers.ContentType?.MediaType);
        Assert.Null(InvalidInputAssertions.ReadField(await refused.Content.ReadFromJsonAsync<JsonElement>()));
        Assert.Equal(before, app.Database.Snapshot(app.Database.Tables()));

        var replay = await Call(client, "POST", path, input);
        Assert.True(JsonElement.DeepEquals(created, replay));
        Assert.Equal(before, app.Database.Snapshot(app.Database.Tables()));
    }

    [Theory]
    [InlineData("empty")]
    [InlineData("long")]
    [InlineData("surrogate")]
    [InlineData("date")]
    [InlineData("period")]
    [InlineData("unknown")]
    public async Task InvalidPersonInputDoesNotWrite(string invalid)
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var client = await LoginAsync(app);
        var id = await LedgerAsync(client);
        var before = app.Database.Snapshot(app.Database.Tables());
        object input = invalid switch
        {
            "empty" => new { requestId = Guid.NewGuid(), name = " \t　 " },
            "long" => new { requestId = Guid.NewGuid(), name = new string('あ', 101) },
            "surrogate" => new { requestId = Guid.NewGuid(), name = string.Concat(Enumerable.Repeat("😀", 51)) },
            "date" => new { requestId = Guid.NewGuid(), name = "父", validFrom = "2026-02-30" },
            "period" => new { requestId = Guid.NewGuid(), name = "父", validFrom = "2026-10-01", validTo = "2026-09-30" },
            _ => new { requestId = Guid.NewGuid(), name = "父", authUserId = app.UserId }
        };
        var result = await Call(client, "POST", $"/ledgers/{id}/people", input, HttpStatusCode.BadRequest);
        InvalidInputAssertions.ReadField(result);
        Assert.Equal(before, app.Database.Snapshot(app.Database.Tables()));
    }

    [Fact]
    public async Task NameComparisonIsExactAndLengthUsesUtf16()
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var client = await LoginAsync(app);
        var id = await LedgerAsync(client);
        foreach (var name in new[] { "A", "a", "Ａ", "é", "e\u0301", new string('あ', 100), string.Concat(Enumerable.Repeat("😀", 50)) })
            await PersonAsync(client, id, name);
        var before = app.Database.Snapshot(app.Database.Tables());
        var duplicate = await Call(client, "POST", $"/ledgers/{id}/people", new { requestId = Guid.NewGuid(), name = " A " }, HttpStatusCode.Conflict);
        MasterConflictAssertions.AssertBody(duplicate, "duplicate_name");
        var people = (await Call(client, "GET", $"/ledgers/{id}/people")).GetProperty("people");
        var other = people.EnumerateArray().Single(row => row.GetProperty("name").GetString() == "a");
        var renamed = await Call(client, "PATCH", $"/ledgers/{id}/people/{other.GetProperty("personId").GetString()}",
            new { revision = Revision(other), name = " A " }, HttpStatusCode.Conflict);
        MasterConflictAssertions.AssertBody(renamed, "duplicate_name");
        Assert.Equal(before, app.Database.Snapshot(app.Database.Tables()));
        Assert.Equal(7L, app.Database.Scalar("SELECT COUNT(*) FROM ledger_people"));
    }

    [Fact]
    public async Task ConcurrentPersonCreatesWithSameNameLeaveOneSuccessRecord()
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var client = await LoginAsync(app);
        var id = await LedgerAsync(client);
        var path = $"/ledgers/{id}/people";
        var responses = await Task.WhenAll(
            client.PostBusinessAsync(path, new { requestId = Guid.NewGuid(), name = "本人" }),
            client.PostBusinessAsync(path, new { requestId = Guid.NewGuid(), name = "本人" }));
        try
        {
            Assert.Single(responses, response => response.StatusCode == HttpStatusCode.Created);
            var duplicate = Assert.Single(responses, response => response.StatusCode == HttpStatusCode.Conflict);
            await MasterConflictAssertions.AssertResponseAsync(duplicate, "duplicate_name");
            Assert.Equal(1L, app.Database.Scalar("SELECT COUNT(*) FROM ledger_people"));
            Assert.Equal(1L, app.Database.Scalar("SELECT COUNT(*) FROM operation_requests WHERE operation_type='person.create'"));
        }
        finally
        {
            foreach (var response in responses) response.Dispose();
        }
    }

    [Theory]
    [InlineData("Viewer")]
    [InlineData("Editor")]
    public async Task MembersReadEveryoneButCanOnlyRenameTheirOwnPerson(string role)
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var owner = await LoginAsync(app);
        var id = await LedgerAsync(owner);
        var me = await PersonAsync(owner, id, "子");
        var other = await PersonAsync(owner, id, "父");
        var account = await app.AddAccountAsync();
        AddMember(app, id, account.UserId, role, me.GetProperty("personId").GetString());
        using var member = await LoginAsync(app, account);
        var people = await Call(member, "GET", $"/ledgers/{id}/people");
        Assert.Equal(2, people.GetProperty("people").GetArrayLength());
        var ledger = await Call(member, "GET", $"/ledgers/{id}");
        Assert.Equal(role, ledger.GetProperty("role").GetString());
        Assert.Equal(me.GetProperty("personId").GetString(), ledger.GetProperty("myPersonId").GetString());
        var ownPath = $"/ledgers/{id}/people/{me.GetProperty("personId").GetString()}";
        var renamed = await Call(member, "PATCH", ownPath, new { revision = Revision(me), name = "本人の新しい名前" });
        var latest = renamed.GetProperty("people").EnumerateArray().Single(row => row.GetProperty("personId").GetString() == me.GetProperty("personId").GetString());
        await Call(member, "PATCH", ownPath, new { revision = Revision(latest), validFrom = (string?)null }, HttpStatusCode.Forbidden);
        await Call(member, "PATCH", $"/ledgers/{id}/people/{other.GetProperty("personId").GetString()}", new { revision = Revision(other), name = "他人" }, HttpStatusCode.Forbidden);
        await Call(member, "POST", $"/ledgers/{id}/people", new { requestId = Guid.NewGuid(), name = "追加" }, HttpStatusCode.Forbidden);
        await Call(member, "GET", $"/ledgers/{id}/members", expected: HttpStatusCode.Forbidden);
        await Call(member, "GET", $"/ledgers/{id}/invitations", expected: HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task GlobalAdminDoesNotBypassLedgerMembership()
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var owner = await LoginAsync(app, await app.AddAccountAsync());
        var id = await LedgerAsync(owner);
        using var outsider = await LoginAsync(app);
        foreach (var suffix in new[] { "people", "members", "invitations" })
            await Call(outsider, "GET", $"/ledgers/{id}/{suffix}", expected: HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task LinkedPersonCannotBeDeletedUntilExplicitlyUnlinked()
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var owner = await LoginAsync(app);
        var id = await LedgerAsync(owner);
        var person = await PersonAsync(owner, id, "父");
        var member = Member(await Call(owner, "GET", $"/ledgers/{id}/members"), app.UserId);
        var linked = await Call(owner, "PATCH", $"/ledgers/{id}/members/{app.UserId}", new { revision = Revision(member), personId = person.GetProperty("personId").GetString() });
        var before = app.Database.Snapshot(app.Database.Tables());
        var refused = await Call(owner, "DELETE", $"/ledgers/{id}/people/{person.GetProperty("personId").GetString()}", new { revision = Revision(person) }, HttpStatusCode.Conflict);
        MasterConflictAssertions.AssertBody(refused, "referenced");
        Assert.Equal(before, app.Database.Snapshot(app.Database.Tables()));
        await Call(owner, "PATCH", $"/ledgers/{id}/members/{app.UserId}", new { revision = Revision(Member(linked, app.UserId)), personId = (string?)null });
        var deleted = await Call(owner, "DELETE", $"/ledgers/{id}/people/{person.GetProperty("personId").GetString()}", new { revision = Revision(person) });
        Assert.Empty(deleted.GetProperty("people").EnumerateArray());
        Assert.Equal(1L, app.Database.Scalar("SELECT COUNT(*) FROM ledger_members"));
    }

    [Fact]
    public async Task OrderHasItsOwnRevisionAndRejectsStaleOrIncompleteLists()
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var owner = await LoginAsync(app);
        var id = await LedgerAsync(owner);
        var first = await PersonAsync(owner, id, "父");
        var initial = await Call(owner, "GET", $"/ledgers/{id}/people");
        var second = await PersonAsync(owner, id, "母");
        var stale = await Call(owner, "PUT", $"/ledgers/{id}/people/order", new { revision = initial.GetProperty("orderRevision").GetString(), personIds = new[] { first.GetProperty("personId").GetString() } }, HttpStatusCode.Conflict);
        RecordRevisionAssertions.Check(stale);
        var current = await Call(owner, "GET", $"/ledgers/{id}/people");
        Assert.Equal(2, current.GetProperty("people").GetArrayLength());
        var revision = current.GetProperty("orderRevision").GetString();
        await Call(owner, "PUT", $"/ledgers/{id}/people/order", new { revision, personIds = new[] { first.GetProperty("personId").GetString(), first.GetProperty("personId").GetString() } }, HttpStatusCode.BadRequest);
        var renamed = await Call(owner, "PATCH", $"/ledgers/{id}/people/{first.GetProperty("personId").GetString()}", new { revision = Revision(first), name = "父親" });
        Assert.Equal(revision, renamed.GetProperty("orderRevision").GetString());
        var sorted = await Call(owner, "PUT", $"/ledgers/{id}/people/order", new { revision, personIds = new[] { second.GetProperty("personId").GetString(), first.GetProperty("personId").GetString() } });
        Assert.Equal("母", sorted.GetProperty("people")[0].GetProperty("name").GetString());
        Assert.Equal(Revision(second), Revision(sorted.GetProperty("people")[0]));
        Assert.Equal(Revision(renamed.GetProperty("people")[0]), Revision(sorted.GetProperty("people")[1]));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public async Task PersonCompositionAndOrderRespectTheFirstCommittedRequest(bool add, bool orderFirst)
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var owner = await LoginAsync(app);
        var id = await LedgerAsync(owner);
        var root = $"/ledgers/{id}/people";
        var first = await PersonAsync(owner, id, "父");
        var second = await PersonAsync(owner, id, "母");
        var third = await PersonAsync(owner, id, "子");
        var a = first.GetProperty("personId").GetString()!;
        var b = second.GetProperty("personId").GetString()!;
        var c = third.GetProperty("personId").GetString()!;
        var state = await Call(owner, "GET", root);
        var revision = state.GetProperty("orderRevision").GetString();
        var requested = new { revision, personIds = new[] { c, a, b } };

        if (orderFirst)
            await Call(owner, "PUT", root + "/order", requested);

        var added = add ? await PersonAsync(owner, id, "祖父") : default;
        if (!add)
            await Call(owner, "DELETE", root + "/" + a, new { revision = Revision(first) });

        if (!orderFirst)
        {
            var before = app.Database.Snapshot(app.Database.Tables());
            var conflict = await Call(owner, "PUT", root + "/order", requested, HttpStatusCode.Conflict);
            RecordRevisionAssertions.Check(conflict);
            Assert.Equal(new[] { b, c }, (await Call(owner, "GET", root)).GetProperty("people").EnumerateArray()
                .Select(row => row.GetProperty("personId").GetString()));
            Assert.Equal(before, app.Database.Snapshot(app.Database.Tables()));
        }

        var current = await Call(owner, "GET", root);
        Assert.NotEqual(revision, current.GetProperty("orderRevision").GetString());
        var rows = current.GetProperty("people").EnumerateArray().ToArray();
        var expected = add ? new[] { c, a, b, added.GetProperty("personId").GetString()! } : orderFirst ? new[] { c, b } : new[] { b, c };
        Assert.Equal(expected, rows.Select(row => row.GetProperty("personId").GetString()));
        Assert.Equal(add ? new[] { 0, 1, 2, 3 } : orderFirst ? new[] { 0, 2 } : new[] { 1, 2 },
            rows.Select(row => StoredPersonOrder(app, id, row)));
        Assert.Equal(Revision(second), Revision(rows.Single(row => row.GetProperty("personId").GetString() == b)));
        Assert.Equal(Revision(third), Revision(rows.Single(row => row.GetProperty("personId").GetString() == c)));
    }

    [Fact]
    public async Task PeopleWithTheSameStoredOrderUseIdOrderWithoutRenumberingOnSave()
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var client = await LoginAsync(app);
        var ledger = await LedgerAsync(client);
        var path = $"/ledgers/{ledger}/people";
        await PersonAsync(client, ledger, "乙");
        await PersonAsync(client, ledger, "甲");
        app.Database.Execute($"UPDATE ledger_people SET display_order=7 WHERE ledger_id='{DbUuid(ledger)}'");
        var current = await Call(client, "GET", path);
        var ids = current.GetProperty("people").EnumerateArray().Select(row => row.GetProperty("personId").GetString()!).ToArray();
        Assert.Equal(2, ids.Length);
        Assert.Equal(ids.Order(StringComparer.Ordinal), ids);

        var before = app.Database.Snapshot(app.Database.Tables());
        var saved = await Call(client, "PUT", path + "/order", new { revision = current.GetProperty("orderRevision").GetString(), personIds = ids });
        Assert.Equal(current.GetRawText(), saved.GetRawText());
        Assert.Equal(before, app.Database.Snapshot(app.Database.Tables()));
    }

    [Fact]
    public async Task SamePersonOrderPreservesRevisionEvenWhenEmptyOrDisplayOrdersHaveGaps()
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var owner = await LoginAsync(app);
        var id = await LedgerAsync(owner);
        var path = $"/ledgers/{id}/people/order";
        var empty = await Call(owner, "GET", $"/ledgers/{id}/people");
        var emptyRevision = empty.GetProperty("orderRevision").GetString();
        var emptySaved = await Call(owner, "PUT", path, new { revision = emptyRevision, personIds = Array.Empty<string>() });
        Assert.Equal(emptyRevision, emptySaved.GetProperty("orderRevision").GetString());

        var first = await PersonAsync(owner, id, "父");
        var middle = await PersonAsync(owner, id, "母");
        var last = await PersonAsync(owner, id, "子");
        var beforeDelete = await Call(owner, "GET", $"/ledgers/{id}/people");
        await Call(owner, "DELETE", $"/ledgers/{id}/people/{middle.GetProperty("personId").GetString()}",
            new { revision = Revision(middle) });
        var current = await Call(owner, "GET", $"/ledgers/{id}/people");
        var revision = current.GetProperty("orderRevision").GetString();
        var ids = new[] { first.GetProperty("personId").GetString(), last.GetProperty("personId").GetString() };
        Assert.Equal(2, current.GetProperty("people").GetArrayLength());
        Assert.Equal(2, StoredPersonOrder(app, id, current.GetProperty("people")[1]));
        Assert.NotEqual(beforeDelete.GetProperty("orderRevision").GetString(), revision);

        var snapshot = app.Database.Snapshot(app.Database.Tables());
        var unchanged = await Call(owner, "PUT", path, new { revision, personIds = ids });
        Assert.Equal(revision, unchanged.GetProperty("orderRevision").GetString());
        Assert.Equal(snapshot, app.Database.Snapshot(app.Database.Tables()));

        var reversed = ids.Reverse().ToArray();
        var changed = await Call(owner, "PUT", path, new { revision, personIds = reversed });
        var changedRevision = changed.GetProperty("orderRevision").GetString();
        Assert.NotEqual(revision, changedRevision);
        Assert.Equal(last.GetProperty("personId").GetString(), changed.GetProperty("people")[0].GetProperty("personId").GetString());

        var repeated = await Call(owner, "PUT", path, new { revision = changedRevision, personIds = reversed });
        Assert.Equal(changedRevision, repeated.GetProperty("orderRevision").GetString());

        var stale = await Call(owner, "PUT", path, new { revision, personIds = reversed }, HttpStatusCode.Conflict);
        RecordRevisionAssertions.Check(stale);
        Assert.Equal(changedRevision, (await Call(owner, "GET", path[..^"/order".Length])).GetProperty("orderRevision").GetString());
    }

    [Fact]
    public async Task PersonConflictOmitsLatestAndNullClearsOnlyTheSpecifiedDate()
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var owner = await LoginAsync(app);
        var id = await LedgerAsync(owner);
        var initial = await Call(owner, "POST", $"/ledgers/{id}/people", new { requestId = Guid.NewGuid(), name = "父", validFrom = "2026-04-01", validTo = "2026-09-30" }, HttpStatusCode.Created);
        var person = initial.GetProperty("people")[0];
        var path = $"/ledgers/{id}/people/{person.GetProperty("personId").GetString()}";
        var updated = await Call(owner, "PATCH", path, new { revision = Revision(person), name = "父親" });
        var conflict = await Call(owner, "PATCH", path, new { revision = Revision(person), validFrom = (string?)null }, HttpStatusCode.Conflict);
        RecordRevisionAssertions.Check(conflict);
        var latest = (await Call(owner, "GET", $"/ledgers/{id}/people")).GetProperty("people")[0];
        Assert.Equal("父親", latest.GetProperty("name").GetString());
        Assert.Equal("2026-04-01", latest.GetProperty("validFrom").GetString());
        Assert.Equal("2026-09-30", latest.GetProperty("validTo").GetString());
        var cleared = await Call(owner, "PATCH", path, new { revision = Revision(updated.GetProperty("people")[0]), validFrom = (string?)null });
        Assert.Equal(JsonValueKind.Null, cleared.GetProperty("people")[0].GetProperty("validFrom").ValueKind);
        Assert.Equal("2026-09-30", cleared.GetProperty("people")[0].GetProperty("validTo").GetString());
    }

    [Fact]
    public async Task MemberReadUpdateAndExclusionReturnTheSameOrderedListContract()
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var owner = await LoginAsync(app);
        var ledger = await LedgerAsync(owner);
        var path = $"/ledgers/{ledger}/members";
        foreach (var name in new[] { "甲", "乙", "丙" })
            await PersonAsync(owner, ledger, name);
        var people = (await Call(owner, "GET", $"/ledgers/{ledger}/people")).GetProperty("people")
            .EnumerateArray().Select(row => row.GetProperty("personId").GetString()!).Order(StringComparer.Ordinal).ToArray();
        app.Database.Execute($"UPDATE ledger_people SET display_order=CASE WHEN id='{DbUuid(people[2])}' THEN 0 ELSE 1 END WHERE ledger_id='{DbUuid(ledger)}'");

        // 対応済みでは人物順が加入日時・アカウント順より優先。未対応は加入日時、その同値はアカウント順。
        var ids = new List<string>();
        for (var n = 1; n <= 6; n++)
        {
            var account = await app.AddAccountAsync($"00000000-0000-4000-8000-{n:D12}");
            ids.Add(account.UserId);
        }
        AddMember(app, ledger, ids[0], personId: people[1]);
        AddMember(app, ledger, ids[1], personId: people[0]);
        AddMember(app, ledger, ids[2], personId: people[2]);
        foreach (var accountId in ids.Skip(3).Reverse())
            AddMember(app, ledger, accountId);
        app.Database.Execute($"UPDATE ledger_members SET joined_at_utc='2026-10-02' WHERE ledger_id='{DbUuid(ledger)}' AND auth_user_id IN ('{ids[1]}','{ids[3]}')");

        var expected = new[] { app.UserId, ids[2], ids[1], ids[0], ids[4], ids[5], ids[3] };
        var list = await Call(owner, "GET", path);
        AssertList(list, expected);
        Assert.Equal(JsonValueKind.Null, Member(list, ids[4]).GetProperty("personId").ValueKind);
        Assert.Equal(Guid.Parse(people[0]).ToString("D"), Member(list, ids[1]).GetProperty("personId").GetString());

        var target = path + "/" + ids[1];
        var changed = await Call(owner, "PATCH", target, new { revision = Revision(Member(list, ids[1])), role = "Editor" });
        AssertList(changed, expected);
        Assert.Equal("Editor", Member(changed, ids[1]).GetProperty("role").GetString());
        var excluded = await Call(owner, "DELETE", target, new { revision = Revision(Member(changed, ids[1])) });
        AssertList(excluded, expected.Where(id => id != ids[1]));

        static void AssertList(JsonElement result, IEnumerable<string> expectedIds)
        {
            Assert.Equal("members", Assert.Single(result.EnumerateObject()).Name);
            var rows = result.GetProperty("members").EnumerateArray().ToArray();
            Assert.Equal(expectedIds.Select(id => id.ToLowerInvariant()), rows.Select(row => row.GetProperty("accountId").GetString()));
            foreach (var row in rows)
            {
                Assert.Equal(new[] { "accountId", "displayName", "personId", "revision", "role" },
                    row.EnumerateObject().Select(property => property.Name).Order(StringComparer.Ordinal));
                Assert.Equal(JsonValueKind.String, row.GetProperty("displayName").ValueKind);
                Assert.Equal(Guid.Parse(Revision(row)).ToString("D"), Revision(row));
            }
        }
    }

    [Fact]
    public async Task MemberConflictAndDuplicateAssignmentDoNotPartiallyChangeRole()
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var owner = await LoginAsync(app);
        var id = await LedgerAsync(owner);
        var person = await PersonAsync(owner, id, "子");
        var first = await app.AddAccountAsync();
        var second = await app.AddAccountAsync();
        AddMember(app, id, first.UserId); AddMember(app, id, second.UserId);
        var members = await Call(owner, "GET", $"/ledgers/{id}/members");
        var firstMember = Member(members, first.UserId);
        var firstPath = $"/ledgers/{id}/members/{first.UserId}";
        var unassigned = await Call(owner, "PATCH", firstPath, new { revision = Guid.NewGuid() }, HttpStatusCode.Conflict);
        RecordRevisionAssertions.Check(unassigned);
        Assert.Equal(JsonValueKind.Null, Member(await Call(owner, "GET", $"/ledgers/{id}/members"), first.UserId).GetProperty("personId").ValueKind);
        var changed = Member(await Call(owner, "PATCH", firstPath, new { revision = Revision(firstMember), role = "eDiToR", personId = person.GetProperty("personId").GetString() }), first.UserId);
        var saved = app.Database.Snapshot(app.Database.Tables());
        foreach (var method in new[] { "PATCH", "DELETE" })
        {
            var conflict = await Call(owner, method, firstPath, new { revision = Revision(firstMember) }, HttpStatusCode.Conflict);
            RecordRevisionAssertions.Check(conflict);
            var latest = Member(await Call(owner, "GET", $"/ledgers/{id}/members"), first.UserId);
            var keys = latest.EnumerateObject().Select(property => property.Name).Order().ToArray();
            Assert.Equal(new[] { "accountId", "displayName", "personId", "revision", "role" }, keys);
            Assert.Equal(first.UserId.ToLowerInvariant(), latest.GetProperty("accountId").GetString());
            Assert.Equal(changed.GetProperty("displayName").GetString(), latest.GetProperty("displayName").GetString());
            Assert.Equal("Editor", latest.GetProperty("role").GetString());
            Assert.Equal(Guid.Parse(person.GetProperty("personId").GetString()!).ToString("D"), latest.GetProperty("personId").GetString());
            Assert.Equal(Guid.Parse(Revision(changed)).ToString("D"), Revision(latest));
        }
        var rejected = await Call(owner, "PATCH", $"/ledgers/{id}/members/{second.UserId}", new { revision = Revision(Member(members, second.UserId)), role = "Admin", personId = person.GetProperty("personId").GetString() }, HttpStatusCode.Conflict);
        MasterConflictAssertions.AssertBody(rejected, "person_already_assigned", "personId");
        Assert.Equal(saved, app.Database.Snapshot(app.Database.Tables()));
        using var oldEdit = await owner.GetAsync($"/ledgers/{id}/members/{second.UserId}/edit");
        Assert.Equal(HttpStatusCode.NotFound, oldEdit.StatusCode);
    }

    [Theory]
    [InlineData("PATCH", false)]
    [InlineData("PATCH", true)]
    [InlineData("DELETE", false)]
    [InlineData("DELETE", true)]
    public async Task StaleMemberWriteRequiresCurrentAdminBeforeReturningLatest(string method, bool removed)
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var owner = await LoginAsync(app);
        var id = await LedgerAsync(owner);
        var account = await app.AddAccountAsync();
        AddMember(app, id, account.UserId, "Admin");
        using var other = await LoginAsync(app, account);
        var members = await Call(owner, "GET", $"/ledgers/{id}/members");
        var actor = Member(members, account.UserId);
        var actorPath = $"/ledgers/{id}/members/{account.UserId}";
        if (removed)
            await Call(owner, "DELETE", actorPath, new { revision = Revision(actor) });
        else
            await Call(owner, "PATCH", actorPath, new { revision = Revision(actor), role = "Viewer" });
        var before = app.Database.Snapshot(app.Database.Tables());
        var rejection = await Call(other, method, $"/ledgers/{id}/members/{app.UserId}", new { revision = Guid.NewGuid() },
            removed ? HttpStatusCode.NotFound : HttpStatusCode.Forbidden);
        Assert.False(rejection.TryGetProperty("latest", out var latest) && latest.ValueKind != JsonValueKind.Null);
        Assert.Equal(before, app.Database.Snapshot(app.Database.Tables()));
    }

    [Theory]
    [InlineData("N")]
    [InlineData("D")]
    [InlineData("B")]
    [InlineData("P")]
    public async Task MemberPathAndDeleteQueryUseGuidParsingRatherThanJsonGuidParsing(string format)
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var client = await LoginAsync(app);
        var ledger = await LedgerAsync(client);
        var other = await app.AddAccountAsync();
        AddMember(app, ledger, other.UserId);
        var root = $"/ledgers/{ledger}/members";
        var member = Member(await Call(client, "GET", root), other.UserId);
        var path = root + "/" + Guid.Parse(other.UserId).ToString(format).ToUpperInvariant();
        var before = app.Database.Snapshot(app.Database.Tables());
        var revision = Revision(member);
        var unchanged = await Call(client, "PATCH", path, new { revision = revision.ToUpperInvariant() });
        Assert.Equal(revision, Revision(Member(unchanged, other.UserId)));
        Assert.Equal(before, app.Database.Snapshot(app.Database.Tables()));
        var deleted = await Call(client, "DELETE", path, new { revision = Guid.Parse(revision).ToString(format).ToUpperInvariant() });
        Assert.Single(deleted.GetProperty("members").EnumerateArray());
        Assert.Equal(0L, app.Database.Scalar($"SELECT COUNT(*) FROM ledger_members WHERE auth_user_id='{other.UserId}'"));
    }

    [Theory]
    [InlineData("PATCH")]
    [InlineData("DELETE")]
    public async Task MemberMalformedPathDoesNotMatchButEmptyGuidReachesOperation(string method)
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var client = await LoginAsync(app);
        var ledger = await LedgerAsync(client);
        var root = $"/ledgers/{ledger}/members";
        var before = app.Database.Snapshot(app.Database.Tables());
        var input = new { revision = Guid.NewGuid() };
        using var invalid = BusinessRequest.Create(method, root + "/not-a-uuid", input);
        using var rejected = await client.SendAsync(invalid);
        Assert.Equal(HttpStatusCode.NotFound, rejected.StatusCode);
        Assert.NotEqual("application/problem+json", rejected.Content.Headers.ContentType?.MediaType);
        var missing = await Call(client, method, $"{root}/{Guid.Empty:D}", input, HttpStatusCode.NotFound);
        NotFoundAssertions.AssertBody(missing);
        Assert.Equal(before, app.Database.Snapshot(app.Database.Tables()));
        app.Database.Execute("UPDATE ledger_members SET role='Viewer'");
        var denied = await Call(client, method, $"{root}/{Guid.Empty:D}", input, HttpStatusCode.Forbidden);
        ForbiddenAssertions.AssertBody(denied);
    }

    [Fact]
    public async Task SelfDemotionAndSelfExclusionAreRejected()
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var owner = await LoginAsync(app);
        var id = await LedgerAsync(owner);
        var self = Member(await Call(owner, "GET", $"/ledgers/{id}/members"), app.UserId);
        var path = $"/ledgers/{id}/members/{app.UserId}";
        var before = app.Database.Snapshot(app.Database.Tables());
        var noChange = await Call(owner, "PATCH", path, new { revision = Revision(self), role = "aDmIn" });
        Assert.Equal(Revision(self), Revision(Member(noChange, app.UserId)));
        var stale = await Call(owner, "PATCH", path, new { revision = Guid.NewGuid(), role = "Viewer", personId = Guid.NewGuid() }, HttpStatusCode.Conflict);
        RecordRevisionAssertions.Check(stale);
        foreach (var (method, suffix, input, code) in new (string, string, object?, string)[]
        {
            ("PATCH", "", new { revision = Revision(self), role = "Viewer", personId = Guid.NewGuid() }, "self_role_change"),
            ("DELETE", "", new { revision = Revision(self) }, "self_exclusion"),
            ("DELETE", "", null, "self_exclusion"),
            ("DELETE", "?revision=bad&revision=bad&extra=1", null, "self_exclusion")
        })
        {
            using var request = BusinessRequest.Create(method, path + suffix, input);
            using var response = await owner.SendAsync(request);
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
            Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
            var problem = await response.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal("https://github.com/k-o-a-b-c/monetail/blob/main/docs/specs/api/common/errors.md#" + code,
                problem.GetProperty("type").GetString());
            Assert.Equal(403, problem.GetProperty("status").GetInt32());
            Assert.False(string.IsNullOrEmpty(problem.GetProperty("title").GetString()));
            Assert.False(string.IsNullOrEmpty(problem.GetProperty("detail").GetString()));
            foreach (var key in new[] { "permissions", "field", "latest", "errors", "code", "message" })
                Assert.False(problem.TryGetProperty(key, out _), key);
        }
        Assert.Equal(before, app.Database.Snapshot(app.Database.Tables()));
    }

    [Theory]
    [InlineData("PATCH")]
    [InlineData("DELETE")]
    public async Task UnknownMemberWriteQueryFollowsPermissionButPrecedesMissingTarget(string method)
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var owner = await LoginAsync(app);
        var ledger = await LedgerAsync(owner);
        var account = await app.AddAccountAsync();
        using var other = await LoginAsync(app, account);
        var path = $"/ledgers/{ledger}/members/{Guid.NewGuid():D}?extra=1";
        var revision = Guid.NewGuid();
        object? input = method == "PATCH" ? new { revision } : null;
        if (method == "DELETE")
            path += $"&revision={revision:D}";

        var before = app.Database.Snapshot();
        var invalid = await Call(owner, method, path, input, HttpStatusCode.BadRequest);
        Assert.Equal("extra", InvalidInputAssertions.ReadField(invalid));
        await Call(other, method, path, input, HttpStatusCode.NotFound);
        Assert.Equal(before, app.Database.Snapshot());

        AddMember(app, ledger, account.UserId, "Editor");
        before = app.Database.Snapshot();
        await Call(other, method, path, input, HttpStatusCode.Forbidden);
        Assert.Equal(before, app.Database.Snapshot());
    }

    [Theory]
    [InlineData("revision", null)]
    [InlineData("revision", "00000000-0000-0000-0000-000000000000")]
    [InlineData("role", "2")]
    [InlineData("role", " Admin")]
    [InlineData("role", "Admin,Editor")]
    [InlineData("role", "Unknown")]
    [InlineData("role", null)]
    [InlineData("personId", "00000000-0000-0000-0000-000000000000")]
    public async Task MemberPatchValidatesInputBeforeTargetAndRevision(string field, string? value)
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var owner = await LoginAsync(app);
        var id = await LedgerAsync(owner);
        var before = app.Database.Snapshot(app.Database.Tables());
        var input = new Dictionary<string, object?> { ["revision"] = Guid.NewGuid(), ["role"] = "Viewer", [field] = value };
        foreach (var target in new[] { app.UserId, Guid.NewGuid().ToString("D") })
        {
            var error = await Call(owner, "PATCH", $"/ledgers/{id}/members/{target}", input, HttpStatusCode.BadRequest);
            Assert.Equal(field, InvalidInputAssertions.ReadField(error));
        }
        Assert.Equal(before, app.Database.Snapshot(app.Database.Tables()));
    }

    [Theory]
    [InlineData("revision")]
    [InlineData("personId")]
    public async Task MemberJsonUuidMustBeAStringAndUseTheJsonGuidFormat(string field)
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var client = await LoginAsync(app);
        var ledger = await LedgerAsync(client);
        var path = $"/ledgers/{ledger}/members";
        var revision = Revision(Member(await Call(client, "GET", path), app.UserId));
        var before = app.Database.Snapshot(app.Database.Tables());
        foreach (var invalid in new object[] { 1, "", Guid.NewGuid().ToString("N"), Guid.NewGuid().ToString("B"), Guid.Empty })
        {
            var input = new Dictionary<string, object> { ["revision"] = revision, [field] = invalid };
            var error = await Call(client, "PATCH", path + "/" + app.UserId, input, HttpStatusCode.BadRequest);
            Assert.Equal(field, InvalidInputAssertions.ReadField(error));
        }
        Assert.Equal(before, app.Database.Snapshot(app.Database.Tables()));
    }

    [Fact]
    public async Task MissingOrForeignMemberPersonIsInputErrorOnlyAfterTargetAndRevisionMatch()
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var owner = await LoginAsync(app);
        var id = await LedgerAsync(owner);
        var other = await LedgerAsync(owner);
        var foreign = (await PersonAsync(owner, other, "別家計簿の人物")).GetProperty("personId").GetString();
        var account = await app.AddAccountAsync();
        AddMember(app, id, account.UserId);
        var member = Member(await Call(owner, "GET", $"/ledgers/{id}/members"), account.UserId);
        var before = app.Database.Snapshot(app.Database.Tables());
        var path = $"/ledgers/{id}/members";
        string? missingDetail = null;
        foreach (var personId in new[] { Guid.NewGuid().ToString("D"), foreign })
        {
            var input = new { revision = Revision(member), role = "Editor", personId };
            var error = await Call(owner, "PATCH", $"{path}/{account.UserId}", input, HttpStatusCode.BadRequest);
            Assert.Equal("personId", InvalidInputAssertions.ReadField(error));
            missingDetail ??= error.GetProperty("detail").GetString();
            Assert.Equal(missingDetail, error.GetProperty("detail").GetString());
            var missing = await Call(owner, "PATCH", $"{path}/{Guid.NewGuid():D}", input, HttpStatusCode.NotFound);
            NotFoundAssertions.AssertBody(missing);
            var stale = await Call(owner, "PATCH", $"{path}/{account.UserId}", input with { revision = Guid.NewGuid().ToString("D") }, HttpStatusCode.Conflict);
            RecordRevisionAssertions.Check(stale);
        }
        Assert.Equal(before, app.Database.Snapshot(app.Database.Tables()));
    }

    [Fact]
    public async Task InvitationQueriesAreRejectedWithoutChangingStateOrDisclosingSecrets()
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var owner = await LoginAsync(app);
        using var guest = await LoginAsync(app, await app.AddAccountAsync());
        using var anonymous = app.Client();
        var collection = $"/ledgers/{await LedgerAsync(owner)}/invitations";
        var issued = await Call(owner, "POST", collection, new { requestId = Guid.NewGuid() }, HttpStatusCode.Created);
        var cancel = $"{collection}/{issued.GetProperty("invitationId").GetGuid()}";
        var token = InviteToken(issued);
        var input = new { token };
        var before = app.Database.Snapshot();
        foreach (var (client, method, path, body) in new (HttpClient, string, string, object?)[]
        {
            (owner, "GET", collection, null),
            (owner, "POST", collection, new { requestId = Guid.NewGuid() }),
            (owner, "DELETE", cancel, null),
            (guest, "POST", "/ledger-invitations/preview", input),
            (guest, "POST", "/ledger-invitations/accept", input)
        })
        {
            using var anonymousRequest = BusinessRequest.Create(method, path + "?revision=value", body);
            using var unauthorized = await anonymous.SendAsync(anonymousRequest);
            Assert.Equal(HttpStatusCode.Unauthorized, unauthorized.StatusCode);
            foreach (var query in new[] { "?revision=private-value", "?revision", "?revision=", "?revision=private-value&revision=other-value", "?revision=private-value&REVISION=other-value" })
            {
                using var request = BusinessRequest.Create(method, path + query, body);
                using var response = await client.SendAsync(request);
                Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
                Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
                var problem = await response.Content.ReadFromJsonAsync<JsonElement>();
                var field = InvalidInputAssertions.ReadField(problem);
                Assert.Single(problem.GetProperty("errors").EnumerateObject());
                if (query.Contains("REVISION", StringComparison.Ordinal))
                    Assert.Contains(field, new[] { "revision", "REVISION" });
                else
                    Assert.Equal("revision", field);
                foreach (var name in new[] { "invitation", "invitations", "url", "token" })
                    Assert.False(problem.TryGetProperty(name, out _), name);
                foreach (var secret in new[] { "private-value", "other-value", token, issued.GetProperty("url").GetString()! })
                    Assert.DoesNotContain(secret, problem.GetRawText());
            }
        }
        Assert.Equal("valid", (await Call(guest, "POST", "/ledger-invitations/preview", input)).GetProperty("status").GetString());
        Assert.Equal(before, app.Database.Snapshot());

        Assert.Empty((await Call(owner, "DELETE", cancel)).GetProperty("invitations").EnumerateArray());
        var revoked = app.Database.Snapshot();
        Assert.Empty((await Call(owner, "DELETE", cancel)).GetProperty("invitations").EnumerateArray());
        Assert.Equal(revoked, app.Database.Snapshot());
    }

    [Fact]
    public async Task RevokeInvitationChecksAccessBeforeQueryAndQueryBeforeTarget()
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var owner = await LoginAsync(app);
        var id = await LedgerAsync(owner);
        var guestAccount = await app.AddAccountAsync();
        using var guest = await LoginAsync(app, guestAccount);
        var other = await LedgerAsync(guest);
        var foreign = (await Call(guest, "POST", $"/ledgers/{other}/invitations", new { requestId = Guid.NewGuid() }, HttpStatusCode.Created)).GetProperty("invitationId").GetGuid();
        var missing = Guid.NewGuid();
        var before = app.Database.Snapshot();
        foreach (var target in new[] { missing, foreign })
        {
            var problem = await Call(owner, "DELETE", $"/ledgers/{id}/invitations/{target}?revision=value", expected: HttpStatusCode.BadRequest);
            Assert.Equal("revision", InvalidInputAssertions.ReadField(problem));
        }
        foreach (var ledger in new[] { id, Guid.NewGuid().ToString("D") })
            await Call(guest, "DELETE", $"/ledgers/{ledger}/invitations/{missing}?revision=value", expected: HttpStatusCode.NotFound);
        Assert.Equal(before, app.Database.Snapshot());

        AddMember(app, id, guestAccount.UserId);
        foreach (var role in new[] { "Viewer", "Editor" })
        {
            app.Database.Execute($"UPDATE ledger_members SET role='{role}' WHERE ledger_id='{DbUuid(id)}' AND auth_user_id='{guestAccount.UserId}'");
            before = app.Database.Snapshot();
            await Call(guest, "DELETE", $"/ledgers/{id}/invitations/{missing}?revision=value", expected: HttpStatusCode.Forbidden);
            Assert.Equal(before, app.Database.Snapshot());
        }
    }

    [Theory]
    [InlineData("preview")]
    [InlineData("accept")]
    public async Task MissingInvitationTokenIsDistinctFromInvalidInput(string operation)
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var owner = await LoginAsync(app);
        var ledgerId = await LedgerAsync(owner);
        await Call(owner, "POST", $"/ledgers/{ledgerId}/invitations", new { requestId = Guid.NewGuid() }, HttpStatusCode.Created);
        // 大小文字・前後空白を変換しないことを固定のテストデータで検証する。
        var activeToken = "Aa" + new string('b', 41);
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(activeToken));
        app.Database.Execute($"UPDATE ledger_invitations SET token_hash=X'{Convert.ToHexString(hash)}'");
        using var guest = await LoginAsync(app, await app.AddAccountAsync());
        var before = app.Database.Snapshot(app.Database.Tables());
        var path = "/ledger-invitations/" + operation;
        using var anonymous = app.Client();
        using var unauthenticated = await anonymous.PostBusinessAsync(path, new { token = 123 });
        Assert.Equal(HttpStatusCode.Unauthorized, unauthenticated.StatusCode);
        Assert.DoesNotContain("invitation_invalid", await unauthenticated.Content.ReadAsStringAsync());
        foreach (var value in new[] { "", " ", "unmatched-invitation", activeToken.ToUpperInvariant(), " " + activeToken, activeToken + " " })
        {
            using var response = await guest.PostBusinessAsync(path, new { token = value });
            await AssertInvitationStateAsync(response, "invitation_invalid", activeToken, HttpStatusCode.NotFound);
            if (!string.IsNullOrWhiteSpace(value))
                Assert.DoesNotContain(value.Trim(), await response.Content.ReadAsStringAsync());
        }
        foreach (var input in new object[] { new { }, new { token = (string?)null }, new { token = 123 } })
        {
            using var response = await guest.PostBusinessAsync(path, input);
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
            Assert.Equal("token", InvalidInputAssertions.ReadField(await response.Content.ReadFromJsonAsync<JsonElement>()));
        }
        Assert.Equal("valid", (await Call(guest, "POST", "/ledger-invitations/preview", new { token = activeToken })).GetProperty("status").GetString());
        Assert.Equal(before, app.Database.Snapshot(app.Database.Tables()));
    }

    [Fact]
    public async Task InvitationReplayPreviewAcceptAndRejoinPreserveTheContract()
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var owner = await LoginAsync(app);
        var id = await LedgerAsync(owner);
        var requestId = Guid.NewGuid();
        var issued = await Call(owner, "POST", $"/ledgers/{id}/invitations", new { requestId }, HttpStatusCode.Created);
        var value = InviteToken(issued);
        var newId = issued.GetProperty("invitationId").GetGuid();
        Assert.Equal(newId.ToString("D"), issued.GetProperty("invitationId").GetString());
        Assert.Equal(LoginTestApp.Origin + "/ledger-invitation#token=" + value, issued.GetProperty("url").GetString());
        Assert.Matches("^[A-Za-z0-9_-]{43}$", value);
        Assert.Equal(32, Microsoft.AspNetCore.WebUtilities.WebEncoders.Base64UrlDecode(value).Length);
        AssertInvitationRows(issued, newId);
        var replay = await Call(owner, "POST", $"/ledgers/{id}/invitations", new { requestId });
        Assert.Equal(newId, replay.GetProperty("invitationId").GetGuid());
        Assert.Equal(JsonValueKind.Null, replay.GetProperty("url").ValueKind);
        AssertInvitationRows(replay, newId);
        Assert.DoesNotContain(value, replay.GetRawText());
        Assert.Equal(SHA256.HashData(Encoding.UTF8.GetBytes(value)), Assert.IsType<byte[]>(app.Database.Scalar("SELECT token_hash FROM ledger_invitations")));
        Assert.DoesNotContain(value, app.Database.Snapshot());
        var before = app.Database.Snapshot(app.Database.Tables());
        var ownPreview = await Call(owner, "POST", "/ledger-invitations/preview", new { token = value });
        Assert.Equal("already_member", ownPreview.GetProperty("status").GetString());
        Assert.Equal(id, ownPreview.GetProperty("ledgerId").GetString());
        var alreadyJoined = await Call(owner, "POST", "/ledger-invitations/accept", new { token = value });
        Assert.Equal(ownPreview.GetRawText(), alreadyJoined.GetRawText());
        Assert.Equal(before, app.Database.Snapshot(app.Database.Tables()));
        var account = await app.AddAccountAsync();
        using var guest = await LoginAsync(app, account);
        var preview = await Call(guest, "POST", "/ledger-invitations/preview", new { token = value });
        Assert.Equal("valid", preview.GetProperty("status").GetString());
        Assert.Equal(id, preview.GetProperty("ledgerId").GetString());
        var joined = await Call(guest, "POST", "/ledger-invitations/accept", new { token = value });
        Assert.Equal(id, joined.GetProperty("ledger").GetProperty("ledgerId").GetString());
        var revision = joined.GetProperty("ledger").GetProperty("revision");
        Assert.Equal(revision.GetGuid().ToString("D"), revision.GetString());
        Assert.Equal("Viewer", joined.GetProperty("ledger").GetProperty("role").GetString());
        Assert.Equal(JsonValueKind.Null, joined.GetProperty("ledger").GetProperty("myPersonId").ValueKind);
        Assert.Equal(DBNull.Value, app.Database.Scalar($"SELECT last_opened_ledger_id FROM ledger_account_state WHERE auth_user_id='{account.UserId}'"));
        var afterJoin = app.Database.Snapshot(app.Database.Tables());
        await AssertInactiveInvitationAsync(owner, guest, id, requestId, newId, value, "invitation_used");
        Assert.Equal(afterJoin, app.Database.Snapshot(app.Database.Tables()));
        var member = Member(await Call(owner, "GET", $"/ledgers/{id}/members"), account.UserId);
        await Call(owner, "DELETE", $"/ledgers/{id}/members/{account.UserId}", new { revision = Revision(member) });
        await Call(guest, "GET", $"/ledgers/{id}/people", expected: HttpStatusCode.NotFound);
        await Call(guest, "POST", "/ledger-invitations/accept", new { token = value }, HttpStatusCode.Conflict);
        var next = await Call(owner, "POST", $"/ledgers/{id}/invitations", new { requestId = Guid.NewGuid() }, HttpStatusCode.Created);
        await Call(guest, "POST", "/ledger-invitations/accept", new { token = InviteToken(next) });
        Assert.Equal("Viewer", app.Database.Scalar($"SELECT role FROM ledger_members WHERE auth_user_id='{account.UserId}'"));
        Assert.Null(app.Database.Scalar($"SELECT person_id FROM ledger_members WHERE auth_user_id='{account.UserId}'") as string);
    }

    [Fact]
    public async Task InvitationReplacementReturnsOnlyTheNewLinkAndReplaysTheCurrentList()
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var owner = await LoginAsync(app);
        var route = $"/ledgers/{await LedgerAsync(owner)}/invitations";
        var issueKey = Guid.NewGuid();
        var original = await Call(owner, "POST", route, new { requestId = issueKey }, HttpStatusCode.Created);
        var oldId = original.GetProperty("invitationId").GetGuid();
        var oldToken = InviteToken(original);
        var other = await Call(owner, "POST", route, new { requestId = Guid.NewGuid() }, HttpStatusCode.Created);
        var otherId = other.GetProperty("invitationId").GetGuid();
        var privateTables = app.Database.Tables().Except(new[] { "ledger_invitations", "operation_requests" }).ToArray();
        var protectedRows = app.Database.Snapshot(privateTables);

        app.Time.Advance(TimeSpan.FromSeconds(1));
        var requestId = Guid.NewGuid();
        var replacement = await Call(owner, "POST", route, new { requestId, replaceInvitationId = oldId }, HttpStatusCode.Created);
        var newId = replacement.GetProperty("invitationId").GetGuid();
        var newToken = InviteToken(replacement);
        Assert.NotEqual(oldId, newId);
        Assert.NotEqual(oldToken, newToken);
        Assert.DoesNotContain(oldToken, replacement.GetRawText());
        AssertInvitationRows(replacement, otherId, newId);
        Assert.Equal(protectedRows, app.Database.Snapshot(privateTables));
        using var revoked = await owner.PostBusinessAsync("/ledger-invitations/preview", new { token = oldToken });
        await AssertInvitationStateAsync(revoked, "invitation_revoked", oldToken);
        Assert.Equal("already_member", (await Call(owner, "POST", "/ledger-invitations/preview", new { token = newToken })).GetProperty("status").GetString());
        var current = await Call(owner, "DELETE", $"{route}/{otherId}");
        AssertInvitationRows(current, newId);
        var listed = await Call(owner, "GET", route);
        Assert.Equal(current.GetRawText(), listed.GetRawText());

        var before = app.Database.Snapshot();
        var replay = await Call(owner, "POST", route, new { requestId, replaceInvitationId = oldId.ToString("D").ToUpperInvariant() });
        Assert.Equal(newId, replay.GetProperty("invitationId").GetGuid());
        Assert.Equal(JsonValueKind.Null, replay.GetProperty("url").ValueKind);
        AssertInvitationRows(replay, newId);
        Assert.DoesNotContain(newToken, replay.GetRawText());
        Assert.DoesNotContain(oldToken, replay.GetRawText());
        foreach (var different in new object[]
        {
            new { requestId }, new { requestId, replaceInvitationId = otherId }, new { requestId = issueKey, replaceInvitationId = oldId }
        })
            Assert.Equal(BusinessRequest.ConflictType, (await Call(owner, "POST", route, different, (HttpStatusCode)422)).GetProperty("type").GetString());
        Assert.Equal(before, app.Database.Snapshot());
    }

    [Fact]
    public async Task InvitationReplayAndItsActiveListUseTheSameExpiryBoundary()
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var owner = await LoginAsync(app);
        var route = $"/ledgers/{await LedgerAsync(owner)}/invitations";
        var body = new { requestId = Guid.NewGuid() };
        var issued = await Call(owner, "POST", route, body, HttpStatusCode.Created);
        var expiry = issued.GetProperty("invitations")[0].GetProperty("expiresAtUtc").GetDateTimeOffset();
        var clock = new InvitationExpiryClock(expiry);
        // 業務判定の時計だけを進め、ログインセッションやHTTPの時計とは分離する。
        await using var factory = app.NewFactory().WithWebHostBuilder(builder => builder.ConfigureServices(services =>
            services.AddScoped(provider => ActivatorUtilities.CreateInstance<LedgerManagementService>(provider, clock))));
        using var retry = app.Client(factory);
        await app.LoginWithCsrfAsync(retry);
        var before = app.Database.Snapshot();
        var replay = await Call(retry, "POST", route, body);
        Assert.Equal(JsonValueKind.Null, replay.GetProperty("url").ValueKind);
        AssertInvitationRows(replay, issued.GetProperty("invitationId").GetGuid());
        using var expired = await retry.PostBusinessAsync(route, body);
        await AssertInvitationStateAsync(expired, "invitation_expired", InviteToken(issued));
        Assert.Equal(before, app.Database.Snapshot());
    }

    private sealed class InvitationExpiryClock(DateTimeOffset expiry) : TimeProvider
    {
        private int reads;
        public override DateTimeOffset GetUtcNow() => Interlocked.Increment(ref reads) == 1 ? expiry.AddTicks(-1) : expiry;
    }

    [Theory]
    [InlineData("ledger_invitations", "INSERT")]
    [InlineData("ledger_invitations", "UPDATE")]
    [InlineData("operation_requests", "INSERT")]
    public async Task ReplacementFailureDoesNotRevokeTheOriginalOrRecordANewSuccess(string table, string operation)
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var owner = await LoginAsync(app);
        var route = $"/ledgers/{await LedgerAsync(owner)}/invitations";
        var original = await Call(owner, "POST", route, new { requestId = Guid.NewGuid() }, HttpStatusCode.Created);
        var body = new { requestId = Guid.NewGuid(), replaceInvitationId = original.GetProperty("invitationId").GetGuid() };
        app.Database.Execute($"CREATE TRIGGER fail_replace BEFORE {operation} ON {table} BEGIN SELECT RAISE(ABORT,'synthetic-replacement'); END");
        var before = app.Database.Snapshot();
        StoreProblemAssertions.AssertInternalError(await Call(owner, "POST", route, body, HttpStatusCode.InternalServerError));
        Assert.Equal(before, app.Database.Snapshot());
        var preview = await Call(owner, "POST", "/ledger-invitations/preview", new { token = InviteToken(original) });
        Assert.Equal("already_member", preview.GetProperty("status").GetString());
        app.Database.Execute("DROP TRIGGER fail_replace");
        var result = await Call(owner, "POST", route, body, HttpStatusCode.Created);
        AssertInvitationRows(result, result.GetProperty("invitationId").GetGuid());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ConcurrentReplacementsCanOnlyInvalidateTheOriginalOnce(bool sameRequest)
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var owner = await LoginAsync(app);
        var route = $"/ledgers/{await LedgerAsync(owner)}/invitations";
        var original = await Call(owner, "POST", route, new { requestId = Guid.NewGuid() }, HttpStatusCode.Created);
        var replaceInvitationId = original.GetProperty("invitationId").GetGuid();
        var key = Guid.NewGuid();
        var requests = new[] { key, sameRequest ? key : Guid.NewGuid() };
        var responses = await Task.WhenAll(requests.Select(requestId => owner.PostBusinessAsync(route, new { requestId, replaceInvitationId })));
        try
        {
            var success = Assert.Single(responses, r => r.StatusCode == HttpStatusCode.Created);
            var body = await success.Content.ReadFromJsonAsync<JsonElement>();
            var newId = body.GetProperty("invitationId").GetGuid();
            Assert.NotEqual(replaceInvitationId, newId);
            Assert.Matches("^[A-Za-z0-9_-]{43}$", InviteToken(body));
            AssertInvitationRows(body, newId);
            if (sameRequest)
            {
                var repeated = Assert.Single(responses, r => r.StatusCode == HttpStatusCode.OK);
                var replay = await repeated.Content.ReadFromJsonAsync<JsonElement>();
                Assert.Equal(JsonValueKind.Null, replay.GetProperty("url").ValueKind);
                Assert.Equal(newId, replay.GetProperty("invitationId").GetGuid());
                AssertInvitationRows(replay, newId);
                Assert.Equal(DbUuid(newId), app.Database.Scalar($"SELECT result_id FROM operation_requests WHERE request_id='{DbUuid(key)}'"));
            }
            else
            {
                var conflict = Assert.Single(responses, r => r.StatusCode == HttpStatusCode.Conflict);
                await AssertInvitationStateAsync(conflict, "invitation_revoked", InviteToken(original));
            }
            AssertInvitationRows(await Call(owner, "GET", route), newId);
            Assert.Equal(1L, app.Database.Scalar("SELECT COUNT(*) FROM ledger_members"));
            Assert.Equal(2L, app.Database.Scalar("SELECT COUNT(*) FROM ledger_invitations"));
            Assert.Equal(1L, app.Database.Scalar("SELECT COUNT(*) FROM ledger_invitations WHERE revoked_at_utc IS NOT NULL"));
            Assert.Equal(2L, app.Database.Scalar("SELECT COUNT(*) FROM operation_requests WHERE operation_type='ledger-invitation.create'"));
        }
        finally
        {
            foreach (var response in responses)
                response.Dispose();
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ConcurrentReplaceAndUseOrCancelOnlyCommitAConsistentOutcome(bool accept)
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var owner = await LoginAsync(app);
        var guestAccount = await app.AddAccountAsync();
        using var guest = await LoginAsync(app, guestAccount);
        var route = $"/ledgers/{await LedgerAsync(owner)}/invitations";
        var original = await Call(owner, "POST", route, new { requestId = Guid.NewGuid() }, HttpStatusCode.Created);
        var replaceInvitationId = original.GetProperty("invitationId").GetGuid();
        var token = InviteToken(original);
        var requestId = Guid.NewGuid();
        var results = await Task.WhenAll(
            owner.PostBusinessAsync(route, new { requestId, replaceInvitationId }),
            accept ? guest.PostBusinessAsync("/ledger-invitations/accept", new { token }) : owner.DeleteAsync($"{route}/{replaceInvitationId}"));
        using var replacement = results[0];
        using var competing = results[1];
        var replaced = replacement.StatusCode == HttpStatusCode.Created;
        var joined = accept && !replaced;
        Guid[] active;
        if (replaced)
        {
            var issued = await replacement.Content.ReadFromJsonAsync<JsonElement>();
            var newId = issued.GetProperty("invitationId").GetGuid();
            Assert.NotEqual(replaceInvitationId, newId);
            Assert.Matches("^[A-Za-z0-9_-]{43}$", InviteToken(issued));
            active = [newId];
            AssertInvitationRows(issued, newId);
            Assert.Equal(DbUuid(newId), app.Database.Scalar($"SELECT result_id FROM operation_requests WHERE request_id='{DbUuid(requestId)}'"));
        }
        else
        {
            await AssertInvitationStateAsync(replacement, accept ? "invitation_used" : "invitation_revoked", token);
            active = [];
            Assert.Equal(0L, app.Database.Scalar($"SELECT COUNT(*) FROM operation_requests WHERE request_id='{DbUuid(requestId)}'"));
        }

        if (accept && replaced)
            await AssertInvitationStateAsync(competing, "invitation_revoked", token);
        else
        {
            Assert.Equal(HttpStatusCode.OK, competing.StatusCode);
            var body = await competing.Content.ReadFromJsonAsync<JsonElement>();
            if (joined)
                Assert.Equal("joined", body.GetProperty("status").GetString());
            else
                AssertInvitationRows(body, active);
        }

        // どちらが先に確定しても、旧リンクの消費/取消は排他。新招待の存在と再発行成功記録は一致する。
        var old = $"FROM ledger_invitations WHERE id='{DbUuid(replaceInvitationId)}'";
        Assert.Equal(joined ? 1L : 0L, app.Database.Scalar($"SELECT COUNT(*) {old} AND used_by_auth_user_id='{guestAccount.UserId}' AND used_at_utc IS NOT NULL AND revoked_at_utc IS NULL"));
        Assert.Equal(joined ? 0L : 1L, app.Database.Scalar($"SELECT COUNT(*) {old} AND used_by_auth_user_id IS NULL AND used_at_utc IS NULL AND revoked_at_utc IS NOT NULL"));
        Assert.Equal(joined ? 1L : 0L, app.Database.Scalar($"SELECT COUNT(*) FROM ledger_members WHERE auth_user_id='{guestAccount.UserId}' AND role='Viewer'"));
        Assert.Equal(joined ? 2L : 1L, app.Database.Scalar("SELECT COUNT(*) FROM ledger_members"));
        Assert.Equal(replaced ? 2L : 1L, app.Database.Scalar("SELECT COUNT(*) FROM ledger_invitations"));
        Assert.Equal(replaced ? 2L : 1L, app.Database.Scalar("SELECT COUNT(*) FROM operation_requests WHERE operation_type='ledger-invitation.create'"));
        AssertInvitationRows(await Call(owner, "GET", route), active);
    }

    [Fact]
    public async Task ReplacementValidatesItsTargetWithinTheLedgerAndAfterAdminAuthorization()
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var owner = await LoginAsync(app);
        using var other = await LoginAsync(app, await app.AddAccountAsync());
        var ledger = await LedgerAsync(owner);
        var route = $"/ledgers/{ledger}/invitations";
        var foreign = await Call(other, "POST", $"/ledgers/{await LedgerAsync(other)}/invitations", new { requestId = Guid.NewGuid() }, HttpStatusCode.Created);
        var requestId = Guid.NewGuid();
        var before = app.Database.Snapshot();
        foreach (var invalid in new object?[] { null, 123, "wrong", Guid.Empty })
        {
            var problem = await Call(owner, "POST", route, new { requestId, replaceInvitationId = invalid }, HttpStatusCode.BadRequest);
            Assert.Equal("replaceInvitationId", InvalidInputAssertions.ReadField(problem));
        }
        foreach (var missing in new[] { Guid.NewGuid(), foreign.GetProperty("invitationId").GetGuid() })
            NotFoundAssertions.AssertBody(await Call(owner, "POST", route, new { requestId, replaceInvitationId = missing }, HttpStatusCode.NotFound));
        Assert.Equal(before, app.Database.Snapshot());
        app.Database.Execute($"UPDATE ledger_members SET role='Viewer' WHERE ledger_id='{DbUuid(ledger)}'");
        before = app.Database.Snapshot();
        ForbiddenAssertions.AssertBody(await Call(owner, "POST", route, new { requestId, replaceInvitationId = (string?)null }, HttpStatusCode.Forbidden));
        Assert.Equal(before, app.Database.Snapshot());
    }

    [Fact]
    public async Task InvitationAcceptAndRevokeCommitWithoutCompressingSecretResponses()
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var owner = await LoginAsync(app);
        var id = await LedgerAsync(owner);
        var route = $"/ledgers/{id}/invitations";
        var invitation = await Call(owner, "POST", route, new { requestId = Guid.NewGuid() }, HttpStatusCode.Created);
        var cancellation = await Call(owner, "POST", route, new { requestId = Guid.NewGuid() }, HttpStatusCode.Created);
        var account = await app.AddAccountAsync();
        using var guest = await LoginAsync(app, account);
        var acceptInput = new { token = InviteToken(invitation) };
        var revokePath = $"{route}/{cancellation.GetProperty("invitationId").GetString()}";
        using var accept = new HttpRequestMessage(HttpMethod.Post, "/ledger-invitations/accept")
        {
            Content = JsonContent.Create(acceptInput)
        };
        using var revoke = new HttpRequestMessage(HttpMethod.Delete, revokePath)
        {
            Content = new StringContent("not JSON")
        };
        accept.Headers.AcceptEncoding.ParseAdd("identity;q=0,zstd");
        revoke.Headers.AcceptEncoding.ParseAdd("identity;q=0,zstd");

        using var joinedResponse = await guest.SendAsync(accept);
        Assert.Equal(HttpStatusCode.OK, joinedResponse.StatusCode);
        Assert.Empty(joinedResponse.Content.Headers.ContentEncoding);
        var joined = await joinedResponse.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("joined", joined.GetProperty("status").GetString());
        Assert.Equal(DBNull.Value, app.Database.Scalar($"SELECT last_opened_ledger_id FROM ledger_account_state WHERE auth_user_id='{account.UserId}'"));

        using var revokedResponse = await owner.SendAsync(revoke);
        Assert.Equal(HttpStatusCode.OK, revokedResponse.StatusCode);
        Assert.Empty(revokedResponse.Content.Headers.ContentEncoding);
        var afterRevoke = await revokedResponse.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Empty(afterRevoke.GetProperty("invitations").EnumerateArray());
    }

    [Theory]
    [InlineData("ledger_members")]
    [InlineData("ledger_invitations")]
    [InlineData("ledger_account_state")]
    public async Task JoinFailureRollsBackMembershipInvitationAndOrderRevision(string table)
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var owner = await LoginAsync(app);
        var id = await LedgerAsync(owner);
        var issued = await Call(owner, "POST", $"/ledgers/{id}/invitations", new { requestId = Guid.NewGuid() }, HttpStatusCode.Created);
        using var guest = await LoginAsync(app, await app.AddAccountAsync());
        var operation = table == "ledger_invitations" ? "UPDATE" : "INSERT";
        app.Database.Execute($"CREATE TRIGGER fail_join BEFORE {operation} ON {table} BEGIN SELECT RAISE(ABORT,'synthetic-private-error'); END");
        var before = app.Database.Snapshot(app.Database.Tables());
        var failure = await Call(guest, "POST", "/ledger-invitations/accept", new { token = InviteToken(issued) }, HttpStatusCode.InternalServerError);
        StoreProblemAssertions.AssertInternalError(failure);
        Assert.DoesNotContain("synthetic", failure.ToString());
        Assert.Equal(before, app.Database.Snapshot(app.Database.Tables()));
        app.Database.Execute("DROP TRIGGER fail_join");
        await Call(guest, "POST", "/ledger-invitations/accept", new { token = InviteToken(issued) });
    }

    [Fact]
    public async Task JoiningAndExclusionChangeOnlyTheAffectedAccountsOrderAndKeepItsSelection()
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var owner = await LoginAsync(app);
        var target = await LedgerAsync(owner);
        var invite = await Call(owner, "POST", $"/ledgers/{target}/invitations", new { requestId = Guid.NewGuid() }, HttpStatusCode.Created);
        var token = InviteToken(invite);
        var guestAccount = await app.AddAccountAsync();
        using var guest = await LoginAsync(app, guestAccount);
        var original = await guest.CreateLedgerIdAsync("既存");
        using var openOriginal = await guest.PostAsync($"/ledgers/{original}/open", null);
        Assert.Equal(HttpStatusCode.OK, openOriginal.StatusCode);
        var scope = $" WHERE auth_user_id='{guestAccount.UserId}'";
        app.Database.Execute($"UPDATE ledger_members SET display_order={int.MaxValue}" + scope);
        var before = app.Database.Snapshot();
        var overflow = await Call(guest, "POST", "/ledger-invitations/accept", new { token }, HttpStatusCode.BadRequest);
        Assert.EndsWith("#invalid_input", overflow.GetProperty("type").GetString());
        Assert.False(overflow.TryGetProperty("errors", out _));
        Assert.Equal(before, app.Database.Snapshot());

        app.Database.Execute("UPDATE ledger_members SET display_order=5" + scope);
        var ownerOrder = (await owner.GetFromJsonAsync<LedgerListResponse>("/ledgers"))!.OrderRevision;
        var initial = (await guest.GetFromJsonAsync<LedgerListResponse>("/ledgers"))!;
        await Call(guest, "POST", "/ledger-invitations/accept", new { token });
        var joined = (await guest.GetFromJsonAsync<LedgerListResponse>("/ledgers"))!;
        Assert.Equal([Guid.Parse(original), Guid.Parse(target)], joined.Ledgers.Select(ledger => ledger.LedgerId));
        Assert.NotEqual(initial.OrderRevision, joined.OrderRevision);
        Assert.Equal(6L, app.Database.Scalar("SELECT display_order FROM ledger_members" + scope + $" AND ledger_id='{DbUuid(target)}'"));
        Assert.Equal(DbUuid(original), app.Database.Scalar("SELECT last_opened_ledger_id FROM ledger_account_state" + scope));

        using var openJoined = await guest.PostAsync($"/ledgers/{target}/open", null);
        Assert.Equal(HttpStatusCode.OK, openJoined.StatusCode);
        var member = Member(await Call(owner, "GET", $"/ledgers/{target}/members"), guestAccount.UserId);
        var path = $"/ledgers/{target}/members/{guestAccount.UserId}";
        var person = await PersonAsync(owner, target, "参加者");
        string[] unaffectedTables = ["ledger_account_state", "ledgers", "ledger_people"];
        var unaffected = app.Database.Snapshot(unaffectedTables);
        var updated = Member(await Call(owner, "PATCH", path, new
        {
            revision = Revision(member),
            role = "Editor",
            personId = person.GetProperty("personId").GetGuid()
        }), guestAccount.UserId);
        Assert.Equal("Editor", updated.GetProperty("role").GetString());
        Assert.Equal(person.GetProperty("personId").GetGuid(), updated.GetProperty("personId").GetGuid());
        Assert.NotEqual(Revision(member), Revision(updated));
        Assert.Equal(unaffected, app.Database.Snapshot(unaffectedTables));

        var delete = new { revision = Revision(updated) };
        app.Database.Execute("CREATE TRIGGER fail_exclusion BEFORE UPDATE OF order_revision ON ledger_account_state BEGIN SELECT RAISE(ABORT,'synthetic-private-error'); END");
        before = app.Database.Snapshot();
        StoreProblemAssertions.AssertInternalError(await Call(owner, "DELETE", path, delete, HttpStatusCode.InternalServerError));
        Assert.Equal(before, app.Database.Snapshot());
        app.Database.Execute("DROP TRIGGER fail_exclusion");
        await Call(owner, "DELETE", path, delete);

        before = app.Database.Snapshot();
        await Call(owner, "PATCH", path, new { revision = Revision(updated), role = "Admin" }, HttpStatusCode.NotFound);
        await Call(owner, "DELETE", path, delete, HttpStatusCode.NotFound);
        var current = await Call(owner, "GET", $"/ledgers/{target}/members");
        Assert.Equal(app.UserId.ToLowerInvariant(), Assert.Single(current.GetProperty("members").EnumerateArray()).GetProperty("accountId").GetString());
        Assert.Equal(before, app.Database.Snapshot());

        var remaining = (await guest.GetFromJsonAsync<LedgerListResponse>("/ledgers"))!;
        Assert.Equal(Guid.Parse(original), Assert.Single(remaining.Ledgers).LedgerId);
        Assert.NotEqual(joined.OrderRevision, remaining.OrderRevision);
        Assert.Equal(5L, app.Database.Scalar("SELECT display_order FROM ledger_members" + scope));
        Assert.Equal(DbUuid(target), app.Database.Scalar("SELECT last_opened_ledger_id FROM ledger_account_state" + scope));
        Assert.Equal(ownerOrder, (await owner.GetFromJsonAsync<LedgerListResponse>("/ledgers"))!.OrderRevision);
    }

    [Fact]
    public async Task ExpiredAndRevokedInvitationsNeverPermitJoin()
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var owner = await LoginAsync(app);
        var id = await LedgerAsync(owner);
        var firstKey = Guid.NewGuid();
        var secondKey = Guid.NewGuid();
        var first = await Call(owner, "POST", $"/ledgers/{id}/invitations", new { requestId = firstKey }, HttpStatusCode.Created);
        var second = await Call(owner, "POST", $"/ledgers/{id}/invitations", new { requestId = secondKey }, HttpStatusCode.Created);
        using var guest = await LoginAsync(app, await app.AddAccountAsync());
        var remaining = await Call(owner, "DELETE", $"/ledgers/{id}/invitations/{first.GetProperty("invitationId").GetString()}");
        Assert.Single(remaining.GetProperty("invitations").EnumerateArray());
        var before = app.Database.Snapshot(app.Database.Tables());
        await AssertInactiveInvitationAsync(owner, guest, id, firstKey, first.GetProperty("invitationId").GetGuid(), InviteToken(first), "invitation_revoked");
        Assert.Equal(before, app.Database.Snapshot(app.Database.Tables()));
        app.Time.Advance(TimeSpan.FromDays(7));
        await AssertInactiveInvitationAsync(owner, guest, id, secondKey, second.GetProperty("invitationId").GetGuid(), InviteToken(second), "invitation_expired");
        // 期限も過ぎた取消済み招待は、引き続き取消済みとして応答する。
        await AssertInactiveInvitationAsync(owner, guest, id, firstKey, first.GetProperty("invitationId").GetGuid(), InviteToken(first), "invitation_revoked");
        Assert.Equal(before, app.Database.Snapshot(app.Database.Tables()));
        Assert.Equal(1L, app.Database.Scalar("SELECT COUNT(*) FROM ledger_members"));
        Assert.Equal(2L, app.Database.Scalar("SELECT COUNT(*) FROM ledger_invitations"));

        app.Database.Execute($"UPDATE ledger_members SET role='Viewer' WHERE ledger_id='{DbUuid(id)}' AND auth_user_id='{app.UserId}'");
        var denied = await Call(owner, "POST", $"/ledgers/{id}/invitations", new { requestId = firstKey }, HttpStatusCode.Forbidden);
        ForbiddenAssertions.AssertBody(denied);
        Assert.DoesNotContain(InviteToken(first), denied.GetRawText());
        Assert.DoesNotContain("invitation_revoked", denied.GetRawText());
    }

    [Fact]
    public async Task InvitationExpiringAtJoinCommitRollsBackAndReturnsTheSameStateProblem()
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var owner = await LoginAsync(app);
        var id = await LedgerAsync(owner);
        var invitation = await Call(owner, "POST", $"/ledgers/{id}/invitations", new { requestId = Guid.NewGuid() }, HttpStatusCode.Created);
        var value = InviteToken(invitation);
        using var guest = await LoginAsync(app, await app.AddAccountAsync());
        // 新規参加の消費書込後・確定前だけ期限に到達させる。
        app.Database.Execute("CREATE TRIGGER expire_at_join AFTER UPDATE OF used_at_utc ON ledger_invitations BEGIN UPDATE ledger_invitations SET expires_at_utc=NEW.used_at_utc WHERE id=NEW.id; END");
        var before = app.Database.Snapshot(app.Database.Tables());
        using var response = await guest.PostBusinessAsync("/ledger-invitations/accept", new { token = value });
        await AssertInvitationStateAsync(response, "invitation_expired", value);
        Assert.Equal(before, app.Database.Snapshot(app.Database.Tables()));
    }

    [Fact]
    public async Task SimultaneousJoinAdmitsOnlyOneAccount()
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var owner = await LoginAsync(app);
        var id = await LedgerAsync(owner);
        var invitation = await Call(owner, "POST", $"/ledgers/{id}/invitations", new { requestId = Guid.NewGuid() }, HttpStatusCode.Created);
        using var first = await LoginAsync(app, await app.AddAccountAsync());
        using var second = await LoginAsync(app, await app.AddAccountAsync());
        var body = new { token = InviteToken(invitation) };
        var responses = await Task.WhenAll(first.PostBusinessAsync("/ledger-invitations/accept", body), second.PostBusinessAsync("/ledger-invitations/accept", body));
        try
        {
            Assert.Single(responses, response => response.StatusCode == HttpStatusCode.OK);
            Assert.Single(responses, response => response.StatusCode == HttpStatusCode.Conflict);
            Assert.Equal(2L, app.Database.Scalar("SELECT COUNT(*) FROM ledger_members"));
        }
        finally { foreach (var response in responses) response.Dispose(); }
    }

    [Fact]
    public async Task SimultaneousAssignmentCannotStealTheSamePerson()
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var owner = await LoginAsync(app);
        var id = await LedgerAsync(owner);
        var person = await PersonAsync(owner, id, "子");
        var first = await app.AddAccountAsync(); var second = await app.AddAccountAsync();
        AddMember(app, id, first.UserId); AddMember(app, id, second.UserId);
        var members = await Call(owner, "GET", $"/ledgers/{id}/members");
        var responses = await Task.WhenAll(new[] { first.UserId, second.UserId }.Select(accountId => owner.PatchAsJsonAsync(
            $"/ledgers/{id}/members/{accountId}", new { revision = Revision(Member(members, accountId)), personId = person.GetProperty("personId").GetString() })));
        try
        {
            Assert.Single(responses, response => response.StatusCode == HttpStatusCode.OK);
            Assert.Single(responses, response => response.StatusCode == HttpStatusCode.Conflict);
            Assert.Equal(1L, app.Database.Scalar("SELECT COUNT(*) FROM ledger_members WHERE person_id IS NOT NULL"));
        }
        finally { foreach (var response in responses) response.Dispose(); }
    }

    [Theory]
    [InlineData("DELETE", "DELETE")]
    [InlineData("PATCH", "PATCH")]
    [InlineData("PATCH", "DELETE")]
    public async Task ConcurrentAdminChangesRequireTheLosingActorsCurrentMembershipAndRole(string ownerMethod, string otherMethod)
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var owner = await LoginAsync(app);
        var id = await LedgerAsync(owner);
        var account = await app.AddAccountAsync();
        AddMember(app, id, account.UserId, "Admin");
        using var other = await LoginAsync(app, account);
        var members = await Call(owner, "GET", $"/ledgers/{id}/members");
        async Task<HttpResponseMessage> Change(HttpClient client, string method, string targetId)
        {
            var revision = Revision(Member(members, targetId));
            object input = method == "DELETE" ? new { revision } : new { revision, role = "Editor" };
            using var request = BusinessRequest.Create(method, $"/ledgers/{id}/members/{targetId}", input);
            return await client.SendAsync(request);
        }
        var responses = await Task.WhenAll(Change(owner, ownerMethod, account.UserId), Change(other, otherMethod, app.UserId));
        using var ownerResponse = responses[0];
        using var otherResponse = responses[1];
        var success = Assert.Single(responses, response => response.StatusCode == HttpStatusCode.OK);
        var ownerWon = success == ownerResponse;
        var rejection = ownerWon ? otherResponse : ownerResponse;
        if ((ownerWon ? ownerMethod : otherMethod) == "DELETE")
            await NotFoundAssertions.AssertResponseAsync(rejection);
        else
            await ForbiddenAssertions.AssertResponseAsync(rejection);
        Assert.Equal(1L, app.Database.Scalar("SELECT COUNT(*) FROM ledger_members WHERE role='Admin'"));
    }

    [Fact]
    public async Task PeopleAndInvitationsShareTheExistingAccountWriteLimit()
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var owner = await LoginAsync(app);
        var id = await LedgerAsync(owner);
        var person = await PersonAsync(owner, id, "父");
        await Call(owner, "POST", $"/ledgers/{id}/invitations", new { requestId = Guid.NewGuid() }, HttpStatusCode.Created);
        var self = Member(await Call(owner, "GET", $"/ledgers/{id}/members"), app.UserId);
        await Call(owner, "PATCH", $"/ledgers/{id}/members/{app.UserId}", new { revision = Revision(self), personId = (string?)null });
        for (var i = 0; i < 16; i++)
            await Call(owner, "PATCH", $"/ledgers/{id}/people/{person.GetProperty("personId").GetString()}", new { revision = Guid.NewGuid(), name = "変更" }, HttpStatusCode.Conflict);
        using var blocked = await owner.PostBusinessAsync($"/ledgers/{id}/people", new { requestId = Guid.NewGuid(), name = "追加" });
        Assert.Equal(HttpStatusCode.TooManyRequests, blocked.StatusCode);
        using var sameAccount = await LoginAsync(app);
        using var alsoBlocked = await sameAccount.PostBusinessAsync($"/ledgers/{id}/invitations", new { requestId = Guid.NewGuid() });
        Assert.Equal(HttpStatusCode.TooManyRequests, alsoBlocked.StatusCode);
        await Call(owner, "GET", $"/ledgers/{id}/people");
        using var another = await LoginAsync(app, await app.AddAccountAsync());
        await LedgerAsync(another);
    }

    [Fact]
    public async Task PreviewUsesTheSharedReadLimitDespiteBeingPost()
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var owner = await LoginAsync(app);
        var id = await LedgerAsync(owner);
        var invite = await Call(owner, "POST", $"/ledgers/{id}/invitations", new { requestId = Guid.NewGuid() }, HttpStatusCode.Created);
        for (var i = 0; i < 120; i++)
        {
            if (i % 4 == 0) await Call(owner, "POST", "/ledger-invitations/preview", new { token = InviteToken(invite) });
            else await Call(owner, "GET", $"/ledgers/{id}/{(i % 4 == 1 ? "people" : i % 4 == 2 ? "members" : "invitations")}");
        }
        using var blocked = await owner.PostBusinessAsync("/ledger-invitations/preview", new { token = InviteToken(invite) });
        Assert.Equal(HttpStatusCode.TooManyRequests, blocked.StatusCode);
        await PersonAsync(owner, id, "書込枠は独立");
    }

    [Theory]
    [InlineData("PATCH", "csrf", HttpStatusCode.BadRequest)]
    [InlineData("PATCH", "origin", HttpStatusCode.Forbidden)]
    [InlineData("PATCH", "large", HttpStatusCode.RequestEntityTooLarge)]
    [InlineData("PUT", "origin", HttpStatusCode.Forbidden)]
    [InlineData("PUT", "large", HttpStatusCode.RequestEntityTooLarge)]
    [InlineData("DELETE", "csrf", HttpStatusCode.BadRequest)]
    [InlineData("PREVIEW", "origin", HttpStatusCode.Forbidden)]
    [InlineData("PREVIEW", "http", HttpStatusCode.BadRequest)]
    public async Task NewEndpointsKeepTheHttpBoundary(string method, string invalid, HttpStatusCode expected)
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var owner = await LoginAsync(app);
        var id = await LedgerAsync(owner);
        var person = await PersonAsync(owner, id, "父");
        var path = method == "PREVIEW" ? "/ledger-invitations/preview" : method == "PUT" ? $"/ledgers/{id}/people/order" : $"/ledgers/{id}/people/{person.GetProperty("personId").GetString()}";
        var before = app.Database.Snapshot(app.Database.Tables());
        if (invalid == "csrf") owner.DefaultRequestHeaders.Remove("X-CSRF-TOKEN");
        if (invalid == "origin") { owner.DefaultRequestHeaders.Remove("Origin"); owner.DefaultRequestHeaders.Add("Origin", "https://other.example.test"); }
        if (invalid == "http") path = "http://monetail.example.test" + path;
        using var request = new HttpRequestMessage(new HttpMethod(method == "PREVIEW" ? "POST" : method), path)
        { Content = new StringContent(invalid == "large" ? new string('x', 70000) : "{}", Encoding.UTF8, "application/json") };
        using var response = await owner.SendAsync(request);
        Assert.Equal(expected, response.StatusCode);
        Assert.Equal(before, app.Database.Snapshot(app.Database.Tables()));
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
    }

    [Fact]
    public async Task SqliteEnforcesSameLedgerAndOneToOnePersonReferences()
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var owner = await LoginAsync(app);
        var first = await LedgerAsync(owner); var second = await LedgerAsync(owner);
        var person = await PersonAsync(owner, first, "父");
        var key = person.GetProperty("personId").GetString();
        var account = await app.AddAccountAsync();
        AddMember(app, first, account.UserId);
        using var connection = app.Database.OpenForeignKeyConnection();
        Assert.Equal(19, Assert.Throws<SqliteException>(() => AuthDatabaseFixture.Execute(connection,
            $"UPDATE ledger_members SET person_id='{DbUuid(key)}' WHERE ledger_id='{DbUuid(second)}'")).SqliteErrorCode);
        AuthDatabaseFixture.Execute(connection, $"UPDATE ledger_members SET person_id='{DbUuid(key)}' WHERE ledger_id='{DbUuid(first)}' AND auth_user_id='{account.UserId}'");
        Assert.Equal(19, Assert.Throws<SqliteException>(() => AuthDatabaseFixture.Execute(connection,
            $"UPDATE ledger_members SET person_id='{DbUuid(key)}' WHERE ledger_id='{DbUuid(first)}' AND auth_user_id='{app.UserId}'")).SqliteErrorCode);
        Assert.Equal(19, Assert.Throws<SqliteException>(() => AuthDatabaseFixture.Execute(connection,
            $"UPDATE ledger_people SET valid_from='2026-10-01',valid_to='2026-09-30' WHERE ledger_id='{DbUuid(first)}'")).SqliteErrorCode);
    }

    [Theory]
    [InlineData("ledger")]
    [InlineData("operation")]
    [InlineData("actor")]
    public async Task SharedRequestIdCannotChangeLedgerOperationOrActor(string mismatch)
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var owner = await LoginAsync(app);
        var id = await LedgerAsync(owner);
        var requestId = Guid.NewGuid();
        await Call(owner, "POST", $"/ledgers/{id}/people", new { requestId, name = "父" }, HttpStatusCode.Created);
        if (mismatch == "ledger")
        {
            var another = await LedgerAsync(owner);
            var failure = await Call(owner, "POST", $"/ledgers/{another}/people", new { requestId, name = "父" }, (HttpStatusCode)422);
            Assert.Equal(BusinessRequest.ConflictType, failure.GetProperty("type").GetString());
        }
        else if (mismatch == "operation")
            Assert.Equal(BusinessRequest.ConflictType, (await Call(owner, "POST", $"/ledgers/{id}/invitations", new { requestId }, (HttpStatusCode)422)).GetProperty("type").GetString());
        else
        {
            var account = await app.AddAccountAsync(); AddMember(app, id, account.UserId, "Admin");
            using var other = await LoginAsync(app, account);
            Assert.Equal(BusinessRequest.ConflictType, (await Call(other, "POST", $"/ledgers/{id}/people", new { requestId, name = "父" }, (HttpStatusCode)422)).GetProperty("type").GetString());
        }
        Assert.Equal(1L, app.Database.Scalar("SELECT COUNT(*) FROM ledger_people"));
        Assert.Equal(0L, app.Database.Scalar("SELECT COUNT(*) FROM ledger_invitations"));
    }

    [Theory]
    [InlineData("POST")]
    [InlineData("DELETE")]
    public async Task PersonCompositionRollsBackWhenOrderVersionCannotBeSaved(string method)
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var owner = await LoginAsync(app);
        var id = await LedgerAsync(owner);
        var person = await PersonAsync(owner, id, "父");
        app.Database.Execute("CREATE TRIGGER ignore_order BEFORE UPDATE OF people_order_revision ON ledgers BEGIN SELECT RAISE(IGNORE); END");
        var before = app.Database.Snapshot(app.Database.Tables());
        var result = method == "POST"
            ? await Call(owner, method, $"/ledgers/{id}/people", new { requestId = Guid.NewGuid(), name = "母" }, HttpStatusCode.InternalServerError)
            : await Call(owner, method, $"/ledgers/{id}/people/{person.GetProperty("personId").GetString()}",
                new { revision = Revision(person) }, HttpStatusCode.InternalServerError);
        StoreProblemAssertions.AssertInternalError(result);
        Assert.Equal(before, app.Database.Snapshot(app.Database.Tables()));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PersonDeletionDistinguishesIncomingReferencesFromStoreFailure(bool referenced)
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var owner = await LoginAsync(app);
        var id = await LedgerAsync(owner);
        var person = await PersonAsync(owner, id, "父");
        if (referenced)
            app.Database.Execute($"CREATE TABLE synthetic_reference(ledger_id TEXT,person_id TEXT,FOREIGN KEY(ledger_id,person_id) REFERENCES ledger_people(ledger_id,id) ON DELETE RESTRICT); INSERT INTO synthetic_reference VALUES('{DbUuid(id)}','{DbUuid(person.GetProperty("personId").GetString()!)}')");
        else
            app.Database.Execute("CREATE TRIGGER fail_person_delete BEFORE DELETE ON ledger_people BEGIN SELECT RAISE(ABORT,'synthetic-private-error'); END");
        var before = app.Database.Snapshot(app.Database.Tables());
        var failure = await Call(owner, "DELETE", $"/ledgers/{id}/people/{person.GetProperty("personId").GetString()}",
            new { revision = Revision(person) }, referenced ? HttpStatusCode.Conflict : HttpStatusCode.InternalServerError);
        if (referenced)
            MasterConflictAssertions.AssertBody(failure, "referenced");
        else
            StoreProblemAssertions.AssertInternalError(failure);
        Assert.Equal(before, app.Database.Snapshot(app.Database.Tables()));
    }

    [Theory]
    [InlineData("person")]
    [InlineData("member")]
    [InlineData("order")]
    public async Task AdmittedManagementConflictOmitsLatestAndNextRequestSeesExpiry(string kind)
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var owner = await LoginAsync(app);
        var id = await LedgerAsync(owner);
        var person = await PersonAsync(owner, id, "最新内容を公開しない人物");
        var interceptor = new ExpireDuringConflictRead(app.Time, kind);
        await using var factory = app.NewFactory().WithWebHostBuilder(builder => builder.ConfigureServices(services =>
            services.AddDbContext<ApiDbContext>(options => options.AddInterceptors(interceptor))));
        using var client = app.Client(factory);
        await app.LoginAsync(client);
        await LoginTestApp.CsrfAsync(client);
        interceptor.Armed = true;
        var path = kind == "person" ? $"/ledgers/{id}/people/{person.GetProperty("personId").GetString()}" :
            kind == "member" ? $"/ledgers/{id}/members/{app.UserId}" : $"/ledgers/{id}/people/order";
        object body = kind == "person" ? new { revision = Guid.NewGuid(), name = "未保存の入力" } :
            kind == "member" ? new { revision = Guid.NewGuid(), personId = (string?)null } :
            new { revision = Guid.NewGuid(), personIds = new[] { person.GetProperty("personId").GetString() } };
        var conflict = await Call(client, kind == "order" ? "PUT" : "PATCH", path, body, HttpStatusCode.Conflict);
        Assert.False(interceptor.Armed);
        RecordRevisionAssertions.Check(conflict);
        Assert.Equal("最新内容を公開しない人物", app.Database.Scalar("SELECT name FROM ledger_people"));
        using var next = await client.GetAsync($"/ledgers/{id}");
        Assert.Equal(HttpStatusCode.Unauthorized, next.StatusCode);
    }

    /// <summary>対象・版の読込中にだけ時計を進め、応答直前の期限切れを再現する。</summary>
    private sealed class ExpireDuringConflictRead(LoginTestApp.LoginTime time, string kind) : DbCommandInterceptor
    {
        public bool Armed { get; set; }
        private int transactionalMemberReads;
        public override ValueTask<DbDataReader> ReaderExecutedAsync(DbCommand command, CommandExecutedEventData eventData,
            DbDataReader result, CancellationToken cancellationToken = default)
        {
            var target = kind switch
            {
                "member" => Armed && command.Transaction is not null &&
                    command.CommandText.Contains("FROM \"ledger_members\"", StringComparison.Ordinal) && ++transactionalMemberReads == 2,
                "order" => command.CommandText.Contains("FROM \"ledgers\"", StringComparison.Ordinal) &&
                    command.CommandText.Split('\n', 2)[0].Contains(".\"people_order_revision\"", StringComparison.Ordinal),
                _ => command.CommandText.Contains("FROM \"ledger_people\"", StringComparison.Ordinal)
            };
            if (Armed && target)
            {
                Armed = false;
                time.Advance(TimeSpan.FromDays(15));
            }
            return ValueTask.FromResult(result);
        }
    }

    [Theory]
    [InlineData("Viewer")]
    [InlineData("Editor")]
    public async Task PermissionFailureDoesNotDiscloseMembershipOrLatestPrivateData(string role)
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var owner = await LoginAsync(app);
        var id = await LedgerAsync(owner);
        var person = await PersonAsync(owner, id, "本人");
        var account = await app.AddAccountAsync();
        var personId = person.GetProperty("personId").GetString();
        AddMember(app, id, account.UserId, "Admin", personId);
        using var member = await LoginAsync(app, account);
        await Call(member, "GET", $"/ledgers/{id}/people");
        app.Database.Execute($"UPDATE ledger_members SET role='{role}' WHERE ledger_id='{DbUuid(id)}' AND auth_user_id='{account.UserId}'");

        var refused = await Call(member, "PATCH", $"/ledgers/{id}/people/{personId}",
            new { revision = Revision(person), name = "未保存", validFrom = (string?)null }, HttpStatusCode.Forbidden);

        ForbiddenAssertions.AssertBody(refused);
        Assert.False(refused.TryGetProperty("people", out _));
        Assert.False(refused.TryGetProperty("members", out _));
        // 降格後も、許可されている本人の名前変更は妨げない。
        await Call(member, "PATCH", $"/ledgers/{id}/people/{personId}", new { revision = Revision(person), name = "本人の名前変更" });
    }

    [Fact]
    public async Task MissingPersonAndLostMembershipHaveDistinctPermissionsWithoutDisclosingOtherLedgers()
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var owner = await LoginAsync(app);
        var id = await LedgerAsync(owner);
        var missingPerson = await Call(owner, "PATCH", $"/ledgers/{id}/people/{Guid.NewGuid():N}",
            new { revision = Guid.NewGuid(), name = "存在しない人物" }, HttpStatusCode.NotFound);
        NotFoundAssertions.AssertBody(missingPerson);

        var account = await app.AddAccountAsync();
        AddMember(app, id, account.UserId);
        using var member = await LoginAsync(app, account);
        await Call(member, "GET", $"/ledgers/{id}/people");
        app.Database.Execute($"DELETE FROM ledger_members WHERE ledger_id='{DbUuid(id)}' AND auth_user_id='{account.UserId}'");
        foreach (var ledgerId in new[] { id, Guid.NewGuid().ToString("N") })
        {
            var refused = await Call(member, "GET", $"/ledgers/{ledgerId}/people", expected: HttpStatusCode.NotFound);
            NotFoundAssertions.AssertBody(refused);
            Assert.Equal(missingPerson.GetRawText(), refused.GetRawText());
        }
        using var anonymous = app.Client();
        using var response = await anonymous.GetAsync($"/ledgers/{id}/people");
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.DoesNotContain("permissions", await response.Content.ReadAsStringAsync());
    }

    private static async Task AssertInactiveInvitationAsync(HttpClient owner, HttpClient guest, string ledgerId, Guid requestId, Guid invitationId, string token, string code)
    {
        foreach (var (client, path, body) in new (HttpClient, string, object)[]
        {
            (guest, "/ledger-invitations/preview", new { token }),
            (guest, "/ledger-invitations/accept", new { token }),
            (owner, $"/ledgers/{ledgerId}/invitations", new { requestId }),
            (owner, $"/ledgers/{ledgerId}/invitations", new { requestId = Guid.NewGuid(), replaceInvitationId = invitationId })
        })
        {
            using var response = await client.PostBusinessAsync(path, body);
            await AssertInvitationStateAsync(response, code, token);
        }
    }

    private static async Task AssertInvitationStateAsync(HttpResponseMessage response, string code, string token,
        HttpStatusCode expected = HttpStatusCode.Conflict)
    {
        Assert.Equal(expected, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("https://github.com/k-o-a-b-c/monetail/blob/main/docs/specs/api/common/errors.md#" + code,
            problem.GetProperty("type").GetString());
        Assert.Equal((int)expected, problem.GetProperty("status").GetInt32());
        Assert.False(string.IsNullOrEmpty(problem.GetProperty("title").GetString()));
        Assert.False(string.IsNullOrEmpty(problem.GetProperty("detail").GetString()));
        foreach (var key in new[] { "permissions", "field", "latest", "errors", "code", "message", "token", "url", "ledgerId", "accountId" })
            Assert.False(problem.TryGetProperty(key, out _), key);
        Assert.DoesNotContain(token, problem.GetRawText());
    }

    private static int StoredPersonOrder(LoginTestApp app, string ledger, JsonElement row) => checked((int)Assert.IsType<long>(
        app.Database.Scalar($"SELECT display_order FROM ledger_people WHERE ledger_id='{DbUuid(ledger)}' AND id='{DbUuid(row.GetProperty("personId").GetString()!)}'")));

    private static string Revision(JsonElement value) => value.GetProperty("revision").GetString()!;
    private static JsonElement Member(JsonElement value, string id) => value.GetProperty("members").EnumerateArray().Single(row => row.GetProperty("accountId").GetString() == id.ToLowerInvariant());
    private static void AssertInvitationRows(JsonElement response, params Guid[] expected)
    {
        var fields = response.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal).ToArray();
        Assert.Equal(response.TryGetProperty("invitationId", out _)
            ? new[] { "invitationId", "invitations", "url" } : new[] { "invitations" }, fields);
        var rows = response.GetProperty("invitations").EnumerateArray().ToArray();
        Assert.Equal(expected, rows.Select(row => row.GetProperty("invitationId").GetGuid()).ToArray());
        foreach (var row in rows)
            Assert.Equal(new[] { "createdAtUtc", "expiresAtUtc", "invitationId" },
                row.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal).ToArray());
    }

    private static string InviteToken(JsonElement value) => new Uri(value.GetProperty("url").GetString()!).Fragment["#token=".Length..];
    private static void AddMember(LoginTestApp app, string id, string accountId, string role = "Viewer", string? personId = null) =>
        app.Database.Execute($"INSERT INTO ledger_members(ledger_id,auth_user_id, display_order,role,joined_at_utc,revision,person_id) VALUES('{DbUuid(id)}','{accountId}', 0,'{role}','2026-10-01','{DbUuid(Guid.NewGuid())}',{(personId is null ? "NULL" : "'" + DbUuid(personId) + "'")})");
    private static async Task<string> LedgerAsync(HttpClient client) =>
        await client.CreateLedgerIdAsync("家計簿");
    private static async Task<JsonElement> PersonAsync(HttpClient client, string id, string name) =>
        (await Call(client, "POST", $"/ledgers/{id}/people", new { requestId = Guid.NewGuid(), name }, HttpStatusCode.Created)).GetProperty("people").EnumerateArray().Single(row => row.GetProperty("name").GetString() == name);
    private static async Task<HttpClient> LoginAsync(LoginTestApp app, (string UserId, byte[] CredentialId)? account = null)
    {
        var client = app.Client();
        var options = await app.BeginAsync(client);
        using var login = await app.VerifyAsync(client, account is { } user ? app.AssertionFor(options, user.UserId, user.CredentialId) : app.Assertion(options));
        Assert.Equal(HttpStatusCode.NoContent, login.StatusCode);
        await LoginTestApp.CsrfAsync(client);
        return client;
    }
    private static async Task<JsonElement> Call(HttpClient client, string method, string path, object? body = null, HttpStatusCode expected = HttpStatusCode.OK)
    {
        using var request = BusinessRequest.Create(method, path, body);
        using var response = await client.SendAsync(request);
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == expected, $"{method} {path}: expected {expected}, got {response.StatusCode}: {text}");
        using var json = JsonDocument.Parse(text);
        MasterOrderAssertions.AssertWireContract(path, response.IsSuccessStatusCode, json.RootElement);
        MasterConflictAssertions.AssertMediaIfMasterConflict(response, json.RootElement);
        if (expected == HttpStatusCode.NotFound) NotFoundAssertions.AssertResponse(response, json.RootElement);
        if (expected == HttpStatusCode.Forbidden) ForbiddenAssertions.AssertResponse(response, json.RootElement);
        return json.RootElement.Clone();
    }
}
