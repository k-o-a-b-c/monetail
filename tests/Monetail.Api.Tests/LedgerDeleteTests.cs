using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Monetail.Api.Features.Monetail.Ledgers;
using Xunit;
using static Monetail.Api.Tests.AuthDatabaseFixture;
using static Monetail.Api.Tests.RecordApiTestData;

namespace Monetail.Api.Tests;

public sealed partial class LedgerAccountStateTests
{
    [Fact]
    public async Task DeleteRemovesOnlyOwnedAdministrationAndUpdatesCurrentAndFormerMembersAtomically()
    {
        await using var f = await RecordApiFixture.Create();
        var db = f.App.Database;
        var target = Assert.Single((await ListAsync(f.Client)).Ledgers);
        f.Role("Admin", f.Owner);
        var keep = await CreateAsync(f.Client, "残す");
        var guestAccount = await f.App.AddAccountAsync();
        var formerAccount = await f.App.AddAccountAsync();
        using var guest = await LoginAsync(f.App, guestAccount);
        using var former = await LoginAsync(f.App, formerAccount);
        await JoinLedgerAsync(f.Client, guest, target.LedgerId);
        await JoinLedgerAsync(f.Client, former, target.LedgerId);
        using var ownerOpen = await f.Client.PostAsync($"/ledgers/{keep.LedgerId:D}/open", null);
        using var guestOpen = await guest.PostAsync($"/ledgers/{target.LedgerId:D}/open", null);
        using var formerOpen = await former.PostAsync($"/ledgers/{target.LedgerId:D}/open", null);
        Assert.All(new[] { ownerOpen, guestOpen, formerOpen }, r => Assert.Equal(HttpStatusCode.OK, r.StatusCode));
        var targetKey = DbUuid(target.LedgerId);
        var formerRevision = db.Scalar($"SELECT revision FROM ledger_members WHERE ledger_id='{targetKey}' AND auth_user_id='{formerAccount.UserId}'");
        using var exclude = await f.Client.DeleteAsync($"/ledgers/{target.LedgerId:D}/members/{formerAccount.UserId}?revision={formerRevision}");
        Assert.Equal(HttpStatusCode.OK, exclude.StatusCode);
        var formerBefore = await ListAsync(former);
        var guestBefore = await ListAsync(guest);
        var ownerBefore = await ListAsync(f.Client);
        var keepRank = db.Scalar($"SELECT display_order FROM ledger_members WHERE ledger_id='{DbUuid(keep.LedgerId)}'");
        string[] childTables = ["ledger_invitations", "ledger_members", "ledger_people", "ledger_categories", "ledger_payment_methods"];
        var untouchedTables = db.Tables().Except(childTables).Except(["ledgers", "ledger_account_state"]).ToArray();
        var untouched = db.Snapshot(untouchedTables);
        Assert.All(childTables, table => Assert.True((long)db.Scalar($"SELECT count(*) FROM {table} WHERE ledger_id='{targetKey}'")! > 0));

        using var deleted = await f.Client.DeleteAsync(DeleteLedgerRoute(target));
        Assert.Equal(HttpStatusCode.OK, deleted.StatusCode);
        Assert.Equal("application/json", deleted.Content.Headers.ContentType?.MediaType);
        var result = (await deleted.Content.ReadFromJsonAsync<LedgerListResponse>())!;
        Assert.Equal(keep, Assert.Single(result.Ledgers));
        Assert.NotEqual(ownerBefore.OrderRevision, result.OrderRevision);
        Assert.Equal(4, result.OrderRevision.Version);
        AssertSameList(result, await ListAsync(f.Client));
        var guestAfter = await ListAsync(guest);
        Assert.Empty(guestAfter.Ledgers);
        Assert.NotEqual(guestBefore.OrderRevision, guestAfter.OrderRevision);
        Assert.Equal(4, guestAfter.OrderRevision.Version);
        AssertSameList(formerBefore, await ListAsync(former));
        Assert.Equal(0L, db.Scalar($"SELECT count(*) FROM ledger_account_state WHERE last_opened_ledger_id='{targetKey}'"));
        Assert.Equal(DbUuid(keep.LedgerId), db.Scalar($"SELECT last_opened_ledger_id FROM ledger_account_state WHERE auth_user_id='{f.App.UserId}'"));
        Assert.Equal(keepRank, db.Scalar($"SELECT display_order FROM ledger_members WHERE ledger_id='{DbUuid(keep.LedgerId)}'"));
        Assert.All(childTables, table => Assert.Equal(0L, db.Scalar($"SELECT count(*) FROM {table} WHERE ledger_id='{targetKey}'")));
        Assert.Equal(0L, db.Scalar($"SELECT count(*) FROM ledgers WHERE id='{targetKey}'"));
        Assert.Equal(untouched, db.Snapshot(untouchedTables));
        var after = db.Snapshot();
        using var replay = await f.Client.DeleteAsync(DeleteLedgerRoute(target));
        await NotFoundAssertions.AssertResponseAsync(replay);
        using var reopened = await guest.PostAsync("/ledgers/open-last", null);
        Assert.Equal(HttpStatusCode.OK, reopened.StatusCode);
        Assert.Equal(JsonValueKind.Null, (await reopened.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("ledger").ValueKind);
        Assert.Equal(after, db.Snapshot());
    }

    [Fact]
    public async Task DeleteLastLedgerReturnsPersistedEmptyListAndRetainsPriorCreationSuccess()
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var client = await LoginAsync(app);
        var input = new { name = "最後", requestId = Guid.NewGuid() };
        using var created = await client.PostBusinessAsync("/ledgers", input);
        var ledger = await created.ReadCreatedLedgerAsync();
        var before = await ListAsync(client);
        var creationLog = app.Database.Snapshot(["operation_requests"]);
        using var deleted = await client.DeleteAsync(DeleteLedgerRoute(ledger));
        Assert.Equal(HttpStatusCode.OK, deleted.StatusCode);
        var result = (await deleted.Content.ReadFromJsonAsync<LedgerListResponse>())!;
        Assert.Empty(result.Ledgers);
        Assert.NotEqual(before.OrderRevision, result.OrderRevision);
        AssertSameList(result, await ListAsync(client));
        using var replay = await client.PostBusinessAsync("/ledgers", input);
        await NotFoundAssertions.AssertResponseAsync(replay);
        Assert.Equal(creationLog, app.Database.Snapshot(["operation_requests"]));
    }

    [Theory]
    [InlineData("receipt")]
    [InlineData("transfer")]
    public async Task DeleteChecksInputThenRowVersionThenExistingRecordAndNeverCascades(string record)
    {
        await using var f = await RecordApiFixture.Create();
        if (record == "receipt")
            await f.CreateReceipt(f.Input());
        else
            await CreateTransfer(f, TransferInput(f));
        var target = Assert.Single((await ListAsync(f.Client)).Ledgers);
        var before = f.Snapshot();
        var route = $"/ledgers/{target.LedgerId:D}";
        var cases = new (string Query, string Field)[]
        {
            ("", "revision"),
            ("?revision=bad", "revision"),
            ($"?revision={Guid.Empty:D}", "revision"),
            ($"?revision={target.Revision:D}&REVISION={target.Revision:D}", "revision"),
            ($"?extra=1&revision={Guid.NewGuid():D}", "extra")
        };
        foreach (var (query, field) in cases)
        {
            using var invalid = await f.Client.DeleteAsync(route + query);
            await AssertOrderInputErrorAsync(invalid, field);
        }
        using var stale = await f.Client.DeleteAsync($"{route}?revision={Guid.NewGuid():D}");
        await AssertOrderConflictAsync(stale);
        using var blocked = await f.Client.DeleteAsync(DeleteLedgerRoute(target));
        await AssertDeleteReferencedAsync(blocked);
        Assert.Equal(before, f.Snapshot());
    }

    [Fact]
    public async Task DeleteRequiresTargetAdminBeforeReportingQueryOrVersionErrors()
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var admin = await LoginAsync(app);
        var ledger = await CreateAsync(admin, "対象");
        var otherAccount = await app.AddAccountAsync();
        using var other = await LoginAsync(app, otherAccount);
        using var anon = app.Client();
        await LoginTestApp.CsrfAsync(anon);
        var malformed = $"/ledgers/{ledger.LedgerId:D}?unexpected=1";
        using var unauthenticated = await anon.DeleteAsync(malformed);
        Assert.Equal(HttpStatusCode.Unauthorized, unauthenticated.StatusCode);
        using var excluded = await other.DeleteAsync(malformed);
        await NotFoundAssertions.AssertResponseAsync(excluded);
        await JoinLedgerAsync(admin, other, ledger.LedgerId);
        foreach (var role in new[] { "Viewer", "Editor" })
        {
            app.Database.Execute($"UPDATE ledger_members SET role='{role}' WHERE auth_user_id='{otherAccount.UserId}'");
            var before = app.Database.Snapshot();
            using var denied = await other.DeleteAsync(malformed);
            await ForbiddenAssertions.AssertResponseAsync(denied);
            using var valid = await other.DeleteAsync(DeleteLedgerRoute(ledger));
            await ForbiddenAssertions.AssertResponseAsync(valid);
            Assert.Equal(before, app.Database.Snapshot());
        }
        using var missing = await admin.DeleteAsync($"/ledgers/{Guid.NewGuid():D}?unexpected=1");
        await NotFoundAssertions.AssertResponseAsync(missing);
    }

    [Fact]
    public async Task DeleteAndDemotionOfItsActorCannotBothCommit()
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var owner = await LoginAsync(app);
        var guestAccount = await app.AddAccountAsync();
        using var guest = await LoginAsync(app, guestAccount);
        var target = await CreateAsync(owner, "対象");
        await JoinLedgerAsync(owner, guest, target.LedgerId);
        app.Database.Execute($"UPDATE ledger_members SET role='Admin' WHERE auth_user_id='{guestAccount.UserId}'");
        var memberRevision = app.Database.Scalar($"SELECT revision FROM ledger_members WHERE auth_user_id='{guestAccount.UserId}'");
        var demoting = owner.PatchAsJsonAsync($"/ledgers/{target.LedgerId:D}/members/{guestAccount.UserId}", new { revision = memberRevision, role = "Viewer" });
        var deleting = guest.DeleteAsync(DeleteLedgerRoute(target));
        using var demoted = await demoting;
        using var deleted = await deleting;
        if (demoted.StatusCode == HttpStatusCode.OK)
        {
            await ForbiddenAssertions.AssertResponseAsync(deleted);
            Assert.Equal("Viewer", Assert.Single((await ListAsync(guest)).Ledgers).Role);
        }
        else
        {
            await NotFoundAssertions.AssertResponseAsync(demoted);
            Assert.Equal(HttpStatusCode.OK, deleted.StatusCode);
            Assert.Empty((await ListAsync(owner)).Ledgers);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DeleteNeverConvertsUnrelatedStoreFailuresIntoReferencedAndRollsBackAllSteps(bool foreignKey)
    {
        await using var f = await RecordApiFixture.Create();
        var ledger = Assert.Single((await ListAsync(f.Client)).Ledgers);
        using var opened = await f.Client.PostAsync($"/ledgers/{ledger.LedgerId:D}/open", null);
        Assert.Equal(HttpStatusCode.OK, opened.StatusCode);
        await IssueLedgerInvitationAsync(f.Client, ledger.LedgerId);
        if (foreignKey)
        {
            f.App.Database.Execute("CREATE TABLE unexpected_reference (id TEXT REFERENCES ledgers(id) ON DELETE RESTRICT)");
            f.App.Database.Execute($"INSERT INTO unexpected_reference VALUES ('{DbUuid(ledger.LedgerId)}')");
        }
        else
        {
            f.App.Database.Execute("CREATE TRIGGER fail_delete AFTER DELETE ON ledgers BEGIN SELECT RAISE(ABORT,'synthetic-delete-failure'); END");
        }
        var before = f.Snapshot();
        using var failed = await f.Client.DeleteAsync(DeleteLedgerRoute(ledger));
        Assert.Equal(HttpStatusCode.InternalServerError, failed.StatusCode);
        StoreProblemAssertions.AssertInternalError(await failed.Content.ReadFromJsonAsync<JsonElement>());
        Assert.Equal(before, f.Snapshot());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DeleteAndRecordCreationCannotBothCommitOrLeaveAnOrphan(bool receipt)
    {
        await using var f = await RecordApiFixture.Create();
        var ledger = Assert.Single((await ListAsync(f.Client)).Ledgers);
        using var another = await LoginAsync(f.App);
        var creating = another.PostBusinessAsync(receipt ? f.Root : TransferRoot(f), receipt ? f.Input() : TransferInput(f));
        var deleting = f.Client.DeleteAsync(DeleteLedgerRoute(ledger));
        using var created = await creating;
        using var deleted = await deleting;
        if (created.StatusCode == HttpStatusCode.Created)
        {
            await AssertDeleteReferencedAsync(deleted);
            Assert.Single((await ListAsync(f.Client)).Ledgers);
        }
        else
        {
            await NotFoundAssertions.AssertResponseAsync(created);
            Assert.Equal(HttpStatusCode.OK, deleted.StatusCode);
            Assert.Empty((await ListAsync(f.Client)).Ledgers);
        }
        var expected = created.StatusCode == HttpStatusCode.Created ? 1L : 0L;
        var table = receipt ? "ledger_receipts" : "ledger_transfers";
        Assert.Equal(expected, f.App.Database.Scalar($"SELECT count(*) FROM {table}"));
        Assert.Equal(0L, f.App.Database.Scalar("SELECT count(*) FROM pragma_foreign_key_check"));
    }

    private static string DeleteLedgerRoute(LedgerResponse ledger) => $"/ledgers/{ledger.LedgerId:D}?revision={ledger.Revision:D}";

    private static async Task AssertDeleteReferencedAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.EndsWith("#referenced", body.GetProperty("type").GetString());
        Assert.Equal(409, body.GetProperty("status").GetInt32());
        Assert.Equal(new[] { "detail", "status", "title", "type" }, body.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal));
    }
}
