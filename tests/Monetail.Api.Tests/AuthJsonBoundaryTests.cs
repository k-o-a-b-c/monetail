using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using Monetail.Authentication;
using Xunit;

namespace Monetail.Api.Tests;

public sealed class AuthJsonBoundaryTests
{
    [Theory]
    [InlineData("login", "syntax")]
    [InlineData("reauthentication", "utf16")]
    [InlineData("passkeys", "bom")]
    [InlineData("enrollment", "utf8")]
    [InlineData("self-registration", "surrogate")]
    public async Task VerifyRejectsMediaTypeBeforeConsumptionAndMalformedJsonAfterConsumption(string purpose, string corruption)
    {
        await using var app = await LoginTestApp.CreateAsync(publicRegistration: purpose == "self-registration");
        using var client = app.Client();
        if (purpose is "reauthentication" or "passkeys") await app.LoginAsync(client);
        await LoginTestApp.CsrfAsync(client);
        object? input = purpose switch
        {
            "enrollment" => new { token = (await AccountIdentityTests.PendingAccountAsync(app)).Token(), displayName = "登\u2028録" },
            "self-registration" => new { displayName = "登\u2029録" },
            "login" => new { },
            _ => null
        };
        var path = $"/auth/{purpose}";

        async Task<(object Credential, string Cookie)> StartAsync()
        {
            using var response = await client.PostAsync(path + "/options", input is null ? null : JsonContent.Create(input));
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var options = await response.Content.ReadFromJsonAsync<JsonElement>();
            var credential = purpose is "login" or "reauthentication"
                ? app.Assertion(options)
                : app.Attestation(options, RandomNumberGenerator.GetBytes(32));
            return (credential, response.Headers.GetValues("Set-Cookie").Single().Split(';')[0]);
        }

        var candidate = await StartAsync();
        var before = app.Database.Snapshot(app.Database.Tables());
        using var badBody = corruption switch
        {
            "utf16" => new StringContent("{}", Encoding.Unicode, "application/json"),
            "bom" => new StringContent("\uFEFF{}", Encoding.UTF8, "application/json"),
            "utf8" => new ByteArrayContent([.. """{"credential":{"x":"""u8, 0x22, 0xFF, 0x22, 0x7D, 0x7D]),
            "surrogate" => new StringContent("""{"credential":{"x":"\ud800"}}""", Encoding.UTF8, "application/json"),
            _ => new StringContent("{", Encoding.UTF8, "application/json")
        };
        if (corruption == "utf8") badBody.Headers.ContentType = new("application/json");
        using var malformed = await client.PostAsync(path + "/verify", badBody);
        await AssertProblemAsync(malformed, HttpStatusCode.BadRequest);
        Assert.Contains(malformed.Headers.GetValues("Set-Cookie"), cookie => cookie.Contains("expires=", StringComparison.OrdinalIgnoreCase));
        using var replayRequest = new HttpRequestMessage(HttpMethod.Post, path + "/verify")
        {
            Content = JsonContent.Create(new { credential = candidate.Credential })
        };
        replayRequest.Headers.Add("Cookie", candidate.Cookie);
        using var replay = await client.SendAsync(replayRequest);
        await AssertProblemAsync(replay, HttpStatusCode.BadRequest);
        Assert.Equal(before, app.Database.Snapshot(app.Database.Tables()));

        candidate = await StartAsync();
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
        Assert.Equal(before, app.Database.Snapshot(app.Database.Tables()));

        var credentialWithExtension = JsonSerializer.Serialize(candidate.Credential)[..^1] + ",\"vendorExtension\":true}";
        using var completed = await client.PostAsync(path + "/verify",
            new StringContent("{\"credential\":" + credentialWithExtension + "}", Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.NoContent, completed.StatusCode);
        Assert.Empty(await completed.Content.ReadAsByteArrayAsync());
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
        var before = app.Database.Snapshot(app.Database.Tables());
        using var rejected = await client.PostAsync("/auth/login/options", new StringContent(json, Encoding.UTF8, "application/json"));
        await AssertProblemAsync(rejected, HttpStatusCode.BadRequest);
        Assert.False(rejected.Headers.Contains("Set-Cookie"));
        Assert.Equal(before, app.Database.Snapshot(app.Database.Tables()));
    }

    [Fact]
    public async Task FormTokenDoesNotReplaceHeaderAndBoundedNonJsonLogoutBodyIsIgnored()
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var client = app.Client();
        await app.LoginAsync(client);
        await LoginTestApp.CsrfAsync(client);
        var token = client.DefaultRequestHeaders.GetValues("X-CSRF-TOKEN").Single();
        var before = app.Database.Snapshot(app.Database.Tables());
        client.DefaultRequestHeaders.Remove("X-CSRF-TOKEN");
        using var form = new FormUrlEncodedContent([new("__RequestVerificationToken", token)]);
        using var denied = await client.PostAsync("/auth/logout", form);
        await AssertProblemAsync(denied, HttpStatusCode.BadRequest);
        client.DefaultRequestHeaders.Add("X-CSRF-TOKEN", token);
        using var oversized = await client.PostAsync("/auth/logout", new StringContent(new string('x', 65_537)));
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, oversized.StatusCode);
        Assert.Equal(before, app.Database.Snapshot(app.Database.Tables()));
        using var logout = await client.PostAsync("/auth/logout", new StringContent("任意の未読本文"));
        Assert.Equal(HttpStatusCode.NoContent, logout.StatusCode);
    }

    [Fact]
    public async Task KestrelAcceptsBodyFreeLogoutWithoutReadingAnUnknownLengthBody()
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var browser = app.Client();
        await app.LoginAsync(browser);
        await using var hosting = app.NewFactory().WithWebHostBuilder(builder =>
            builder.UseSetting("Passkeys:TrustedProxies:0", "127.0.0.1"));
        hosting.UseKestrel(options => options.Listen(IPAddress.Loopback, 0));
        var address = hosting.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();
        using var client = new HttpClient { BaseAddress = new Uri(address) };
        client.DefaultRequestHeaders.Add("X-Forwarded-Host", "monetail.example.test");
        client.DefaultRequestHeaders.Add("X-Forwarded-Proto", "https");
        client.DefaultRequestHeaders.Add("Origin", LoginTestApp.Origin);
        var session = app.SessionCookie.Split(';')[0];
        client.DefaultRequestHeaders.Add("Cookie", session);
        using var csrf = await client.GetAsync("/auth/csrf");
        csrf.EnsureSuccessStatusCode();
        var csrfCookie = csrf.Headers.GetValues("Set-Cookie").Single().Split(';')[0];
        var token = (await csrf.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("token").GetString();

        // 認証済みセッションに対応するトークンを取得してから、長さ不明の本文を送る。
        client.DefaultRequestHeaders.Remove("Cookie");
        client.DefaultRequestHeaders.Add("Cookie", session + "; " + csrfCookie);
        client.DefaultRequestHeaders.Add("X-CSRF-TOKEN", token);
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

    [Fact]
    public async Task PatchAdvertisesSupportedMediaTypeAndNormalizesSavedName()
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var client = app.Client();
        await app.LoginAsync(client);
        await LoginTestApp.CsrfAsync(client);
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

    [Fact]
    public async Task LiveSessionRejectsAnonymousOperationsWithoutReplacingSessionOrChallenge()
    {
        await using var app = await LoginTestApp.CreateAsync(publicRegistration: true);
        using var client = app.Client();
        var pending = await app.BeginAsync(client);
        var challenge = app.ChallengeCookie;
        using var other = app.Client();
        await app.LoginAsync(other);
        await LoginTestApp.CsrfAsync(other);
        other.DefaultRequestHeaders.Add("Cookie", challenge);
        var before = app.Database.Snapshot(app.Database.Tables());
        foreach (var purpose in new[] { "login", "enrollment", "self-registration" })
        {
            foreach (var action in new[] { "options", "verify" })
            {
                using var rejected = await other.PostAsJsonAsync($"/auth/{purpose}/{action}", new { });
                await AssertProblemAsync(rejected, HttpStatusCode.Conflict);
                Assert.False(rejected.Headers.Contains("Set-Cookie"));
            }
        }
        Assert.Equal(before, app.Database.Snapshot(app.Database.Tables()));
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

    private static async Task AssertProblemAsync(HttpResponseMessage response, HttpStatusCode status)
    {
        Assert.Equal(status, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("about:blank", problem.GetProperty("type").GetString());
        Assert.Equal((int)status, problem.GetProperty("status").GetInt32());
        Assert.False(string.IsNullOrWhiteSpace(problem.GetProperty("title").GetString()));
        Assert.False(string.IsNullOrWhiteSpace(problem.GetProperty("detail").GetString()));
    }
}
