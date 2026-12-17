using System.Net;
using System.Net.Http.Json;
using Monetail.Windows.Authentication;
using Monetail.Windows.Client.Transport;
using Xunit;

namespace Monetail.Windows.Client.Tests;

public sealed class AuthenticationConnectionTests : IDisposable
{
    private static readonly ApiEndpoint Endpoint = ApiEndpoint.Parse("https://connection.example.test/");
    private static readonly AuthenticationApplication Application = new("test-desktop", "test-api", "検証", "test");
    private readonly string directory = Path.Combine(Path.GetTempPath(), "auth-connection-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public void StorageAndContextImplementationAreNotPublic()
    {
        Type[] storageTypes = [typeof(ClientSettingsStore), typeof(FileTokenStore), typeof(DpapiDataProtector),
            typeof(IDataProtector), typeof(ITokenStore), typeof(TokenSet)];
        var exported = typeof(AuthenticationConnection).Assembly.GetExportedTypes();
        Assert.All(storageTypes, type => Assert.DoesNotContain(type, exported));

        var constructor = Assert.Single(typeof(AuthenticationConnection).GetConstructors());
        Assert.Equal(new[] { typeof(AuthenticationApplication), typeof(string), typeof(HttpClient) },
            constructor.GetParameters().Select(parameter => parameter.ParameterType));
        Assert.Null(typeof(ClientSession).GetMethod("EnsureCurrentContext"));
        Assert.Null(typeof(BrowserOAuthLogin).GetProperty("RedirectUri"));
    }

    [Fact]
    public async Task EndpointReplacementDetectedInsideCallbackInvalidatesOnce()
    {
        var settings = new ClientSettingsStore(directory);
        settings.Save(Endpoint);
        var store = new PeopleClientTests.Store { Current = new("saved", "refresh", DateTimeOffset.UtcNow.AddMinutes(5)) };
        var saved = store.Current;
        using var http = new HttpClient();
        using var connection = new AuthenticationConnection(Application, settings, store, http);
        Assert.True(connection.LoadSettings());
        var session = Assert.IsType<ClientSession>(connection.Session);
        var invalidations = 0;
        session.AuthenticationInvalidated += () => invalidations++;
        var replacement = ApiEndpoint.Parse("https://other.example.test/");

        await Assert.ThrowsAsync<AuthenticationContextChangedException>(() => session.ExecuteAuthenticatedAsync((_, _) =>
        {
            settings.Save(replacement);
            return Task.FromResult(session.HasSavedAuthentication());
        }));

        Assert.Equal(1, invalidations);
        Assert.Equal(replacement, settings.Load());
        Assert.Same(saved, store.Current);
    }

    [Theory]
    [InlineData("success")]
    [InlineData("rejected")]
    [InlineData("conflict")]
    [InlineData("context-changed")]
    [InlineData("uncertain")]
    public async Task ReplacingTheSessionAtTheSameEndpointRejectsLateDefiniteResults(string response)
    {
        var settings = new ClientSettingsStore(directory);
        settings.Save(Endpoint);
        var store = new PeopleClientTests.Store
        {
            Current = new("saved", "refresh", DateTimeOffset.UtcNow.AddMinutes(5))
        };
        var waiting = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var reply = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var token = TestContext.Current.CancellationToken;
        using var http = new HttpClient();
        using var connection = new AuthenticationConnection(Application, settings, store, http);
        Assert.True(connection.LoadSettings());
        var previous = connection.Session!;
        var invalidations = 0;
        void Invalidate() => invalidations++;
        previous.AuthenticationInvalidated += Invalidate;
        var pending = previous.ExecuteAuthenticatedAsync(async (_, cancellation) =>
        {
            waiting.SetResult();
            var result = await reply.Task.WaitAsync(cancellation);
            return result switch
            {
                "rejected" => throw new AuthenticationRejectedException(),
                "conflict" => throw new LedgerRequestException(HttpStatusCode.Conflict),
                "context-changed" => throw new AuthenticationContextChangedException(),
                "uncertain" => throw new ReceiptWriteUncertainException(ReceiptWriteFailureKind.Connection),
                _ => result
            };
        }, token);
        await waiting.Task.WaitAsync(token);

        Assert.True(connection.LoadSettings());
        Assert.NotSame(previous, connection.Session);
        Assert.Equal(1, invalidations);
        reply.SetResult(response);

        if (response == "uncertain")
            await Assert.ThrowsAsync<ReceiptWriteUncertainException>(() => pending);
        else
            await Assert.ThrowsAsync<AuthenticationContextChangedException>(() => pending);

        Assert.Equal(1, invalidations);
        previous.AuthenticationInvalidated -= Invalidate;
        Assert.Equal("saved", await connection.Session!.ExecuteAuthenticatedAsync(
            (access, _) => Task.FromResult(access), token));
    }

    [Fact]
    public async Task DisposingTheConnectionDuringRefreshDoesNotCommitTheOldResponse()
    {
        var settings = new ClientSettingsStore(directory);
        settings.Save(Endpoint);
        var store = new PeopleClientTests.Store
        {
            Current = new("saved", "refresh", DateTimeOffset.UtcNow.AddMinutes(-1))
        };
        using var handler = new DelayedRefresh();
        using var http = new HttpClient(handler);
        using var connection = new AuthenticationConnection(Application, settings, store, http);
        Assert.True(connection.LoadSettings());
        var previous = connection.Session!;
        var token = TestContext.Current.CancellationToken;
        var restore = previous.RestoreAsync(token);
        await handler.Waiting.Task.WaitAsync(token);

        connection.Dispose();
        Assert.Null(connection.Session);
        handler.Reply.SetResult();
        await Assert.ThrowsAsync<AuthenticationContextChangedException>(() => restore);

        Assert.Equal("refresh", store.Current!.RefreshToken);
        Assert.Equal(1, handler.Requests);
    }

    public void Dispose()
    {
        if (Directory.Exists(directory))
            Directory.Delete(directory, recursive: true);
    }

    private sealed class DelayedRefresh : HttpMessageHandler
    {
        public TaskCompletionSource Waiting { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Reply { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int Requests { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Requests++;
            Assert.Equal("/connect/token", request.RequestUri!.AbsolutePath);
            Waiting.SetResult();
            await Reply.Task.WaitAsync(token);
            return new(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(new
                {
                    access_token = "new",
                    refresh_token = "rotated",
                    token_type = "Bearer",
                    expires_in = 600
                })
            };
        }
    }
}
