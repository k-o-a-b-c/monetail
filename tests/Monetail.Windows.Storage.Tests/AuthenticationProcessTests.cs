using Monetail.Windows.Authentication;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Xunit;

namespace Monetail.Windows.Storage.Tests;

public sealed class AuthenticationProcessTests : IDisposable
{
    private static readonly ApiEndpoint Endpoint = ApiEndpoint.Parse("https://authentication.example.test/");
    private readonly string directory = Path.Combine(Path.GetTempPath(), "monetail-auth-process-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public async Task IndependentWindowsAppsUseOnlyTheAuthenticationLibraryAndSeparateStorage()
    {
        await using var process = new Worker(directory);
        await process.ExpectAsync("independent-authentication-complete");
    }

    [Fact]
    public async Task ExistingVersionOneDpapiPayloadCanBeRestoredAndLoggedOut()
    {
        Directory.CreateDirectory(directory);
        var settingsPath = Path.Combine(directory, "settings.json");
        var authenticationPath = Path.Combine(directory, "authentication.dat");
        var settings = JsonSerializer.SerializeToUtf8Bytes(new { version = 1, apiUrl = Endpoint.Value });
        File.WriteAllBytes(settingsPath, settings);

        // 分離前の保存形式とエントロピーで作り、現在のストアで書き直してから検証しない。
        var plaintext = JsonSerializer.SerializeToUtf8Bytes(new
        {
            Version = 1,
            ApiUrl = Endpoint.Value,
            AccessToken = "old-access",
            RefreshToken = "old-refresh",
            AccessTokenExpiresAtUtc = DateTimeOffset.UtcNow.AddMinutes(-1)
        });
        File.WriteAllBytes(authenticationPath, ProtectedData.Protect(plaintext,
            Encoding.UTF8.GetBytes("Monetail.Windows.Authentication.v1"), DataProtectionScope.CurrentUser));

        await using (var restoring = new Worker(directory, "refresh"))
        {
            await restoring.ExpectAsync("refresh");
            await restoring.ContinueAsync();
            await restoring.ExpectAsync("restored");
            await restoring.ExpectAsync("done");
        }
        Assert.Equal("rotated-refresh", Store().Load(Endpoint)?.RefreshToken);

        await using var logout = new Worker(directory, "logout");
        await logout.ExpectAsync("logged-out");
        await logout.ExpectAsync("done");
        Assert.False(File.Exists(authenticationPath));
        Assert.Equal(settings, File.ReadAllBytes(settingsPath));
    }

    [Fact]
    public async Task ConcurrentRefreshAndLogoutCannotReuseOrClearTokensRotatedByAnotherProcess()
    {
        var settings = Settings();
        var store = Store();
        var expires = DateTimeOffset.UtcNow.AddMinutes(-1);
        store.Save(Endpoint, new TokenSet("old-access", "old-refresh", expires));
        using var http = new HttpClient(new Server());
        var logout = new ClientSession(new AuthenticationApiClient(Endpoint, http, "monetail-windows"), Endpoint, Store(),
            new FixedTime(expires.AddMinutes(-10)), settings);
        Assert.NotNull(await logout.RestoreAsync(TestContext.Current.CancellationToken));
        var contender = new ClientSession(new AuthenticationApiClient(Endpoint, http, "monetail-windows"), Endpoint, Store(), settings: settings);
        var login = await contender.BeginLoginAsync(TestContext.Current.CancellationToken);
        await using var process = new Worker(directory, "refresh");
        await process.ExpectAsync("refresh");

        var refresh = contender.RestoreAsync(TestContext.Current.CancellationToken);
        var revoke = logout.LogoutAsync(TestContext.Current.CancellationToken);
        Assert.False(refresh.IsCompleted);
        Assert.False(revoke.IsCompleted);
        await process.ContinueAsync();
        await process.ExpectAsync("restored");
        await process.ExpectAsync("done");

        await Assert.ThrowsAsync<AuthenticationContextChangedException>(() => refresh);
        await Assert.ThrowsAsync<AuthenticationContextChangedException>(() => revoke);
        await Assert.ThrowsAsync<AuthenticationContextChangedException>(() =>
            contender.AcceptLoginAsync(login, new TokenSet("late-access", "late-refresh", expires.AddDays(1)),
                TestContext.Current.CancellationToken));
        Assert.Equal("rotated-refresh", store.Load(Endpoint)?.RefreshToken);
    }

    [Fact]
    public async Task ContentionDoesNotLookLikeMissingAuthenticationAndForcedExitReleasesTheLease()
    {
        var settings = Settings();
        using var http = new HttpClient(new Server());
        var session = new ClientSession(new AuthenticationApiClient(Endpoint, http, "monetail-windows"), Endpoint, Store(), settings: settings);
        await using var process = new Worker(directory, "hold");
        await process.ExpectAsync("locked");
        Assert.True(session.HasSavedAuthentication());

        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var restore = session.RestoreAsync(cancellation.Token);
        Assert.False(restore.IsCompleted);
        await cancellation.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => restore);
        Assert.True(session.HasSavedAuthentication());

        await process.StopAsync();
        // Windowsでハンドルの解放が見えるまでの競合は、実際の復元経路で待って確認する。
        using var recovery = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        recovery.CancelAfter(TimeSpan.FromSeconds(10));
        Assert.Null(await session.RestoreAsync(recovery.Token));
    }

    [Fact]
    public async Task ACorruptFileReadDuringContentionCannotDeleteTheReplacement()
    {
        var settings = Settings();
        File.WriteAllBytes(Path.Combine(directory, "authentication.dat"), [1, 2, 3]);
        using var http = new HttpClient(new Server());
        var session = new ClientSession(new AuthenticationApiClient(Endpoint, http, "monetail-windows"), Endpoint, Store(), settings: settings);
        await using var process = new Worker(directory, "replace");
        await process.ExpectAsync("locked");

        Assert.True(session.HasSavedAuthentication());
        Assert.Equal(new byte[] { 1, 2, 3 }, File.ReadAllBytes(Path.Combine(directory, "authentication.dat")));
        var restore = session.RestoreAsync(TestContext.Current.CancellationToken);
        Assert.False(restore.IsCompleted);
        await process.ContinueAsync();
        await process.ExpectAsync("done");

        Assert.NotNull(await restore);
        Assert.Equal("replacement-refresh", Store().Load(Endpoint)?.RefreshToken);
    }

    [Fact]
    public async Task LateIdentityResponseCannotRestoreAnAccountAfterAnotherProcessReplacesIt()
    {
        Settings();
        Store().Save(Endpoint, new TokenSet("original-access", "original-refresh", DateTimeOffset.UtcNow.AddMinutes(5)));
        await using var restore = new Worker(directory, "validate");
        await restore.ExpectAsync("validate");

        await using var replacement = new Worker(directory, "replace");
        await replacement.ExpectAsync("locked");
        await replacement.ContinueAsync();
        await replacement.ExpectAsync("done");

        await restore.ContinueAsync();
        await restore.ExpectAsync("context-changed");
        await restore.ExpectAsync("done");
        Assert.Equal("replacement-refresh", Store().Load(Endpoint)?.RefreshToken);
    }

    [Fact]
    public async Task AnotherProcessCanLogInWithoutReactivatingALoggedOutSession()
    {
        var settings = Settings();
        Store().Save(Endpoint, new TokenSet("original-access", "original-refresh", DateTimeOffset.UtcNow.AddMinutes(5)));
        using var http = new HttpClient(new Server());
        var session = new ClientSession(new AuthenticationApiClient(Endpoint, http, "monetail-windows"), Endpoint, Store(), settings: settings);
        var token = TestContext.Current.CancellationToken;
        await session.LogoutAsync(token);

        await using var replacement = new Worker(directory, "replace");
        await replacement.ExpectAsync("locked");
        await replacement.ContinueAsync();
        await replacement.ExpectAsync("done");

        Assert.Null(await session.RestoreAsync(token));
        await session.LogoutAsync(token);
        Assert.Equal("replacement-refresh", Store().Load(Endpoint)?.RefreshToken);
    }

    [Fact]
    public async Task ConnectionChangeCannotDiscardCredentialsSavedDuringDiscoveryByAnotherProcess()
    {
        var settings = Settings();
        Store().Save(Endpoint, new TokenSet("original-access", "original-refresh", DateTimeOffset.UtcNow.AddMinutes(5)));
        var candidate = ApiEndpoint.Parse("https://other.example.test/");
        using var discovery = new Discovery(candidate);
        using var http = new HttpClient(discovery);
        using var connection = new AuthenticationConnection(
            new("monetail-windows", "monetail-api", "Monetail", "Monetail.Windows.Authentication.v1"), directory, http);
        Assert.True(connection.LoadSettings());
        var changing = connection.ConnectAsync(candidate, TestContext.Current.CancellationToken);
        await discovery.Reached.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

        await using var replacement = new Worker(directory, "replace");
        await replacement.ExpectAsync("locked");
        await replacement.ContinueAsync();
        await replacement.ExpectAsync("done");

        discovery.Respond.TrySetResult();
        await Assert.ThrowsAsync<AuthenticationContextChangedException>(() => changing);
        Assert.Equal(Endpoint, settings.Load());
        Assert.Equal("replacement-refresh", Store().Load(Endpoint)?.RefreshToken);
    }

    private ClientSettingsStore Settings()
    {
        var settings = new ClientSettingsStore(directory);
        settings.Save(Endpoint);
        return settings;
    }

    private FileTokenStore Store() => new(directory, new DpapiDataProtector("Monetail.Windows.Authentication.v1"));

    public void Dispose()
    {
        if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
    }

    private sealed class FixedTime(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class Server : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            if (request.RequestUri!.AbsolutePath == "/auth/logout")
            {
                Assert.Equal("original-access", request.Headers.Authorization?.Parameter);
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NoContent));
            }
            Assert.Equal("/auth/me", request.RequestUri!.AbsolutePath);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(new
                {
                    authUserId = Guid.Parse("a2c0bd76-85c0-4906-93e2-b4e42c990412"),
                    displayName = "検証用", expiresAtUtc = DateTimeOffset.UtcNow.AddDays(1),
                    verifiedAtUtc = DateTimeOffset.UtcNow
                })
            });
        }
    }

    private sealed class Discovery(ApiEndpoint candidate) : HttpMessageHandler
    {
        public TaskCompletionSource Reached { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Respond { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Assert.Equal(candidate.Resolve(".well-known/openid-configuration"), request.RequestUri);
            Assert.Null(request.Headers.Authorization);
            Reached.TrySetResult();
            await Respond.Task.WaitAsync(token);
            return new(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(new
                {
                    issuer = candidate.Value, authorization_endpoint = candidate.Resolve("connect/authorize"),
                    token_endpoint = candidate.Resolve("connect/token"), response_types_supported = new[] { "code" },
                    code_challenge_methods_supported = new[] { "S256" }
                })
            };
        }
    }

    private sealed class Worker : IAsyncDisposable
    {
        private readonly Process process;

        public Worker(string directory, string? mode = null)
        {
            var dotnet = Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet";
            var start = new ProcessStartInfo(dotnet)
            {
                RedirectStandardError = true, RedirectStandardInput = true, RedirectStandardOutput = true,
                UseShellExecute = false, CreateNoWindow = true
            };
            var executable = mode is null ? "Monetail.Windows.Authentication.IndependentApp.dll" : "Monetail.Windows.Storage.ProcessWorker.dll";
            start.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory, executable));
            start.ArgumentList.Add(directory);
            if (mode is not null)
                start.ArgumentList.Add(mode);
            process = Process.Start(start) ?? throw new InvalidOperationException("検証プロセスを起動できませんでした。");
        }

        public async Task ExpectAsync(string expected)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            var line = await process.StandardOutput.ReadLineAsync(timeout.Token);
            if (line is null) throw new InvalidOperationException(await process.StandardError.ReadToEndAsync(timeout.Token));
            Assert.Equal(expected, line);
        }

        public async Task ContinueAsync()
        {
            await process.StandardInput.WriteLineAsync("continue");
            await process.StandardInput.FlushAsync();
        }

        public async Task StopAsync()
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            await process.WaitForExitAsync(timeout.Token);
        }

        public async ValueTask DisposeAsync()
        {
            using (process) await StopAsync();
        }
    }
}
