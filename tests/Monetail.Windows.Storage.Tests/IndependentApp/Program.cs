using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using System.Runtime.CompilerServices;
using Monetail.Windows.Authentication;

await IndependentAuthenticationScenario.RunAsync(args[0]);
Console.WriteLine("independent-authentication-complete");

file static class IndependentAuthenticationScenario
{
    private static readonly ApiEndpoint Endpoint = ApiEndpoint.Parse("https://independent.example.test/");

    public static async Task RunAsync(string root)
    {
        var consumer = typeof(IndependentAuthenticationScenario).Assembly;
        var library = typeof(AuthenticationConnection).Assembly;
        var consumerName = consumer.GetName().Name;
        Require(!library.GetCustomAttributes<InternalsVisibleToAttribute>().Any(attribute =>
            new AssemblyName(attribute.AssemblyName).Name == consumerName), "独立利用の検証に内部アクセスが許可されています。");
        var references = new[] { consumer, library };
        Require(references.SelectMany(assembly => assembly.GetReferencedAssemblies())
            .Where(reference => reference.Name!.StartsWith("Monetail.", StringComparison.Ordinal))
            .All(reference => reference.Name == "Monetail.Windows.Authentication"), "認証以外の製品参照があります。");

        var first = new AuthenticationApplication("first-desktop", "first-api", "別アプリ <設定>", "first-auth");
        var second = new AuthenticationApplication("second-desktop", "second-api", "第2アプリ", "second-auth");
        var firstDirectory = Path.Combine(root, "first");
        var secondDirectory = Path.Combine(root, "second");
        using var browser = new HttpClient(new HttpClientHandler { UseProxy = false });
        using var firstServer = new Server(first);
        using var secondServer = new Server(second);
        using var firstHttp = new HttpClient(firstServer);
        using var secondHttp = new HttpClient(secondServer);
        await SignInAsync(first, firstDirectory, firstHttp, browser);
        await SignInAsync(second, secondDirectory, secondHttp, browser);

        using var firstConnection = new AuthenticationConnection(first, firstDirectory, firstHttp);
        using var secondConnection = new AuthenticationConnection(second, secondDirectory, secondHttp);
        Require(firstConnection.LoadSettings() && secondConnection.LoadSettings(), "再起動後に設定を読み取れません。");
        firstServer.RequireRefresh = true;
        Require((await firstConnection.Session!.RestoreAsync())?.DisplayName == first.DisplayName, "第1アプリを復元できません。");
        Require(firstServer.Refreshed && !secondServer.Refreshed, "更新要求が別アプリに影響しました。");
        await firstConnection.Session.LogoutAsync();

        Require(!File.Exists(Path.Combine(firstDirectory, "authentication.dat")) &&
            File.Exists(Path.Combine(secondDirectory, "authentication.dat")), "ログアウト時に別アプリの保存へ影響しました。");
        Require(File.Exists(Path.Combine(firstDirectory, "settings.json")) &&
            (await secondConnection.Session!.RestoreAsync())?.DisplayName == second.DisplayName, "接続先または第2アプリの認証が失われました。");
    }

    private static async Task SignInAsync(AuthenticationApplication application, string directory, HttpClient http,
        HttpClient browser)
    {
        using var connection = new AuthenticationConnection(application, directory, http);
        await connection.ConnectAsync(Endpoint);
        await using var login = await connection.BeginLoginAsync();
        var query = DecodeForm(login.AuthorizationUri.Query[1..]);
        Require(query["client_id"] == application.ClientId && query["scope"] == application.ApiScope + " offline_access",
            "認可要求にアプリ固有の設定が使われていません。");
        var completion = login.CompleteAsync();
        var html = await browser.GetStringAsync(query["redirect_uri"] + "?code=synthetic&state=" + Uri.EscapeDataString(query["state"]));
        Require(html.Contains(WebUtility.HtmlEncode(application.DisplayName), StringComparison.Ordinal) &&
            !html.Contains("<設定>", StringComparison.Ordinal), "アプリ表示名が安全に表示されません。");
        Require((await completion)?.DisplayName == application.DisplayName, "認証の確定に失敗しました。");
    }

    private static Dictionary<string, string> DecodeForm(string text) => text.Split('&')
        .Select(part => part.Split('=', 2))
        .ToDictionary(part => WebUtility.UrlDecode(part[0]), part => WebUtility.UrlDecode(part[1]));

    private static void Require(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }

    private sealed class Server(AuthenticationApplication application) : HttpMessageHandler
    {
        private string Access => application.ClientId + (Refreshed ? "-rotated" : "-access");
        private readonly Guid accountId = Guid.NewGuid();

        public bool RequireRefresh { get; set; }
        public bool Refreshed { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            switch (request.RequestUri!.AbsolutePath)
            {
                case "/.well-known/openid-configuration":
                    return Json(new
                    {
                        issuer = Endpoint.Value,
                        authorization_endpoint = Endpoint.Resolve("connect/authorize"),
                        token_endpoint = Endpoint.Resolve("connect/token"),
                        response_types_supported = new[] { "code" },
                        code_challenge_methods_supported = new[] { "S256" }
                    });
                case "/connect/token":
                    var form = DecodeForm(await request.Content!.ReadAsStringAsync(token));
                    Require(form["client_id"] == application.ClientId, "交換のクライアントIDが一致しません。");
                    if (form["grant_type"] == "refresh_token")
                    {
                        Require(RequireRefresh && !Refreshed && form["refresh_token"] == application.ClientId + "-refresh",
                            "別アプリまたは使用済みの更新トークンが送信されました。");
                        Refreshed = true;
                    }
                    else
                    {
                        Require(form["grant_type"] == "authorization_code" && form["code"] == "synthetic" &&
                            form.ContainsKey("code_verifier"), "認可コード交換の形式が一致しません。");
                    }
                    return Json(new
                    {
                        access_token = Access,
                        refresh_token = application.ClientId + (Refreshed ? "-new-refresh" : "-refresh"),
                        token_type = "Bearer",
                        expires_in = 600
                    });
                case "/auth/me":
                    Require(request.Headers.Authorization?.Parameter == Access, "別アプリのトークンが送信されました。");
                    if (RequireRefresh && !Refreshed)
                        return new(HttpStatusCode.Unauthorized);
                    return Json(new
                    {
                        authUserId = accountId,
                        displayName = application.DisplayName,
                        expiresAtUtc = DateTimeOffset.UtcNow.AddDays(1),
                        verifiedAtUtc = DateTimeOffset.UtcNow
                    });
                case "/auth/logout":
                    Require(request.Headers.Authorization?.Parameter == Access, "別アプリがログアウトを要求しました。");
                    return new(HttpStatusCode.NoContent);
                default:
                    throw new InvalidOperationException("想定外の通信です。");
            }
        }

        private static HttpResponseMessage Json(object value) => new(HttpStatusCode.OK)
        {
            Content = JsonContent.Create(value)
        };
    }
}
