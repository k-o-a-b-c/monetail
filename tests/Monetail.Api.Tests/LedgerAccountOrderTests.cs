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
    private const string OrderRoute = "/ledgers/order";

    [Fact]
    public async Task FirstDirectOrderConflictsWithPersistedEmptyListAndCanRetryUnchanged()
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var client = await LoginAsync(app);
        using var conflict = await SaveLedgerOrderAsync(client, Guid.NewGuid(), []);
        var latest = await ReadOrderConflictAsync(conflict);
        Assert.Empty(latest.Ledgers);
        Assert.NotEqual(Guid.Empty, latest.OrderRevision);
        Assert.Equal(DbUuid(latest.OrderRevision), app.Database.Scalar("SELECT order_revision FROM ledger_account_state"));
        Assert.Equal(DBNull.Value, app.Database.Scalar("SELECT last_opened_ledger_id FROM ledger_account_state"));
        var before = app.Database.Snapshot();
        using var unchanged = await SaveLedgerOrderAsync(client, latest.OrderRevision, []);
        Assert.Equal(HttpStatusCode.OK, unchanged.StatusCode);
        AssertSameList(latest, (await unchanged.Content.ReadFromJsonAsync<LedgerListResponse>())!);
        AssertSameList(latest, await ListAsync(client));
        Assert.Equal(before, app.Database.Snapshot());
    }

    [Fact]
    public async Task ExclusionOfLastMembershipReturnsEmptyLatestWithoutChangingLastSelection()
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var owner = await LoginAsync(app);
        var account = await app.AddAccountAsync();
        using var guest = await LoginAsync(app, account);
        var ledger = await CreateAsync(owner, "A");
        await JoinLedgerAsync(owner, guest, ledger.LedgerId);
        using var opened = await guest.PostAsync($"/ledgers/{ledger.LedgerId:D}/open", null);
        Assert.Equal(HttpStatusCode.OK, opened.StatusCode);
        var initial = await ListAsync(guest);
        var memberRevision = app.Database.Scalar($"SELECT revision FROM ledger_members WHERE ledger_id='{DbUuid(ledger.LedgerId)}' AND auth_user_id='{account.UserId}'");
        using var excluded = await owner.DeleteAsync($"/ledgers/{ledger.LedgerId:D}/members/{account.UserId}?revision={memberRevision}");
        Assert.Equal(HttpStatusCode.OK, excluded.StatusCode);
        var before = app.Database.Snapshot();
        using var conflict = await SaveLedgerOrderAsync(guest, initial.OrderRevision, [ledger.LedgerId]);
        var latest = await ReadOrderConflictAsync(conflict);
        Assert.Empty(latest.Ledgers);
        Assert.NotEqual(initial.OrderRevision, latest.OrderRevision);
        AssertSameList(latest, await ListAsync(guest));
        Assert.Equal(DbUuid(ledger.LedgerId), app.Database.Scalar($"SELECT last_opened_ledger_id FROM ledger_account_state WHERE auth_user_id='{account.UserId}'"));
        Assert.Equal(before, app.Database.Snapshot());
    }

    [Fact]
    public async Task FirstOrderFailsWithoutPublishingUnpersistedInitialRevision()
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var client = await LoginAsync(app);
        app.Database.Execute("CREATE TRIGGER fail_order_initialization BEFORE INSERT ON ledger_account_state BEGIN SELECT RAISE(ABORT,'synthetic-order-initialization'); END");
        var before = app.Database.Snapshot();
        using var failed = await SaveLedgerOrderAsync(client, Guid.NewGuid(), []);
        Assert.Equal(HttpStatusCode.InternalServerError, failed.StatusCode);
        StoreProblemAssertions.AssertInternalError(await failed.Content.ReadFromJsonAsync<JsonElement>());
        Assert.Equal(before, app.Database.Snapshot());
        Assert.DoesNotContain("synthetic-order-initialization", await failed.Content.ReadAsStringAsync());
        app.Database.Execute("DROP TRIGGER fail_order_initialization");
        using var conflict = await SaveLedgerOrderAsync(client, Guid.NewGuid(), []);
        AssertSameList(await ListAsync(client), await ReadOrderConflictAsync(conflict));
    }

    [Theory]
    [InlineData("Viewer")]
    [InlineData("Editor")]
    [InlineData("Admin")]
    public async Task AccountOrderDoesNotChangeSharedLedgerOrOtherAccount(string role)
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var owner = await LoginAsync(app);
        var otherAccount = await app.AddAccountAsync();
        using var guest = await LoginAsync(app, otherAccount);
        var first = await CreateAsync(owner, "A");
        var second = await CreateAsync(owner, "B");
        await JoinLedgerAsync(owner, guest, first.LedgerId);
        await JoinLedgerAsync(owner, guest, second.LedgerId);
        app.Database.Execute($"UPDATE ledger_members SET role='{role}' WHERE auth_user_id='{otherAccount.UserId}'");
        using var openOwner = await owner.PostAsync($"/ledgers/{first.LedgerId:D}/open", null);
        using var openGuest = await guest.PostAsync($"/ledgers/{second.LedgerId:D}/open", null);
        Assert.Equal(HttpStatusCode.OK, openOwner.StatusCode);
        Assert.Equal(HttpStatusCode.OK, openGuest.StatusCode);
        var guestBefore = await ListAsync(guest);
        var ownerBefore = await ListAsync(owner);
        var untouched = app.Database.Snapshot(app.Database.Tables().Except(["ledger_members", "ledger_account_state"]));
        var membershipRevisions = app.Database.Scalar("SELECT group_concat(revision, '|') FROM (SELECT revision FROM ledger_members ORDER BY auth_user_id,ledger_id)");
        using var saved = await SaveLedgerOrderAsync(guest, guestBefore.OrderRevision, [second.LedgerId, first.LedgerId]);
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        var body = (await saved.Content.ReadFromJsonAsync<LedgerListResponse>())!;
        Assert.Equal(guestBefore.Ledgers.Reverse(), body.Ledgers);
        Assert.NotEqual(guestBefore.OrderRevision, body.OrderRevision);
        Assert.Equal(4, body.OrderRevision.Version);
        Assert.Equal(0L, app.Database.Scalar($"SELECT display_order FROM ledger_members WHERE auth_user_id='{otherAccount.UserId}' AND ledger_id='{DbUuid(second.LedgerId)}'"));
        Assert.Equal(1L, app.Database.Scalar($"SELECT display_order FROM ledger_members WHERE auth_user_id='{otherAccount.UserId}' AND ledger_id='{DbUuid(first.LedgerId)}'"));
        AssertSameList(ownerBefore, await ListAsync(owner));
        AssertSameList(body, await ListAsync(guest));
        Assert.Equal(DbUuid(first.LedgerId), app.Database.Scalar($"SELECT last_opened_ledger_id FROM ledger_account_state WHERE auth_user_id='{app.UserId}'"));
        Assert.Equal(DbUuid(second.LedgerId), app.Database.Scalar($"SELECT last_opened_ledger_id FROM ledger_account_state WHERE auth_user_id='{otherAccount.UserId}'"));
        Assert.Equal(membershipRevisions, app.Database.Scalar("SELECT group_concat(revision, '|') FROM (SELECT revision FROM ledger_members ORDER BY auth_user_id,ledger_id)"));
        Assert.Equal(untouched, app.Database.Snapshot(app.Database.Tables().Except(["ledger_members", "ledger_account_state"])));
    }

    [Theory]
    [InlineData(1, false)]
    [InlineData(2, false)]
    [InlineData(2, true)]
    public async Task UnchangedOrderKeepsRanksEvenWhenGappedOrTied(int count, bool tied)
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var client = await LoginAsync(app);
        for (var i = 0; i < count; i++)
            await CreateAsync(client, $"家計簿{i}");
        app.Database.Execute(tied ? "UPDATE ledger_members SET display_order=7" : "UPDATE ledger_members SET display_order=display_order*5+4");
        var initial = await ListAsync(client);
        var before = app.Database.Snapshot();
        var ids = initial.Ledgers.Select(row => row.LedgerId).ToArray();
        using var same = await SaveLedgerOrderAsync(client, initial.OrderRevision, ids);
        Assert.Equal(HttpStatusCode.OK, same.StatusCode);
        AssertSameList(initial, (await same.Content.ReadFromJsonAsync<LedgerListResponse>())!);
        using var stale = await SaveLedgerOrderAsync(client, Guid.NewGuid(), ids);
        AssertSameList(initial, await ReadOrderConflictAsync(stale));
        Assert.Equal(before, app.Database.Snapshot());
    }

    [Fact]
    public async Task ValidationRejectsBadInputBeforeConflictButConflictBeforeWholeSetValidation()
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var client = await LoginAsync(app);
        using var anonymous = app.Client();
        var first = await CreateAsync(client, "A");
        var stale = (await ListAsync(client)).OrderRevision;
        var second = await CreateAsync(client, "B");
        using var other = await LoginAsync(app, await app.AddAccountAsync());
        var hidden = await CreateAsync(other, "非公開");
        var latest = await ListAsync(client);
        var before = app.Database.Snapshot();
        using var unauthorized = await SaveLedgerOrderAsync(anonymous, stale, []);
        Assert.Equal(HttpStatusCode.Unauthorized, unauthorized.StatusCode);
        var inputs = new (string Json, string? Field)[]
        {
            ("{}", "revision"),
            ("{\"revision\":null,\"ledgerIds\":[]}", "revision"),
            ($$"""{"revision":"{{Guid.Empty:D}}","ledgerIds":[]}""", "revision"),
            ($$"""{"revision":"{{stale:D}}","ledgerIds":null}""", "ledgerIds"),
            ($$"""{"revision":"{{stale:D}}","ledgerIds":[null]}""", "ledgerIds"),
            ($$"""{"revision":"{{stale:D}}","ledgerIds":["{{Guid.Empty:D}}"]}""", "ledgerIds"),
            ($$"""{"revision":"{{stale:D}}","ledgerIds":["{{first.LedgerId:D}}","{{first.LedgerId.ToString("D").ToUpperInvariant()}}"]}""", "ledgerIds"),
            ($$"""{"revision":"{{stale:D}}","ledgerIds":["\uD800"]}""", null),
            ($$"""{"revision":"{{stale:D}}","ledgerIds":[],"ledgerIds":[]}""", null),
            ($$"""{"revision":"{{stale:D}}","ledgerIds":[],"accountId":"{{app.UserId}}"}""", null)
        };
        foreach (var (json, field) in inputs)
        {
            using var response = await client.PutAsync(OrderRoute, new StringContent(json, Encoding.UTF8, "application/json"));
            await AssertOrderInputErrorAsync(response, field);
        }
        using var invalidQuery = await client.PutBusinessAsync(OrderRoute + "?other=1", new { revision = stale, ledgerIds = new[] { first.LedgerId } });
        await AssertOrderInputErrorAsync(invalidQuery, "other");
        foreach (var ids in new[] { new[] { first.LedgerId }, new[] { first.LedgerId, hidden.LedgerId }, new[] { first.LedgerId, second.LedgerId, Guid.NewGuid() } })
        {
            using var staleRequest = await SaveLedgerOrderAsync(client, stale, ids);
            AssertSameList(latest, await ReadOrderConflictAsync(staleRequest));
            using var currentRequest = await SaveLedgerOrderAsync(client, latest.OrderRevision, ids);
            await AssertOrderInputErrorAsync(currentRequest, "ledgerIds");
            Assert.DoesNotContain(hidden.Name, await currentRequest.Content.ReadAsStringAsync());
        }
        Assert.Equal(before, app.Database.Snapshot());
    }

    [Theory]
    [InlineData("csrf", HttpStatusCode.BadRequest)]
    [InlineData("origin", HttpStatusCode.Forbidden)]
    [InlineData("large", HttpStatusCode.RequestEntityTooLarge)]
    [InlineData("media", HttpStatusCode.UnsupportedMediaType)]
    public async Task OrderUsesExistingProtectedWriteBoundary(string invalid, HttpStatusCode expected)
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var client = await LoginAsync(app);
        var before = app.Database.Snapshot();
        if (invalid == "csrf")
            client.DefaultRequestHeaders.Remove("X-CSRF-TOKEN");
        if (invalid == "origin")
        {
            client.DefaultRequestHeaders.Remove("Origin");
            client.DefaultRequestHeaders.Add("Origin", "https://other.example.test");
        }
        var body = invalid == "large" ? new string('a', 70000) : JsonSerializer.Serialize(new { revision = Guid.NewGuid(), ledgerIds = Array.Empty<Guid>() });
        using var response = await client.PutAsync(OrderRoute, new StringContent(body, Encoding.UTF8, invalid == "media" ? "text/plain" : "application/json"));
        Assert.Equal(expected, response.StatusCode);
        Assert.Equal(before, app.Database.Snapshot());
    }

    [Fact]
    public async Task ConcurrentFirstDirectOrdersSharePersistedConflictRevision()
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var client = await LoginAsync(app);
        var responses = await Task.WhenAll(SaveLedgerOrderAsync(client, Guid.NewGuid(), []),
            SaveLedgerOrderAsync(client, Guid.NewGuid(), []));
        try
        {
            var first = await ReadOrderConflictAsync(responses[0]);
            var second = await ReadOrderConflictAsync(responses[1]);
            Assert.Empty(first.Ledgers);
            AssertSameList(first, second);
            AssertSameList(first, await ListAsync(client));
            Assert.Equal(1L, app.Database.Scalar("SELECT COUNT(*) FROM ledger_account_state"));
        }
        finally
        {
            foreach (var response in responses)
                response.Dispose();
        }
    }

    [Theory]
    [InlineData("ledger_account_state", "order_revision")]
    [InlineData("ledger_members", "display_order")]
    public async Task OrderWriteFailureRollsBackAllRanksAndRevision(string table, string column)
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var client = await LoginAsync(app);
        var first = await CreateAsync(client, "A");
        var second = await CreateAsync(client, "B");
        var original = await ListAsync(client);
        app.Database.Execute($"CREATE TRIGGER fail_order BEFORE UPDATE OF {column} ON {table} BEGIN SELECT RAISE(ABORT,'synthetic-order-error'); END");
        var before = app.Database.Snapshot();
        using var failed = await SaveLedgerOrderAsync(client, original.OrderRevision, [second.LedgerId, first.LedgerId]);
        Assert.Equal(HttpStatusCode.InternalServerError, failed.StatusCode);
        StoreProblemAssertions.AssertInternalError(await failed.Content.ReadFromJsonAsync<JsonElement>());
        Assert.DoesNotContain("synthetic-order-error", await failed.Content.ReadAsStringAsync());
        Assert.Equal(before, app.Database.Snapshot());
        app.Database.Execute("DROP TRIGGER fail_order");
        using var retry = await SaveLedgerOrderAsync(client, original.OrderRevision, [second.LedgerId, first.LedgerId]);
        Assert.Equal(HttpStatusCode.OK, retry.StatusCode);
    }

    [Fact]
    public async Task ConcurrentChangingOrdersWithOneRevisionCommitExactlyOnce()
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var first = await LoginAsync(app);
        using var second = await LoginAsync(app);
        var a = await CreateAsync(first, "A");
        var b = await CreateAsync(first, "B");
        var c = await CreateAsync(first, "C");
        var initial = await ListAsync(first);
        var responses = await Task.WhenAll(
            SaveLedgerOrderAsync(first, initial.OrderRevision, [b.LedgerId, a.LedgerId, c.LedgerId]),
            SaveLedgerOrderAsync(second, initial.OrderRevision, [c.LedgerId, b.LedgerId, a.LedgerId]));
        try
        {
            var saved = Assert.Single(responses, row => row.StatusCode == HttpStatusCode.OK);
            var conflict = Assert.Single(responses, row => row.StatusCode == HttpStatusCode.Conflict);
            var result = (await saved.Content.ReadFromJsonAsync<LedgerListResponse>())!;
            Assert.NotEqual(initial.OrderRevision, result.OrderRevision);
            AssertSameList(result, await ReadOrderConflictAsync(conflict));
            AssertSameList(result, await ListAsync(first));
        }
        finally
        {
            foreach (var response in responses)
                response.Dispose();
        }
    }

    [Theory]
    [InlineData("creation")]
    [InlineData("joining")]
    [InlineData("exclusion")]
    public async Task OrderConcurrentWithCompositionChangeUsesOneConsistentAccountState(string change)
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var client = await LoginAsync(app);
        var otherAccount = await app.AddAccountAsync();
        using var other = await LoginAsync(app, otherAccount);
        var first = await CreateAsync(client, "A");
        var second = await CreateAsync(other, "B");
        await JoinLedgerAsync(other, client, second.LedgerId);
        var third = change == "joining" ? await CreateAsync(other, "C") : null;
        var token = third is not null ? await IssueLedgerInvitationAsync(other, third.LedgerId) : null;
        var initial = await ListAsync(client);
        var memberRevision = app.Database.Scalar($"SELECT revision FROM ledger_members WHERE ledger_id='{DbUuid(second.LedgerId)}' AND auth_user_id='{app.UserId}'");
        var reorder = SaveLedgerOrderAsync(client, initial.OrderRevision, [second.LedgerId, first.LedgerId]);
        var composition = change switch
        {
            "creation" => client.PostBusinessAsync("/ledgers", new { name = "C", requestId = Guid.NewGuid() }),
            "joining" => client.PostBusinessAsync("/ledger-invitations/accept", new { token }),
            _ => other.DeleteAsync($"/ledgers/{second.LedgerId:D}/members/{app.UserId}?revision={memberRevision}")
        };
        using var changed = await composition;
        using var saved = await reorder;
        Assert.Equal(change == "creation" ? HttpStatusCode.Created : HttpStatusCode.OK, changed.StatusCode);
        var updated = await ListAsync(client);
        Assert.Equal(change == "exclusion" ? 1 : 3, updated.Ledgers.Length);
        Assert.NotEqual(initial.OrderRevision, updated.OrderRevision);
        if (saved.StatusCode == HttpStatusCode.Conflict)
            AssertSameList(updated, await ReadOrderConflictAsync(saved));
        else
        {
            Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
            var response = (await saved.Content.ReadFromJsonAsync<LedgerListResponse>())!;
            Assert.Equal(new[] { second.LedgerId, first.LedgerId }, response.Ledgers.Select(row => row.LedgerId));
            Assert.NotEqual(response.OrderRevision, updated.OrderRevision);
            Assert.Equal(change == "exclusion" ? new[] { "A" } : new[] { "B", "A", "C" }, updated.Ledgers.Select(row => row.Name));
        }
    }

    private static Task<HttpResponseMessage> SaveLedgerOrderAsync(HttpClient client, Guid revision, Guid[] ledgerIds) =>
        client.PutBusinessAsync(OrderRoute, new { revision, ledgerIds });

    private static async Task<LedgerListResponse> ListAsync(HttpClient client) =>
        (await client.GetFromJsonAsync<LedgerListResponse>("/ledgers"))!;

    private static async Task<LedgerListResponse> ReadOrderConflictAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.EndsWith("#revision_conflict", body.GetProperty("type").GetString());
        Assert.Equal(409, body.GetProperty("status").GetInt32());
        var latest = body.GetProperty("latest");
        Assert.False(body.TryGetProperty("errors", out _));
        return latest.Deserialize<LedgerListResponse>(JsonSerializerOptions.Web)!;
    }

    private static void AssertSameList(LedgerListResponse expected, LedgerListResponse actual)
    {
        Assert.Equal(expected.OrderRevision, actual.OrderRevision);
        Assert.Equal(expected.Ledgers, actual.Ledgers);
    }

    private static async Task AssertOrderInputErrorAsync(HttpResponseMessage response, string? field)
    {
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal(field, InvalidInputAssertions.ReadField(await response.Content.ReadFromJsonAsync<JsonElement>()));
    }

    private static async Task<string> IssueLedgerInvitationAsync(HttpClient owner, Guid ledgerId)
    {
        using var issue = await owner.PostBusinessAsync($"/ledgers/{ledgerId:D}/invitations", new { requestId = Guid.NewGuid() });
        Assert.Equal(HttpStatusCode.Created, issue.StatusCode);
        var invitation = await issue.Content.ReadFromJsonAsync<JsonElement>();
        return new Uri(invitation.GetProperty("url").GetString()!).Fragment["#token=".Length..];
    }

    private static async Task JoinLedgerAsync(HttpClient owner, HttpClient guest, Guid ledgerId)
    {
        var token = await IssueLedgerInvitationAsync(owner, ledgerId);
        using var joined = await guest.PostBusinessAsync("/ledger-invitations/accept", new { token });
        Assert.Equal(HttpStatusCode.OK, joined.StatusCode);
    }
}
