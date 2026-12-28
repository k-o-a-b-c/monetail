using System.Net;
using System.Reflection;
using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Monetail.WinUI.Views.Ledgers;

namespace Monetail.WinUI.Smoke;

public partial class App
{
    private static LedgerCreatePage? CreationScreen(FrameworkElement root) =>
        ((root.FindName("LedgerPageHost") as ContentControl)?.Content as Frame)?.Content as LedgerCreatePage;

    private static bool CreationDetached(LedgerCreatePage page) =>
        new[] { nameof(LedgerCreatePage.CreateRequested), nameof(LedgerCreatePage.RefreshRequested),
            nameof(LedgerCreatePage.LogoutRequested), nameof(LedgerCreatePage.CancelRequested) }
            .All(name => (typeof(LedgerCreatePage).GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)
                ?? throw new InvalidOperationException("作成Pageの操作通知がありません。")).GetValue(page) is null);

    private async Task StartLedgerAdditionFromListAsync(FrameworkElement root)
    {
        await InvokeAsync(() => Find<Button>(root, "AddLedgerButton"));
        await Wait(() => CreationScreen(root) is { IsLoaded: true });
    }

    private async Task OpenLedgerAdditionAsync(FrameworkElement root)
    {
        if (!Visible(root, "ManagementPage"))
        {
            await InvokeAsync(() => Find<Button>(root, "SettingsButton"));
            await Wait(() => Visible(root, "ManagementPage") && Equals(TransferRuntime("busy"), false));
            Find<NavigationView>(root, "ManagementNavigation").SelectedItem = Find<NavigationViewItem>(root, "LedgersNavigation");
            await Wait(() => ManagementVisible(root, "AddLedgerButton") && Equals(TransferRuntime("busy"), false));
        }
        await StartLedgerAdditionFromListAsync(root);
    }

    private async Task CheckLedgerCreationPage()
    {
        using (var fixture = new SyntheticConnection(saved: true) { HasPreviousLedger = true })
        {
            var root = await OpenSyntheticWindow(fixture, (_, initial) =>
                Check(CreationScreen(initial) is null && initial.FindName("LedgerCreatePage") is null && initial.FindName("NewLedgerName") is null,
                    "未訪問の作成Page・旧常駐Gridと内部入力をWindowに生成しない"));
            await StartSyntheticAsync();
            Check(CreationScreen(root) is null, "有効な前回家計簿を開く通常起動でも作成Pageは生成しない");
        }
        using (var fixture = new SyntheticConnection(saved: true))
        {
            var root = await OpenSyntheticWindow(fixture);
            await StartSyntheticAsync();
            await StartLedgerAdditionFromListAsync(root);
            var page = CreationScreen(root) ?? throw new InvalidOperationException("作成Pageがありません。");
            var name = Find<TextBox>(root, "NewLedgerName");
            var create = Find<Button>(root, "CreateLedgerButton");
            var refresh = Find<Button>(root, "RefreshLedgersButton");
            var logout = Find<Button>(root, "CreatePageLogoutButton");
            Check(!CreationDetached(page) && VisibleAncestors(Find<TextBlock>(root, "NoLedgersNotice")) &&
                VisibleAncestors(refresh) && VisibleAncestors(logout) && Find<Button>(root, "CancelLedgerCreation").Visibility == Visibility.Visible,
                "所属0件の追加Pageは案内・更新・ログアウトを表示し、空の一覧へ戻れる");
            await CheckCreationPresentation(root, page, name, create, refresh);
            await PasteSavedInput(name, "  保持する\r\n家計簿  ", "  保持する家計簿  ");
            await ActivateReceiptInputWindowAsync();
            await FocusTransferControl(name);
            await PressReceiptKey(0x0D);
            await Wait(() => ReferenceEquals(FocusManager.GetFocusedElement(root.XamlRoot), create));
            Check(fixture.Creations.Count == 0, "名前のEnterは作成ボタンへ移動するだけで送信しない");
            await PressReceiptKey(0x09, 0x10);
            await Wait(() => ReferenceEquals(FocusManager.GetFocusedElement(root.XamlRoot), name));
            await PressReceiptKey(0x09);
            await Wait(() => ReferenceEquals(FocusManager.GetFocusedElement(root.XamlRoot), create));
            await PressReceiptKey(0x09);
            await Wait(() => ReferenceEquals(FocusManager.GetFocusedElement(root.XamlRoot), Find<Button>(root, "CancelLedgerCreation")));
            await PressReceiptKey(0x09);
            await Wait(() => ReferenceEquals(FocusManager.GetFocusedElement(root.XamlRoot), refresh));
            await PressReceiptKey(0x09);
            await Wait(() => ReferenceEquals(FocusManager.GetFocusedElement(root.XamlRoot), logout));
            Check(fixture.Requests.Count == 3, "所属0件のTab順は名前・作成・キャンセル・更新・ログアウトで、移動だけでは通信しない");
            fixture.FailCreation = true;
            await InvokeAsync(() => create);
            await Wait(() => fixture.Creations.Count == 1 && Equals(TransferRuntime("busy"), false));
            using (var sent = JsonDocument.Parse(fixture.Creations[0]))
                Check(sent.RootElement.GetProperty("name").GetString() == "保持する家計簿", "実Ctrl+Vの全行を連結した家計簿名で作成を送信する");
            var draft = TransferRuntime("creationDraft");
            await InvokeAsync(() => refresh);
            await Wait(() => Equals(TransferRuntime("busy"), false));
            Check(ReferenceEquals(CreationScreen(root), page) && ReferenceEquals(Find<TextBox>(root, "NewLedgerName"), name) &&
                name.Text == "  保持する家計簿  " && ReferenceEquals(TransferRuntime("creationDraft"), draft) && !Find<InfoBar>(root, "ErrorNotice").IsOpen &&
                Find<TextBlock>(root, "MembershipResult").Visibility == Visibility.Visible,
                "所属確認後も0件なら同じPage・入力・同名再送要求を保ち、確認ボタン直下へ通常の結果を示す");
            var tokens = fixture.Tokens.Current;
            fixture.FailLedgerRead = true;
            await InvokeAsync(() => refresh);
            await Wait(() => Equals(TransferRuntime("busy"), false));
            Check(ReferenceEquals(CreationScreen(root), page) && name.Text == "  保持する家計簿  " &&
                Find<InfoBar>(root, "ErrorNotice").IsOpen && ReferenceEquals(tokens, fixture.Tokens.Current) &&
                Find<TextBlock>(root, "MembershipResult").Visibility == Visibility.Collapsed,
                "更新の通信失敗は共有エラーだけを表示し、名前・Page・保存認証を保持する");
            fixture.FailLedgerRead = false;
            fixture.LedgerReadGate = new(TaskCreationOptions.RunContinuationsAsynchronously);
            var reads = fixture.Requests.Count;
            await InvokeAsync(() => refresh);
            await Wait(() => fixture.Requests.Count == reads + 1);
            Check(!page.IsEnabled && !refresh.IsEnabled && Equals(TransferRuntime("busy"), true) &&
                Find<ProgressRing>(root, "BusyProgress") is { IsActive: true, Visibility: Visibility.Visible, Width: 24, Height: 24 } &&
                Find<TextBlock>(root, "MembershipResult").Visibility == Visibility.Collapsed && !All(page).OfType<ProgressRing>().Any(),
                "更新中は既存busyとPage.IsEnabledで入力と操作の二重実行を防ぐ");
            foreach (var operation in new[] { "RefreshLedgerMembership", "LogoutFromCreation" })
                typeof(MainWindow).GetMethod(operation, BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(window, [page, null]);
            typeof(MainWindow).GetMethod("CreateLedger", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(window, [page, "別の名前"]);
            Check(fixture.Requests.Count == reads + 1 && fixture.Creations.Count == 1,
                "処理中の更新・作成・ログアウトの通知が重なっても別の要求を開始しない");
            fixture.LedgerReadGate.SetResult(true);
            await Wait(() => Equals(TransferRuntime("busy"), false));
            fixture.LedgerReadGate = null;
            fixture.FailLogout = true;
            await InvokeAsync(() => logout);
            await Wait(() => Equals(TransferRuntime("busy"), false));
            Check(ReferenceEquals(CreationScreen(root), page) && page.IsEnabled && name.Text == "  保持する家計簿  " &&
                fixture.Tokens.Current is not null && Find<InfoBar>(root, "ErrorNotice").IsOpen,
                "ログアウト通信失敗でも同じ作成Page・入力・認証を保持し再操作できる");
            fixture.FailCreation = false;
            var before = fixture.Requests.Count;
            await InvokeAsync(() => create);
            await Wait(() => Visible(root, "LedgerChoicePage") && Equals(TransferRuntime("busy"), false));
            Check(fixture.Creations.Count == 2 && fixture.Creations[0] == fixture.Creations[1] && CreationDetached(page) && CreationScreen(root) is null &&
                fixture.Requests.Skip(before).SequenceEqual(new[] { "/ledgers" }) &&
                Find<ListView>(root, "LedgerChoices").SelectedItem is null && TransferRuntime("currentLedger") is null,
                "作成再試行はrequestIdを保持し、成功応答から未選択の一覧へ戻りPageを解放する");
        }
        using (var fixture = new SyntheticConnection(saved: true))
        {
            var root = await OpenSyntheticWindow(fixture);
            await StartSyntheticAsync();
            await StartLedgerAdditionFromListAsync(root);
            var name = Find<TextBox>(root, "NewLedgerName");
            name.Text = "結果未確認の家計簿";
            fixture.CreationStoreUnavailable = true;
            await InvokeAsync(() => Find<Button>(root, "CreateLedgerButton"));
            await Wait(() => fixture.Creations.Count == 1 && Equals(TransferRuntime("busy"), false));
            Check(!name.IsReadOnly && name.Text == "結果未確認の家計簿" && TransferRuntime("creationDraft") is null &&
                Find<InfoBar>(root, "ErrorNotice").Message.Contains("一時的に利用できません", StringComparison.Ordinal),
                "家計簿作成の初回の保存先503は入力を残し、編集と明示操作での登録を許可する");

            fixture.CreationStoreUnavailable = false;
            fixture.CreationFailure = HttpStatusCode.ServiceUnavailable;
            await InvokeAsync(() => Find<Button>(root, "CreateLedgerButton"));
            await Wait(() => fixture.Creations.Count == 2 && Equals(TransferRuntime("busy"), false));
            Check(name.IsReadOnly && Equals(Find<Button>(root, "CreateLedgerButton").Content, "再試行"),
                "結果不明中の名前は読み取り専用で、元の要求だけを明示再送する");

            fixture.CreationStoreUnavailable = true;
            await InvokeAsync(() => Find<Button>(root, "CreateLedgerButton"));
            await Wait(() => fixture.Creations.Count == 3 && Equals(TransferRuntime("busy"), false));
            Check(name.IsReadOnly && name.Text == "結果未確認の家計簿" && fixture.Creations[1] == fixture.Creations[2] &&
                Equals(Find<Button>(root, "CreateLedgerButton").Content, "再試行") &&
                Find<InfoBar>(root, "ErrorNotice").Message.Contains("作成結果は未確認", StringComparison.Ordinal),
                "家計簿作成の結果不明後の保存先503では同じID・本文を保持し、自動再送しない");

            fixture.CreationStoreUnavailable = false;
            fixture.CreationFailure = HttpStatusCode.NotFound;
            var before = fixture.Requests.Count;
            await InvokeAsync(() => Find<Button>(root, "CreateLedgerButton"));
            await Wait(() => fixture.Creations.Count == 4 && Equals(TransferRuntime("busy"), false));
            Check(fixture.Creations[2] == fixture.Creations[3] && name.IsReadOnly && TransferRuntime("creationDraft") is null &&
                fixture.Requests.Skip(before).SequenceEqual(new[] { "/ledgers", "/ledgers" }) &&
                Find<Button>(root, "CreateLedgerButton").Visibility == Visibility.Collapsed,
                "作成再送の404では個別GETを行わず所属一覧を1回取得し、名前を保持して旧要求を終了する");
            await InvokeAsync(() => Find<Button>(root, "CancelLedgerCreation"));
            await Wait(() => Visible(root, "LedgerChoicePage"));
        }
        using (var fixture = new SyntheticConnection(saved: true))
        {
            var root = await OpenSyntheticWindow(fixture);
            await StartSyntheticAsync();
            await StartLedgerAdditionFromListAsync(root);
            var page = CreationScreen(root);
            var name = Find<TextBox>(root, "NewLedgerName");
            name.Text = "送信前の家計簿名";
            fixture.RejectSession = true;
            await InvokeAsync(() => Find<Button>(root, "RefreshLedgersButton"));
            await Wait(() => Visible(root, "LoginPage") && Equals(TransferRuntime("busy"), false));
            Check(ReferenceEquals(CreationScreen(root), page) && !VisibleAncestors(name) && fixture.Creations.Count == 0,
                "作成要求がなくても、所属確認の401で同じ作成Pageを非表示で保持する");
            fixture.RejectSession = false;
            fixture.CompleteLogin = true;
            await InvokeAsync(() => Find<Button>(root, "LoginButton"));
            await Wait(() => VisibleAncestors(name) && Equals(TransferRuntime("busy"), false));
            Check(ReferenceEquals(CreationScreen(root), page) && name.Text == "送信前の家計簿名" && fixture.Creations.Count == 0,
                "同じ本人への再認証で未送信の作成入力を復元し、自動作成しない");
        }
        using (var fixture = new SyntheticConnection(saved: true) { CreationFailure = HttpStatusCode.RequestEntityTooLarge })
        {
            var root = await OpenSyntheticWindow(fixture);
            await StartSyntheticAsync();
            await StartLedgerAdditionFromListAsync(root);
            var name = Find<TextBox>(root, "NewLedgerName");
            var create = Find<Button>(root, "CreateLedgerButton");
            name.Text = "  ああ  ";
            await InvokeAsync(() => create);
            await Wait(() => fixture.Creations.Count == 1 && Equals(TransferRuntime("busy"), false));
            Check(!create.IsEnabled && !name.IsReadOnly && name.Text == "  ああ  " &&
                Find<InfoBar>(root, "ErrorNotice").Message.Contains("短く", StringComparison.Ordinal),
                "初回413は名前を保持し、作成ボタンを止める");
            name.Text = "いい";
            await ActivateReceiptInputWindowAsync();
            await FocusTransferControl(name);
            await PressReceiptKey(0x0D, 0x11);
            Check(!create.IsEnabled && fixture.Creations.Count == 1, "同じバイト数への変更とCtrl+Enterでは再送しない");
            name.Text = "A";
            await Wait(() => create.IsEnabled);
            fixture.CreationFailure = HttpStatusCode.UnsupportedMediaType;
            await PressReceiptKey(0x0D, 0x11);
            await Wait(() => fixture.Creations.Count == 2 && Equals(TransferRuntime("busy"), false));
            Check(!name.IsReadOnly && create.IsEnabled && TransferRuntime("creationDraft") is null &&
                Find<InfoBar>(root, "ErrorNotice").Message.Contains("形式", StringComparison.Ordinal),
                "容量を減らした明示操作で送信し、415では形式通知のみを表示する");
            fixture.CreationFailure = HttpStatusCode.BadGateway;
            await InvokeAsync(() => create);
            await Wait(() => fixture.Creations.Count == 3 && name.IsReadOnly && Equals(TransferRuntime("busy"), false));
            var draft = TransferRuntime("creationDraft");
            fixture.CreationFailure = HttpStatusCode.RequestEntityTooLarge;
            await InvokeAsync(() => create);
            await Wait(() => fixture.Creations.Count == 4 && Equals(TransferRuntime("busy"), false));
            Check(draft is not null && ReferenceEquals(draft, TransferRuntime("creationDraft")) &&
                fixture.Creations[2] == fixture.Creations[3] && name.IsReadOnly && !create.IsEnabled &&
                Find<InfoBar>(root, "ErrorNotice").Message.Contains("未確認", StringComparison.Ordinal),
                "作成結果不明後の413では元の要求を保持したまま同じ本文の再送を止める");
        }
        using (var fixture = new SyntheticConnection(saved: true) { CreationFailure = HttpStatusCode.NotFound })
        {
            var root = await OpenSyntheticWindow(fixture);
            await StartSyntheticAsync();
            await StartLedgerAdditionFromListAsync(root);
            var name = Find<TextBox>(root, "NewLedgerName");
            name.Text = "未確認の作成要求";
            var before = fixture.Requests.Count;
            await InvokeAsync(() => Find<Button>(root, "CreateLedgerButton"));
            await Wait(() => fixture.Creations.Count == 1 && Equals(TransferRuntime("busy"), false));
            var draft = TransferRuntime("creationDraft");
            Check(draft is not null && name.IsReadOnly && Equals(Find<Button>(root, "CreateLedgerButton").Content, "再試行") &&
                fixture.Requests.Skip(before).SequenceEqual(new[] { "/ledgers" }),
                "正規404でも初回作成の応答なら結果不明として元要求を保持する");
            fixture.MalformedLedgerNotFound = true;
            await InvokeAsync(() => Find<Button>(root, "CreateLedgerButton"));
            await Wait(() => fixture.Creations.Count == 2 && Equals(TransferRuntime("busy"), false));
            Check(ReferenceEquals(draft, TransferRuntime("creationDraft")) && name.Text == "未確認の作成要求" && name.IsReadOnly &&
                fixture.Creations[0] == fixture.Creations[1] && fixture.Requests.Skip(before).SequenceEqual(new[] { "/ledgers", "/ledgers" }),
                "再送時も不正404は元要求と入力を保持し所属一覧を自動取得しない");
            fixture.MalformedLedgerNotFound = false;
            fixture.ChoiceCount = 1;
            await InvokeAsync(() => Find<Button>(root, "CreateLedgerButton"));
            await Wait(() => fixture.Creations.Count == 3 && Equals(TransferRuntime("busy"), false));
            Check(name.Text == "未確認の作成要求" && name.IsReadOnly && TransferRuntime("creationDraft") is null &&
                fixture.Creations[1] == fixture.Creations[2] && Find<Button>(root, "CreateLedgerButton").Visibility == Visibility.Collapsed &&
                fixture.Requests.Skip(before).SequenceEqual(new[] { "/ledgers", "/ledgers", "/ledgers", "/ledgers" }),
                "正規再送404だけで要求を終了し所属一覧を1回確認する");
        }
        foreach (var (terminalStatus, wasUnknown) in new[] {
            (HttpStatusCode.NotFound, true), (HttpStatusCode.UnprocessableEntity, true), (HttpStatusCode.UnprocessableEntity, false) })
        {
            using var fixture = new SyntheticConnection(saved: true);
            var root = await OpenSyntheticWindow(fixture);
            await StartSyntheticAsync();
            await StartLedgerAdditionFromListAsync(root);
            var page = CreationScreen(root);
            var name = Find<TextBox>(root, "NewLedgerName");
            name.Text = "終了済みの作成要求";
            if (wasUnknown)
            {
                fixture.CreationFailure = HttpStatusCode.ServiceUnavailable;
                await InvokeAsync(() => Find<Button>(root, "CreateLedgerButton"));
                await Wait(() => fixture.Creations.Count == 1 && Equals(TransferRuntime("busy"), false));
            }
            fixture.CreationFailure = terminalStatus;
            fixture.RejectMembershipAfterRemoval = true;
            var beforeTerminal = fixture.Requests.Count;
            await InvokeAsync(() => Find<Button>(root, "CreateLedgerButton"));
            if (terminalStatus == HttpStatusCode.UnprocessableEntity)
            {
                var attempts = wasUnknown ? 2 : 1;
                await Wait(() => fixture.Creations.Count == attempts && Equals(TransferRuntime("busy"), false));
                var notice = Find<InfoBar>(root, "ErrorNotice");
                Check(!Visible(root, "LoginPage") && notice.ActionButton is null &&
                    name.IsReadOnly && name.Text == "終了済みの作成要求" &&
                    Find<Button>(root, "CreateLedgerButton").Visibility == Visibility.Collapsed &&
                    notice.Message.Contains(wasUnknown ? "結果を確認できません" : "内容が一致しません", StringComparison.Ordinal) &&
                    fixture.Requests.Skip(beforeTerminal).SequenceEqual(new[] { "/ledgers" }),
                    "422は初回と結果不明後を区別して入力を保持し、書込を終了して所属一覧を取得しない");
                if (wasUnknown)
                    Check(fixture.Creations[0] == fixture.Creations[1], "422までの明示再送は元の要求IDと本文を維持する");
                await (Task)typeof(MainWindow).GetMethod("CreateLedgerAsync", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(window, [name.Text])!;
                Check(fixture.Creations.Count == attempts, "終了したPageから再び送信できない");
                var oldRequest = JsonDocument.Parse(fixture.Creations[0]);
                using (oldRequest)
                {
                    var oldId = oldRequest.RootElement.GetProperty("requestId").GetGuid();
                    var startNew = Find<Button>(root, "CancelLedgerCreation");
                    Check(Equals(startNew.Content, "新しい家計簿を作成"), "所属0件でも新しい作成操作へ明示的に進める");
                    fixture.RejectMembershipAfterRemoval = false;
                    await InvokeAsync(() => startNew);
                    await Wait(() => CreationScreen(root) is { IsLoaded: true } current && !ReferenceEquals(current, page));
                    var next = Find<TextBox>(root, "NewLedgerName");
                    Check(CreationDetached(page!) && next.Text.Length == 0 && !next.IsReadOnly &&
                        fixture.Creations.Count == attempts && TransferRuntime("creationDraft") is null, "新規作成を明示すると旧Pageを解放し、未送信の空の入力から開始する");
                    fixture.CreationFailure = null;
                    next.Text = "終了済みの作成要求";
                    await InvokeAsync(() => Find<Button>(root, "CreateLedgerButton"));
                    await Wait(() => Visible(root, "LedgerChoicePage") && Equals(TransferRuntime("busy"), false));
                    using var sent = JsonDocument.Parse(fixture.Creations.Last());
                    Check(fixture.Creations.Count == attempts + 1 && sent.RootElement.GetProperty("requestId").GetGuid() != oldId,
                        "明示的な新規作成の送信時だけ新しい要求IDを生成する");
                }
                continue;
            }

            await Wait(() => Visible(root, "LoginPage") && Equals(TransferRuntime("busy"), false));
            fixture.RejectMembershipAfterRemoval = fixture.RejectAuthentication = false;
            fixture.CompleteLogin = true;
            fixture.ChoiceCount = 1;
            var beforeLogin = fixture.Requests.Count;
            await InvokeAsync(() => Find<Button>(root, "LoginButton"));
            await Wait(() => VisibleAncestors(name) && Equals(TransferRuntime("busy"), false));
            Check(ReferenceEquals(CreationScreen(root), page) && name.IsReadOnly &&
                Find<Button>(root, "CreateLedgerButton").Visibility == Visibility.Collapsed &&
                !fixture.Requests.Skip(beforeLogin).Any(path => path.StartsWith("/ledgers", StringComparison.Ordinal)),
                "再送404後の401からは再送終了状態に戻り、所属一覧の取得も明示操作まで行わない");
            var beforeRetry = fixture.Requests.Count;
            await InvokeAsync(() => (Button)Find<InfoBar>(root, "ErrorNotice").ActionButton);
            await Wait(() => fixture.Requests.Count > beforeRetry && Equals(TransferRuntime("busy"), false));
            Check(fixture.Requests.Skip(beforeRetry).SequenceEqual(new[] { "/ledgers" }) &&
                fixture.Creations.Count == 2 && fixture.Creations[0] == fixture.Creations[1] &&
                Find<InfoBar>(root, "ErrorNotice").ActionButton is null && TransferRuntime("creationDraft") is null,
                "再認証後の明示再試行は所属一覧GETだけを行い、終了済みの作成要求を復活させない");
        }
        foreach (var (count, previous) in new[] { (1, false), (2, false), (1, true) })
        {
            using var fixture = new SyntheticConnection(saved: true);
            var root = await OpenSyntheticWindow(fixture);
            await StartSyntheticAsync();
            await StartLedgerAdditionFromListAsync(root);
            var page = CreationScreen(root) ?? throw new InvalidOperationException("作成Pageがありません。");
            Find<TextBox>(root, "NewLedgerName").Text = "更新前の入力";
            fixture.ChoiceCount = count;
            fixture.HasPreviousLedger = previous;
            var reads = fixture.Requests.Count;
            await InvokeAsync(() => Find<Button>(root, "RefreshLedgersButton"));
            await Wait(() => Visible(root, "LedgerChoicePage") && Equals(TransferRuntime("busy"), false));
            Check(CreationScreen(root) is null && CreationDetached(page) &&
                Find<ListView>(root, "LedgerChoices").Items.Count == count &&
                fixture.Requests.Skip(reads).SequenceEqual(new[] { "/ledgers" }),
                $"更新後の所属{count}件・最終家計簿{previous}でも一覧GETだけで未選択の一覧へ戻る");
        }
        using (var fixture = new SyntheticConnection(saved: true))
        {
            var root = await OpenSyntheticWindow(fixture);
            await StartSyntheticAsync();
            await StartLedgerAdditionFromListAsync(root);
            var page = CreationScreen(root) ?? throw new InvalidOperationException("作成Pageがありません。");
            await InvokeAsync(() => Find<Button>(root, "CreatePageLogoutButton"));
            await Wait(() => Visible(root, "LoginPage") && Equals(TransferRuntime("busy"), false));
            Check(fixture.Tokens.Current is null && CreationDetached(page) && CreationScreen(root) is null,
                "所属0件のログアウト成功は既存の認証情報削除とログイン遷移を使い、作成Pageを解放する");
        }
        using (var fixture = new SyntheticConnection(saved: true) { HasPreviousLedger = true, ChoiceCount = 1 })
        {
            var root = await OpenSyntheticWindow(fixture);
            await StartSyntheticAsync();
            var ledger = TransferRuntime("currentLedger");
            await OpenLedgerAdditionAsync(root);
            var first = CreationScreen(root) ?? throw new InvalidOperationException("追加Pageがありません。");
            Check(Find<TextBlock>(root, "PageTitle").Text == "家計簿の作成" &&
                Find<StackPanel>(root, "InvitationSection").Visibility == Visibility.Collapsed &&
                Find<Border>(root, "InvitationDivider").Visibility == Visibility.Collapsed &&
                Find<Border>(root, "LogoutDivider").Visibility == Visibility.Collapsed &&
                Find<TextBlock>(root, "NoLedgersNotice").Visibility == Visibility.Collapsed &&
                Find<Button>(root, "RefreshLedgersButton").Visibility == Visibility.Collapsed &&
                Find<Button>(root, "CreatePageLogoutButton").Visibility == Visibility.Collapsed && VisibleAncestors(Find<Button>(root, "CancelLedgerCreation")),
                "後からの追加は同じPage型を使い、案内・更新・ログアウトを隠してキャンセルを表示する");
            Find<TextBox>(root, "NewLedgerName").Text = "追加を取消";
            await InvokeAsync(() => Find<Button>(root, "CancelLedgerCreation"));
            await Wait(() => ManagementVisible(root, "AddLedgerButton"));
            Check(CreationDetached(first) && CreationScreen(root) is null && Equals(TransferRuntime("currentLedger"), ledger),
                "追加キャンセルは元の家計簿へ戻り、4通知とPage参照を解放する");
            await OpenLedgerAdditionAsync(root);
            var second = CreationScreen(root) ?? throw new InvalidOperationException("再訪Pageがありません。");
            var name = Find<TextBox>(root, "NewLedgerName");
            Check(!ReferenceEquals(first, second) && name.Text.Length == 0 && !CreationDetached(second),
                "作成Pageの通常再訪は新しい入力と4通知で開始する");
            name.Text = "追加の家計簿";
            fixture.CreationFailure = HttpStatusCode.UnprocessableEntity;
            await InvokeAsync(() => Find<Button>(root, "CreateLedgerButton"));
            await Wait(() => fixture.Creations.Count == 1 && Equals(TransferRuntime("busy"), false));
            Check(name.IsReadOnly && name.Text == "追加の家計簿" &&
                Equals(Find<Button>(root, "CancelLedgerCreation").Content, "閉じる"), "所属ありの初回422でも入力を保持して終了する");
            await InvokeAsync(() => Find<Button>(root, "CancelLedgerCreation"));
            await Wait(() => Visible(root, "HomePage"));
            Check(CreationDetached(second) && Equals(TransferRuntime("currentLedger"), ledger),
                "終了済みの作成Pageを閉じると元家計簿へ戻る");
            await OpenLedgerAdditionAsync(root);
            var fresh = CreationScreen(root) ?? throw new InvalidOperationException("新規追加Pageがありません。");
            name = Find<TextBox>(root, "NewLedgerName");
            Check(name.Text.Length == 0 && fixture.Creations.Count == 1, "新たな追加操作では空の入力から始まり未送信");
            fixture.CreationFailure = null;
            name.Text = "追加の家計簿";
            await ActivateReceiptInputWindowAsync();
            await FocusTransferControl(name);
            var before = fixture.Requests.Count;
            await PressReceiptKey(0x0D, 0x11);
            await Wait(() => ManagementVisible(root, "AddLedgerButton") && Equals(TransferRuntime("busy"), false));
            using var oldRequest = JsonDocument.Parse(fixture.Creations[0]);
            using var newRequest = JsonDocument.Parse(fixture.Creations[1]);
            Check(fixture.Creations.Count == 2 && CreationDetached(fresh) &&
                Equals(TransferRuntime("currentLedger"), ledger) && Find<ListView>(root, "LedgerChoices").Items.Count == 2 &&
                Find<ListView>(root, "LedgerChoices").SelectedItem is null &&
                fixture.Requests.Skip(before).SequenceEqual(new[] { "/ledgers" }) &&
                oldRequest.RootElement.GetProperty("requestId").GetGuid() != newRequest.RootElement.GetProperty("requestId").GetGuid(),
                "Ctrl+Enterは新しい要求IDで作成し、開いている家計簿を維持して一覧だけを置き換える");
        }
        foreach (var closing in new[] { false, true })
        {
            using var fixture = new SyntheticConnection(saved: true) { IgnoreConnectionCancellation = true };
            var root = await OpenSyntheticWindow(fixture);
            await StartSyntheticAsync();
            await StartLedgerAdditionFromListAsync(root);
            var current = window ?? throw new InvalidOperationException("Windowがありません。");
            var page = CreationScreen(root) ?? throw new InvalidOperationException("作成Pageがありません。");
            var host = Find<ContentControl>(root, "LedgerPageHost");
            fixture.LedgerReadGate = new(TaskCreationOptions.RunContinuationsAsynchronously);
            var reads = fixture.Requests.Count;
            await InvokeAsync(() => Find<Button>(root, "RefreshLedgersButton"));
            await Wait(() => fixture.Requests.Count == reads + 1);
            Check(Equals(TransferRuntime("busy"), true), "遅延した一覧GETの応答前に画面を離れる");
            using var next = new SyntheticConnection();
            if (closing)
                await OpenSyntheticWindow(next);
            else
                typeof(MainWindow).GetMethod("OpenConnectionSetup", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(window, []);
            fixture.LedgerReadGate.SetResult(true);
            var busyField = typeof(MainWindow).GetField("busy", BindingFlags.NonPublic | BindingFlags.Instance)!;
            await Wait(() => Equals(busyField.GetValue(current), false));
            Check(CreationDetached(page) && (closing ? host.Content is null : ConnectionSetupVisible(root) && !Find<InfoBar>(root, "ErrorNotice").IsOpen),
                "更新中のPage離脱/Window終了は購読とFrameを解放し、遅い応答で新画面を上書きしない");
        }
    }
}
