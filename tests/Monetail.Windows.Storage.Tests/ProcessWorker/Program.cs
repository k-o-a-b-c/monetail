using System.Net;
using System.Net.Http.Json;
using Monetail.Windows.Client;
using Monetail.Windows.Client.Authentication;
using Monetail.Windows.Client.Transport;

var directory = args[0];
var mode = args[1];
var settings = new ClientSettingsStore(directory);
var endpoint = settings.Load() ?? throw new InvalidOperationException("接続先を保存してください。");
var store = new FileTokenStore(directory, new DpapiDataProtector());
if (mode is "hold" or "replace")
{
    using var lease = await store.AcquireAsync(default);
    Console.WriteLine("locked");
    await Console.In.ReadLineAsync();
    if (mode == "replace")
        store.Save(endpoint, new TokenSet("replacement-access", "replacement-refresh", DateTimeOffset.UtcNow.AddMinutes(5)));
}
else
{
    using var http = new HttpClient(new Server(mode));
    var session = new ClientSession(new MonetailApiClient(endpoint, http), endpoint, store, settings: settings);
    try
    {
        Console.WriteLine(await session.RestoreAsync() is not null ? "restored" : "missing");
    }
    catch (AuthenticationContextChangedException)
    {
        Console.WriteLine("context-changed");
    }
}
Console.WriteLine("done");

// 実プロセス間のファイル制御を使い、ネットワーク境界だけを制御可能な応答に置き換える。
file sealed class Server(string mode) : HttpMessageHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        switch (request.RequestUri!.AbsolutePath)
        {
            case "/connect/token":
                Console.WriteLine("refresh");
                await Console.In.ReadLineAsync(token);
                return new(HttpStatusCode.OK)
                {
                    Content = JsonContent.Create(new
                    {
                        access_token = "rotated-access", refresh_token = "rotated-refresh",
                        token_type = "Bearer", expires_in = 900
                    })
                };
            case "/auth/me":
                if (mode == "validate")
                {
                    Console.WriteLine("validate");
                    await Console.In.ReadLineAsync(token);
                }
                return new(HttpStatusCode.OK)
                {
                    Content = JsonContent.Create(new
                    {
                        authUserId = Guid.Parse("a2c0bd76-85c0-4906-93e2-b4e42c990412"),
                        displayName = "検証用", expiresAtUtc = DateTimeOffset.UtcNow.AddDays(1),
                        verifiedAtUtc = DateTimeOffset.UtcNow
                    })
                };
            default:
                throw new InvalidOperationException("想定外の通信です。");
        }
    }
}
