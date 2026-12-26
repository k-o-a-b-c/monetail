using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Monetail.Api.Features.Monetail.Ledgers;
using Monetail.Api.Persistence;
using Xunit;
using static Monetail.Api.Tests.AuthDatabaseFixture;

namespace Monetail.Api.Tests;

/// <summary>家計簿の作成・再送・参加範囲・認証と原子的保存を実HTTPとSQLiteで検証する。</summary>
public class LedgerApiTests
{
    [Theory]
    [InlineData("{", null)]
    [InlineData("""{"extra":"x"}""", null)]
    [InlineData("""{"name":"a","name":"b"}""", null)]
    [InlineData("""{"name":"  "}""", "name")]
    [InlineData("""{"name":false}""", "name")]
    public async Task BusinessInputUsesStandardProblemWithoutWriting(string json, string? field)
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var client = await LoginAsync(app);
        var before = app.Database.Snapshot(app.Database.Tables());
        using var request = new HttpRequestMessage(HttpMethod.Post, "/ledgers")
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json")
        };
        request.Headers.Add("Idempotency-Key", $"\"{Guid.NewGuid():D}\"");
        using var response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal(field, InvalidInputAssertions.ReadField(await response.Content.ReadFromJsonAsync<JsonElement>()));
        Assert.Equal(before, app.Database.Snapshot(app.Database.Tables()));
    }

    [Fact]
    public async Task CreationRequiresOnlyOneStructuredIdempotencyKeyAndRejectsOldJsonKey()
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var client = await LoginAsync(app);
        var before = app.Database.Snapshot(app.Database.Tables());
        var key = Guid.Parse("00000000-0000-7000-8000-000000000001");
        foreach (var raw in new string?[] { null, "", key.ToString("D"), "\"bad\"", "\"00000000-0000-0000-0000-000000000000\"", $"\"{key:D}\", \"{key:D}\"" })
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, "/ledgers")
            {
                Content = JsonContent.Create(new { name = "家計簿" })
            };
            if (raw is not null) request.Headers.TryAddWithoutValidation("Idempotency-Key", raw);
            using var response = await client.SendAsync(request);
            Assert.Equal(400, (int)response.StatusCode);
            var problem = await response.Content.ReadFromJsonAsync<JsonElement>();
            Assert.True(problem.GetProperty("errors").TryGetProperty("Idempotency-Key", out _));
            Assert.False(problem.TryGetProperty("latest", out _));
            Assert.Equal(before, app.Database.Snapshot(app.Database.Tables()));
        }
        using var legacy = new HttpRequestMessage(HttpMethod.Post, "/ledgers")
        {
            Content = JsonContent.Create(new { name = "家計簿", requestId = key })
        };
        legacy.Headers.TryAddWithoutValidation("Idempotency-Key", $"\"{key:D}\"");
        using var invalid = await client.SendAsync(legacy);
        Assert.Equal(400, (int)invalid.StatusCode);
        Assert.Equal(before, app.Database.Snapshot(app.Database.Tables()));

        async Task<HttpResponseMessage> Send(string name, string format)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, "/ledgers")
            {
                Content = JsonContent.Create(new { name })
            };
            request.Headers.TryAddWithoutValidation("idempotency-key", $"\"{key.ToString(format)}\"");
            return await client.SendAsync(request);
        }
        using var first = await Send("家計簿", "N");
        Assert.Equal(201, (int)first.StatusCode);
        var saved = app.Database.Snapshot(app.Database.Tables());
        using var replay = await Send("家計簿", "D");
        Assert.Equal(200, (int)replay.StatusCode);
        using var conflict = await Send("別内容", "D");
        Assert.Equal(422, (int)conflict.StatusCode);
        Assert.Equal("application/problem+json", conflict.Content.Headers.ContentType?.MediaType);
        var error = await conflict.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(BusinessRequest.ConflictType, error.GetProperty("type").GetString());
        Assert.Equal(422, error.GetProperty("status").GetInt32());
        Assert.False(string.IsNullOrWhiteSpace(error.GetProperty("title").GetString()));
        Assert.False(string.IsNullOrWhiteSpace(error.GetProperty("detail").GetString()));
        foreach (var property in new[] { "field", "latest", "errors", "permissions" })
            Assert.False(error.TryGetProperty(property, out _));
        Assert.Equal(saved, app.Database.Snapshot(app.Database.Tables()));
    }

    [Fact]
    public async Task LedgerCreationRejectsMalformedEncodingBeforeWritingAndAcceptsUnicode()
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var client = await LoginAsync(app);
        var json = """{"name":"ASCII日本語\uD83D\uDE00"}""";
        client.DefaultRequestHeaders.Add("Idempotency-Key", $"\"{Guid.NewGuid():D}\"");
        var bytes = Encoding.UTF8.GetBytes(json);
        var invalid = new (byte[] Body, string? Charset)[]
        {
            ([0xEF, 0xBB, 0xBF, .. bytes], null),
            (bytes, "iso-8859-1"),
            (Encoding.Unicode.GetBytes(json), "utf-16"),
            ([.. Encoding.UTF8.GetBytes("{\"name\":\""), 0xC0, 0xAF, .. Encoding.UTF8.GetBytes("\"}")], null),
            (Encoding.UTF8.GetBytes(json.Replace("ASCII日本語\\uD83D\\uDE00", "\\uD800")), null),
            (Encoding.UTF8.GetBytes(json.Replace("\"name\"", "\"\\uDC00\"")), null),
            (Encoding.UTF8.GetBytes(json.Replace("\"name\":", "\"name\":\"duplicate\",\"name\":")), null),
            (Encoding.UTF8.GetBytes(json.Replace("\"name\":", "\"unknown\":true,\"name\":")), null)
        };
        var before = app.Database.Snapshot(app.Database.Tables());
        foreach (var (body, charset) in invalid)
        {
            using var content = new ByteArrayContent(body);
            content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/json") { CharSet = charset };
            using var response = await client.PostAsync("/ledgers", content);
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            Assert.Equal(before, app.Database.Snapshot(app.Database.Tables()));
        }
        using var conflictingCharset = new ByteArrayContent(bytes);
        conflictingCharset.Headers.ContentType = System.Net.Http.Headers.MediaTypeHeaderValue.Parse("application/json; charset=utf-8; charset=utf-16");
        using var conflicting = await client.PostAsync("/ledgers", conflictingCharset);
        Assert.Equal(HttpStatusCode.BadRequest, conflicting.StatusCode);
        Assert.Equal(before, app.Database.Snapshot(app.Database.Tables()));
        using var goodBody = new ByteArrayContent(bytes);
        goodBody.Headers.ContentType = System.Net.Http.Headers.MediaTypeHeaderValue.Parse("application/json; charset=Utf-8; charset=utf-8");
        using var good = await client.PostAsync("/ledgers", goodBody);
        Assert.Equal(HttpStatusCode.Created, good.StatusCode);
        Assert.Equal("ASCII日本語😀", (await good.ReadCreatedLedgerAsync()).Name);
    }

    [Fact]
    public async Task OrdinaryAccountCanCreateSameNamedLedgersWithoutRecentVerificationOrPeople()
    {
        await using var app = await LoginTestApp.CreateAsync();
        var account = await app.AddAccountAsync();
        using var client = await LoginAsync(app, account);
        app.Time.Advance(TimeSpan.FromMinutes(6));
        var preserved = app.Database.Tables().Where(table => !table.StartsWith("ledger", StringComparison.Ordinal) && table != "operation_requests").ToArray();
        var before = app.Database.Snapshot(preserved);
        using var first = await CreateAsync(client, "  同じ\r\n名前  ");
        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        var listJson = await first.Content.ReadFromJsonAsync<JsonElement>();
        var createdJson = Assert.Single(listJson.GetProperty("ledgers").EnumerateArray());
        Assert.NotEqual(Guid.Empty, listJson.GetProperty("orderRevision").GetGuid());
        Assert.Equal(JsonValueKind.Null, createdJson.GetProperty("myPersonId").ValueKind);
        var ledger = createdJson.Deserialize<LedgerResponse>(JsonSerializerOptions.Web)!;
        Assert.Equal("同じ名前", ledger.Name);
        Assert.Equal("Admin", ledger.Role);
        Assert.Equal(ledger.LedgerId.ToString("D"), createdJson.GetProperty("ledgerId").GetString());
        Assert.Equal(ledger.Revision.ToString("D"), createdJson.GetProperty("revision").GetString());
        Assert.Equal($"/ledgers/{ledger.LedgerId}", first.Headers.Location!.OriginalString);
        using var second = await CreateAsync(client, "同じ名前");
        Assert.Equal(HttpStatusCode.Created, second.StatusCode);
        Assert.NotEqual(ledger.LedgerId, (await second.ReadCreatedLedgerAsync()).LedgerId);
        Assert.Equal(2L, app.Database.Scalar("SELECT COUNT(*) FROM ledgers"));
        Assert.Equal(2L, app.Database.Scalar("SELECT COUNT(*) FROM ledger_members WHERE role='Admin'"));
        Assert.Equal(account.UserId, app.Database.Scalar($"SELECT created_by_auth_user_id FROM ledgers WHERE id='{DbUuid(ledger.LedgerId)}'"));
        Assert.Equal(0L, app.Database.Scalar($"SELECT COUNT(*) FROM AspNetUserRoles WHERE UserId='{account.UserId}'"));
        Assert.Equal(0L, app.Database.Scalar("SELECT COUNT(*) FROM ledger_people"));
        Assert.DoesNotContain("m_payment_classification", app.Database.Tables());
        Assert.Equal(before, app.Database.Snapshot(preserved));
    }

    [Fact]
    public async Task CommonLedgerResponsesReturnTheCurrentPersonAndIndividualGetDoesNotOpen()
    {
        await using var app = await LoginTestApp.CreateAsync();
        var account = await app.AddAccountAsync();
        using var client = await LoginAsync(app, account);
        var request = Guid.NewGuid();
        using var created = await CreateAsync(client, "復帰先", request);
        var ledger = await created.ReadCreatedLedgerAsync();
        var person = Guid.NewGuid();
        await using (var scope = app.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApiDbContext>();
            var member = await db.Set<LedgerMember>().SingleAsync();
            db.Add(new LedgerPerson { Id = person, LedgerId = member.LedgerId, Name = "本人", Revision = Guid.NewGuid(), PaymentOrderRevision = Guid.NewGuid() });
            await db.SaveChangesAsync();
            member.PersonId = person;
            await db.SaveChangesAsync();
        }
        using var other = await CreateAsync(client, "最終選択");
        var selected = await other.ReadCreatedLedgerAsync();
        using var selectedResponse = await client.PostAsync($"/ledgers/{selected.LedgerId:D}/open", null);
        Assert.Equal(HttpStatusCode.OK, selectedResponse.StatusCode);
        var navigation = app.Database.Scalar("SELECT last_opened_ledger_id FROM ledger_account_state");
        var item = await client.GetFromJsonAsync<LedgerResponse>($"/ledgers/{ledger.LedgerId}");
        Assert.Equal(person, item!.MyPersonId);
        Assert.Equal(navigation, app.Database.Scalar("SELECT last_opened_ledger_id FROM ledger_account_state"));
        var list = await client.GetFromJsonAsync<LedgerListResponse>("/ledgers");
        Assert.Equal(item, Assert.Single(list!.Ledgers, row => row.LedgerId == ledger.LedgerId));
        using var opened = await client.PostAsync($"/ledgers/{ledger.LedgerId}/open", null);
        Assert.Equal(item, await opened.Content.ReadFromJsonAsync<LedgerResponse>());
        using var last = await client.PostAsync("/ledgers/open-last", null);
        var lastJson = await last.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(person.ToString("D"), lastJson.GetProperty("ledger").GetProperty("myPersonId").GetString());
        using var replay = await CreateAsync(client, "復帰先", request);
        Assert.Equal(item, (await replay.Content.ReadFromJsonAsync<LedgerListResponse>())!.Ledgers[0]);
    }

    [Theory]
    [InlineData("null")]
    [InlineData("empty")]
    [InlineData("spaces")]
    [InlineData("long")]
    [InlineData("surrogate")]
    [InlineData("missing-request")]
    [InlineData("bad-request")]
    [InlineData("role")]
    [InlineData("creator")]
    public async Task InvalidNamesRequestsAndClientSuppliedOwnershipNeverWrite(string kind)
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var client = await LoginAsync(app);
        var data = new Dictionary<string, object?> { ["name"] = "家計簿", ["requestId"] = Guid.NewGuid() };
        switch (kind)
        {
            case "null": data["name"] = null; break;
            case "empty": data["name"] = ""; break;
            case "spaces": data["name"] = " \t "; break;
            case "long": data["name"] = new string('あ', 101); break;
            case "surrogate": data["name"] = string.Concat(Enumerable.Repeat("😀", 51)); break;
            case "missing-request": data.Remove("requestId"); break;
            case "bad-request": data["requestId"] = "invalid"; break;
            case "role": data["role"] = "Admin"; break;
            case "creator": data["createdByAuthUserId"] = "another-account"; break;
        }
        var before = app.Database.Snapshot(app.Database.Tables());
        using var response = await client.PostBusinessAsync("/ledgers", data);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(before, app.Database.Snapshot(app.Database.Tables()));
    }

    [Fact]
    public async Task MaximumNameLengthAndNormalizedReplayAreAccepted()
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var client = await LoginAsync(app);
        var request = Guid.NewGuid();
        var name = new string('あ', 100);
        using var first = await CreateAsync(client, $"  {name.Insert(50, "\r\n")}  ", request);
        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        var original = await first.Content.ReadFromJsonAsync<LedgerListResponse>();
        var before = app.Database.Snapshot(app.Database.Tables());
        using var replay = await CreateAsync(client, name, request);
        Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
        var repeated = (await replay.Content.ReadFromJsonAsync<LedgerListResponse>())!;
        Assert.Equal(original!.Ledgers, repeated.Ledgers);
        Assert.Equal(original.OrderRevision, repeated.OrderRevision);
        using var changed = await CreateAsync(client, "異なる名前", request);
        Assert.Equal((HttpStatusCode)422, changed.StatusCode);
        Assert.Equal(before, app.Database.Snapshot(app.Database.Tables()));
    }

    [Theory]
    [InlineData("GET", "/ledgers")]
    [InlineData("GET", "/ledgers/11111111-1111-1111-1111-111111111111")]
    [InlineData("POST", "/ledgers")]
    public async Task AnonymousRequestsAreRejectedWithoutWrites(string method, string path)
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var client = app.Client();
        var before = app.Database.Snapshot(app.Database.Tables());
        using var request = new HttpRequestMessage(new HttpMethod(method), path);
        if (method == "POST") request.Content = JsonContent.Create(new { name = "家計簿", requestId = Guid.NewGuid() });
        using var response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal(before, app.Database.Snapshot(app.Database.Tables()));
    }

    [Theory]
    [InlineData("csrf", HttpStatusCode.BadRequest)]
    [InlineData("origin", HttpStatusCode.Forbidden)]
    [InlineData("http", HttpStatusCode.BadRequest)]
    [InlineData("host", HttpStatusCode.BadRequest)]
    [InlineData("large", HttpStatusCode.RequestEntityTooLarge)]
    public async Task CreationUsesTheSameHttpBoundaryAsAuthentication(string invalid, HttpStatusCode expected)
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var client = await LoginAsync(app);
        var before = app.Database.Snapshot(app.Database.Tables());
        if (invalid == "csrf") client.DefaultRequestHeaders.Remove("X-CSRF-TOKEN");
        if (invalid == "origin") { client.DefaultRequestHeaders.Remove("Origin"); client.DefaultRequestHeaders.Add("Origin", "https://other.example.test"); }
        var address = invalid switch { "http" => "http://monetail.example.test/ledgers", "host" => "https://other.example.test/ledgers", _ => "/ledgers" };
        using var body = new StringContent(JsonSerializer.Serialize(new { name = invalid == "large" ? new string('a', 70000) : "家計簿", requestId = Guid.NewGuid() }), Encoding.UTF8, "application/json");
        using var response = await client.PostAsync(address, body);
        Assert.Equal(expected, response.StatusCode);
        Assert.Equal(before, app.Database.Snapshot(app.Database.Tables()));
    }

    [Theory]
    [InlineData("Viewer")]
    [InlineData("Editor")]
    [InlineData("Admin")]
    public async Task ReadsUseCurrentMembershipAndGlobalAdminHasNoBypass(string role)
    {
        await using var app = await LoginTestApp.CreateAsync();
        var owner = await app.AddAccountAsync();
        using var ownerClient = await LoginAsync(app, owner);
        using var created = await CreateAsync(ownerClient, "別の人の家計簿");
        var ledger = await created.ReadCreatedLedgerAsync();
        using var admin = await LoginAsync(app);
        Assert.Empty((await admin.GetFromJsonAsync<LedgerListResponse>("/ledgers"))!.Ledgers);
        using var hidden = await admin.GetAsync($"/ledgers/{ledger.LedgerId}");
        using var absent = await admin.GetAsync($"/ledgers/{Guid.NewGuid():N}");
        Assert.Equal(HttpStatusCode.NotFound, hidden.StatusCode);
        Assert.Equal(hidden.StatusCode, absent.StatusCode);
        Assert.Equal("application/problem+json", hidden.Content.Headers.ContentType?.MediaType);
        var problem = await hidden.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("https://github.com/k-o-a-b-c/monetail/blob/main/docs/specs/api/common/errors.md#not_found", problem.GetProperty("type").GetString());
        Assert.Equal(404, problem.GetProperty("status").GetInt32());
        Assert.False(string.IsNullOrEmpty(problem.GetProperty("title").GetString()));
        Assert.False(string.IsNullOrEmpty(problem.GetProperty("detail").GetString()));
        foreach (var key in new[] { "field", "errors", "latest", "permissions", "code", "message", "ledgerId" })
            Assert.False(problem.TryGetProperty(key, out _), key);
        Assert.Equal(await hidden.Content.ReadAsStringAsync(), await absent.Content.ReadAsStringAsync());
        app.Database.Execute($"INSERT INTO ledger_members(ledger_id,auth_user_id, display_order,role,joined_at_utc,revision) VALUES('{DbUuid(ledger.LedgerId)}','{app.UserId}', 0,'{role}','2026-10-27','{DbUuid(Guid.NewGuid())}')");
        var before = app.Database.Snapshot(app.Database.Tables());
        var visible = Assert.Single((await admin.GetFromJsonAsync<LedgerListResponse>("/ledgers"))!.Ledgers);
        Assert.Equal(role, visible.Role);
        using var details = await admin.GetAsync($"/ledgers/{ledger.LedgerId}");
        Assert.Equal(visible, await details.Content.ReadFromJsonAsync<LedgerResponse>());
        Assert.Equal("no-store", details.Headers.CacheControl!.ToString());
        Assert.Equal(before, app.Database.Snapshot(app.Database.Tables()));
        app.Database.Execute($"DELETE FROM ledger_members WHERE ledger_id='{DbUuid(ledger.LedgerId)}' AND auth_user_id='{app.UserId}'");
        using var removed = await admin.GetAsync($"/ledgers/{ledger.LedgerId}");
        Assert.Equal(HttpStatusCode.NotFound, removed.StatusCode);
    }

    [Theory]
    [InlineData("viewer")]
    [InlineData("unjoined")]
    [InlineData("deleted")]
    public async Task ReplayDoesNotRestoreMissingLedgerMembershipOrManagementRole(string state)
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var client = await LoginAsync(app);
        var request = Guid.NewGuid();
        const string name = "private-ledger";
        using var created = await CreateAsync(client, name, request);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var ledger = await created.ReadCreatedLedgerAsync();
        if (state == "viewer")
            app.Database.Execute("UPDATE ledger_members SET role='Viewer'");
        else
        {
            app.Database.Execute("DELETE FROM ledger_members");
            if (state == "deleted")
            {
                app.Database.Execute("DELETE FROM ledger_account_state");
                app.Database.Execute("DELETE FROM ledgers");
            }
        }
        var before = app.Database.Snapshot(app.Database.Tables());
        using var replay = await CreateAsync(client, name, request);
        if (state == "viewer")
        {
            Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
            Assert.Equal("Viewer", Assert.Single((await replay.Content.ReadFromJsonAsync<LedgerListResponse>())!.Ledgers).Role);
        }
        else
        {
            Assert.Equal(HttpStatusCode.NotFound, replay.StatusCode);
            Assert.Equal("application/problem+json", replay.Content.Headers.ContentType?.MediaType);
            using var details = await client.GetAsync($"/ledgers/{ledger.LedgerId}");
            Assert.Equal(HttpStatusCode.NotFound, details.StatusCode);
            var body = await replay.Content.ReadAsStringAsync();
            Assert.Equal(await details.Content.ReadAsStringAsync(), body);
            Assert.DoesNotContain(name, body);
            Assert.DoesNotContain(ledger.LedgerId.ToString("D"), body);
            Assert.DoesNotContain(request.ToString("D"), body);

            // 同じ要求IDでも内容が異なる場合、現在の参加状態を公開せず不一致として拒否する。
            using var mismatch = await CreateAsync(client, "changed-name", request);
            Assert.Equal(HttpStatusCode.UnprocessableEntity, mismatch.StatusCode);
            var conflict = await mismatch.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal("https://github.com/k-o-a-b-c/monetail/blob/main/docs/specs/api/common/errors.md#request_conflict",
                conflict.GetProperty("type").GetString());
        }
        Assert.Equal(before, app.Database.Snapshot(app.Database.Tables()));
    }

    [Fact]
    public async Task AnotherAccountCannotReplayTheSameRequestOrSeeItsResult()
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var first = await LoginAsync(app);
        var request = Guid.NewGuid();
        using var created = await CreateAsync(first, "非公開の名前", request);
        var ledger = await created.ReadCreatedLedgerAsync();
        using var other = await LoginAsync(app, await app.AddAccountAsync());
        var before = app.Database.Snapshot(app.Database.Tables());
        using var replay = await CreateAsync(other, "非公開の名前", request);
        Assert.Equal((HttpStatusCode)422, replay.StatusCode);
        var body = await replay.Content.ReadAsStringAsync();
        Assert.DoesNotContain(ledger.LedgerId.ToString("D"), body);
        Assert.DoesNotContain(ledger.Name, body);
        Assert.Equal(before, app.Database.Snapshot(app.Database.Tables()));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ConcurrentRequestsPreserveAtomicCreationAndReplay(bool sameRequest)
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var client = await LoginAsync(app);
        var request = Guid.NewGuid();
        var responses = await Task.WhenAll(CreateAsync(client, "同名", request), CreateAsync(client, "同名", sameRequest ? request : Guid.NewGuid()));
        try
        {
            Assert.Equal(sameRequest ? 1 : 2, responses.Count(response => response.StatusCode == HttpStatusCode.Created));
            Assert.Equal(sameRequest ? 1 : 0, responses.Count(response => response.StatusCode == HttpStatusCode.OK));
            foreach (var table in new[] { "ledgers", "ledger_members", "operation_requests" })
                Assert.Equal(sameRequest ? 1L : 2L, app.Database.Scalar($"SELECT COUNT(*) FROM {table}"));
        }
        finally { foreach (var response in responses) response.Dispose(); }
    }

    [Theory]
    [InlineData("ledgers")]
    [InlineData("ledger_members")]
    [InlineData("operation_requests")]
    [InlineData("ledger_account_state")]
    public async Task EveryWriteFailureRollsBackAllRowsAndAllowsRetry(string table)
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var client = await LoginAsync(app);
        app.Database.Execute($"CREATE TRIGGER fail_ledger BEFORE INSERT ON {table} BEGIN SELECT RAISE(ABORT,'synthetic-private-error'); END");
        var before = app.Database.Snapshot(app.Database.Tables());
        var request = Guid.NewGuid();
        using var failed = await CreateAsync(client, "家計簿", request);
        Assert.Equal(HttpStatusCode.InternalServerError, failed.StatusCode);
        Assert.DoesNotContain("synthetic-private-error", await failed.Content.ReadAsStringAsync());
        Assert.Equal(before, app.Database.Snapshot(app.Database.Tables()));
        app.Database.Execute("DROP TRIGGER fail_ledger");
        using var retry = await CreateAsync(client, "家計簿", request);
        Assert.Equal(HttpStatusCode.Created, retry.StatusCode);
    }

    [Theory]
    [InlineData("UPDATE AspNetUsers SET is_enabled=0 WHERE Id=NEW.actor_auth_user_id")]
    [InlineData("UPDATE auth_sessions SET revoked_at_utc=created_at_utc WHERE auth_user_id=NEW.actor_auth_user_id")]
    [InlineData("UPDATE auth_sessions SET expires_at_utc=created_at_utc WHERE auth_user_id=NEW.actor_auth_user_id")]
    public async Task AuthenticationChangesDuringSavingRollBackAllWrites(string mutation)
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var client = await LoginAsync(app);
        app.Database.Execute($"CREATE TRIGGER change_ledger_actor AFTER INSERT ON operation_requests BEGIN {mutation}; END");
        var before = app.Database.Snapshot(app.Database.Tables());
        using var result = await CreateAsync(client, "家計簿");
        Assert.Equal(HttpStatusCode.Unauthorized, result.StatusCode);
        Assert.Equal(before, app.Database.Snapshot(app.Database.Tables()));
    }

    [Fact]
    public async Task LosingCreatorAdminDuringSavingDoesNotLeaveAnUnmanagedLedger()
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var client = await LoginAsync(app);
        app.Database.Execute("CREATE TRIGGER change_creator AFTER INSERT ON ledger_members BEGIN UPDATE ledger_members SET role='Viewer' WHERE ledger_id=NEW.ledger_id AND auth_user_id=NEW.auth_user_id; END");
        var before = app.Database.Snapshot(app.Database.Tables());
        using var result = await CreateAsync(client, "家計簿");
        Assert.Equal(HttpStatusCode.InternalServerError, result.StatusCode);
        Assert.Equal(before, app.Database.Snapshot(app.Database.Tables()));
    }

    [Fact]
    public async Task StoreFailureReturnsNoDataAndNeverRecreatesTheMissingTable()
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var client = await LoginAsync(app);
        app.Database.Execute("DROP TABLE ledger_members");
        var before = app.Database.Snapshot(app.Database.Tables());
        using var result = await client.GetAsync("/ledgers");
        Assert.Equal(HttpStatusCode.InternalServerError, result.StatusCode);
        Assert.Equal(before, app.Database.Snapshot(app.Database.Tables()));
    }

    [Fact]
    public async Task MembershipAndRequestConstraintsAreEnforcedBySqlite()
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var client = await LoginAsync(app);
        using var created = await CreateAsync(client, "家計簿");
        var ledger = await created.ReadCreatedLedgerAsync();
        using var connection = app.Database.OpenForeignKeyConnection();
        var insert = $"INSERT INTO ledger_members(ledger_id,auth_user_id, display_order,role,joined_at_utc,revision) VALUES('{DbUuid(ledger.LedgerId)}','{app.UserId}', 0,'Admin','2026-10-27','{DbUuid(Guid.NewGuid())}')";
        foreach (var sql in new[]
        {
            insert,
            insert.Replace(DbUuid(ledger.LedgerId), "missing"),
            insert.Replace(app.UserId, "missing"),
            "UPDATE ledger_members SET role='Owner'",
            "UPDATE ledger_members SET role=NULL",
            "UPDATE operation_requests SET actor_auth_user_id='missing'"
        }) Assert.Equal(19, Assert.Throws<SqliteException>(() => AuthDatabaseFixture.Execute(connection, sql)).SqliteErrorCode);
        await using var scope = app.Factory.Services.CreateAsyncScope();
        var database = scope.ServiceProvider.GetRequiredService<ApiDbContext>().Database;
        await DatabaseInitializer.EnsureReadyAsync(scope.ServiceProvider.GetRequiredService<ApiDbContext>());
    }

    /// <summary>指定したアカウントでログインし、その状態のCSRFトークンを取得する。</summary>
    private static async Task<HttpClient> LoginAsync(LoginTestApp app, (string UserId, byte[] CredentialId)? account = null)
    {
        var client = app.Client();
        var options = await app.BeginAsync(client);
        using var login = await app.VerifyAsync(client, account is { } user ? app.AssertionFor(options, user.UserId, user.CredentialId) : app.Assertion(options));
        Assert.Equal(HttpStatusCode.NoContent, login.StatusCode);
        await LoginTestApp.CsrfAsync(client);
        return client;
    }

    /// <summary>家計簿名と作成要求IDだけを送信する。</summary>
    private static Task<HttpResponseMessage> CreateAsync(HttpClient client, string name, Guid? request = null) =>
        client.PostBusinessAsync("/ledgers", new { name, requestId = request ?? Guid.NewGuid() });
}
