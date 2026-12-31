using Microsoft.Extensions.DependencyInjection;
using Monetail.Windows.Authentication;
using Windows.Storage;
using Windows.System;

namespace Monetail.WinUI;

/// <summary>Windowごとに接続を構成し、Window終了まで所有する。</summary>
internal static class WindowComposition
{
    internal static readonly AuthenticationApplication Application =
        new("monetail-windows", "monetail-api", "Monetail", "Monetail.Windows.Authentication.v1");

    internal static MainWindow Open(Func<ClientConnection>? createConnection = null, Action<MainWindow>? beforeActivate = null, string? layoutDirectory = null)
    {
#if MONETAIL_MSIX
        var directory = ApplicationData.Current.LocalFolder.Path;
#else
        var directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Monetail");
#endif
        var services = new ServiceCollection();
        services.AddSingleton(_ => createConnection is null ? CreateConnection(directory) : createConnection());
        var provider = services.BuildServiceProvider();
        MainWindow? window = null;
        try
        {
            window = new MainWindow(provider.GetRequiredService<ClientConnection>(), provider.Dispose, new(layoutDirectory ?? directory));
            beforeActivate?.Invoke(window);
            window.Activate();
            return window;
        }
        catch (Exception startupFailure)
        {
            try
            {
                window?.CloseAfterStartupFailure(startupFailure);
            }
            finally
            {
                provider.Dispose();
            }
            throw;
        }
    }

    private static ClientConnection CreateConnection(string directory)
    {
        var http = AuthenticationConnection.CreateHttpClient();
        try
        {
            var authentication = new AuthenticationConnection(Application, directory, http);
            return new ClientConnection(authentication, http, async uri => await Launcher.LaunchUriAsync(uri));
        }
        catch
        {
            http.Dispose();
            throw;
        }
    }
}
