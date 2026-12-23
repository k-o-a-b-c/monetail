using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Monetail.Api.Persistence;
using Xunit;

namespace Monetail.Api.Tests;

public partial class DesktopOAuthTests
{
    [Theory]
    [InlineData(10, HttpStatusCode.InternalServerError)] // SQLITE_IOERR
    [InlineData(5, HttpStatusCode.ServiceUnavailable)] // SQLITE_BUSY
    public async Task SessionReadFailureDuringRefreshDoesNotIssueTokens(int errorCode, HttpStatusCode status)
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var browser = app.Client();
        await app.LoginAsync(browser);
        using var native = Native(app);
        var issued = await IssueAsync(app, browser, native);
        var before = TokenCounts(app);
        var queries = new SessionQueryCounter { FailureCode = errorCode };
        await using var factory = app.NewFactory().WithWebHostBuilder(builder => builder.ConfigureServices(services =>
            services.ConfigureDbContext<ApiDbContext>(options => options.AddInterceptors(queries))));
        using var faulted = Native(app, factory);

        using var rejected = await RefreshAsync(faulted, issued.GetProperty("refresh_token").GetString()!);
        Assert.Equal(status, rejected.StatusCode);
        Assert.True(queries.Count > 0);
        Assert.Empty(await rejected.Content.ReadAsStringAsync());
        Assert.Empty(rejected.Headers.WwwAuthenticate);
        Assert.Equal(before, TokenCounts(app));

        queries.FailureCode = null;
        using var recovered = await RefreshAsync(faulted, issued.GetProperty("refresh_token").GetString()!);
        Assert.Equal(HttpStatusCode.OK, recovered.StatusCode);
        using var browserAccess = await browser.GetAsync("/auth/me");
        Assert.Equal(HttpStatusCode.OK, browserAccess.StatusCode);
    }

    [Fact]
    public async Task ConcurrentSessionRefreshesDuringSqliteWriterLockAllowRecoveryOnNewHost()
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var browser = app.Client();
        await app.LoginAsync(browser);
        using var first = Native(app);
        var firstTokens = await IssueAsync(app, browser, first);
        using var second = Native(app);
        var secondTokens = await IssueAsync(app, browser, second);
        using var independent = Native(app);
        await IssueAsync(app, browser, independent);
        var before = TokenCounts(app);

        var connection = new SqliteConnectionStringBuilder(app.Database.ConnectionString) { DefaultTimeout = 1 };
        await using (var factory = app.NewFactory().WithWebHostBuilder(builder =>
            builder.UseSetting("ConnectionStrings:Monetail", connection.ToString())))
        {
            using var faulted = Native(app, factory);
            using var writer = app.Database.OpenForeignKeyConnection();
            using var transaction = writer.BeginTransaction();
            // 一つの書込ロックを保ったまま、別々の有効なセッションの通常更新を並行して送る。
            await Task.WhenAll(CheckRejectedAsync(firstTokens), CheckRejectedAsync(secondTokens));

            async Task CheckRejectedAsync(JsonElement tokens)
            {
                using var rejected = await RefreshAsync(faulted, tokens.GetProperty("refresh_token").GetString()!);
                Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);
                var error = await rejected.Content.ReadFromJsonAsync<JsonElement>();
                Assert.Equal("invalid_grant", error.GetProperty("error").GetString());
                Assert.False(error.TryGetProperty("access_token", out _));
                Assert.False(error.TryGetProperty("refresh_token", out _));
            }
        }

        Assert.Equal(before, TokenCounts(app));
        // 同じDBと鍵の新しいホストで、既存Cookieによる認可からトークン交換までを確認する。
        await using var restarted = app.NewFactory();
        using var resumedBrowser = app.Client(restarted);
        resumedBrowser.DefaultRequestHeaders.Add("Cookie", app.SessionCookie.Split(';')[0]);
        using var next = Native(app, restarted);
        await IssueAsync(app, resumedBrowser, next);
        using var recovered = await next.GetAsync("/auth/me");
        Assert.Equal(HttpStatusCode.OK, recovered.StatusCode);
        next.DefaultRequestHeaders.Authorization = independent.DefaultRequestHeaders.Authorization;
        using var unaffected = await next.GetAsync("/auth/me");
        Assert.Equal(HttpStatusCode.OK, unaffected.StatusCode);
        using var browserAccess = await resumedBrowser.GetAsync("/auth/me");
        Assert.Equal(HttpStatusCode.OK, browserAccess.StatusCode);
    }

    [Fact]
    public async Task RefreshResponseDisconnectedOverHttpsAllowsNewAuthorization()
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var browser = app.Client();
        await app.LoginAsync(browser);
        using var native = Native(app);
        var issued = await IssueAsync(app, browser, native);
        using var independent = Native(app);
        await IssueAsync(app, browser, independent);
        var originalRefresh = issued.GetProperty("refresh_token").GetString()!;
        var before = TokenCounts(app);
        using var rsa = RSA.Create(2048);
        using var certificate = new CertificateRequest("CN=monetail.example.test", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1)
            .CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
        var disconnect = new DisconnectTokenResponse();
        await using (var hosting = app.NewFactory().WithWebHostBuilder(builder =>
            builder.ConfigureServices(services => services.AddSingleton<IStartupFilter>(disconnect))))
        {
            hosting.UseKestrel(options => options.Listen(IPAddress.Loopback, 0, endpoint => endpoint.UseHttps(certificate)));
            var addresses = hosting.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses;
            using var direct = new HttpClient(new HttpClientHandler
            {
                AllowAutoRedirect = false,
                UseCookies = false,
                ServerCertificateCustomValidationCallback = (_, actual, _, _) => actual?.Thumbprint == certificate.Thumbprint
            }) { BaseAddress = new Uri(Assert.Single(addresses)), Timeout = TimeSpan.FromSeconds(15) };
            direct.DefaultRequestHeaders.Host = "monetail.example.test";

            await Assert.ThrowsAnyAsync<HttpRequestException>(async () =>
            {
                using var _ = await RefreshAsync(direct, originalRefresh);
            });
            Assert.Equal(StatusCodes.Status200OK, await disconnect.Status.Task.WaitAsync(TimeSpan.FromSeconds(5)));
            Assert.Equal(1, disconnect.Requests);
            var after = TokenCounts(app);
            Assert.Equal(before.Redeemed + 1, after.Redeemed);
            Assert.True(after.Total > before.Total);
        }

        await using var restarted = app.NewFactory();
        using var next = Native(app, restarted);
        // 利用者が明示的にやり直した旧更新は拒否され、新たに認可する。
        using var rejected = await RefreshAsync(next, originalRefresh);
        Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);
        Assert.Equal("invalid_grant", (await rejected.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error").GetString());
        next.DefaultRequestHeaders.Authorization = native.DefaultRequestHeaders.Authorization;
        using var oldAccess = await next.GetAsync("/auth/me");
        Assert.Equal(HttpStatusCode.Unauthorized, oldAccess.StatusCode);
        next.DefaultRequestHeaders.Authorization = independent.DefaultRequestHeaders.Authorization;
        using var unaffected = await next.GetAsync("/auth/me");
        Assert.Equal(HttpStatusCode.OK, unaffected.StatusCode);
        using var browserAccess = await browser.GetAsync("/auth/me");
        Assert.Equal(HttpStatusCode.OK, browserAccess.StatusCode);

        await IssueAsync(app, browser, next);
        using var recovered = await next.GetAsync("/auth/me");
        Assert.Equal(HttpStatusCode.OK, recovered.StatusCode);
    }

    private static (long Total, long Redeemed) TokenCounts(LoginTestApp app) =>
        ((long)app.Database.Scalar("SELECT COUNT(*) FROM OpenIddictTokens")!,
         (long)app.Database.Scalar("SELECT COUNT(*) FROM OpenIddictTokens WHERE Status='redeemed'")!);

    // 成功応答を送信する直前に、テスト用Kestrelの実通信だけを切断する。
    private sealed class DisconnectTokenResponse : IStartupFilter
    {
        public TaskCompletionSource<int> Status { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int Requests => Volatile.Read(ref requests);
        private int requests;

        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => application =>
        {
            application.Use(pipeline => async http =>
            {
                if (http.Request.Path == "/connect/token" && HttpMethods.IsPost(http.Request.Method))
                {
                    Interlocked.Increment(ref requests);
                    http.Response.OnStarting(() =>
                    {
                        Status.TrySetResult(http.Response.StatusCode);
                        http.Abort();
                        return Task.CompletedTask;
                    });
                }
                await pipeline(http);
            });
            next(application);
        };
    }
}
