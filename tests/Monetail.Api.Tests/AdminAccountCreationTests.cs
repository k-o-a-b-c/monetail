using System.Data.Common;
using System.Net.Http.Json;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Monetail.Authentication;
using Monetail.Authentication.Accounts;
using Monetail.Api.Persistence;
using Xunit;

namespace Monetail.Api.Tests;

/// <summary>一般アカウントの初回発行・永続的な再送識別・権限・保存の原子性を検証する。</summary>
public class AdminAccountCreationTests
{
    [Fact]
    public async Task CreationPreservesExistingDataAndReturnsAHashOnlyCodeThatCanEnrollAnOrdinaryAccount()
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var admin = app.Client();
        await LoginAsync(app, admin);
        var tables = app.Database.Tables().Except(new[] { "AspNetUsers", "auth_enrollment_codes", "auth_account_creation_requests", "auth_account_admin_notes" }).ToArray();
        var before = app.Database.Snapshot(tables);
        using var created = await CreateAsync(admin, Guid.NewGuid(), "招待先の管理メモ");
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        Assert.False(created.Headers.Contains("Set-Cookie"));
        Assert.Equal("no-store", created.Headers.CacheControl!.ToString());
        var body = await created.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(new[] { "authUserId", "enrollmentUrl", "expiresAtUtc" }, body.EnumerateObject().Select(property => property.Name).Order().ToArray());
        var wireId = body.GetProperty("authUserId").GetString()!;
        Assert.Equal(4, Guid.ParseExact(wireId, "D").Version);
        Assert.Equal(wireId.ToLowerInvariant(), wireId);
        var id = wireId.ToUpperInvariant();
        using (var connection = app.Database.OpenForeignKeyConnection())
        using (var command = connection.CreateCommand())
        {
            command.CommandText = "SELECT Id FROM AspNetUsers WHERE Id = $id";
            command.Parameters.AddWithValue("$id", Guid.Parse(wireId));
            Assert.Equal(id, command.ExecuteScalar());
        }
        var code = body.GetProperty("enrollmentUrl").GetString()!.EnrollmentToken();
        Assert.False(body.TryGetProperty("userCode", out _));
        Assert.Equal(43, code.Length);
        Assert.Equal(app.Time.GetUtcNow().AddDays(7), body.GetProperty("expiresAtUtc").GetDateTimeOffset());
        Assert.Equal(0L, app.Database.Scalar($"SELECT is_enabled FROM AspNetUsers WHERE Id='{id}'"));
        Assert.Equal(0L, app.Database.Scalar($"SELECT COUNT(*) FROM AspNetUserRoles WHERE UserId='{id}'"));
        Assert.Equal(0L, app.Database.Scalar($"SELECT COUNT(*) FROM AspNetUsers WHERE Id='{id}' AND (PasswordHash IS NOT NULL OR Email IS NOT NULL)"));
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(code)));
        Assert.Equal(1L, app.Database.Scalar($"SELECT COUNT(*) FROM auth_enrollment_codes WHERE code_hash=X'{hash}' AND auth_user_id='{id}'"));
        Assert.DoesNotContain(code, app.Database.Snapshot());
        Assert.DoesNotContain(code, new AccountCreationResponse(id, code, null).ToString());
        Assert.Equal(before, app.Database.Snapshot(tables));
        using var enrollee = app.Client();
        await LoginTestApp.CsrfAsync(enrollee);
        using var begin = await enrollee.PostAsJsonAsync("/auth/enrollment/options", new { token = code, displayName = "新しいアカウント名" });
        var options = await begin.Content.ReadFromJsonAsync<JsonElement>();
        var key = RandomNumberGenerator.GetBytes(32);
        using var enrolled = await enrollee.PostAsJsonAsync("/auth/enrollment/verify", new { credential = app.Attestation(options, key) });
        Assert.Equal(HttpStatusCode.NoContent, enrolled.StatusCode);
        using var notLoggedIn = await enrollee.GetAsync("/auth/me");
        Assert.Equal(HttpStatusCode.Unauthorized, notLoggedIn.StatusCode);
        options = await app.BeginAsync(enrollee);
        using var loggedIn = await app.VerifyAsync(enrollee, app.AssertionFor(options, id, key));
        Assert.Equal(HttpStatusCode.NoContent, loggedIn.StatusCode);
        var me = await enrollee.GetFromJsonAsync<JsonElement>("/auth/me");
        Assert.False(me.TryGetProperty("userCode", out _));
        Assert.False(me.TryGetProperty("adminNote", out _));
        Assert.Equal("招待先の管理メモ", app.Database.Scalar($"SELECT admin_note FROM auth_account_admin_notes WHERE auth_user_id='{id}'"));
        Assert.Equal("新しいアカウント名", me.GetProperty("displayName").GetString());
        await LoginTestApp.CsrfAsync(enrollee);
        using var denied = await CreateAsync(enrollee, Guid.NewGuid());
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
    }

    [Fact]
    public async Task RetryAfterRestartReturnsTheSameAccountWithoutShowingOrReissuingTheCode()
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var admin = app.Client();
        await LoginAsync(app, admin);
        var request = Guid.NewGuid();
        using var first = await CreateAsync(admin, request);
        var original = await first.Content.ReadFromJsonAsync<JsonElement>();
        var id = original.GetProperty("authUserId").GetString()!.ToUpperInvariant();
        app.Database.Execute($"UPDATE auth_enrollment_codes SET revoked_at_utc=created_at_utc WHERE auth_user_id='{id}'");
        var before = app.Database.Snapshot();
        await using var restarted = app.NewFactory();
        using var retry = app.Client(restarted);
        retry.DefaultRequestHeaders.Add("Cookie", app.SessionCookie.Split(';')[0]);
        await LoginTestApp.CsrfAsync(retry);
        using var response = await CreateAsync(retry, request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(id.ToLowerInvariant(), body.GetProperty("authUserId").GetString());
        Assert.Equal(JsonValueKind.Null, body.GetProperty("enrollmentUrl").ValueKind);
        Assert.Equal(JsonValueKind.Null, body.GetProperty("expiresAtUtc").ValueKind);
        Assert.Equal(before, app.Database.Snapshot());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ConcurrentRequestsAreDeduplicatedOnlyForTheSameRequestId(bool sameRequest)
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var admin = app.Client();
        await LoginAsync(app, admin);
        var request = Guid.NewGuid();
        var responses = await Task.WhenAll(CreateAsync(admin, request), CreateAsync(admin, sameRequest ? request : Guid.NewGuid()));
        try
        {
            Assert.Equal(sameRequest ? 1 : 2, responses.Count(response => response.StatusCode == HttpStatusCode.Created));
            if (sameRequest) Assert.Single(responses, response => response.StatusCode == HttpStatusCode.OK);
            var bodies = await Task.WhenAll(responses.Select(response => response.Content.ReadAsStringAsync()));
            Assert.Equal(sameRequest ? 1 : 2, bodies.Count(body => JsonDocument.Parse(body).RootElement.TryGetProperty("enrollmentUrl", out var code) && code.ValueKind == JsonValueKind.String));
            Assert.Equal(sameRequest ? 1L : 2L, app.Database.Scalar("SELECT COUNT(*) FROM auth_account_creation_requests"));
        }
        finally { foreach (var response in responses) response.Dispose(); }
    }

    [Fact]
    public async Task RequestIsBoundToItsOriginalAdministratorAndDoesNotRevealTheCodeToAnother()
    {
        await using var app = await LoginTestApp.CreateAsync();
        var other = await app.AddAccountAsync();
        await using (var scope = app.Factory.Services.CreateAsyncScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<AuthUser>>();
            Assert.True((await users.AddToRoleAsync((await users.FindByIdAsync(other.UserId))!, "Admin")).Succeeded);
        }
        using var admin = app.Client();
        await LoginAsync(app, admin);
        var request = Guid.NewGuid();
        using var first = await CreateAsync(admin, request);
        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        using var another = app.Client();
        var options = await app.BeginAsync(another);
        using var login = await app.VerifyAsync(another, app.AssertionFor(options, other.UserId, other.CredentialId));
        Assert.Equal(HttpStatusCode.NoContent, login.StatusCode);
        await LoginTestApp.CsrfAsync(another);
        var before = app.Database.Snapshot();
        using var wrongAdmin = await CreateAsync(another, request);
        Assert.Equal(HttpStatusCode.UnprocessableContent, wrongAdmin.StatusCode);
        Assert.False((await wrongAdmin.Content.ReadFromJsonAsync<JsonElement>()).TryGetProperty("enrollmentUrl", out _));
        Assert.Equal(before, app.Database.Snapshot());
    }

    [Fact]
    public async Task ConcurrentDifferentNotesWithTheSameKeyCreateOnlyOneAccount()
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var admin = app.Client();
        await LoginAsync(app, admin);
        var request = Guid.NewGuid();
        var responses = await Task.WhenAll(CreateAsync(admin, request, "先方A"), CreateAsync(admin, request, "先方B"));
        try
        {
            Assert.Single(responses, response => response.StatusCode == HttpStatusCode.Created);
            var conflict = Assert.Single(responses, response => response.StatusCode == HttpStatusCode.UnprocessableContent);
            var problem = await conflict.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal("about:blank", problem.GetProperty("type").GetString());
            Assert.False(problem.TryGetProperty("authUserId", out _));
            Assert.False(problem.TryGetProperty("enrollmentUrl", out _));
            Assert.Equal(1L, app.Database.Scalar("SELECT COUNT(*) FROM auth_account_creation_requests"));
            Assert.Equal(1L, app.Database.Scalar("SELECT COUNT(*) FROM auth_account_admin_notes"));
            Assert.Equal(2L, app.Database.Scalar("SELECT COUNT(*) FROM AspNetUsers"));
        }
        finally { foreach (var response in responses) response.Dispose(); }
    }

    [Fact]
    public async Task AdminNoteLimitAndErrorAreIdenticalOnCreationAndUpdate()
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var admin = app.Client();
        await LoginAsync(app, admin);
        var tooLong = new string('あ', 101);
        var requestId = Guid.NewGuid();

        using var rejectedCreate = await CreateAsync(admin, requestId, tooLong);
        await AssertInvalidNoteAsync(rejectedCreate);
        using var created = await CreateAsync(admin, requestId, new string('あ', 100));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var account = await created.Content.ReadFromJsonAsync<JsonElement>();
        var path = $"/admin/accounts/{account.GetProperty("authUserId").GetGuid():D}/admin-note";

        using var rejectedUpdate = await admin.PatchAsJsonAsync(path, new { adminNote = tooLong });
        await AssertInvalidNoteAsync(rejectedUpdate);
        using var updated = await admin.PatchAsJsonAsync(path, new { adminNote = new string('い', 100) });
        Assert.Equal(HttpStatusCode.NoContent, updated.StatusCode);

        static async Task AssertInvalidNoteAsync(HttpResponseMessage response)
        {
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            var problem = await response.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal("招待先メモは100文字以内で入力してください。",
                problem.GetProperty("errors").GetProperty("adminNote")[0].GetString());
        }
    }

    [Fact]
    public async Task ReplayComparesTheOriginalNormalizedNoteAfterTheCurrentNoteChanges()
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var admin = app.Client();
        await LoginAsync(app, admin);
        var request = Guid.NewGuid();
        const string original = "Ａb c";
        using var first = await CreateAsync(admin, request, " \tＡb\u2028 c\r\n  ");
        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        var created = await first.Content.ReadFromJsonAsync<JsonElement>();
        var user = created.GetProperty("authUserId").GetGuid();
        Assert.Equal("blob", app.Database.Scalar("SELECT typeof(request_hash) FROM auth_account_creation_requests"));
        Assert.Equal(32L, app.Database.Scalar("SELECT length(request_hash) FROM auth_account_creation_requests"));
        Assert.Equal(Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(original))),
            app.Database.Scalar("SELECT hex(request_hash) FROM auth_account_creation_requests"));

        using var patch = await admin.PatchAsJsonAsync($"/admin/accounts/{user:D}/admin-note", new { adminNote = "更新後" });
        Assert.Equal(HttpStatusCode.NoContent, patch.StatusCode);
        var before = app.Database.Snapshot();
        using var replay = await CreateAsync(admin, request, original);
        Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
        var replayed = await replay.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(user, replayed.GetProperty("authUserId").GetGuid());
        Assert.Equal(JsonValueKind.Null, replayed.GetProperty("enrollmentUrl").ValueKind);
        Assert.Equal(JsonValueKind.Null, replayed.GetProperty("expiresAtUtc").ValueKind);
        foreach (var note in new[] { "更新後", "Ab c", "ＡB c", "Ａb  c" })
        {
            using var mismatch = await CreateAsync(admin, request, note);
            Assert.Equal(HttpStatusCode.UnprocessableContent, mismatch.StatusCode);
        }
        Assert.Equal(before, app.Database.Snapshot());
    }

    [Fact]
    public async Task OmittedNullAndBlankNotesAndUuidSpellingsAreEquivalent()
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var admin = app.Client();
        await LoginAsync(app, admin);
        var request = Guid.CreateVersion7();
        using var first = await SendAsync(admin, JsonContent.Create(new { }), $"\"{request:D}\"");
        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        Assert.Equal(request.ToString("D").ToUpperInvariant(), app.Database.Scalar("SELECT request_id FROM auth_account_creation_requests"));
        var before = app.Database.Snapshot();
        using var nullNote = await SendAsync(admin, JsonContent.Create(new { adminNote = (string?)null }), $"\"{request:N}\"");
        using var emptyNote = await SendAsync(admin, JsonContent.Create(new { adminNote = " \u0085 \t" }), $"\"{request:X}\"");
        Assert.Equal(HttpStatusCode.OK, nullNote.StatusCode);
        Assert.Equal(HttpStatusCode.OK, emptyNote.StatusCode);
        Assert.Equal(before, app.Database.Snapshot());
    }

    [Theory]
    [InlineData("anonymous", HttpStatusCode.Unauthorized)]
    [InlineData("role", HttpStatusCode.Forbidden)]
    [InlineData("stale", HttpStatusCode.Forbidden)]
    [InlineData("future", HttpStatusCode.Forbidden)]
    [InlineData("disabled", HttpStatusCode.Unauthorized)]
    [InlineData("revoked", HttpStatusCode.Unauthorized)]
    [InlineData("expired", HttpStatusCode.Unauthorized)]
    public async Task InvalidAdministratorStateCannotCreateAnything(string change, HttpStatusCode expected)
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var admin = app.Client();
        if (change != "anonymous") await LoginAsync(app, admin);
        else await LoginTestApp.CsrfAsync(admin);
        switch (change)
        {
            case "role": app.Database.Execute("DELETE FROM AspNetUserRoles"); break;
            case "stale": app.Time.Advance(TimeSpan.FromMinutes(5)); break;
            case "future": app.Database.Execute("UPDATE auth_sessions SET verified_at_utc=expires_at_utc"); break;
            case "disabled": app.Database.Execute("UPDATE AspNetUsers SET is_enabled=0"); break;
            case "revoked": app.Database.Execute("UPDATE auth_sessions SET revoked_at_utc=created_at_utc"); break;
            case "expired": app.Database.Execute("UPDATE auth_sessions SET expires_at_utc=created_at_utc"); break;
        }
        var before = app.Database.Snapshot();
        using var result = await CreateAsync(admin, Guid.NewGuid());
        Assert.Equal(expected, result.StatusCode);
        Assert.Equal(before, app.Database.Snapshot());
    }

    [Theory]
    [InlineData("AspNetUsers")]
    [InlineData("auth_enrollment_codes")]
    [InlineData("auth_account_creation_requests")]
    [InlineData("auth_account_admin_notes")]
    public async Task EveryWriteFailureRollsBackTheWholeCreationAndAllowsTheSameRequestToRetry(string table)
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var admin = app.Client();
        await LoginAsync(app, admin);
        app.Database.Execute($"CREATE TRIGGER reject_creation BEFORE INSERT ON {table} BEGIN SELECT RAISE(ABORT,'synthetic-private-error'); END");
        var before = app.Database.Snapshot();
        var request = Guid.NewGuid();
        using var failed = await CreateAsync(admin, request);
        Assert.Equal(HttpStatusCode.InternalServerError, failed.StatusCode);
        Assert.DoesNotContain("synthetic-private-error", await failed.Content.ReadAsStringAsync());
        Assert.Equal(before, app.Database.Snapshot());
        app.Database.Execute("DROP TRIGGER reject_creation");
        using var retried = await CreateAsync(admin, request);
        Assert.Equal(HttpStatusCode.Created, retried.StatusCode);
    }

    [Theory]
    [InlineData("DELETE FROM AspNetUserRoles WHERE UserId=NEW.created_by_auth_user_id")]
    [InlineData("UPDATE AspNetUsers SET is_enabled=0 WHERE Id=NEW.created_by_auth_user_id")]
    [InlineData("UPDATE auth_sessions SET revoked_at_utc=created_at_utc WHERE auth_user_id=NEW.created_by_auth_user_id")]
    public async Task AdministratorChangesDuringSavingRollBackAllWrites(string mutation)
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var admin = app.Client();
        await LoginAsync(app, admin);
        app.Database.Execute($"CREATE TRIGGER change_actor AFTER INSERT ON auth_account_creation_requests BEGIN {mutation}; END");
        var before = app.Database.Snapshot();
        using var result = await CreateAsync(admin, Guid.NewGuid());
        Assert.Equal(HttpStatusCode.Forbidden, result.StatusCode);
        Assert.Equal(before, app.Database.Snapshot());
    }

    [Fact]
    public async Task VerificationExpiringDuringSavingRollsBackTheNewAccount()
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var owner = app.Client();
        await LoginAsync(app, owner);
        await using var delayed = app.NewFactory().WithWebHostBuilder(builder => builder.ConfigureServices(services =>
            services.ConfigureDbContext<ApiDbContext>(options => options.AddInterceptors(new DelayCreation(app.Time)))));
        using var admin = app.Client(delayed);
        admin.DefaultRequestHeaders.Add("Cookie", app.SessionCookie.Split(';')[0]);
        await LoginTestApp.CsrfAsync(admin);
        var before = app.Database.Snapshot();
        using var result = await CreateAsync(admin, Guid.NewGuid());
        Assert.Equal(HttpStatusCode.Forbidden, result.StatusCode);
        Assert.Equal(before, app.Database.Snapshot());
    }

    [Theory]
    [InlineData("初回")]
    [InlineData("変更後")]
    public async Task VerificationExpiringWhileReadingTheRecordPreventsReplayOrConflictDisclosure(string note)
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var owner = app.Client();
        await LoginAsync(app, owner);
        var key = Guid.NewGuid();
        using var first = await CreateAsync(owner, key, "初回");
        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        await using var delayed = app.NewFactory().WithWebHostBuilder(builder => builder.ConfigureServices(services =>
            services.ConfigureDbContext<ApiDbContext>(options => options.AddInterceptors(new DelayCreation(app.Time, reading: true)))));
        using var admin = app.Client(delayed);
        admin.DefaultRequestHeaders.Add("Cookie", app.SessionCookie.Split(';')[0]);
        await LoginTestApp.CsrfAsync(admin);
        var before = app.Database.Snapshot();

        using var result = await CreateAsync(admin, key, note);

        Assert.Equal(HttpStatusCode.Forbidden, result.StatusCode);
        Assert.DoesNotContain("authUserId", await result.Content.ReadAsStringAsync());
        Assert.Equal(before, app.Database.Snapshot());
    }

    [Theory]
    [InlineData("null")]
    [InlineData("{\"requestId\":\"11111111-1111-4111-8111-111111111111\"}")]
    [InlineData("{\"adminNote\":\"first\",\"adminNote\":\"second\"}")]
    [InlineData("{\"AdminNote\":null}")]
    [InlineData("{\"adminNote\":123}")]
    [InlineData("{\"requestId\":\"00000000-0000-0000-0000-000000000000\",\"userCode\":3}")]
    [InlineData("{\"requestId\":\"invalid\",\"userCode\":3}")]
    [InlineData("{\"requestId\":\"11111111-1111-1111-1111-111111111111\",\"userCode\":3,\"role\":\"Admin\"}")]
    [InlineData("{\"requestId\":\"11111111-1111-1111-1111-111111111111\",\"name\":\"新規人物\"}")]
    public async Task MalformedOrUnsupportedRequestsDoNotChangeAnything(string body)
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var admin = app.Client();
        await LoginAsync(app, admin);
        var before = app.Database.Snapshot();
        using var result = await SendAsync(admin, new StringContent(body, Encoding.UTF8, "application/json"), $"\"{Guid.NewGuid():D}\"");
        Assert.Equal(HttpStatusCode.BadRequest, result.StatusCode);
        Assert.Equal(before, app.Database.Snapshot());
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData("", null)]
    [InlineData("\"\"", null)]
    [InlineData("11111111-1111-4111-8111-111111111111", null)]
    [InlineData("\"00000000-0000-0000-0000-000000000000\"", null)]
    [InlineData("\"bad\"", null)]
    [InlineData("\"11111111-1111-4111-8111-111111111111\";p=1", null)]
    [InlineData("\"11111111-1111-4111-8111-111111111111\", \"11111111-1111-4111-8111-111111111111\"", null)]
    [InlineData("\"11111111-1111-4111-8111-111111111111\"", "\"11111111-1111-4111-8111-111111111111\"")]
    public async Task InvalidHeaderIsRejectedWithoutWrites(string? first, string? second)
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var admin = app.Client();
        await LoginAsync(app, admin);
        var before = app.Database.Snapshot();
        string[] keys = first is null ? [] : second is null ? [first] : [first, second];
        using var denied = await SendAsync(admin, JsonContent.Create(new { }), keys);
        Assert.Equal(HttpStatusCode.BadRequest, denied.StatusCode);
        var problem = await denied.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(problem.GetProperty("errors").TryGetProperty("Idempotency-Key", out _));
        Assert.Equal(before, app.Database.Snapshot());
    }

    [Fact]
    public async Task JsonEncodingValidationPrecedesHeaderValidation()
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var admin = app.Client();
        await LoginAsync(app, admin);
        var before = app.Database.Snapshot();
        using var body = new ByteArrayContent([.. "{\"adminNote\":\""u8, 0xff, .. "\"}"u8]);
        body.Headers.ContentType = new("application/json");

        using var denied = await SendAsync(admin, body);

        Assert.Equal(HttpStatusCode.BadRequest, denied.StatusCode);
        var problem = await denied.Content.ReadFromJsonAsync<JsonElement>();
        Assert.False(problem.TryGetProperty("errors", out _));
        Assert.Equal(before, app.Database.Snapshot());
    }

    [Fact]
    public async Task CsrfOriginBodyLimitAndSharedRateLimitProtectCreation()
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var admin = app.Client();
        await LoginAsync(app, admin);
        var before = app.Database.Snapshot();
        admin.DefaultRequestHeaders.Remove("X-CSRF-TOKEN");
        using var csrf = await CreateAsync(admin, Guid.NewGuid());
        Assert.Equal(HttpStatusCode.BadRequest, csrf.StatusCode);
        await LoginTestApp.CsrfAsync(admin);
        admin.DefaultRequestHeaders.Remove("Origin");
        admin.DefaultRequestHeaders.Add("Origin", "https://other.example.test");
        using var origin = await CreateAsync(admin, Guid.NewGuid());
        Assert.Equal(HttpStatusCode.Forbidden, origin.StatusCode);
        admin.DefaultRequestHeaders.Remove("Origin");
        admin.DefaultRequestHeaders.Add("Origin", LoginTestApp.Origin);
        using var oversized = await admin.PostAsync("/admin/accounts", new StringContent(new string(' ', 65537), Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, oversized.StatusCode);
        Assert.Equal(before, app.Database.Snapshot());
        await using var isolated = app.NewFactory();
        using var limited = app.Client(isolated);
        limited.DefaultRequestHeaders.Add("Cookie", app.SessionCookie.Split(';')[0]);
        await LoginTestApp.CsrfAsync(limited);
        for (var index = 0; index < 20; index++)
        {
            using var response = await CreateAsync(limited, Guid.Empty);
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        }
        using var throttled = await limited.PostAsJsonAsync("/auth/login/options", new { });
        Assert.Equal(HttpStatusCode.TooManyRequests, throttled.StatusCode);
        Assert.Equal(before, app.Database.Snapshot());
    }

    [Fact]
    public async Task MissingStorageIsRejectedWithoutCreatingTheTable()
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var admin = app.Client();
        await LoginAsync(app, admin);
        await using (var scope = app.Factory.Services.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<ApiDbContext>().Database.ExecuteSqlRawAsync("DROP TABLE auth_account_creation_requests");
        var before = app.Database.Snapshot();
        using var result = await CreateAsync(admin, Guid.NewGuid());
        Assert.Equal(HttpStatusCode.InternalServerError, result.StatusCode);
        Assert.Equal(before, app.Database.Snapshot());
        Assert.DoesNotContain("auth_account_creation_requests", app.Database.Tables());
    }

    /// <summary>管理者としてログインし、その本人に対応するCSRFトークンを取得する。</summary>
    private static async Task LoginAsync(LoginTestApp app, HttpClient client)
    {
        await app.LoginAsync(client);
        await LoginTestApp.CsrfAsync(client);
    }

    internal static Task<HttpResponseMessage> CreateAsync(HttpClient client, Guid requestId, string? adminNote = null) =>
        SendAsync(client, JsonContent.Create(new { adminNote }), $"\"{requestId:D}\"");

    private static async Task<HttpResponseMessage> SendAsync(HttpClient client, HttpContent body, params string[] keys)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/admin/accounts") { Content = body };
        if (keys.Length != 0) Assert.True(request.Headers.TryAddWithoutValidation("Idempotency-Key", keys));
        return await client.SendAsync(request);
    }

    /// <summary>要求記録の保存・取得中に本人確認の有効期間を超過させる。</summary>
    private sealed class DelayCreation(LoginTestApp.LoginTime time, bool reading = false) : DbCommandInterceptor
    {
        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData,
            InterceptionResult<DbDataReader> result, CancellationToken token = default)
        {
            if (reading ? command.CommandText.Contains("FROM \"auth_account_creation_requests\"", StringComparison.Ordinal) :
                command.CommandText.StartsWith("INSERT INTO \"auth_account_creation_requests\"", StringComparison.Ordinal))
                time.Advance(TimeSpan.FromMinutes(5));
            return base.ReaderExecutingAsync(command, eventData, result, token);
        }
    }
}
