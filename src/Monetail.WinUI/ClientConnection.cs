using Monetail.Windows.Authentication;
using Monetail.Windows.Client.Ledgers;
using Monetail.Windows.Client.Transport;
using Windows.System;

namespace Monetail.WinUI;

/// <summary>画面が使う認証と業務のClientを構成する。</summary>
internal sealed class ClientConnection(AuthenticationConnection authentication, HttpClient http,
    Func<Uri, Task<bool>> openBrowser) : IDisposable
{
    internal static readonly AuthenticationApplication Application =
        new("monetail-windows", "monetail-api", "Monetail", "Monetail.Windows.Authentication.v1");

    public AuthenticationConnection Authentication => authentication;
    public LedgerMasterCache Masters { get; } = new();
    public ApiEndpoint? Endpoint => authentication.Session?.Endpoint;
    public MonetailApiClient Api { get; private set; } = null!;
    public ClientSession Session => authentication.Session!;
    public LedgerWorkspace Ledgers { get; private set; } = null!;
    public Func<Uri, Task<bool>> OpenBrowser { get; } = openBrowser;

    public static ClientConnection CreateDefault()
    {
        var directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Monetail");
        var http = AuthenticationConnection.CreateHttpClient();
        return new(new AuthenticationConnection(Application, directory, http), http, async uri => await Launcher.LaunchUriAsync(uri));
    }

    public bool LoadSettings()
    {
        var found = authentication.LoadSettings();
        BindBusinessClient();
        return found;
    }

    public async Task ConnectAsync(ApiEndpoint candidate, CancellationToken token)
    {
        await authentication.ConnectAsync(candidate, token);
        BindBusinessClient();
    }

    public void ReloadEndpointForLogin()
    {
        authentication.ReloadEndpointForLogin();
        BindBusinessClient();
    }

    private void BindBusinessClient()
    {
        var current = authentication.Session;
        if (ReferenceEquals(current, Api?.Session))
            return;

        ReleaseBusinessClient();
        if (current is null)
            return;

        Api = new(current, http);
        Ledgers = new(Api, current);
    }

    private void ReleaseBusinessClient()
    {
        Api?.Dispose();
        Masters.Clear();
        Api = null!;
        Ledgers = null!;
    }

    public void Dispose()
    {
        authentication.Dispose();
        ReleaseBusinessClient();
        http.Dispose();
    }
}
