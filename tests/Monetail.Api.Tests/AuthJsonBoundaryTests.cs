using System.Data.Common;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Net.Http.Headers;
using Monetail.Api.Persistence;
using Monetail.Authentication;
using Xunit;

namespace Monetail.Api.Tests;

public sealed class AuthJsonBoundaryTests
{
    [Theory]
    [InlineData(null)]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(65_536)]
    public async Task ReadsTheActualJsonLengthRegardlessOfTheDeclaredLength(int? declaredLength)
    {
        const int limit = 65_536;
        const string json = "{\"name\":\"example\"}";
        var http = new DefaultHttpContext();
        http.Request.ContentType = "application/json";
        http.Request.ContentLength = declaredLength;

        using var acceptedBody = new MemoryStream(Encoding.UTF8.GetBytes(json.PadRight(limit)));
        http.Request.Body = acceptedBody;
        var accepted = await AuthJson.ReadAsync<Dictionary<string, string>>(http);
        Assert.Equal("example", accepted["name"]);
        Assert.Equal(limit, acceptedBody.Position);

        using var oversizedBody = new MemoryStream(Encoding.UTF8.GetBytes(json.PadRight(limit + 8)));
        http.Request.Body = oversizedBody;
        var rejected = await Assert.ThrowsAsync<AuthInputException>(() => AuthJson.ReadAsync<Dictionary<string, string>>(http));
        Assert.Equal(StatusCodes.Status413PayloadTooLarge, rejected.BoundaryStatus);
        Assert.Equal(limit + 1, oversizedBody.Position);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ShortJsonDoesNotAllocateTheFullRequestLimit(bool knownLength)
    {
        var http = new DefaultHttpContext();
        http.Request.ContentType = "application/json";
        using var body = new MemoryStream(Encoding.UTF8.GetBytes("{\"name\":\"example\"}"));
        http.Request.Body = body;
        http.Request.ContentLength = knownLength ? body.Length : null;

        // 同期完了するメモリストリームで、実際のReadAsyncを同じスレッドで計測する。
        for (var i = 0; i < 32; i++)
        {
            body.Position = 0;
            var read = AuthJson.ReadAsync<Dictionary<string, string>>(http);
            Assert.True(read.IsCompletedSuccessfully);
            await read;
        }
        const int repetitions = 32;
        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < repetitions; i++)
        {
            body.Position = 0;
            var read = AuthJson.ReadAsync<Dictionary<string, string>>(http);
            Assert.True(read.IsCompletedSuccessfully);
            await read;
        }
        var bytesPerRequest = (GC.GetAllocatedBytesForCurrentThread() - before) / repetitions;
        Assert.True(bytesPerRequest < 16 * 1024, $"1要求の割当バイト数: {bytesPerRequest}");
    }

    [Theory]
    [InlineData("login")]
    [InlineData("reauthentication")]
    [InlineData("passkeys")]
    [InlineData("enrollment")]
    [InlineData("self-registration")]
    public async Task InvalidEncodingOrJsonConsumesTheChallengeWithoutChangingTheDatabase(string purpose)
    {
        await using var app = await LoginTestApp.CreateAsync(publicRegistration: purpose == "self-registration");
        using var client = app.Client();
        var input = await PrepareVerificationAsync(app, client, purpose);
        var path = $"/auth/{purpose}";

        string[] corruptions = ["charset", "bom", "utf8", "syntax", "surrogate"];
        foreach (var corruption in purpose == "login" ? corruptions.Append("surrogateName") : corruptions)
        {
            var candidate = await StartVerificationAsync(app, client, purpose, input);
            var before = app.Database.Snapshot();
            var json = JsonSerializer.Serialize(new { credential = candidate.Credential });
            // 正常な資格情報に余分な項目を付け、文字列の不正自体が拒否されることを確認する。
            var extension = json[..^2] + ",\"vendorExtension\":\"";
            using var badBody = corruption switch
            {
                "charset" => new StringContent(json, Encoding.Unicode, "application/json"),
                "bom" => new StringContent("\uFEFF" + json, Encoding.UTF8, "application/json"),
                "utf8" => new ByteArrayContent([.. Encoding.UTF8.GetBytes(extension), 0xFF, .. "\"}}"u8]),
                "syntax" => new StringContent(json[..^1], Encoding.UTF8, "application/json"),
                "surrogate" => new StringContent(extension + "\\ud800\"}}", Encoding.UTF8, "application/json"),
                "surrogateName" => new StringContent(json[..^2] + ",\"\\udc00\":true}}", Encoding.UTF8, "application/json"),
                _ => throw new InvalidOperationException(corruption)
            };
            if (corruption == "utf8") badBody.Headers.ContentType = new("application/json");
            using var malformed = await client.PostAsync(path + "/verify", badBody);
            var problem = await AssertProblemAsync(malformed, HttpStatusCode.BadRequest);
            Assert.Equal("入力内容を確認してやり直してください。", problem.GetProperty("detail").GetString());
            var expiredCookie = SetCookieHeaderValue.Parse(Assert.Single(malformed.Headers.GetValues("Set-Cookie")));
            Assert.Equal(candidate.Cookie.Split('=')[0], expiredCookie.Name.Value);
            Assert.True(expiredCookie.Expires < app.Time.GetUtcNow());
            Assert.Equal(before, app.Database.Snapshot());

            // ブラウザーのCookieが消えた後でも、消費前の値を直接送って再利用できないことを確認する。
            using var replayRequest = new HttpRequestMessage(HttpMethod.Post, path + "/verify")
            {
                Content = JsonContent.Create(new { credential = candidate.Credential })
            };
            replayRequest.Headers.Add("Cookie", candidate.Cookie);
            using var replay = await client.SendAsync(replayRequest);
            await AssertProblemAsync(replay, HttpStatusCode.BadRequest);
            Assert.Equal(before, app.Database.Snapshot());
        }
    }

    [Theory]
    [InlineData("login")]
    [InlineData("reauthentication")]
    [InlineData("passkeys")]
    [InlineData("enrollment")]
    [InlineData("self-registration")]
    public async Task VerificationPreconditionsFailWithoutConsumingTheChallenge(string purpose)
    {
        await using var app = await LoginTestApp.CreateAsync(publicRegistration: purpose == "self-registration");
        using var client = app.Client();
        var input = await PrepareVerificationAsync(app, client, purpose);
        var path = $"/auth/{purpose}";
        var candidate = await StartVerificationAsync(app, client, purpose, input);
        var before = app.Database.Snapshot();
        using var noMediaType = new ByteArrayContent("{}"u8.ToArray());
        using var missing = await client.PostAsync(path + "/verify", noMediaType);
        Assert.Equal(HttpStatusCode.UnsupportedMediaType, missing.StatusCode);
        Assert.False(missing.Headers.Contains("Set-Cookie"));
        using var unsupported = await client.PostAsync(path + "/verify", new StringContent("{}", Encoding.UTF8, "application/custom+json"));
        Assert.Equal(HttpStatusCode.UnsupportedMediaType, unsupported.StatusCode);
        Assert.False(unsupported.Headers.Contains("Set-Cookie"));
        using var oversized = await client.PostAsync(path + "/verify", new StringContent(new string('x', 65_537), Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, oversized.StatusCode);

        client.DefaultRequestHeaders.Add("Sec-Fetch-Site", "cross-site");
        using var crossOrigin = await client.PostAsJsonAsync(path + "/verify", new { credential = candidate.Credential });
        Assert.Equal(HttpStatusCode.Forbidden, crossOrigin.StatusCode);
        Assert.False(crossOrigin.Headers.Contains("Set-Cookie"));
        client.DefaultRequestHeaders.Remove("Sec-Fetch-Site");
        var csrf = client.DefaultRequestHeaders.GetValues("X-CSRF-TOKEN").Single();
        client.DefaultRequestHeaders.Remove("X-CSRF-TOKEN");
        using var noToken = await client.PostAsJsonAsync(path + "/verify", new { credential = candidate.Credential });
        await AssertProblemAsync(noToken, HttpStatusCode.BadRequest);
        Assert.False(noToken.Headers.Contains("Set-Cookie"));
        client.DefaultRequestHeaders.Add("X-CSRF-TOKEN", csrf);
        Assert.Equal(before, app.Database.Snapshot());

        var credentialWithExtension = JsonSerializer.Serialize(candidate.Credential)[..^1] + ",\"vendor\\u0045xtension\":\"拡張\\ud83d\\ude00\"}";
        using var completed = await client.PostAsync(path + "/verify",
            new StringContent("{\"credential\":" + credentialWithExtension + "}", Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.NoContent, completed.StatusCode);
        Assert.Empty(await completed.Content.ReadAsByteArrayAsync());
    }

    [Theory]
    [InlineData("login", 5, HttpStatusCode.ServiceUnavailable)]
    [InlineData("reauthentication", 6, HttpStatusCode.ServiceUnavailable)]
    [InlineData("passkeys", 1, HttpStatusCode.InternalServerError)]
    [InlineData("enrollment", 10, HttpStatusCode.InternalServerError)]
    [InlineData("self-registration", 11, HttpStatusCode.InternalServerError)]
    [InlineData("login", 11, HttpStatusCode.InternalServerError)]
    [InlineData("reauthentication", 11, HttpStatusCode.InternalServerError)]
    [InlineData("passkeys", 5, HttpStatusCode.ServiceUnavailable)]
    [InlineData("enrollment", 6, HttpStatusCode.ServiceUnavailable)]
    [InlineData("self-registration", 5, HttpStatusCode.ServiceUnavailable)]
    [InlineData("login", null, HttpStatusCode.InternalServerError)]
    [InlineData("enrollment", null, HttpStatusCode.InternalServerError)]
    public async Task FailureDuringIdentityCredentialReadConsumesChallengeWithoutChangingDatabase(
        string purpose, int? sqliteCode, HttpStatusCode status)
    {
        var publicRegistration = purpose == "self-registration";
        await using var app = await LoginTestApp.CreateAsync(publicRegistration: publicRegistration);
        var fault = new CredentialReadFault(sqliteCode);
        await using var host = app.NewFactory(publicRegistration).WithWebHostBuilder(builder => builder.ConfigureServices(services =>
            services.ConfigureDbContext<ApiDbContext>(options => options.AddInterceptors(fault))));
        using var client = app.Client(host);
        var input = await PrepareVerificationAsync(app, client, purpose);
        var candidate = await StartVerificationAsync(app, client, purpose, input);
        var before = app.Database.Snapshot();
        var path = $"/auth/{purpose}/verify";

        fault.Arm();
        using var failed = await client.PostAsJsonAsync(path, new { credential = candidate.Credential });
        Assert.Equal(1, fault.Failures);
        var problem = await AssertProblemAsync(failed, status);
        Assert.False(failed.Headers.Contains("Retry-After"));
        Assert.False(failed.Headers.Contains("WWW-Authenticate"));
        Assert.DoesNotContain(CredentialReadFault.Diagnostic, problem.GetRawText());
        Assert.Equal(before, app.Database.Snapshot());

        using var consumed = new HttpRequestMessage(HttpMethod.Post, path)
        {
            Content = JsonContent.Create(new { credential = candidate.Credential })
        };
        consumed.Headers.Add("Cookie", candidate.Cookie);
        using var replay = await client.SendAsync(consumed);
        await AssertProblemAsync(replay, HttpStatusCode.BadRequest);
        Assert.Equal(before, app.Database.Snapshot());

        var fresh = await StartVerificationAsync(app, client, purpose, input);
        using var completed = await client.PostAsJsonAsync(path, new { credential = fresh.Credential });
        Assert.Equal(HttpStatusCode.NoContent, completed.StatusCode);
    }

    private sealed class CredentialReadFault(int? sqliteCode) : DbCommandInterceptor
    {
        internal const string Diagnostic = "Identityの資格情報照合に注入したテスト専用エラー";
        private int armed;
        public int Failures { get; private set; }

        public void Arm() => Interlocked.Exchange(ref armed, 1);

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken token = default)
        {
            var where = command.CommandText.IndexOf("WHERE ", StringComparison.Ordinal);
            // 登録対象確認のユーザー単位一覧ではなく、Identityが検証中に行う資格情報IDの照合だけを失敗させる。
            if (where >= 0 && command.CommandText.Contains("\"AspNetUserPasskeys\"", StringComparison.Ordinal) &&
                command.CommandText.AsSpan(where).Contains("\"CredentialId\"", StringComparison.Ordinal) &&
                Interlocked.Exchange(ref armed, 0) == 1)
            {
                Failures++;
                throw sqliteCode is int code ? new SqliteException(Diagnostic, code) : new InvalidOperationException(Diagnostic);
            }
            return base.ReaderExecutingAsync(command, eventData, result, token);
        }
    }

    private static async Task<object?> PrepareVerificationAsync(LoginTestApp app, HttpClient client, string purpose)
    {
        if (purpose is "reauthentication" or "passkeys")
            await app.LoginWithCsrfAsync(client);
        else
            await LoginTestApp.CsrfAsync(client);
        return purpose switch
        {
            "enrollment" => new { token = (await AccountIdentityTests.PendingAccountAsync(app)).Token(), displayName = "登\u2028録" },
            "self-registration" => new { displayName = "登\u2029録" },
            "login" => new { },
            _ => null
        };
    }

    private static async Task<(object Credential, string Cookie)> StartVerificationAsync(LoginTestApp app,
        HttpClient client, string purpose, object? input)
    {
        using var response = await client.PostAsync($"/auth/{purpose}/options", input is null ? null : JsonContent.Create(input));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var options = await response.Content.ReadFromJsonAsync<JsonElement>();
        var credential = purpose is "login" or "reauthentication"
            ? app.Assertion(options)
            : app.Attestation(options, RandomNumberGenerator.GetBytes(32));
        return (credential, Assert.Single(response.Headers.GetValues("Set-Cookie")).Split(';')[0]);
    }

    [Theory]
    [InlineData("{\"TimeZone\":null}")]
    [InlineData("{\"timeZone\":null,\"timeZone\":null}")]
    [InlineData("{\"unknown\":null}")]
    [InlineData("{\"timeZone\":1}")]
    [InlineData("{\"timeZone\":\"\\uD800\"}")]
    [InlineData("\uFEFF{}")]
    public async Task LoginOptionsRejectsInvalidJsonWithoutIssuingChallenge(string json)
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var client = app.Client();
        await LoginTestApp.CsrfAsync(client);
        var before = app.Database.Snapshot();
        using var rejected = await client.PostAsync("/auth/login/options", new StringContent(json, Encoding.UTF8, "application/json"));
        await AssertProblemAsync(rejected, HttpStatusCode.BadRequest);
        Assert.False(rejected.Headers.Contains("Set-Cookie"));
        Assert.Equal(before, app.Database.Snapshot());
    }

    [Fact]
    public async Task FormTokenDoesNotReplaceHeaderAndBoundedNonJsonLogoutBodyIsIgnored()
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var client = app.Client();
        await app.LoginWithCsrfAsync(client);
        var token = client.DefaultRequestHeaders.GetValues("X-CSRF-TOKEN").Single();
        var before = app.Database.Snapshot();
        client.DefaultRequestHeaders.Remove("X-CSRF-TOKEN");
        using var form = new FormUrlEncodedContent([new("__RequestVerificationToken", token)]);
        using var denied = await client.PostAsync("/auth/logout", form);
        await AssertProblemAsync(denied, HttpStatusCode.BadRequest);
        client.DefaultRequestHeaders.Add("X-CSRF-TOKEN", token);
        using var oversized = await client.PostAsync("/auth/logout", new StringContent(new string('x', 65_537)));
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, oversized.StatusCode);
        Assert.Equal(before, app.Database.Snapshot());
        using var logout = await client.PostAsync("/auth/logout", new StringContent("任意の未読本文"));
        Assert.Equal(HttpStatusCode.NoContent, logout.StatusCode);
    }

    [Theory]
    [InlineData("/auth/logout", null, HttpStatusCode.BadRequest)]
    [InlineData("/auth/logout", "", HttpStatusCode.BadRequest)]
    [InlineData("/auth/logout", "valid", HttpStatusCode.UnsupportedMediaType)]
    [InlineData("/ledgers/open-last", null, HttpStatusCode.BadRequest)]
    [InlineData("/ledgers/open-last", "", HttpStatusCode.BadRequest)]
    [InlineData("/ledgers/open-last", "valid", HttpStatusCode.UnsupportedMediaType)]
    public async Task EncodedFormDoesNotReadBodyAndChecksCsrfBeforeEncoding(string path, string? header, HttpStatusCode expected)
    {
        await using var app = await LoginTestApp.CreateAsync();
        await using var hosting = app.NewFactory().WithWebHostBuilder(builder => builder.ConfigureServices(services =>
            services.AddSingleton<IStartupFilter, RejectFormReadStartupFilter>()));
        using var client = app.Client(hosting);
        await app.LoginWithCsrfAsync(client);
        var token = client.DefaultRequestHeaders.GetValues("X-CSRF-TOKEN").Single();
        var before = app.Database.Snapshot();
        client.DefaultRequestHeaders.Remove("X-CSRF-TOKEN");

        using var request = new HttpRequestMessage(HttpMethod.Post, path)
        {
            Content = new FormUrlEncodedContent([new("__RequestVerificationToken", token)])
        };
        request.Content.Headers.ContentEncoding.Add("zstd");
        if (header is not null)
            request.Headers.TryAddWithoutValidation("X-CSRF-TOKEN", header == "valid" ? token : header);
        using var response = await client.SendAsync(request);

        Assert.Equal(expected, response.StatusCode);
        if (expected == HttpStatusCode.UnsupportedMediaType)
        {
            Assert.Equal("identity", response.Headers.GetValues("Accept-Encoding").Single());
            Assert.Empty(await response.Content.ReadAsByteArrayAsync());
        }
        else if (path.StartsWith("/auth/", StringComparison.Ordinal))
            await AssertProblemAsync(response, HttpStatusCode.BadRequest);
        else
            Assert.Equal("操作を確認できません。画面を更新してやり直してください。",
                (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("message").GetString());
        Assert.Equal(before, app.Database.Snapshot());
    }

    private sealed class RejectFormReadStartupFilter : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use((http, continuation) =>
            {
                if (http.Request.HasFormContentType && http.Request.Headers.ContainsKey("Content-Encoding"))
                    http.Features.Set<IFormFeature>(new UnreadableForm());
                return continuation(http);
            });
            next(app);
        };
    }

    private sealed class UnreadableForm : IFormFeature
    {
        public bool HasFormContentType => true;
        public IFormCollection? Form
        {
            get => throw new InvalidOperationException("圧縮フォームを読み取ってはいけません。");
            set => throw new InvalidOperationException("圧縮フォームを読み取ってはいけません。");
        }
        public IFormCollection ReadForm() => throw new InvalidOperationException("圧縮フォームを読み取ってはいけません。");
        public Task<IFormCollection> ReadFormAsync(CancellationToken cancellationToken) =>
            throw new InvalidOperationException("圧縮フォームを読み取ってはいけません。");
    }

    [Fact]
    public async Task KestrelSeparatesCookieAuthenticationAndPermissionRejections()
    {
        await using var app = await LoginTestApp.CreateAsync();
        await using var hosting = app.NewFactory().WithWebHostBuilder(builder =>
            builder.UseSetting("Passkeys:TrustedProxies:0", "127.0.0.1"));
        using var client = CreateForwardedKestrelClient(hosting);
        using var anonymous = await client.GetAsync("/admin/accounts");
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        Assert.Empty(anonymous.Headers.WwwAuthenticate);
        Assert.Null(anonymous.Headers.Location);
        Assert.Empty(await anonymous.Content.ReadAsByteArrayAsync());

        using var browser = app.Client();
        await app.LoginAsync(browser);
        client.DefaultRequestHeaders.Add("Cookie", app.SessionCookie.Split(';')[0]);
        app.Database.Execute("DELETE FROM AspNetUserRoles");
        var before = app.Database.Snapshot();
        using var denied = await client.GetAsync("/admin/accounts");
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        using var ownKeys = await client.GetAsync("/auth/passkeys");
        Assert.Equal(HttpStatusCode.OK, ownKeys.StatusCode);
        Assert.Equal(before, app.Database.Snapshot());

        app.Database.Execute("UPDATE auth_sessions SET revoked_at_utc=created_at_utc");
        using var revoked = await client.GetAsync("/auth/passkeys");
        Assert.Equal(HttpStatusCode.Unauthorized, revoked.StatusCode);
        Assert.Empty(revoked.Headers.WwwAuthenticate);
        Assert.Null(revoked.Headers.Location);
    }

    [Fact]
    public async Task KestrelAcceptsBodyFreeLogoutWithoutReadingAnUnknownLengthBody()
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var browser = app.Client();
        await app.LoginAsync(browser);
        await using var hosting = app.NewFactory().WithWebHostBuilder(builder =>
            builder.UseSetting("Passkeys:TrustedProxies:0", "127.0.0.1"));
        using var client = CreateForwardedKestrelClient(hosting);
        var session = app.SessionCookie.Split(';')[0];
        client.DefaultRequestHeaders.Add("Cookie", session);
        var csrfCookie = await FetchKestrelCsrfCookieAsync(client);

        // 認証済みセッションに対応するトークンを取得してから、長さ不明の本文を送る。
        client.DefaultRequestHeaders.Remove("Cookie");
        client.DefaultRequestHeaders.Add("Cookie", session + "; " + csrfCookie);
        using var logout = new HttpRequestMessage(HttpMethod.Post, "/auth/logout")
        {
            Content = new StringContent(new string('x', 65_537))
        };
        logout.Headers.TransferEncodingChunked = true;
        using var response = await client.SendAsync(logout);
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        using var me = await client.GetAsync("/auth/me");
        Assert.Equal(HttpStatusCode.Unauthorized, me.StatusCode);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task KestrelRejectsAnOversizedVerificationWithoutConsumingTheChallenge(bool chunked, bool malformed)
    {
        await using var app = await LoginTestApp.CreateAsync();
        await using var hosting = app.NewFactory().WithWebHostBuilder(builder =>
            builder.UseSetting("Passkeys:TrustedProxies:0", "127.0.0.1"));
        using var client = CreateForwardedKestrelClient(hosting);
        var csrfCookie = await FetchKestrelCsrfCookieAsync(client);
        client.DefaultRequestHeaders.Add("Cookie", csrfCookie);
        var candidate = await StartVerificationAsync(app, client, "login", new { });
        client.DefaultRequestHeaders.Remove("Cookie");
        client.DefaultRequestHeaders.Add("Cookie", csrfCookie + "; " + candidate.Cookie);
        var before = app.Database.Snapshot();

        // 通常のJSONと、先頭で構文不正が分かる本文の両方で、受信上限が先に判定される。
        const int limit = 65_536;
        var json = JsonSerializer.Serialize(new { credential = candidate.Credential });
        var oversizedJson = (malformed ? "!" : json).PadRight(limit + 1);
        using var oversized = new HttpRequestMessage(HttpMethod.Post, "/auth/login/verify")
        {
            Version = HttpVersion.Version11,
            Content = new StringContent(oversizedJson, Encoding.UTF8, "application/json")
        };
        oversized.Headers.TransferEncodingChunked = chunked;
        using var rejected = await client.SendAsync(oversized);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, rejected.StatusCode);
        Assert.False(rejected.Headers.Contains("Set-Cookie"));
        Assert.Empty(await rejected.Content.ReadAsByteArrayAsync());
        Assert.Equal(before, app.Database.Snapshot());

        // チャンク転送ではKestrelが転送枠も上限に含めるため、枠込みで収まる同じ資格情報を送る。
        using var retry = new HttpRequestMessage(HttpMethod.Post, "/auth/login/verify")
        {
            Version = HttpVersion.Version11,
            Content = new StringContent(chunked ? json : json.PadRight(limit), Encoding.UTF8, "application/json")
        };
        retry.Headers.TransferEncodingChunked = chunked;
        using var completed = await client.SendAsync(retry);
        Assert.Equal(HttpStatusCode.NoContent, completed.StatusCode);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task KestrelClassifiesCorruptStoredDatesAndUnexpectedManagerFailuresAsInternalErrors(
        bool derivedManager, bool managerFailure)
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var browser = app.Client();
        await app.LoginAsync(browser);
        var fault = new ListingManagerFault();
        await using var hosting = app.NewFactory().WithWebHostBuilder(builder =>
        {
            builder.UseSetting("Passkeys:TrustedProxies:0", "127.0.0.1");
            if (!derivedManager) return;
            builder.ConfigureServices(services =>
            {
                services.AddSingleton(fault);
                services.AddScoped<UserManager<AuthUser>, ListingUserManager>();
            });
        });
        using var client = CreateForwardedKestrelClient(hosting);
        client.DefaultRequestHeaders.Add("Cookie", app.SessionCookie.Split(';')[0]);
        using var healthy = await client.GetAsync("/auth/passkeys");
        Assert.Equal(HttpStatusCode.OK, healthy.StatusCode);

        if (managerFailure)
            fault.Armed = true;
        else
        {
            var id = Convert.ToHexString(app.CredentialId);
            app.Database.Execute($"UPDATE AspNetUserPasskeys SET Data=json_set(Data,'$.CreatedAt',123) WHERE hex(CredentialId)='{id}'");
        }
        var before = app.Database.Snapshot();

        using var failed = await client.GetAsync("/auth/passkeys");
        var problem = await AssertProblemAsync(failed, HttpStatusCode.InternalServerError);
        Assert.DoesNotContain(ListingManagerFault.Diagnostic, problem.GetRawText());
        Assert.DoesNotContain("CreatedAt", problem.GetRawText());
        Assert.False(failed.Headers.Contains("Retry-After"));
        Assert.False(failed.Headers.Contains("WWW-Authenticate"));
        Assert.Equal(before, app.Database.Snapshot());
    }

    private sealed class ListingManagerFault
    {
        internal const string Diagnostic = "一覧Managerの合成試験専用障害";
        internal bool Armed { get; set; }
    }

    private sealed class ListingUserManager(IUserStore<AuthUser> store, IOptions<IdentityOptions> options,
        IPasswordHasher<AuthUser> hasher, IEnumerable<IUserValidator<AuthUser>> userValidators,
        IEnumerable<IPasswordValidator<AuthUser>> passwordValidators, ILookupNormalizer normalizer,
        IdentityErrorDescriber errors, IServiceProvider services, ILogger<UserManager<AuthUser>> logger, ListingManagerFault fault)
        : UserManager<AuthUser>(store, options, hasher, userValidators, passwordValidators, normalizer, errors, services, logger)
    {
        public override Task<IList<UserPasskeyInfo>> GetPasskeysAsync(AuthUser user) => fault.Armed
            ? throw new ArgumentOutOfRangeException(nameof(user), ListingManagerFault.Diagnostic)
            : base.GetPasskeysAsync(user);
    }

    [Theory]
    [InlineData("healthy", HttpStatusCode.NoContent)]
    [InlineData("wrong-challenge", HttpStatusCode.BadRequest)]
    [InlineData("opaque-key", HttpStatusCode.BadRequest)]
    [InlineData("empty-key", HttpStatusCode.InternalServerError)]
    [InlineData("empty-key-wrong-challenge", HttpStatusCode.InternalServerError)]
    [InlineData("malformed-storage", HttpStatusCode.InternalServerError)]
    public async Task KestrelKeepsIdentityRejectionsSeparateFromKnownStoredKeyFailures(string scenario, HttpStatusCode expected)
    {
        await using var app = await LoginTestApp.CreateAsync();
        await using var hosting = app.NewFactory().WithWebHostBuilder(builder =>
            builder.UseSetting("Passkeys:TrustedProxies:0", "127.0.0.1"));
        using var client = CreateForwardedKestrelClient(hosting);
        var csrfCookie = await FetchKestrelCsrfCookieAsync(client);
        client.DefaultRequestHeaders.Add("Cookie", csrfCookie);
        using var begin = await client.PostAsJsonAsync("/auth/login/options", new { });
        Assert.Equal(HttpStatusCode.OK, begin.StatusCode);
        var options = await begin.Content.ReadFromJsonAsync<JsonElement>();
        var challengeCookie = Assert.Single(begin.Headers.GetValues("Set-Cookie")).Split(';')[0];
        client.DefaultRequestHeaders.Remove("Cookie");
        client.DefaultRequestHeaders.Add("Cookie", csrfCookie + "; " + challengeCookie);

        var target = Convert.ToHexString(app.CredentialId);
        if (scenario is "empty-key" or "empty-key-wrong-challenge" or "opaque-key")
        {
            await using var scope = app.Factory.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<ApiDbContext>();
            var stored = await db.UserPasskeys.SingleAsync(key => key.UserId == app.UserId);
            stored.Data.PublicKey = scenario == "opaque-key" ? [1] : [];
            await db.SaveChangesAsync();
        }
        if (scenario == "malformed-storage")
            app.Database.Execute($"UPDATE AspNetUserPasskeys SET Data=json_set(Data,'$.PublicKey',json('{{}}')) WHERE hex(CredentialId)='{target}'");

        // JSON形式は正しいが元のオプションとは異なるチャレンジで、Identityの不一致を検証する。
        var assertionOptions = options;
        if (scenario is "wrong-challenge" or "empty-key-wrong-challenge")
        {
            var different = WebEncoders.Base64UrlDecode(options.GetProperty("challenge").GetString()!);
            different[0] ^= 1;
            assertionOptions = JsonSerializer.SerializeToElement(new { challenge = WebEncoders.Base64UrlEncode(different) });
        }
        var credential = app.Assertion(assertionOptions);
        var before = app.Database.Snapshot();
        using var response = await client.PostAsJsonAsync("/auth/login/verify", new { credential });
        Assert.Equal(expected, response.StatusCode);
        if (expected == HttpStatusCode.NoContent)
        {
            Assert.Equal(1L, app.Database.Scalar("SELECT COUNT(*) FROM auth_sessions"));
            return;
        }

        var problem = await AssertProblemAsync(response, expected);
        Assert.DoesNotContain("PublicKey", problem.GetRawText());
        Assert.DoesNotContain("AspNetUserPasskeys", problem.GetRawText());
        Assert.DoesNotContain(target, problem.GetRawText(), StringComparison.OrdinalIgnoreCase);
        Assert.Equal(before, app.Database.Snapshot());
        using var replay = await client.PostAsJsonAsync("/auth/login/verify", new { credential });
        await AssertProblemAsync(replay, HttpStatusCode.BadRequest);
        Assert.Equal(before, app.Database.Snapshot());
    }

    private static HttpClient CreateForwardedKestrelClient(WebApplicationFactory<Program> hosting)
    {
        hosting.UseKestrel(options => options.Listen(IPAddress.Loopback, 0));
        var address = hosting.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();
        var client = new HttpClient(new HttpClientHandler { UseCookies = false }) { BaseAddress = new Uri(address) };
        client.DefaultRequestHeaders.Add("X-Forwarded-Host", "monetail.example.test");
        client.DefaultRequestHeaders.Add("X-Forwarded-Proto", "https");
        client.DefaultRequestHeaders.Add("Origin", LoginTestApp.Origin);
        return client;
    }

    private static async Task<string> FetchKestrelCsrfCookieAsync(HttpClient client)
    {
        using var response = await client.GetAsync("/auth/csrf");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var token = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("token").GetString();
        client.DefaultRequestHeaders.Add("X-CSRF-TOKEN", token);
        return Assert.Single(response.Headers.GetValues("Set-Cookie")).Split(';')[0];
    }

    [Fact]
    public async Task PatchAdvertisesSupportedMediaTypeAndNormalizesSavedName()
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var client = app.Client();
        await app.LoginWithCsrfAsync(client);
        var keys = await client.GetFromJsonAsync<JsonElement>("/auth/passkeys");
        var path = "/auth/passkeys/" + keys[0].GetProperty("id").GetString();
        using var unsupported = await client.PatchAsync(path, new StringContent("{}"));
        Assert.Equal(HttpStatusCode.UnsupportedMediaType, unsupported.StatusCode);
        Assert.Equal("application/json", unsupported.Headers.GetValues("Accept-Patch").Single());
        Assert.False(unsupported.Headers.Contains("Accept-Encoding"));
        using var success = await client.PatchAsJsonAsync(path, new { name = "  Ａ\r\n\v\f\u0085\u2028\u2029  B  " });
        Assert.Equal(HttpStatusCode.NoContent, success.StatusCode);
        keys = await client.GetFromJsonAsync<JsonElement>("/auth/passkeys");
        Assert.Equal("Ａ  B", keys[0].GetProperty("name").GetString());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task LiveSessionRejectsAnonymousOperationsWithoutReplacingSessionOrChallenge(bool publicRegistration)
    {
        await using var app = await LoginTestApp.CreateAsync(publicRegistration);
        using var client = app.Client();
        var pending = await app.BeginAsync(client);
        var challenge = app.ChallengeCookie;
        using var other = app.Client();
        await app.LoginWithCsrfAsync(other);
        other.DefaultRequestHeaders.Add("Cookie", challenge);
        var before = app.Database.Snapshot();
        foreach (var purpose in new[] { "login", "enrollment", "self-registration" })
        {
            foreach (var action in new[] { "options", "verify" })
            {
                using var rejected = await other.PostAsJsonAsync($"/auth/{purpose}/{action}", new { });
                if (!publicRegistration && purpose == "self-registration")
                    Assert.Equal(HttpStatusCode.Forbidden, rejected.StatusCode);
                else
                    await AssertProblemAsync(rejected, HttpStatusCode.Conflict);
                Assert.False(rejected.Headers.Contains("Set-Cookie"));
            }
        }
        Assert.Equal(before, app.Database.Snapshot());
        using var completed = await app.VerifyAsync(client, app.Assertion(pending));
        Assert.Equal(HttpStatusCode.NoContent, completed.StatusCode);
    }

    [Fact]
    public async Task EachPurposeHasItsOwnCapacityAndExpiry()
    {
        await using var app = await LoginTestApp.CreateAsync();
        var services = app.Factory.Services;
        var login = services.GetRequiredService<PasskeyChallenges<LoginChallenge>>();
        var reauthentication = services.GetRequiredService<PasskeyChallenges<ReauthenticationChallenge>>();
        var addition = services.GetRequiredService<PasskeyChallenges<PasskeyAdditionChallenge>>();
        var enrollment = services.GetRequiredService<PasskeyChallenges<EnrollmentChallenge>>();
        var self = services.GetRequiredService<PasskeyChallenges<SelfRegistrationChallenge>>();
        var loginState = new LoginChallenge("assertion", TimeZoneInfo.Utc);
        var selfState = new SelfRegistrationChallenge("candidate", "name", "attestation");

        var firstLogin = Fill(login, loginState);
        var firstReauthentication = Fill(reauthentication, new ReauthenticationChallenge("assertion", "account", []));
        Fill(addition, new PasskeyAdditionChallenge("account", [], "attestation"));
        Fill(enrollment, new EnrollmentChallenge("account", "name", [], "attestation"));
        Fill(self, selfState);
        Assert.Null(login.Take(firstReauthentication));
        Assert.NotNull(reauthentication.Take(firstReauthentication));
        Assert.NotNull(login.Add(loginState, firstLogin, out _));
        Assert.Null(login.Take(firstLogin));
        Assert.Null(self.Add(selfState, null, out _));

        app.Time.Advance(TimeSpan.FromMinutes(5));
        Assert.NotNull(self.Add(selfState, null, out _));

        static string Fill<T>(PasskeyChallenges<T> store, T state)
        {
            var first = Assert.IsType<string>(store.Add(state, null, out _));
            for (var index = 1; index < 1024; index++) Assert.NotNull(store.Add(state, null, out _));
            Assert.Null(store.Add(state, null, out _));
            return first;
        }
    }

    private static async Task<JsonElement> AssertProblemAsync(HttpResponseMessage response, HttpStatusCode status)
    {
        Assert.Equal(status, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("about:blank", problem.GetProperty("type").GetString());
        Assert.Equal((int)status, problem.GetProperty("status").GetInt32());
        Assert.False(string.IsNullOrWhiteSpace(problem.GetProperty("title").GetString()));
        Assert.False(string.IsNullOrWhiteSpace(problem.GetProperty("detail").GetString()));
        return problem;
    }
}
