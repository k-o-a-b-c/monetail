using System.Runtime.Versioning;

namespace Monetail.Windows.Authentication;

/// <summary>アプリ専用の保存先から、現在の接続・認証セッションを構成する。</summary>
public sealed class AuthenticationConnection : IDisposable
{
    public static readonly TimeSpan ConnectionTimeout = TimeSpan.FromSeconds(10);

    private readonly AuthenticationApplication application;
    private readonly ClientSettingsStore settings;
    private readonly ITokenStore tokens;
    private readonly HttpClient http;
    private readonly object gate = new();
    private ClientSession? session;
    private bool disposed;

    public ClientSession? Session => Volatile.Read(ref session);

    /// <param name="application">認証ホストに登録したアプリの情報。</param>
    /// <param name="directory">他アプリと共有しない、アプリ専用の絶対パス。</param>
    /// <param name="http">Cookieと自動リダイレクトを無効にした、呼び出し側が所有するClient。</param>
    [SupportedOSPlatform("windows")]
    public AuthenticationConnection(AuthenticationApplication application, string directory, HttpClient http)
        : this(application, new ClientSettingsStore(RequireAbsolutePath(directory)),
            new FileTokenStore(directory, new DpapiDataProtector(application.DataProtectionId)), http) { }

    internal AuthenticationConnection(AuthenticationApplication application, ClientSettingsStore settings, ITokenStore tokens, HttpClient http)
    {
        this.application = application;
        this.settings = settings;
        this.tokens = tokens;
        this.http = http;
    }

    public static HttpClient CreateHttpClient() => new(new HttpClientHandler
    {
        AllowAutoRedirect = false,
        UseCookies = false
    }) { Timeout = Timeout.InfiniteTimeSpan };

    public bool LoadSettings()
    {
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            var saved = settings.Load();
            ReplaceSession(saved);
            return saved is not null;
        }
    }

    public void ReloadEndpointForLogin()
    {
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            var saved = settings.Load();
            if (saved is not null && !Equals(session?.Endpoint, saved))
                ReplaceSession(saved);
        }
    }

    public async Task ConnectAsync(ApiEndpoint candidate, CancellationToken cancellationToken = default)
    {
        (ClientSession? Session, ApiEndpoint? Endpoint, object? Stamp) previous;
        using (await tokens.AcquireAsync(cancellationToken))
        {
            lock (gate)
            {
                ObjectDisposedException.ThrowIf(disposed, this);
                var endpoint = session?.Endpoint;
                EnsureSavedEndpoint(endpoint);
                previous = (session, endpoint, tokens.ReadStamp(endpoint ?? candidate));
            }
        }

        await CreateApi(candidate).CheckConnectionAsync(cancellationToken);

        using (await tokens.AcquireAsync(cancellationToken))
        {
            lock (gate)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (disposed || !ReferenceEquals(previous.Session, session))
                    throw new AuthenticationContextChangedException();
                EnsureSavedEndpoint(previous.Endpoint);
                if (!Equals(previous.Stamp, tokens.ReadStamp(previous.Endpoint ?? candidate)))
                    throw new AuthenticationContextChangedException();

                settings.Save(candidate);
                if (!Equals(previous.Endpoint, candidate))
                    tokens.Clear();
                ReplaceSession(candidate);
            }
        }
    }

    public Task<BrowserOAuthLogin> BeginLoginAsync(CancellationToken cancellationToken = default)
    {
        var current = Session ?? throw new AuthenticationContextChangedException();
        return current.BeginBrowserLoginAsync(application, cancellationToken);
    }

    public void Dispose()
    {
        lock (gate)
        {
            if (disposed)
                return;

            disposed = true;
            ReplaceSession(null);
        }
    }

    private void ReplaceSession(ApiEndpoint? endpoint)
    {
        session?.Retire();
        Volatile.Write(ref session, endpoint is null ? null :
            new ClientSession(CreateApi(endpoint), endpoint, tokens, settings: settings));
    }

    private AuthenticationApiClient CreateApi(ApiEndpoint endpoint) => new(endpoint, http, application.ClientId);

    private void EnsureSavedEndpoint(ApiEndpoint? endpoint)
    {
        if (!Equals(endpoint, settings.Load()))
            throw new AuthenticationContextChangedException();
    }

    private static string RequireAbsolutePath(string directory) =>
        Path.IsPathFullyQualified(directory) ? directory :
        throw new ArgumentException("アプリ専用の保存先には絶対パスを指定してください。", nameof(directory));
}
