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
    public async Task AccountStateSchemaKeepsSelectionNullableAndMembershipOrderRequired()
    {
        await using var app = await LoginTestApp.CreateAsync();
        Assert.Equal(1L, app.Database.Scalar("SELECT pk FROM pragma_table_info('ledger_account_state') WHERE name='auth_user_id'"));
        Assert.Equal(0L, app.Database.Scalar("""SELECT "notnull" FROM pragma_table_info('ledger_account_state') WHERE name='last_opened_ledger_id'"""));
        Assert.Equal(1L, app.Database.Scalar("""SELECT "notnull" FROM pragma_table_info('ledger_account_state') WHERE name='order_revision' AND type='TEXT'"""));
        Assert.Equal(1L, app.Database.Scalar("""SELECT "notnull" FROM pragma_table_info('ledger_members') WHERE name='display_order' AND type='INTEGER'"""));
        Assert.Equal(2L, app.Database.Scalar("SELECT COUNT(*) FROM pragma_foreign_key_list('ledger_account_state') WHERE on_delete='RESTRICT'"));
    }

    [Fact]
    public async Task NoHistoryAndListingNeverSaveASelection()
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var client = await LoginAsync(app);
        var before = app.Database.Snapshot();
        using var invalid = await client.PostAsync("/ledgers/open-last?unexpected", null);
        await AssertInvalidQueryAsync(invalid);
        Assert.Equal(JsonValueKind.Null, (await OpenLastAsync(client)).GetProperty("ledger").ValueKind);
        Assert.Equal(before, app.Database.Snapshot());
        var lists = await Task.WhenAll(Enumerable.Range(0, 4)
            .Select(_ => client.GetFromJsonAsync<LedgerListResponse>("/ledgers")));
        var revision = lists[0]!.OrderRevision;
        Assert.NotEqual(Guid.Empty, revision);
        Assert.All(lists, list =>
        {
            Assert.Empty(list!.Ledgers);
            Assert.Equal(revision, list.OrderRevision);
        });
        Assert.Equal(1L, app.Database.Scalar("SELECT COUNT(*) FROM ledger_account_state"));
        Assert.Equal(DBNull.Value, app.Database.Scalar("SELECT last_opened_ledger_id FROM ledger_account_state"));
        Assert.Equal(DbUuid(revision), app.Database.Scalar("SELECT order_revision FROM ledger_account_state"));
    }

    [Theory]
    [InlineData("Viewer")]
    [InlineData("Editor")]
    [InlineData("Admin")]
    public async Task SelectionIsAccountScopedSharedBetweenSessionsAndUsesCurrentRole(string role)
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var first = await LoginAsync(app);
        var ledger = await CreateAsync(first, "家計簿");
        app.Database.Execute($"UPDATE ledger_members SET role='{role}' WHERE ledger_id='{DbUuid(ledger.LedgerId)}'");
        using var saved = await first.PostAsync($"/ledgers/{ledger.LedgerId}/open", null);
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        using var second = await LoginAsync(app);
        var response = await OpenLastAsync(second);
        Assert.Equal(ledger.LedgerId.ToString("D"), response.GetProperty("ledger").GetProperty("ledgerId").GetString());
        Assert.Equal(role, response.GetProperty("ledger").GetProperty("role").GetString());
        var before = app.Database.Snapshot(app.Database.Tables());
        using var repeated = await second.PostAsync($"/ledgers/{ledger.LedgerId}/open", null);
        Assert.Equal(HttpStatusCode.OK, repeated.StatusCode);
        Assert.Equal(before, app.Database.Snapshot(app.Database.Tables()));
        using var other = await LoginAsync(app, await app.AddAccountAsync());
        Assert.Equal(JsonValueKind.Null, (await OpenLastAsync(other)).GetProperty("ledger").ValueKind);
    }

    [Fact]
    public async Task UnavailableHistoryIsNotReturnedOrDeletedAndAnotherSelectionCanReplaceIt()
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var client = await LoginAsync(app);
        var old = await CreateAsync(client, "前回");
        var next = await CreateAsync(client, "今回");
        await client.PostAsync($"/ledgers/{old.LedgerId}/open", null);
        app.Database.Execute($"DELETE FROM ledger_members WHERE ledger_id='{DbUuid(old.LedgerId)}'");
        var before = app.Database.Snapshot(app.Database.Tables());
        using var invalid = await client.PostAsync("/ledgers/open-last?unexpected", null);
        await AssertInvalidQueryAsync(invalid);
        var response = await OpenLastAsync(client);
        Assert.Equal(JsonValueKind.Null, response.GetProperty("ledger").ValueKind);
        Assert.Equal(before, app.Database.Snapshot(app.Database.Tables()));
        using var saved = await client.PostAsync($"/ledgers/{next.LedgerId}/open", null);
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        Assert.Equal(DbUuid(next.LedgerId), app.Database.Scalar("SELECT last_opened_ledger_id FROM ledger_account_state"));
    }

    [Fact]
    public async Task UnknownAndUnjoinedLedgersHaveSameRejectionAndNeverChangeHistory()
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var client = await LoginAsync(app);
        var mine = await CreateAsync(client, "自分");
        await client.PostAsync($"/ledgers/{mine.LedgerId}/open", null);
        using var other = await LoginAsync(app, await app.AddAccountAsync());
        var hidden = await CreateAsync(other, "秘密");
        var before = app.Database.Snapshot(app.Database.Tables());
        using var hiddenDetails = await client.GetAsync($"/ledgers/{hidden.LedgerId}");
        Assert.Equal(HttpStatusCode.NotFound, hiddenDetails.StatusCode);
        var expected = await hiddenDetails.Content.ReadAsStringAsync();
        foreach (var id in new[] { hidden.LedgerId.ToString("D"), Guid.NewGuid().ToString("N") })
        {
            using var response = await client.PostAsync($"/ledgers/{id}/open", null);
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
            Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
            Assert.Equal(expected, await response.Content.ReadAsStringAsync());
        }
        Assert.Equal(before, app.Database.Snapshot(app.Database.Tables()));
    }

    private static (HttpMethod Method, string Path)[] ScopedReadRoutes(Guid ledgerId) =>
    [
        (HttpMethod.Get, $"/ledgers/{ledgerId}"),
        (HttpMethod.Post, $"/ledgers/{ledgerId}/open"),
        (HttpMethod.Get, $"/ledgers/{ledgerId}/people"),
        (HttpMethod.Get, $"/ledgers/{ledgerId}/categories"),
        (HttpMethod.Get, $"/ledgers/{ledgerId}/payment-methods"),
        (HttpMethod.Get, $"/ledgers/{ledgerId}/members"),
        (HttpMethod.Get, $"/ledgers/{ledgerId}/invitations")
    ];

    private static async Task AssertInvalidQueryAsync(HttpResponseMessage response, bool mixedCaseDuplicate = false)
    {
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>();
        var field = InvalidInputAssertions.ReadField(problem);
        if (mixedCaseDuplicate)
            Assert.Contains(field, new[] { "unexpected", "UNEXPECTED" });
        else
            Assert.Equal("unexpected", field);
        Assert.Single(problem.GetProperty("errors").EnumerateObject());
        foreach (var name in new[] { "ledger", "ledgerId", "people", "categories", "paymentMethods", "members", "invitations" })
            Assert.False(problem.TryGetProperty(name, out _), name);
    }

    [Fact]
    public async Task UnknownQueriesOnLedgerReadsAreRejectedWithoutReturningDataOrChangingSelection()
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var owner = await LoginAsync(app);
        using var anonymous = app.Client();
        var target = await CreateAsync(owner, "private-ledger");
        var selected = await CreateAsync(owner, "previous-selection");
        using var openSelected = await owner.PostAsync($"/ledgers/{selected.LedgerId:D}/open", null);
        Assert.Equal(HttpStatusCode.OK, openSelected.StatusCode);
        using var issued = await owner.PostBusinessAsync($"/ledgers/{target.LedgerId}/invitations", new { requestId = Guid.NewGuid() });
        Assert.Equal(HttpStatusCode.Created, issued.StatusCode);
        var invitation = await issued.Content.ReadFromJsonAsync<JsonElement>();
        var token = new Uri(invitation.GetProperty("url").GetString()!).Fragment["#token=".Length..];
        var routes = ScopedReadRoutes(target.LedgerId)
            .Append((HttpMethod.Get, "/ledgers"))
            .Append((HttpMethod.Post, "/ledgers/open-last"))
            .ToArray();
        var before = app.Database.Snapshot();
        foreach (var (method, path) in routes)
        {
            using var anonymousRequest = new HttpRequestMessage(method, path + "?unexpected=1");
            using var unauthorized = await anonymous.SendAsync(anonymousRequest);
            Assert.Equal(HttpStatusCode.Unauthorized, unauthorized.StatusCode);
            foreach (var query in new[] { "?unexpected", "?unexpected=", "?unexpected=1&unexpected=2", "?unexpected=1&UNEXPECTED=2" })
            {
                using var request = new HttpRequestMessage(method, path + query);
                using var response = await owner.SendAsync(request);
                await AssertInvalidQueryAsync(response, mixedCaseDuplicate: query == "?unexpected=1&UNEXPECTED=2");
                var body = await response.Content.ReadAsStringAsync();
                Assert.DoesNotContain(target.Name, body);
                Assert.DoesNotContain(token, body);
            }
        }
        Assert.Equal(DbUuid(selected.LedgerId), app.Database.Scalar("SELECT last_opened_ledger_id FROM ledger_account_state"));
        Assert.Equal(before, app.Database.Snapshot());

        foreach (var (method, path) in routes)
        {
            using var request = new HttpRequestMessage(method, path);
            using var response = await owner.SendAsync(request);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }
        Assert.Equal(DbUuid(target.LedgerId), app.Database.Scalar("SELECT last_opened_ledger_id FROM ledger_account_state"));
    }

    [Fact]
    public async Task ScopedReadsCheckMembershipAndAdminRoleBeforeUnknownQueries()
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var owner = await LoginAsync(app);
        var target = await CreateAsync(owner, "private-ledger");
        using var outsider = await LoginAsync(app, await app.AddAccountAsync());
        var before = app.Database.Snapshot();
        foreach (var ledgerId in new[] { target.LedgerId, Guid.NewGuid() })
        {
            foreach (var (method, path) in ScopedReadRoutes(ledgerId))
            {
                using var request = new HttpRequestMessage(method, path + "?unexpected");
                using var response = await outsider.SendAsync(request);
                await NotFoundAssertions.AssertResponseAsync(response);
            }
        }
        Assert.Equal(before, app.Database.Snapshot());

        app.Database.Execute($"UPDATE ledger_members SET role='Viewer' WHERE ledger_id='{DbUuid(target.LedgerId)}'");
        before = app.Database.Snapshot();
        foreach (var resource in new[] { "members", "invitations" })
        {
            using var response = await owner.GetAsync($"/ledgers/{target.LedgerId}/{resource}?unexpected");
            await ForbiddenAssertions.AssertResponseAsync(response);
        }
        Assert.Equal(before, app.Database.Snapshot());
    }

    [Fact]
    public async Task OpenRequestsUseThePathAndCurrentAccountRegardlessOfBody()
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var client = await LoginAsync(app);
        var mine = await CreateAsync(client, "自分");
        var selected = await CreateAsync(client, "選択済み");
        var otherAccount = await app.AddAccountAsync();
        using var other = await LoginAsync(app, otherAccount);
        var hidden = await CreateAsync(other, "秘密");
        using var select = await client.PostAsync($"/ledgers/{selected.LedgerId:D}/open", null);
        Assert.Equal(HttpStatusCode.OK, select.StatusCode);
        using var selectOther = await other.PostAsync($"/ledgers/{hidden.LedgerId:D}/open", null);
        Assert.Equal(HttpStatusCode.OK, selectOther.StatusCode);
        var ignored = new { authUserId = otherAccount.UserId, ledgerId = hidden.LedgerId };
        using var last = await client.PostBusinessAsync("/ledgers/open-last", ignored);
        Assert.Equal(HttpStatusCode.OK, last.StatusCode);
        Assert.Equal(selected.LedgerId.ToString("D"),
            (await last.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("ledger").GetProperty("ledgerId").GetString());
        using var opened = await client.PostBusinessAsync($"/ledgers/{mine.LedgerId}/open", ignored);
        Assert.Equal(HttpStatusCode.OK, opened.StatusCode);
        Assert.Equal(mine.LedgerId, (await opened.Content.ReadFromJsonAsync<LedgerResponse>())!.LedgerId);
        Assert.Equal(DbUuid(mine.LedgerId), app.Database.Scalar($"SELECT last_opened_ledger_id FROM ledger_account_state WHERE auth_user_id='{app.UserId}'"));
        Assert.Equal(DbUuid(hidden.LedgerId), app.Database.Scalar($"SELECT last_opened_ledger_id FROM ledger_account_state WHERE auth_user_id='{otherAccount.UserId}'"));
    }

    [Theory]
    [InlineData("/ledgers/open-last")]
    [InlineData("/ledgers/11111111111111111111111111111111/open")]
    public async Task AnonymousRequestsAreRejected(string path)
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var client = app.Client();
        using var request = new HttpRequestMessage(HttpMethod.Post, path);
        using var response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal(0L, app.Database.Scalar("SELECT COUNT(*) FROM ledger_account_state"));
    }

    [Theory]
    [InlineData("csrf", false, HttpStatusCode.BadRequest)]
    [InlineData("origin", false, HttpStatusCode.Forbidden)]
    [InlineData("large", false, HttpStatusCode.RequestEntityTooLarge)]
    [InlineData("csrf", true, HttpStatusCode.BadRequest)]
    [InlineData("origin", true, HttpStatusCode.Forbidden)]
    [InlineData("large", true, HttpStatusCode.RequestEntityTooLarge)]
    public async Task SavingAppliesTheExistingCookieHttpBoundary(string invalid, bool last, HttpStatusCode expected)
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var client = await LoginAsync(app);
        if (invalid == "csrf") client.DefaultRequestHeaders.Remove("X-CSRF-TOKEN");
        if (invalid == "origin") { client.DefaultRequestHeaders.Remove("Origin"); client.DefaultRequestHeaders.Add("Origin", "https://other.example.test"); }
        var body = invalid == "large" ? new string('a', 70000) : JsonSerializer.Serialize(new { ledgerId = Guid.NewGuid() });
        var path = last ? "/ledgers/open-last" : $"/ledgers/{Guid.NewGuid():N}/open";
        using var response = await client.PostAsync(path, new StringContent(body, Encoding.UTF8, "application/json"));
        Assert.Equal(expected, response.StatusCode);
        Assert.Equal(0L, app.Database.Scalar("SELECT COUNT(*) FROM ledger_account_state"));
    }

    [Theory]
    [InlineData("UPDATE auth_sessions SET revoked_at_utc=created_at_utc WHERE auth_user_id=NEW.auth_user_id", HttpStatusCode.Unauthorized)]
    [InlineData("UPDATE AspNetUsers SET is_enabled=0 WHERE Id=NEW.auth_user_id", HttpStatusCode.Unauthorized)]
    [InlineData("DELETE FROM ledger_members WHERE ledger_id=NEW.last_opened_ledger_id AND auth_user_id=NEW.auth_user_id", HttpStatusCode.NotFound)]
    [InlineData("SELECT RAISE(ABORT,'synthetic-private-error')", HttpStatusCode.InternalServerError)]
    public async Task SaveFailuresAndLostAuthorizationRollBackTheWholeTransaction(string mutation, HttpStatusCode expected)
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var client = await LoginAsync(app);
        var ledger = await CreateAsync(client, "家計簿");
        app.Database.Execute("DELETE FROM ledger_account_state");
        app.Database.Execute($"CREATE TRIGGER change_navigation AFTER INSERT ON ledger_account_state BEGIN {mutation}; END");
        var before = app.Database.Snapshot(app.Database.Tables());
        using var response = await client.PostAsync($"/ledgers/{ledger.LedgerId}/open", null);
        Assert.Equal(expected, response.StatusCode);
        Assert.DoesNotContain("synthetic-private-error", await response.Content.ReadAsStringAsync());
        Assert.Equal(before, app.Database.Snapshot(app.Database.Tables()));
        app.Database.Execute("DROP TRIGGER change_navigation");
        using var retry = await client.PostAsync($"/ledgers/{ledger.LedgerId}/open", null);
        Assert.Equal(HttpStatusCode.OK, retry.StatusCode);
    }

    private static async Task<JsonElement> OpenLastAsync(HttpClient client)
    {
        using var response = await client.PostAsync("/ledgers/open-last", null);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    [Fact]
    public async Task CreationAndReplayReturnCurrentOrderWithoutOpeningOrAllocatingForReplay()
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var client = await LoginAsync(app);
        var requestId = Guid.NewGuid();
        var selected = await CreateAsync(client, "最初");
        using var opened = await client.PostAsync($"/ledgers/{selected.LedgerId:D}/open", null);
        Assert.Equal(HttpStatusCode.OK, opened.StatusCode);
        var initial = (await client.GetFromJsonAsync<LedgerListResponse>("/ledgers"))!;
        using var first = await client.PostBusinessAsync("/ledgers", new { name = "ABC", requestId });
        var ledger = await first.ReadCreatedLedgerAsync();
        var updated = (await client.GetFromJsonAsync<LedgerListResponse>("/ledgers"))!;
        Assert.Equal([selected, ledger], updated.Ledgers);
        Assert.NotEqual(initial.OrderRevision, updated.OrderRevision);
        Assert.Equal(1L, app.Database.Scalar($"SELECT display_order FROM ledger_members WHERE ledger_id='{DbUuid(ledger.LedgerId)}'"));

        app.Database.Execute($"UPDATE ledgers SET name='変更済み' WHERE id='{DbUuid(ledger.LedgerId)}'");
        app.Database.Execute($"UPDATE ledger_members SET display_order={int.MaxValue}, role='Viewer' WHERE ledger_id='{DbUuid(ledger.LedgerId)}'");
        var before = app.Database.Snapshot();
        using var replay = await client.PostBusinessAsync("/ledgers", new { name = "ABC", requestId });
        Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
        Assert.Null(replay.Headers.Location);
        var list = (await replay.Content.ReadFromJsonAsync<LedgerListResponse>())!;
        Assert.Equal([selected, ledger with { Name = "変更済み", Role = "Viewer" }], list.Ledgers);
        Assert.Equal(updated.OrderRevision, list.OrderRevision);
        using var overflow = await client.PostBusinessAsync("/ledgers", new { name = "上限", requestId = Guid.NewGuid() });
        Assert.Equal(HttpStatusCode.BadRequest, overflow.StatusCode);
        var problem = (await overflow.Content.ReadFromJsonAsync<JsonElement>());
        Assert.EndsWith("#invalid_input", problem.GetProperty("type").GetString());
        Assert.False(problem.TryGetProperty("errors", out _));
        Assert.Equal(DbUuid(selected.LedgerId), app.Database.Scalar("SELECT last_opened_ledger_id FROM ledger_account_state"));
        Assert.Equal(before, app.Database.Snapshot());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CreationRollsBackIfUpdatingOrderFailsButReplaySkipsTheWrite(bool replay)
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var client = await LoginAsync(app);
        await CreateAsync(client, "先頭");
        var requestId = Guid.NewGuid();
        if (replay)
        {
            using var first = await client.PostBusinessAsync("/ledgers", new { name = "対象", requestId });
            Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        }
        app.Database.Execute("CREATE TRIGGER fail_creation_order BEFORE UPDATE OF order_revision ON ledger_account_state BEGIN SELECT RAISE(ABORT,'synthetic-private-error'); END");
        var before = app.Database.Snapshot();
        using var result = await client.PostBusinessAsync("/ledgers", new { name = "対象", requestId });
        Assert.Equal(replay ? HttpStatusCode.OK : HttpStatusCode.InternalServerError, result.StatusCode);
        Assert.Equal(before, app.Database.Snapshot());
        if (!replay)
        {
            StoreProblemAssertions.AssertInternalError(await result.Content.ReadFromJsonAsync<JsonElement>());
            Assert.DoesNotContain("synthetic-private-error", await result.Content.ReadAsStringAsync());
            app.Database.Execute("DROP TRIGGER fail_creation_order");
            using var retry = await client.PostBusinessAsync("/ledgers", new { name = "対象", requestId });
            Assert.Equal(HttpStatusCode.Created, retry.StatusCode);
        }
        Assert.Equal(2L, app.Database.Scalar("SELECT COUNT(*) FROM ledgers"));
        Assert.Equal(DBNull.Value, app.Database.Scalar("SELECT last_opened_ledger_id FROM ledger_account_state"));
    }

    [Fact]
    public async Task InitializationFailureCannotReturnAnUnpersistedOrderRevision()
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var client = await LoginAsync(app);
        app.Database.Execute("CREATE TRIGGER fail_initialization BEFORE INSERT ON ledger_account_state BEGIN SELECT RAISE(ABORT,'synthetic-private-error'); END");
        var before = app.Database.Snapshot();
        using var response = await client.GetAsync("/ledgers");
        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        StoreProblemAssertions.AssertInternalError(await response.Content.ReadFromJsonAsync<JsonElement>());
        Assert.Equal(before, app.Database.Snapshot());
        app.Database.Execute("DROP TRIGGER fail_initialization");
        var list = (await client.GetFromJsonAsync<LedgerListResponse>("/ledgers"))!;
        Assert.Empty(list.Ledgers);
        Assert.Equal(DbUuid(list.OrderRevision), app.Database.Scalar("SELECT order_revision FROM ledger_account_state"));
    }

    private static async Task<HttpClient> LoginAsync(LoginTestApp app, (string UserId, byte[] CredentialId)? account = null)
    {
        var client = app.Client();
        var options = await app.BeginAsync(client);
        using var login = await app.VerifyAsync(client, account is { } user ? app.AssertionFor(options, user.UserId, user.CredentialId) : app.Assertion(options));
        Assert.Equal(HttpStatusCode.NoContent, login.StatusCode);
        await LoginTestApp.CsrfAsync(client);
        return client;
    }

    [Fact]
    public async Task FailedSwitchKeepsThePreviousLedgerAndReturnsNoLedgerData()
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var client = await LoginAsync(app);
        var first = await CreateAsync(client, "前回");
        var next = await CreateAsync(client, "今回");
        using var opened = await client.PostAsync($"/ledgers/{first.LedgerId}/open", null);
        Assert.Equal(HttpStatusCode.OK, opened.StatusCode);
        app.Database.Execute("CREATE TRIGGER fail_switch BEFORE UPDATE ON ledger_account_state BEGIN SELECT RAISE(ABORT,'synthetic-private-error'); END");
        var before = app.Database.Snapshot(app.Database.Tables());
        using var failed = await client.PostAsync($"/ledgers/{next.LedgerId}/open", null);
        Assert.Equal(HttpStatusCode.InternalServerError, failed.StatusCode);
        var body = await failed.Content.ReadAsStringAsync();
        Assert.DoesNotContain(next.LedgerId.ToString("D"), body);
        Assert.DoesNotContain(next.Name, body);
        Assert.Equal(before, app.Database.Snapshot(app.Database.Tables()));
    }

    [Fact]
    public async Task ConcurrentOpensKeepOneAccountRowAndEitherCompletedSelection()
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var client = await LoginAsync(app);
        var first = await CreateAsync(client, "家計簿A");
        var second = await CreateAsync(client, "家計簿B");
        app.Database.Execute("DELETE FROM ledger_account_state");
        var responses = await Task.WhenAll(client.PostAsync($"/ledgers/{first.LedgerId}/open", null),
            client.PostAsync($"/ledgers/{second.LedgerId}/open", null));
        try
        {
            Assert.All(responses, response => Assert.Equal(HttpStatusCode.OK, response.StatusCode));
            Assert.Equal(1L, app.Database.Scalar("SELECT COUNT(*) FROM ledger_account_state"));
            Assert.Contains(app.Database.Scalar("SELECT last_opened_ledger_id FROM ledger_account_state"), new object[] { DbUuid(first.LedgerId), DbUuid(second.LedgerId) });
        }
        finally { foreach (var response in responses) response.Dispose(); }
    }

    [Fact]
    public async Task TiedMembershipRanksSortByStoredIdWithoutChangingTheOrderRevision()
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var client = await LoginAsync(app);
        var first = await CreateAsync(client, "Z");
        var second = await CreateAsync(client, "A");
        var initial = (await client.GetFromJsonAsync<LedgerListResponse>("/ledgers"))!;
        app.Database.Execute("UPDATE ledger_members SET display_order=7");
        using var open = await client.PostAsync($"/ledgers/{second.LedgerId:D}/open", null);
        Assert.Equal(HttpStatusCode.OK, open.StatusCode);
        var list = (await client.GetFromJsonAsync<LedgerListResponse>("/ledgers"))!;
        Assert.Equal(new[] { first, second }.OrderBy(row => DbUuid(row.LedgerId), StringComparer.Ordinal), list.Ledgers);
        Assert.Equal(initial.OrderRevision, list.OrderRevision);
        Assert.Equal(2L, app.Database.Scalar("SELECT COUNT(*) FROM ledger_members WHERE display_order=7"));
    }

    private static async Task<LedgerResponse> CreateAsync(HttpClient client, string name)
    {
        using var response = await client.PostBusinessAsync("/ledgers", new { name, requestId = Guid.NewGuid() });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return await response.ReadCreatedLedgerAsync();
    }
}
