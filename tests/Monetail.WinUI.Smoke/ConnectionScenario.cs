using System.Text.Json.Serialization;
using Monetail.Domain.Masters;
using Monetail.Domain.Ledgers;
using Monetail.Windows.Authentication;
using Monetail.Windows.Presentation.Management;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Monetail.Windows.Client;
using Monetail.Windows.Client.Transport;

namespace Monetail.WinUI.Smoke;

public partial class App
{
    private async Task CheckConnectionFlow(string output, bool capture)
    {
        await CheckWorkspacePageLifetime();
        await CheckAuthenticationFlowLifetime();
        await CheckAuthenticationFailureRetries();
        await CheckAccountLedgerOrder();
        await CheckLedgerCreationDialog();
        await CheckLedgerChoiceControl();
        await CheckConnectionSettingsLifecycle();
        await CheckLoginPageLifecycle();
        await CheckStartupSelection();
        await CheckFailurePageLifecycle();
        await CheckStartupBoundaries();
        await CheckLedgerRenameAsync();
        await CheckLedgerDeleteAsync();
        await CheckMembershipListReconcilesActiveLedgerAsync();
        using (var fixture = new SyntheticConnection())
        {
            var root = await OpenSyntheticWindow(fixture, (_, initial) =>
            {
                Check(Find<ContentControl>(initial, "AuthenticationHost").Content is Frame { Content: Monetail.WinUI.Views.Connection.ConnectionSetupPage } &&
                    initial.FindName("StartupPage") is null && fixture.Requests.Count == 0 &&
                    initial.FindName("ConnectionSettingsContent") is null && ManagementFeature(initial) is null,
                    "未設定はActivate前に初回Pageだけを生成し、Startup/通信/管理用Viewを開始しない");
            });
            await StartSyntheticAsync();
            Check(ConnectionSetupVisible(root), "未設定なら同じWindowで接続先を入力");
            Check(Startup(root) is null && ConnectionSetupVisible(root),
                "未設定は起動画面を生成せず、初回設定を維持する");
            if (capture) await Capture(root, output, "05-connection");
            Find<TextBox>(root, "ServerUrl").Text = "http://invalid.example.test/";
            await InvokeAsync(() => Find<Button>(root, "ConnectButton"));
            await Settle();
            Check(fixture.Requests.Count == 0 && ConnectionView(root).ViewModel.UrlError is not null &&
                Find<TextBox>(root, "ServerUrl").Text == "http://invalid.example.test/", "不正URLは送信せず入力を保持");

            Find<TextBox>(root, "ServerUrl").Text = SyntheticConnection.Endpoint.Value;
            await InvokeAsync(() => Find<Button>(root, "ConnectButton"));
            await Wait(() => Visible(root, "LoginPage"));
            Check(fixture.Requests.SequenceEqual((string[])["/.well-known/openid-configuration"]) &&
                fixture.Settings.Load()!.Equals(SyntheticConnection.Endpoint), "メタデータ1回で接続を確認して設定を保存");
            if (capture) await Capture(root, output, "06-login");

            fixture.FailBrowser = true;
            await InvokeAsync(() => Find<Button>(root, "LoginButton"));
            await Wait(() => BrowserLoginWaiting(root) && Find<InfoBar>(root, "ErrorNotice").IsOpen);
            var waitingUri = fixture.AuthorizationUri;
            fixture.FailBrowser = false;
            await InvokeAsync(() => Find<Button>(root, "ReopenBrowserButton"));
            await Settle();
            Check(fixture.AuthorizationUri == waitingUri && fixture.BrowserOpens == 2,
                "ブラウザー起動失敗でも同じ認証要求で開き直せる");
            if (capture) await Capture(root, output, "07-browser-wait");
            await InvokeAsync(() => Find<Button>(root, "CancelLoginButton"));
            await Wait(() => Visible(root, "LoginPage"));
            Check(fixture.Tokens.Current is null, "ブラウザー認証のキャンセル後はログインで再試行可能");

            var previous = fixture.AuthorizationUri;
            fixture.CompleteLogin = true;
            await InvokeAsync(() => Find<Button>(root, "LoginButton"));
            await Wait(() => Visible(root, "LedgerChoicePage"));
            await fixture.CallbackTask!;
            await StartLedgerAdditionFromListAsync(root);
            Check(fixture.AuthorizationUri != previous && fixture.Tokens.Current is not null,
                "再試行は新しい認証要求で開始し、成功後に家計簿へ進む");
            if (capture) await Capture(CreationDialog(), output, "08-ledger-create");

            Find<TextBox>(CreationDialog(), "NewLedgerName").Text = new string('a', 101);
            await InvokeAsync(CreateButton);
            await Settle();
            Check(fixture.Creations.Count == 0 && Find<TextBlock>(CreationDialog(), "LedgerNameError").Visibility == Visibility.Visible &&
                !Find<InfoBar>(CreationDialog(), "CreationNotice").IsOpen, "家計簿名の上限超過を入力欄直下へ表示しInfoBarを使わない");
            Find<TextBox>(CreationDialog(), "NewLedgerName").Text = "  家族の家計簿  ";
            fixture.OmitCreationLocation = true;
            await InvokeAsync(CreateButton);
            await Wait(() => Find<InfoBar>(CreationDialog(), "CreationNotice").IsOpen && fixture.Creations.Count == 1);
            Check(CreationScreen() is not null && Find<TextBox>(CreationDialog(), "NewLedgerName").Text == "  家族の家計簿  ",
                "Locationのない作成201でも結果未確認として名前と作成画面を保持");
            fixture.OmitCreationLocation = false;
            fixture.WrongLedgerListMedia = true;
            await InvokeAsync(CreateButton);
            await Wait(() => Find<InfoBar>(CreationDialog(), "CreationNotice").IsOpen && fixture.Creations.Count == 2 && Equals(TransferRuntime("busy"), false));
            var pendingName = Find<TextBox>(CreationDialog(), "NewLedgerName");
            Check(CreationScreen() is not null && pendingName.IsReadOnly && pendingName.Text == "  家族の家計簿  " &&
                fixture.Creations[0] == fixture.Creations[1],
                "Content-Typeが不正な成功再送でも元の入力・要求IDを保持する");
            fixture.WrongLedgerListMedia = false;
            var beforeReplay = fixture.Requests.Count;
            await InvokeAsync(CreateButton);
            await Wait(() => CreationClosed() && Visible(root, "LedgerChoicePage"));
            var createdChoices = Find<ListView>(root, "LedgerChoices");
            Check(fixture.Creations.Count == 3 && fixture.Creations[0] == fixture.Creations[2] && createdChoices.Items.Count == 1 &&
                createdChoices.SelectedItem is null && !Find<Button>(root, "OpenLedgerButton").IsEnabled &&
                fixture.Requests.Skip(beforeReplay).SequenceEqual(new[] { "/ledgers" }),
                "作成再送は同じ要求IDを使い、追加GETやオープンなしに応答の未選択一覧を表示");
            createdChoices.SelectedIndex = 0;
            await InvokeAsync(() => Find<Button>(root, "OpenLedgerButton"));
            await Wait(() => Visible(root, "HomePage"));
            Check(Find<TextBlock>(root, "LedgerName").Text == "家族の家計簿" &&
                !fixture.Requests.Any(path => path.EndsWith("/people", StringComparison.Ordinal)),
                "ホームはAPIの家計簿名を表示し、未表示の人物一覧を先読みしない");

            await InvokeAsync(() => Find<Button>(root, "SettingsButton"));
            await Wait(() => Find<ListView>(root, "PeopleList").Items.Count == 1);
            Check(Visible(root, "ManagementPage") && ((PersonRow)Find<ListView>(root, "PeopleList").Items[0]).Name == "父（本人）",
                "管理・設定の右側へAPIの人物一覧を表示");
            var navigation = Find<NavigationView>(root, "ManagementNavigation");
            navigation.SelectedItem = Find<NavigationViewItem>(root, "ConnectionNavigation");
            await Settle();
            Check(Find<ContentControl>(root, "ConnectionSettingsContent").Visibility == Visibility.Visible &&
                navigation.IsPaneOpen, "接続先の設定でも左メニューを保持");
            navigation.SelectedItem = Find<NavigationViewItem>(root, "AccountNavigation");
            await Settle();
            Check(Find<TextBlock>(root, "AccountName").Text == "テスト利用者", "ログイン情報は本人の表示名を表示");

            fixture.FailLogout = true;
            navigation.SelectedItem = Find<NavigationViewItem>(root, "LogoutNavigation");
            await Wait(() => Find<InfoBar>(root, "ErrorNotice").IsOpen);
            Check(fixture.Tokens.Current is not null && Visible(root, "ManagementPage"), "ログアウトの通信失敗では認証と画面を保持");
            Check(ReferenceEquals(navigation.SelectedItem, Find<NavigationViewItem>(root, "AccountNavigation")),
                "ログアウト失敗後はログイン情報の選択へ戻し、同じログアウト操作を再試行できる");
            fixture.FailLogout = false;
            navigation.SelectedItem = Find<NavigationViewItem>(root, "LogoutNavigation");
            await Wait(() => Visible(root, "LoginPage"));
            Check(fixture.Tokens.Current is null && fixture.Settings.Load() is not null,
                "ログアウト成功で認証だけを消し、接続先設定を保持");
        }

        using (var fixture = new SyntheticConnection(saved: true))
        {
            fixture.FailConnection = true;
            var root = await OpenSyntheticWindow(fixture);
            await StartSyntheticAsync();
            Check(Visible(root, "FailurePage") && fixture.Tokens.Current is not null,
                "起動の通信失敗は認証を消さず再試行・接続先変更・終了を表示");
            fixture.FailConnection = false;
            fixture.HasPreviousLedger = true;
            await InvokeAsync(() => Find<Button>(root, "RetryButton"));
            await Wait(() => Visible(root, "HomePage"));
            Check(fixture.Requests.Count(path => path == "/ledgers/open-last") == 1 &&
                !fixture.Requests.Contains("/ledgers") && !fixture.Requests.Any(path => path.EndsWith("/open", StringComparison.Ordinal)),
                "保存ログインは本人確認後、open-lastの1応答から直接ホームへ復元");
        }

        using (var fixture = new SyntheticConnection(saved: true))
        {
            fixture.ChoiceCount = 2;
            var root = await OpenSyntheticWindow(fixture);
            await StartSyntheticAsync();
            var choicePage = Find<Monetail.WinUI.Views.LedgerChoiceView>(root, "LedgerChoicePage");
            var choices = Find<ListView>(choicePage, "LedgerChoices");
            Check(Visible(root, "LedgerChoicePage") && choices.Items.Count == 2, "履歴なしで複数所属なら家計簿選択");
            choices.SelectedIndex = 1;
            await InvokeAsync(() => Find<Button>(choicePage, "OpenLedgerButton"));
            await Wait(() => Visible(root, "HomePage"));
            Check(Find<TextBlock>(root, "LedgerName").Text == "もう一つの家計簿", "選択した家計簿を1回で開く");
        }

        using (var fixture = new SyntheticConnection(saved: true))
        {
            fixture.RejectAuthentication = true;
            var root = await OpenSyntheticWindow(fixture);
            await StartSyntheticAsync();
            Check(Visible(root, "LoginPage") && fixture.Tokens.Current is null && fixture.Settings.Load() is not null,
                "失効した保存ログインは認証だけを破棄し接続設定を残す");
        }

        using (var fixture = new SyntheticConnection(saved: true))
        {
            fixture.HasPreviousLedger = true;
            var root = await OpenSyntheticWindow(fixture);
            await StartSyntheticAsync();
            await InvokeAsync(() => Find<Button>(root, "SettingsButton"));
            await Wait(() => Find<ListView>(root, "PeopleList").Items.Count == 1);
            Find<NavigationView>(root, "ManagementNavigation").SelectedItem = Find<NavigationViewItem>(root, "ConnectionNavigation");
            await Settle();
            Find<TextBox>(root, "ServerUrl").Text = "https://other.example.test/";
            await InvokeAsync(() => Find<Button>(root, "ConnectButton"));
            await Wait(() => Visible(root, "LoginPage"));
            Check(fixture.Tokens.Current is null && fixture.Settings.Load()!.Value == "https://other.example.test/" &&
                fixture.OtherServerRequests.SequenceEqual((string[])["/.well-known/openid-configuration"]),
                "接続先変更はメタデータ確認後に保存し、元の認証を変更先へ送らない");
        }

        using (var fixture = new SyntheticConnection(saved: true))
        {
            fixture.HasPreviousLedger = true;
            fixture.ConnectionGate = new(TaskCreationOptions.RunContinuationsAsynchronously);
            var root = await OpenSyntheticWindow(fixture);
            var startup = window!.StartAsync();
            var page = Startup(root) ?? throw new InvalidOperationException("起動Pageがありません。");
            var progress = (ProgressRing)page.FindName("StartupProgress");
            Check(progress.IsActive && progress.IsEnabled && ReferenceEquals(window!.Content, root),
                "検証が必要な起動は同じWindowのPageで最初からProgressRingを動かす");
            Check(fixture.Requests.SequenceEqual((string[])["/auth/me"]),
                "保存済みログインの検証はメタデータ取得を重複させない");
            if (capture) await Capture(root, output, "09-startup-wait");
            fixture.ConnectionGate.SetResult(true);
            await startup;
            Check(Visible(root, "HomePage") && Startup(root) is null &&
                Find<ContentControl>(root, "AuthenticationHost").Content is null,
                "接続完了後は起動PageとFrameの参照を解放して同じWindowのホームへ進む");
        }

        using (var fixture = new SyntheticConnection(saved: true))
        {
            fixture.ConnectionGate = new(TaskCreationOptions.RunContinuationsAsynchronously);
            var root = await OpenSyntheticWindow(fixture);
            await StartSyntheticAsync();
            Check(fixture.ConnectionCancelled && Visible(root, "FailurePage") && fixture.Tokens.Current is not null &&
                Startup(root) is null,
                "起動接続が10秒でタイムアウトしたら認証を残してエラー表示へ進む");
        }

        using (var fixture = new SyntheticConnection(saved: true))
        {
            fixture.HasPreviousLedger = true;
            fixture.RateLimitOpening = true;
            var root = await OpenSyntheticWindow(fixture);
            await StartSyntheticAsync();
            Check(Visible(root, "FailurePage") && Find<TextBlock>(root, "FailureMessage").Text.Contains("操作回数"),
                "起動先を開けない場合も待機画面に取り残さず再試行を表示");
            fixture.RateLimitOpening = false;
            await InvokeAsync(() => Find<Button>(root, "RetryButton"));
            await Wait(() => Visible(root, "HomePage"));
            Check(fixture.Tokens.Current is not null, "起動先の失敗から本人の再試行で復帰");
        }
    }

    private async Task StartSyntheticAsync(bool reloadSettings = false)
    {
        var current = window ?? throw new InvalidOperationException("起動対象のWindowがありません。");
        if (reloadSettings)
        {
            // 別プロセスでの設定変更を模擬する再起動は、表示前の設定読込段階も通す。
            var restart = typeof(Monetail.WinUI.Authentication.AuthenticationFlow).GetMethod("RestartAsync", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)
                ?? throw new InvalidOperationException("再起動の入口がありません。");
            var flow = CurrentAuthentication ?? throw new InvalidOperationException("認証退避中のフローがありません。");
            await (Task)(restart.Invoke(flow, []) ?? throw new InvalidOperationException());
        }
        else
            await current.StartAsync();
        if (Visible((FrameworkElement)current.Content, "HomePage"))
            await Wait(() => current.ReceiptHomeReady);
    }

    private async Task<FrameworkElement> OpenSyntheticWindow(SyntheticConnection fixture, Action<MainWindow, FrameworkElement>? beforeActivate = null,
        string? layoutDirectory = null)
    {
        var previous = window;
        window = WindowComposition.Open(fixture.CreateConnection, current =>
        {
            var content = (FrameworkElement)current.Content;
            ObserveDialogs(content);
            beforeActivate?.Invoke(current, content);
        }, layoutDirectory: layoutDirectory ?? fixture.LayoutDirectory);
        var root = (FrameworkElement)window.Content;
        await Wait(() => root.IsLoaded);
        previous?.Close();
        return root;
    }

    private static bool Visible(FrameworkElement root, string name) => name switch
    {
        "LoginPage" => LoginScreen(root) is { } login && VisibleAncestors((FrameworkElement)login.FindName("LoginContent")),
        "FailurePage" => FailureScreen(root) is { } failure && VisibleAncestors(failure),
        "ReceiptEditorPage" or "TransferEditorPage" => FindEditorElement(root, name) is FrameworkElement editor && VisibleAncestors(editor),
        "RecordContent" => FindWorkspaceElement(root, name) is FrameworkElement record && VisibleAncestors(record),
        "HomePage" or "ManagementPage" or "LedgerChoicePage" => FindWorkspaceElement(root, name) is FrameworkElement page && VisibleAncestors(page),
        _ => VisibleAncestors(Find<FrameworkElement>(root, name))
    };

    private sealed class MemoryTokens : ITokenStore
    {
        public TokenSet? Current { get; set; }
        internal IOException? LoadFailure;
        public TokenSet? Load(ApiEndpoint endpoint)
        {
            if (LoadFailure is not null)
                throw LoadFailure;
            return Current;
        }
        public void Save(ApiEndpoint endpoint, TokenSet tokens) => Current = tokens;
        public void Clear() => Current = null;
    }

    private static HttpResponseMessage RevisionProblem()
    {
        var body = new Dictionary<string, object>
        {
            ["type"] = "https://github.com/k-o-a-b-c/monetail/blob/main/docs/specs/api/common/errors.md#revision_conflict",
            ["status"] = 409, ["title"] = "更新されています。", ["detail"] = "最新の内容を確認してください。"
        };
        return new(HttpStatusCode.Conflict) { Content = JsonContent.Create(body, new("application/problem+json"), BusinessJson) };
    }

    private static HttpResponseMessage ForbiddenProblem() => new(HttpStatusCode.Forbidden)
    {
        Content = JsonContent.Create(new
        {
            type = "https://github.com/k-o-a-b-c/monetail/blob/main/docs/specs/api/common/errors.md#forbidden",
            title = "権限不足", detail = "操作できません。", status = 403
        }, mediaType: new("application/problem+json"))
    };

    private static HttpResponseMessage NotFoundProblem(bool malformed = false) => new(HttpStatusCode.NotFound)
    {
        Content = JsonContent.Create(new
        {
            type = "https://github.com/k-o-a-b-c/monetail/blob/main/docs/specs/api/common/errors.md#not_found",
            title = "不存在", detail = "確認できません。", status = malformed ? 409 : 404
        }, mediaType: new("application/problem+json"))
    };

    private static readonly JsonSerializerOptions BusinessJson = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter<LedgerRole>(), new JsonStringEnumConverter<IncomeExpenseKind>() }
    };

    private sealed class SyntheticConnection : HttpMessageHandler
    {
        internal static readonly ApiEndpoint Endpoint = ApiEndpoint.Parse("https://api.example.test/");
        private readonly string directory = Path.Combine(Path.GetTempPath(), "monetail-winui-" + Guid.NewGuid().ToString("N"));
        private LedgerInfo first = new(Guid.NewGuid(), "家族の家計簿", LedgerRole.Admin, Guid.NewGuid(), null);
        private LedgerInfo second = new(Guid.NewGuid(), "もう一つの家計簿", LedgerRole.Viewer, Guid.NewGuid(), null);
        private readonly Guid person = Guid.NewGuid();
        private readonly Guid emptyPaymentOrderRevision = Guid.NewGuid();
        internal string LayoutDirectory => directory;
        internal readonly ClientSettingsStore Settings;
        internal readonly MemoryTokens Tokens = new();
        internal readonly List<string> Requests = [];
        internal readonly List<string> Creations = [];
        internal readonly List<string> OtherServerRequests = [];
        internal readonly List<string> RejectedPeopleBodies = [];
        internal readonly List<string> RejectedManagementBodies = [];
        internal Guid AccountId = Guid.Parse("493d9035-2de5-4235-921f-f79b799d828b");
        internal Uri? AuthorizationUri;
        internal Task? CallbackTask;
        internal TaskCompletionSource<bool>? ConnectionGate;
        internal TaskCompletionSource<bool>? LedgerReadGate;
        internal TaskCompletionSource<bool>? LedgerListGate;
        internal TaskCompletionSource<bool>? LedgerSwitchGate;
        internal Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>? ReceiptsHandler;
        internal Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>? InspectionsHandler;
        internal Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>? ReceiptHistoryHandler;
        internal Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>? TransfersHandler;
        internal Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>? CashFlowHandler;
        internal Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>? BalancesHandler;
        internal Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>? PaymentMemosHandler;
        internal Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>? TaxRatesHandler;
        internal int TaxRatesRequests;
        internal Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>? PeopleHandler;
        internal Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>? PaymentsHandler;
        internal Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>? CategoriesHandler;
        internal Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>? ParticipantsHandler;
        private HttpResponseMessage LedgerPermissionProblem(HttpStatusCode status) => status == HttpStatusCode.NotFound
            ? NotFoundProblem(MalformedLedgerNotFound)
            : new(status);
        internal string LedgerDetailsPath => $"/ledgers/{first.LedgerId:D}";
        internal Func<LedgerInfo, LedgerInfo>? LedgerPermissions;
        internal void UsePaymentPermissions(PaymentServer server) =>
            LedgerPermissions = ledger => ledger with { Role = Enum.Parse<LedgerRole>(server.Role), MyPersonId = server.Mapped ? server.Mine : null };

        private LedgerInfo FirstLedger => LedgerPermissions?.Invoke(first) ??
            first with { MyPersonId = PeopleHandler is null ? person : null };

        internal HttpStatusCode? LedgerPermissionFailure;
        internal bool MalformedLedgerNotFound;
        internal bool RejectMembershipAfterRemoval;
        internal bool ConnectionCancelled, RateLimitOpening, RejectSession, CannotOpenLedger, FailLedgerSwitch;
        internal HttpStatusCode? CreationFailure;
        internal bool OmitCreationLocation;
        internal bool WrongLedgerListMedia;
        internal List<string> OrderWrites { get; } = [];
        internal TaskCompletionSource<bool>? OrderWriteGate;
        internal bool LoseOrderReply;
        internal bool LoseRenameReply;
        internal bool DeleteReferenced;
        internal bool LoseDeleteReply;
        internal readonly List<Guid> DeleteRevisions = [];
        private bool omitSecondMembership;
        internal void RenameFirstLedger() => first = first with { Name = "変更後の家計簿", Revision = Guid.NewGuid() };
        internal readonly List<string> RenameBodies = [];
        internal void AllowOtherRename() => second = second with { Role = LedgerRole.Admin };
        private Guid[]? savedOrder;
        private bool omitFirstMembership;
        internal void RemoveFirstMembership()
        {
            omitFirstMembership = true;
            ledgerOrderRevision = Guid.NewGuid();
        }
        internal void RemoveSecondMembership()
        {
            omitSecondMembership = true;
            ledgerOrderRevision = Guid.NewGuid();
        }
        internal void RejoinSecondMembership()
        {
            omitSecondMembership = false;
            ledgerOrderRevision = Guid.NewGuid();
        }
        internal void ChangeAccountOrder()
        {
            savedOrder = [second.LedgerId, first.LedgerId];
            ledgerOrderRevision = Guid.NewGuid();
        }
        internal bool CreationStoreUnavailable;
        internal bool CompleteLogin, FailCreation, FailLogout, FailConnection, FailLedgerRead, HasPreviousLedger, FailBrowser, RejectAuthentication;
        internal int ChoiceCount, BrowserOpens;
        private Guid ledgerOrderRevision = Guid.NewGuid();
        private readonly HashSet<string> completedCreations = [];
        internal bool OtherServerAuthenticated;
        internal bool IgnoreConnectionCancellation;

        internal SyntheticConnection(bool saved = false, bool defaultPanelLayout = false)
        {
            // 左領域だけを対象とする既存シナリオは折りたたみ済みの実設定で検証する。
            // 支払メモの専用シナリオは設定なしの既定展開で入り、左右を同時に操作する。
            if (!defaultPanelLayout)
                new Monetail.WinUI.Views.Workspace.HomeLayoutSettings(directory).SetMemoLayout(420, false);
            Settings = new(directory);
            if (!saved) return;
            Settings.Save(Endpoint);
            Tokens.Current = new("synthetic-access", "synthetic-refresh", DateTimeOffset.UtcNow.AddMinutes(10));
        }

        private HttpClient http = null!;

        internal bool HttpWasDisposed()
        {
            try
            {
                http.CancelPendingRequests();
                return false;
            }
            catch (ObjectDisposedException)
            {
                return true;
            }
        }

        internal ClientConnection CreateConnection()
        {
            http = new HttpClient(this, disposeHandler: false);
            return new(new AuthenticationConnection(WindowComposition.Application, Settings, Tokens, http), http, OpenBrowserAsync);
        }

        private async Task<bool> OpenBrowserAsync(Uri uri)
        {
            AuthorizationUri = uri;
            BrowserOpens++;
            if (FailBrowser) return false;
            if (CompleteLogin)
            {
                var query = uri.Query.TrimStart('?').Split('&').Select(part => part.Split('=', 2))
                    .ToDictionary(part => part[0], part => Uri.UnescapeDataString(part[1]));
                // 実ブラウザーの代わりに、実ループバック受付へ合成の認可応答を送る。
                var callback = new HttpClient(new HttpClientHandler { UseProxy = false });
                CallbackTask = SendCallbackAsync(callback, new Uri(query["redirect_uri"] + "?state=" + Uri.EscapeDataString(query["state"]) + "&code=synthetic"));
                await Task.Yield();
            }
            return true;
        }

        private static async Task SendCallbackAsync(HttpClient callback, Uri uri)
        {
            using (callback)
            {
                // 接続失敗を握りつぶさず、UIが遷移しなければシナリオのタイムアウトで検出する。
                using var response = await callback.GetAsync(uri);
                response.EnsureSuccessStatusCode();
            }
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var path = request.RequestUri!.AbsolutePath;
            Requests.Add(path);
            var origin = ApiEndpoint.Parse(request.RequestUri.GetLeftPart(UriPartial.Authority));
            if (!origin.Equals(Endpoint))
            {
                OtherServerRequests.Add(path);
                OtherServerAuthenticated |= request.Headers.Authorization is not null;
            }
            if (path is "/.well-known/openid-configuration" or "/auth/me" && ConnectionGate is not null)
            {
                try
                {
                    if (IgnoreConnectionCancellation)
                        await ConnectionGate.Task;
                    else
                        await ConnectionGate.Task.WaitAsync(token);
                }
                catch (OperationCanceledException) { ConnectionCancelled = true; throw; }
            }
            if (path == "/.well-known/openid-configuration") return FailConnection ? new(HttpStatusCode.ServiceUnavailable) : Json(new
            {
                issuer = origin.Value, authorization_endpoint = origin.Resolve("connect/authorize"),
                token_endpoint = origin.Resolve("connect/token"), response_types_supported = new[] { "code" },
                code_challenge_methods_supported = new[] { "S256" }
            });
            if (path == "/connect/token")
            {
                if (RejectAuthentication || RejectSession)
                    return new(HttpStatusCode.BadRequest) { Content = JsonContent.Create(new { error = "invalid_grant" }) };
                var form = await request.Content!.ReadAsStringAsync(token);
                return Json(new
                {
                    access_token = "synthetic-access",
                    refresh_token = form.Contains("grant_type=refresh_token", StringComparison.Ordinal)
                        ? "synthetic-refresh-" + Guid.NewGuid().ToString("N") : "synthetic-refresh",
                    token_type = "Bearer", expires_in = 900
                });
            }
            if (request.Headers.Authorization?.Parameter != "synthetic-access") throw new InvalidOperationException("合成Bearerが必要です。");
            if (RejectSession)
            {
                if (path.Contains("/people", StringComparison.Ordinal) && request.Content is not null)
                    RejectedPeopleBodies.Add(request.Headers.Contains("Idempotency-Key")
                        ? await WriteRequestCapture.ReadReplayBodyAsync(request, token) : await request.Content.ReadAsStringAsync(token));
                if (request.Content is not null && (path.Contains("/categories", StringComparison.Ordinal) || path.Contains("/payment-methods", StringComparison.Ordinal) || path.Contains("/members", StringComparison.Ordinal) || path.Contains("/invitations", StringComparison.Ordinal)))
                    RejectedManagementBodies.Add(request.Headers.Contains("Idempotency-Key")
                        ? await WriteRequestCapture.ReadReplayBodyAsync(request, token) : await request.Content.ReadAsStringAsync(token));
                return new(HttpStatusCode.Unauthorized);
            }
            if (path == "/auth/me" && FailConnection) return new(HttpStatusCode.ServiceUnavailable);
            if (path == "/auth/me") return RejectAuthentication ? new(HttpStatusCode.Unauthorized) : Json(new
            {
                authUserId = AccountId, displayName = "テスト利用者",
                expiresAtUtc = DateTimeOffset.UtcNow.AddDays(2), verifiedAtUtc = DateTimeOffset.UtcNow
            });
            if (path == "/auth/logout") return new(FailLogout ? HttpStatusCode.ServiceUnavailable : HttpStatusCode.NoContent);
            var membershipCheck = path == "/ledgers/open-last" ||
                path == "/ledgers" && request.Method == HttpMethod.Get;
            if (membershipCheck && LedgerReadGate is { } readGate)
            {
                if (IgnoreConnectionCancellation)
                    await readGate.Task;
                else
                    await readGate.Task.WaitAsync(token);
            }
            if (membershipCheck && FailLedgerRead) return new(HttpStatusCode.ServiceUnavailable);
            if (path == "/ledgers/open-last") return RateLimitOpening ? new(HttpStatusCode.TooManyRequests) :
                Json(new { ledger = HasPreviousLedger ? FirstLedger : null });
            if (path == "/ledgers" && request.Method == HttpMethod.Get)
            {
                if (LedgerListGate is { } listGate)
                    await listGate.Task.WaitAsync(token);
                if (RejectMembershipAfterRemoval)
                {
                    RejectAuthentication = true;
                    return new(HttpStatusCode.Unauthorized);
                }
                return LedgerListResponse();
            }
            if (request.Method == HttpMethod.Delete && (path == LedgerDetailsPath || path == $"/ledgers/{second.LedgerId:D}"))
            {
                var target = path == LedgerDetailsPath ? FirstLedger : second;
                if (request.Headers.Contains("Idempotency-Key") || request.Content is not null)
                    throw new InvalidOperationException("家計簿の削除に本文・要求IDは不要");
                var prefix = "?revision=";
                var revision = Guid.ParseExact(request.RequestUri.Query[prefix.Length..], "D");
                DeleteRevisions.Add(revision);
                if (path == LedgerDetailsPath && omitFirstMembership || path != LedgerDetailsPath && omitSecondMembership)
                    return NotFoundProblem(false);
                if (target.Role != LedgerRole.Admin)
                    return ForbiddenProblem();
                if (target.Revision != revision)
                    return RevisionProblem();
                if (DeleteReferenced)
                    return new(HttpStatusCode.Conflict)
                    {
                        Content = new StringContent("""{"type":"https://github.com/k-o-a-b-c/monetail/blob/main/docs/specs/api/common/errors.md#referenced","status":409,"title":"使用中","detail":"業務記録あり"}""",
                            System.Text.Encoding.UTF8, "application/problem+json")
                    };
                if (path == LedgerDetailsPath)
                    RemoveFirstMembership();
                else
                {
                    omitSecondMembership = true;
                    ledgerOrderRevision = Guid.NewGuid();
                }
                if (LoseDeleteReply)
                    throw new HttpRequestException("削除確定後の応答喪失");
                return LedgerListResponse();
            }
            if (request.Method == HttpMethod.Patch && (path == LedgerDetailsPath || path == $"/ledgers/{second.LedgerId:D}"))
            {
                var target = path == LedgerDetailsPath ? FirstLedger : second;
                if (target.Role != LedgerRole.Admin)
                    return ForbiddenProblem();
                if (request.Headers.Contains("Idempotency-Key"))
                    throw new InvalidOperationException("改名に要求IDは不要");
                var body = await request.Content!.ReadAsStringAsync(token);
                RenameBodies.Add(body);
                if (path == LedgerDetailsPath ? omitFirstMembership : omitSecondMembership)
                    return NotFoundProblem(false);
                using var json = JsonDocument.Parse(body);
                var input = json.RootElement;
                if (input.GetProperty("revision").GetGuid() != target.Revision)
                    return RevisionProblem();
                var name = input.GetProperty("name").GetString()!;
                if (name != target.Name)
                {
                    var updated = target with { Name = name, Revision = Guid.NewGuid() };
                    if (path == LedgerDetailsPath)
                        first = updated;
                    else
                        second = updated;
                }
                if (LoseRenameReply)
                {
                    LoseRenameReply = false;
                    throw new HttpRequestException("改名確定後の応答喪失");
                }
                return LedgerListResponse();
            }
            if (path == "/ledgers/order" && request.Method == HttpMethod.Put)
            {
                if (request.Headers.Contains("Idempotency-Key"))
                    throw new InvalidOperationException("順序保存に要求IDを付けないこと");
                var body = await request.Content!.ReadAsStringAsync(token);
                OrderWrites.Add(body);
                if (OrderWriteGate is { } gate)
                    await gate.Task.WaitAsync(token);
                using var json = JsonDocument.Parse(body);
                if (json.RootElement.GetProperty("revision").GetGuid() != ledgerOrderRevision)
                    return RevisionProblem();
                var ids = json.RootElement.GetProperty("ledgerIds").EnumerateArray().Select(id => id.GetGuid()).ToArray();
                if (!ids.SequenceEqual(CurrentLedgerList().Ledgers.Select(row => row.LedgerId)))
                {
                    savedOrder = ids;
                    ledgerOrderRevision = Guid.NewGuid();
                }
                if (LoseOrderReply)
                {
                    LoseOrderReply = false;
                    throw new HttpRequestException("結果未確認");
                }
                return LedgerListResponse();
            }
            if (path == "/ledgers" && request.Method == HttpMethod.Post)
            {
                var creation = await WriteRequestCapture.ReadReplayBodyAsync(request, token);
                Creations.Add(creation);
                if (CreationStoreUnavailable)
                    return new(HttpStatusCode.ServiceUnavailable)
                    {
                        Content = new StringContent("""{"type":"https://github.com/k-o-a-b-c/monetail/blob/main/docs/specs/api/common/errors.md#store_unavailable","title":"一時停止","status":503,"detail":"時間をおいてください。"}""",
                            System.Text.Encoding.UTF8, "application/problem+json")
                    };
                if (CreationFailure == HttpStatusCode.UnprocessableEntity) return WriteRequestCapture.RequestConflict();
                if (CreationFailure == HttpStatusCode.NotFound) return LedgerPermissionProblem(HttpStatusCode.NotFound);
                if (CreationFailure is { } failure)
                    return new(failure);
                if (FailCreation)
                    return new(HttpStatusCode.ServiceUnavailable);
                var created = completedCreations.Add(creation);
                if (created)
                {
                    ChoiceCount = Math.Max(ChoiceCount, HasPreviousLedger ? 2 : 1);
                    ledgerOrderRevision = Guid.NewGuid();
                }
                var response = LedgerListResponse();
                if (created)
                {
                    response.StatusCode = HttpStatusCode.Created;
                    if (!OmitCreationLocation)
                        response.Headers.Location = new($"/ledgers/{(HasPreviousLedger ? second : FirstLedger).LedgerId:D}", UriKind.Relative);
                }
                return response;
            }
            if (RateLimitOpening && path.EndsWith("/open", StringComparison.Ordinal))
                return new(HttpStatusCode.TooManyRequests);
            if (path == $"/ledgers/{second.LedgerId:D}/open")
            {
                if (LedgerSwitchGate is { } gate)
                    await gate.Task.WaitAsync(token);
                if (omitSecondMembership)
                    return LedgerPermissionProblem(HttpStatusCode.NotFound);
                return FailLedgerSwitch ? new(HttpStatusCode.ServiceUnavailable) : Json(second);
            }
            if (path == $"/ledgers/{second.LedgerId:D}" && request.Method == HttpMethod.Get)
                return omitSecondMembership ? NotFoundProblem(false) : Json(second);
            if (path == LedgerDetailsPath && request.Method == HttpMethod.Get)
            {
                if (LedgerPermissionFailure is { } failure)
                    return LedgerPermissionProblem(failure);
                return CannotOpenLedger || omitFirstMembership ? LedgerPermissionProblem(HttpStatusCode.NotFound) : Json(FirstLedger);
            }
            if (path == $"/ledgers/{first.LedgerId:D}/open") return CannotOpenLedger || omitFirstMembership ? LedgerPermissionProblem(HttpStatusCode.NotFound) : Json(FirstLedger);
            if (path == "/tax-rates")
            {
                TaxRatesRequests++;
                return TaxRatesHandler is null ? Json(new { rates = Array.Empty<object>() }) : await TaxRatesHandler(request, token);
            }
            if (path.EndsWith("/inspections/receipts", StringComparison.Ordinal) || path.EndsWith("/inspections/balances", StringComparison.Ordinal))
                return InspectionsHandler is not null ? await InspectionsHandler(request, token) : Json(new { rows = Array.Empty<object>(), nextCursor = (string?)null });
            if (path.EndsWith("/receipts/suggestions", StringComparison.Ordinal))
                return ReceiptHistoryHandler is null ? Json(new ReceiptSuggestionsInfo([], false)) : await ReceiptHistoryHandler(request, token);
            if (path.EndsWith("/receipts/autofill", StringComparison.Ordinal))
                return ReceiptHistoryHandler is null ? Json(new ReceiptAutofillInfo(null, null, null, null)) : await ReceiptHistoryHandler(request, token);
            if (path.EndsWith("/receipts", StringComparison.Ordinal) || path.Contains("/receipts/", StringComparison.Ordinal))
                return ReceiptsHandler is not null ? await ReceiptsHandler(request, token) : Json(new ReceiptListInfo([], null));
            if (path.EndsWith("/payment-memos", StringComparison.Ordinal))
                return PaymentMemosHandler is not null ? await PaymentMemosHandler(request, token) :
                    request.Method == HttpMethod.Get ? Json(new { paymentMemos = Array.Empty<object>() }) :
                    throw new InvalidOperationException("想定しない支払メモの書込です。");
            if (CashFlowHandler is not null && (path.EndsWith("/reports/cash-flow", StringComparison.Ordinal) ||
                path.EndsWith("/reports/cash-flow/breakdown", StringComparison.Ordinal)))
                return await CashFlowHandler(request, token);
            if (path.EndsWith("/balances/estimates", StringComparison.Ordinal) && BalancesHandler is null)
                return Json(new { date = TransferQueryValues(request.RequestUri!)["date"], estimates = Array.Empty<object>() });
            if (path.EndsWith("/balances", StringComparison.Ordinal) || path.EndsWith("/balances/estimates", StringComparison.Ordinal))
                return BalancesHandler is not null ? await BalancesHandler(request, token) : Json(new BalanceListInfo([], null));
            if (path.EndsWith("/transfers", StringComparison.Ordinal) || path.Contains("/transfers/", StringComparison.Ordinal))
                return TransfersHandler is not null ? await TransfersHandler(request, token) : Json(new TransferListInfo([], null));
            var ledger = path.StartsWith($"/ledgers/{second.LedgerId:D}/", StringComparison.Ordinal) ? second : FirstLedger;
            if (path.EndsWith("/payment-methods", StringComparison.Ordinal) && PaymentsHandler is null)
                return Json(new PaymentMethodsInfo([], ledger.MyPersonId is Guid owner ? [new(owner, emptyPaymentOrderRevision)] : []));
            if (ParticipantsHandler is not null && (path.Contains("/members", StringComparison.Ordinal) || path.Contains("/invitations", StringComparison.Ordinal)))
                return await ParticipantsHandler(request, token);
            if (CategoriesHandler is not null && path.Contains("/categories", StringComparison.Ordinal))
                return await CategoriesHandler(request, token);
            if (PaymentsHandler is not null && path.Contains("/payment-methods", StringComparison.Ordinal))
                return await PaymentsHandler(request, token);
            if (PeopleHandler is not null && path.Contains("/people", StringComparison.Ordinal))
                return await PeopleHandler(request, token);
            if (path.EndsWith("/people", StringComparison.Ordinal)) return Json(new PeopleInfo(
                [new(ledger.MyPersonId ?? person, "父", null, null, Guid.NewGuid())], Guid.NewGuid()));
            throw new InvalidOperationException("想定しない合成API要求: " + path);
        }

        private LedgerList CurrentLedgerList()
        {
            var rows = new[] { FirstLedger, second }.Take(ChoiceCount)
                .Where(row => !(omitFirstMembership && row.LedgerId == first.LedgerId || omitSecondMembership && row.LedgerId == second.LedgerId)).ToArray();
            if (savedOrder is not null)
                rows = rows.OrderBy(row => Array.IndexOf(savedOrder, row.LedgerId)).ToArray();
            return new(rows, ledgerOrderRevision);
        }

        private HttpResponseMessage LedgerListResponse()
        {
            var response = Json(CurrentLedgerList());
            if (WrongLedgerListMedia)
                response.Content.Headers.ContentType = new("text/html");
            return response;
        }

        private static HttpResponseMessage Json<T>(T value) => new(HttpStatusCode.OK) { Content = JsonContent.Create(value, options: BusinessJson) };

        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }
    }
}
