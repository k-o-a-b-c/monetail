using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Monetail.Api.Features.Monetail.Ledgers;
using Xunit;
using static Monetail.Api.Tests.AuthDatabaseFixture;

namespace Monetail.Api.Tests;

public sealed partial class LedgerAccountStateTests
{
    [Fact]
    public async Task RenameChangesOnlyNameAndRowRevisionForAllMembersAndPreservesCreationReplay()
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var owner = await LoginAsync(app);
        var guestAccount = await app.AddAccountAsync();
        using var guest = await LoginAsync(app, guestAccount);
        var requestId = Guid.NewGuid();
        using var creation = await owner.PostBusinessAsync("/ledgers", new { name = "元の名前", requestId });
        var target = await creation.ReadCreatedLedgerAsync();
        var other = await CreateAsync(owner, "同名");
        await JoinLedgerAsync(owner, guest, target.LedgerId);
        await JoinLedgerAsync(owner, guest, other.LedgerId);
        var guestList = await ListAsync(guest);
        using var order = await SaveLedgerOrderAsync(guest, guestList.OrderRevision, [other.LedgerId, target.LedgerId]);
        Assert.Equal(HttpStatusCode.OK, order.StatusCode);
        using var openedOwner = await owner.PostAsync($"/ledgers/{other.LedgerId:D}/open", null);
        using var openedGuest = await guest.PostAsync($"/ledgers/{target.LedgerId:D}/open", null);
        Assert.Equal(HttpStatusCode.OK, openedOwner.StatusCode);
        Assert.Equal(HttpStatusCode.OK, openedGuest.StatusCode);
        var ownerBefore = await ListAsync(owner);
        var guestBefore = await ListAsync(guest);
        var untouched = app.Database.Snapshot(app.Database.Tables().Except(["ledgers"]));
        var targetId = DbUuid(target.LedgerId);
        var fixedColumns = app.Database.Scalar($"SELECT id || people_order_revision || category_order_revision || created_by_auth_user_id || created_at_utc FROM ledgers WHERE id='{targetId}'");

        using var renamed = await RenameLedgerAsync(owner, target.LedgerId, new { revision = target.Revision, name = "  同\r\n名  " });
        Assert.Equal(HttpStatusCode.OK, renamed.StatusCode);
        Assert.Equal("application/json", renamed.Content.Headers.ContentType?.MediaType);
        var result = (await renamed.Content.ReadFromJsonAsync<LedgerListResponse>())!;
        var updated = Assert.Single(result.Ledgers, row => row.LedgerId == target.LedgerId);
        Assert.Equal("同名", updated.Name);
        Assert.NotEqual(target.Revision, updated.Revision);
        Assert.Equal(4, updated.Revision.Version);
        AssertSameList(ownerBefore with { Ledgers = [updated, other] }, result);
        AssertSameList(result, await ListAsync(owner));
        var expectedGuest = guestBefore with
        {
            Ledgers = guestBefore.Ledgers.Select(row => row.LedgerId == target.LedgerId
                ? row with { Name = updated.Name, Revision = updated.Revision } : row).ToArray()
        };
        AssertSameList(expectedGuest, await ListAsync(guest));
        Assert.Equal(untouched, app.Database.Snapshot(app.Database.Tables().Except(["ledgers"])));
        Assert.Equal(fixedColumns, app.Database.Scalar($"SELECT id || people_order_revision || category_order_revision || created_by_auth_user_id || created_at_utc FROM ledgers WHERE id='{targetId}'"));
        var after = app.Database.Snapshot();
        using var replay = await owner.PostBusinessAsync("/ledgers", new { name = "元の名前", requestId });
        Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
        AssertSameList(result, (await replay.Content.ReadFromJsonAsync<LedgerListResponse>())!);
        Assert.Equal(after, app.Database.Snapshot());
    }

    [Fact]
    public async Task RenameIsAllowedWithExistingReceiptAndKeepsAllRelatedRecords()
    {
        await using var f = await RecordApiFixture.Create();
        var receiptId = await f.CreateReceipt(f.Input());
        var ledger = Assert.Single((await ListAsync(f.Client)).Ledgers);
        f.Role("Admin", f.Owner);
        using var opened = await f.Client.PostAsync($"/ledgers/{ledger.LedgerId:D}/open", null);
        Assert.Equal(HttpStatusCode.OK, opened.StatusCode);
        var before = f.App.Database.Snapshot(f.App.Database.Tables().Except(["ledgers"]));
        using var changed = await RenameLedgerAsync(f.Client, ledger.LedgerId, new { revision = ledger.Revision, name = "記録のある家計簿" });
        Assert.Equal(HttpStatusCode.OK, changed.StatusCode);
        var updated = Assert.Single((await changed.Content.ReadFromJsonAsync<LedgerListResponse>())!.Ledgers);
        Assert.Equal(Guid.Parse(f.Owner), updated.MyPersonId);
        Assert.Equal("記録のある家計簿", updated.Name);
        Assert.Equal(before, f.App.Database.Snapshot(f.App.Database.Tables().Except(["ledgers"])));
        Assert.Equal(Guid.Parse(receiptId), Guid.Parse((await f.Get(receiptId))["receiptId"]!.GetValue<string>()));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("  A\r\nＢ\u2028  ")]
    public async Task RenameNoChangeKeepsEveryValueAndRejectsStaleRevision(string? name)
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var client = await LoginAsync(app);
        var ledger = await CreateAsync(client, "AＢ");
        var initial = await ListAsync(client);
        var before = app.Database.Snapshot();
        object Input(Guid revision) => name is null ? new { revision } : new { revision, name };
        using var unchanged = await RenameLedgerAsync(client, ledger.LedgerId, Input(ledger.Revision));
        Assert.Equal(HttpStatusCode.OK, unchanged.StatusCode);
        AssertSameList(initial, (await unchanged.Content.ReadFromJsonAsync<LedgerListResponse>())!);
        using var stale = await RenameLedgerAsync(client, ledger.LedgerId, Input(Guid.NewGuid()));
        Assert.Equal(ledger, await ReadRenameConflictAsync(stale));
        Assert.Equal(before, app.Database.Snapshot());
    }

    [Fact]
    public async Task RenameStaleRevisionReturnsOnlyTheAuthorizedTargetRowEvenAfterSuccessfulNameChange()
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var client = await LoginAsync(app);
        var ledger = await CreateAsync(client, "A");
        var other = await CreateAsync(client, "別の家計簿");
        using var changed = await RenameLedgerAsync(client, ledger.LedgerId, new { revision = ledger.Revision, name = "B" });
        Assert.Equal(HttpStatusCode.OK, changed.StatusCode);
        var current = (await changed.Content.ReadFromJsonAsync<LedgerListResponse>())!.Ledgers.Single(row => row.LedgerId == ledger.LedgerId);
        var before = app.Database.Snapshot();
        using var replay = await RenameLedgerAsync(client, ledger.LedgerId, new { revision = ledger.Revision, name = "B" });
        Assert.Equal(current, await ReadRenameConflictAsync(replay));
        Assert.DoesNotContain(other.LedgerId.ToString("D"), await replay.Content.ReadAsStringAsync());
        Assert.DoesNotContain("orderRevision", await replay.Content.ReadAsStringAsync());
        Assert.Equal(before, app.Database.Snapshot());
    }

    [Fact]
    public async Task RenameInputErrorsWinOverStaleRevision()
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var client = await LoginAsync(app);
        var ledger = await CreateAsync(client, "A");
        var stale = Guid.NewGuid().ToString("D");
        var before = app.Database.Snapshot();
        var route = RenameRoute(ledger.LedgerId);
        var cases = new (string Json, string? Field)[]
        {
            ("{}", "revision"),
            ("""{"revision":null}""", "revision"),
            ("""{"revision":0}""", "revision"),
            ("""{"revision":"00000000-0000-0000-0000-000000000000"}""", "revision"),
            ($$"""{"revision":"{{stale}}","name":null}""", "name"),
            ($$"""{"revision":"{{stale}}","name":1}""", "name"),
            ($$"""{"revision":"{{stale}}","name":" \r\n "}""", "name"),
            (JsonSerializer.Serialize(new { revision = stale, name = new string('a', 101) }), "name"),
            ($$"""{"revision":"{{stale}}","name":"\uD800"}""", null),
            ($$"""{"revision":"{{stale}}","name":"A","name":"B"}""", null),
            ($$"""{"revision":"{{stale}}","Name":"A"}""", null),
            ($$"""{"revision":"{{stale}}","requestId":"{{stale}}"}""", null),
            ("[", null),
            ("[]", null)
        };
        foreach (var (json, field) in cases)
        {
            using var invalid = await client.PatchAsync(route, new StringContent(json, Encoding.UTF8, "application/json"));
            await AssertOrderInputErrorAsync(invalid, field);
        }
        using var unknownQuery = await client.PatchAsJsonAsync(route + "?revision=" + stale, new { revision = stale });
        await AssertOrderInputErrorAsync(unknownQuery, "revision");
        Assert.Equal(before, app.Database.Snapshot());
    }

    [Theory]
    [InlineData("Viewer", HttpStatusCode.Forbidden)]
    [InlineData("Editor", HttpStatusCode.Forbidden)]
    [InlineData("NonMember", HttpStatusCode.NotFound)]
    public async Task RenameRequiresCurrentTargetAdminBeforeInputAndConflict(string role, HttpStatusCode expected)
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var owner = await LoginAsync(app);
        var otherAccount = await app.AddAccountAsync();
        using var actor = await LoginAsync(app, otherAccount);
        var ledger = await CreateAsync(owner, "非公開の名前");
        if (role != "NonMember")
        {
            await JoinLedgerAsync(owner, actor, ledger.LedgerId);
            app.Database.Execute($"UPDATE ledger_members SET role='{role}' WHERE auth_user_id='{otherAccount.UserId}'");
        }
        var actorLedger = await CreateAsync(actor, "本人のAdmin家計簿");
        var before = app.Database.Snapshot();
        var route = RenameRoute(ledger.LedgerId);
        using var malformed = await actor.PatchAsync(route + "?unexpected", new StringContent("[", Encoding.UTF8, "application/json"));
        using var stale = await actor.PatchAsJsonAsync(route, new { revision = Guid.NewGuid(), name = "変更" });
        foreach (var rejected in new[] { malformed, stale })
        {
            Assert.Equal(expected, rejected.StatusCode);
            Assert.Equal("application/problem+json", rejected.Content.Headers.ContentType?.MediaType);
            var body = await rejected.Content.ReadFromJsonAsync<JsonElement>();
            Assert.EndsWith(expected == HttpStatusCode.Forbidden ? "#forbidden" : "#not_found", body.GetProperty("type").GetString());
            Assert.False(body.TryGetProperty("latest", out _));
            Assert.False(body.TryGetProperty("errors", out _));
            Assert.DoesNotContain(ledger.Name, await rejected.Content.ReadAsStringAsync());
        }
        using var unknown = await actor.PatchAsJsonAsync(RenameRoute(Guid.NewGuid()), new { revision = ledger.Revision });
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
        // 初期管理者の全体Admin権限で別家計簿の参加・Adminを代替できない。
        using var globalAdmin = await RenameLedgerAsync(owner, actorLedger.LedgerId, new { revision = actorLedger.Revision });
        Assert.Equal(HttpStatusCode.NotFound, globalAdmin.StatusCode);
        Assert.Equal(before, app.Database.Snapshot());
    }

    [Fact]
    public async Task RenameRejectsAnonymousAndRevokedSessionsWithoutMutatingTheLedger()
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var client = await LoginAsync(app);
        var ledger = await CreateAsync(client, "A");
        using var anonymous = app.Client();
        await LoginTestApp.CsrfAsync(anonymous);
        var input = new { revision = ledger.Revision, name = "B" };
        var before = app.Database.Snapshot();
        using var rejected = await RenameLedgerAsync(anonymous, ledger.LedgerId, input);
        Assert.Equal(HttpStatusCode.Unauthorized, rejected.StatusCode);
        Assert.Equal(before, app.Database.Snapshot());
        app.Database.Execute($"UPDATE auth_sessions SET revoked_at_utc=created_at_utc WHERE auth_user_id='{app.UserId}'");
        var revokedBefore = app.Database.Snapshot();
        using var revoked = await RenameLedgerAsync(client, ledger.LedgerId, input);
        Assert.Equal(HttpStatusCode.Unauthorized, revoked.StatusCode);
        Assert.Equal(revokedBefore, app.Database.Snapshot());
    }

    [Theory]
    [InlineData("csrf", HttpStatusCode.BadRequest)]
    [InlineData("origin", HttpStatusCode.Forbidden)]
    [InlineData("large", HttpStatusCode.RequestEntityTooLarge)]
    [InlineData("media", HttpStatusCode.UnsupportedMediaType)]
    public async Task RenameUsesProtectedWriteBoundary(string invalid, HttpStatusCode expected)
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var client = await LoginAsync(app);
        var ledger = await CreateAsync(client, "A");
        var before = app.Database.Snapshot();
        if (invalid == "csrf")
            client.DefaultRequestHeaders.Remove("X-CSRF-TOKEN");
        if (invalid == "origin")
        {
            client.DefaultRequestHeaders.Remove("Origin");
            client.DefaultRequestHeaders.Add("Origin", "https://other.example.test");
        }
        var body = invalid == "large" ? new string('a', 70000) : JsonSerializer.Serialize(new { revision = ledger.Revision, name = "B" });
        using var response = await client.PatchAsync(RenameRoute(ledger.LedgerId), new StringContent(body, Encoding.UTF8, invalid == "media" ? "text/plain" : "application/json"));
        Assert.Equal(expected, response.StatusCode);
        if (invalid == "media")
            Assert.Equal("application/json", Assert.Single(response.Headers.GetValues("Accept-Patch")));
        Assert.Equal(before, app.Database.Snapshot());
    }

    [Fact]
    public async Task ConcurrentRenamesWithSameRevisionCommitExactlyOnce()
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var first = await LoginAsync(app);
        using var second = await LoginAsync(app);
        var ledger = await CreateAsync(first, "A");
        var initial = await ListAsync(first);
        var responses = await Task.WhenAll(
            RenameLedgerAsync(first, ledger.LedgerId, new { revision = ledger.Revision, name = "B" }),
            RenameLedgerAsync(second, ledger.LedgerId, new { revision = ledger.Revision, name = "C" }));
        try
        {
            var saved = Assert.Single(responses, row => row.StatusCode == HttpStatusCode.OK);
            var conflict = Assert.Single(responses, row => row.StatusCode == HttpStatusCode.Conflict);
            var result = (await saved.Content.ReadFromJsonAsync<LedgerListResponse>())!;
            Assert.Equal(initial.OrderRevision, result.OrderRevision);
            Assert.Equal(Assert.Single(result.Ledgers), await ReadRenameConflictAsync(conflict));
            AssertSameList(result, await ListAsync(first));
        }
        finally
        {
            foreach (var response in responses)
                response.Dispose();
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ConcurrentRoleLossAndRenameSerializeWithoutUnauthorizedConflictDisclosure(bool exclude)
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var owner = await LoginAsync(app);
        var otherAccount = await app.AddAccountAsync();
        using var other = await LoginAsync(app, otherAccount);
        var ledger = await CreateAsync(owner, "A");
        await JoinLedgerAsync(owner, other, ledger.LedgerId);
        var account = otherAccount.UserId;
        app.Database.Execute($"UPDATE ledger_members SET role='Admin' WHERE auth_user_id='{account}'");
        var memberRevision = app.Database.Scalar($"SELECT revision FROM ledger_members WHERE auth_user_id='{account}'");
        var target = $"/ledgers/{ledger.LedgerId:D}/members/{account}";
        var rename = RenameLedgerAsync(other, ledger.LedgerId, new { revision = ledger.Revision, name = "B" });
        var loseRole = exclude
            ? owner.DeleteAsync(target + "?revision=" + memberRevision)
            : owner.PatchAsJsonAsync(target, new { revision = memberRevision, role = "Editor" });
        using var changed = await loseRole;
        using var renamed = await rename;
        Assert.Equal(HttpStatusCode.OK, changed.StatusCode);
        var current = Assert.Single((await ListAsync(owner)).Ledgers);
        if (renamed.StatusCode == HttpStatusCode.OK)
        {
            var response = Assert.Single((await renamed.Content.ReadFromJsonAsync<LedgerListResponse>())!.Ledgers);
            Assert.Equal("Admin", response.Role);
            Assert.Equal("B", current.Name);
            Assert.Equal(response.Revision, current.Revision);
        }
        else
        {
            Assert.Equal(exclude ? HttpStatusCode.NotFound : HttpStatusCode.Forbidden, renamed.StatusCode);
            Assert.Equal(ledger, current);
        }
        using var rejected = await RenameLedgerAsync(other, ledger.LedgerId, new { revision = Guid.NewGuid(), name = "C" });
        Assert.Equal(exclude ? HttpStatusCode.NotFound : HttpStatusCode.Forbidden, rejected.StatusCode);
        Assert.False((await rejected.Content.ReadFromJsonAsync<JsonElement>()).TryGetProperty("latest", out _));
    }

    [Fact]
    public async Task RenameFailureRollsBackNameAndRevisionAndDoesNotPublishInternalError()
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var client = await LoginAsync(app);
        var original = await CreateAsync(client, "A");
        app.Database.Execute("CREATE TRIGGER fail_rename AFTER UPDATE OF revision ON ledgers BEGIN SELECT RAISE(ABORT,'synthetic-rename-error'); END");
        var before = app.Database.Snapshot();
        var input = new { revision = original.Revision, name = "B" };
        using var failed = await RenameLedgerAsync(client, original.LedgerId, input);
        Assert.Equal(HttpStatusCode.InternalServerError, failed.StatusCode);
        StoreProblemAssertions.AssertInternalError(await failed.Content.ReadFromJsonAsync<JsonElement>());
        Assert.DoesNotContain("synthetic-rename-error", await failed.Content.ReadAsStringAsync());
        Assert.Equal(before, app.Database.Snapshot());
        app.Database.Execute("DROP TRIGGER fail_rename");
        using var recovered = await RenameLedgerAsync(client, original.LedgerId, input);
        Assert.Equal(HttpStatusCode.OK, recovered.StatusCode);
    }

    private static string RenameRoute(Guid ledgerId) => $"/ledgers/{ledgerId:D}";
    private static Task<HttpResponseMessage> RenameLedgerAsync(HttpClient client, Guid ledgerId, object input) =>
        client.PatchAsJsonAsync(RenameRoute(ledgerId), input);

    private static async Task<LedgerResponse> ReadRenameConflictAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.EndsWith("#revision_conflict", body.GetProperty("type").GetString());
        Assert.Equal(409, body.GetProperty("status").GetInt32());
        Assert.False(body.TryGetProperty("errors", out _));
        return body.GetProperty("latest").Deserialize<LedgerResponse>(JsonSerializerOptions.Web)!;
    }
}
