using System.Net;
using System.Reflection;
using System.Text.Json;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Monetail.WinUI.Views.Ledgers;

namespace Monetail.WinUI.Smoke;

public partial class App
{
    private LedgerCreateDialog? CreationScreen() => window is null ? null : LedgerDialog<LedgerCreateDialog>();

    private bool CreationClosed() => CreationScreen() is null && TransferRuntime("departingCreation") is Task { IsCompleted: true };

    private LedgerCreateDialog CreationDialog() =>
        CreationScreen() ?? throw new InvalidOperationException("作成ダイアログがありません。");

    private Task WaitForCreationAsync() => Wait(() => CreationScreen() is { } dialog && DialogInputReady(dialog) &&
        All(dialog).OfType<Button>().Any(button => button.IsLoaded && Equals(button.Content, dialog.CloseButtonText)) &&
        Equals(TransferRuntime("busy"), false));

    private async Task StartLedgerAdditionFromListAsync(FrameworkElement root)
    {
        await InvokeAsync(() => Find<Button>(root, "AddLedgerButton"));
        await WaitForCreationAsync();
        ObserveDialog(CreationDialog());
    }

    private Button CreateButton() => All(CreationDialog()).OfType<Button>().First(button => button.Name == "PrimaryButton");
    private Button CloseCreationButton() => LedgerSwitchFooter(CreationDialog(), false);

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

    private async Task CheckLedgerCreationDialog()
    {
        await CheckTerminalCreationListFailureAsync();
        await CheckLedgerLossWhileCreationClosesAsync();
        await CheckNarrowCreationAsync(fromManagement: false);
        await CheckNarrowCreationAsync(fromManagement: true);
        using (var fixture = new SyntheticConnection(saved: true) { HasPreviousLedger = true })
        {
            var root = await OpenSyntheticWindow(fixture, (_, initial) =>
                Check(initial.FindName("LedgerPageHost") is null && initial.FindName("NewLedgerName") is null,
                    "未訪問の作成ダイアログ・旧常駐Gridと内部入力をWindowに生成しない"));
            await StartSyntheticAsync();
            Check(CreationScreen() is null, "有効な前回家計簿を開く通常起動でも作成ダイアログは生成しない");
        }
        using (var fixture = new SyntheticConnection(saved: true))
        {
            var root = await OpenSyntheticWindow(fixture);
            await StartSyntheticAsync();
            await StartLedgerAdditionFromListAsync(root);
            var page = CreationScreen() ?? throw new InvalidOperationException("作成ダイアログがありません。");
            var name = Find<TextBox>(CreationDialog(), "NewLedgerName");
            var create = CreateButton();
            Check(Visible(root, "LedgerChoicePage") && Find<Button>(root, "RefreshLedgerListButton").IsLoaded &&
                Find<Button>(root, "LogoutLedgerListButton").IsLoaded,
                "起動時の共用一覧を背後に残し、一覧更新とログアウトは一覧に置く");
            await CheckCreationPresentation(root, page, name, create);
            await PasteSavedInput(name, "  保持する\r\n家計簿  ", "  保持する家計簿  ");
            await ActivateReceiptInputWindowAsync();
            await FocusTransferControl(name);
            await PressReceiptKey(0x0D);
            await Wait(() => FocusManager.GetFocusedElement(root.XamlRoot) is Button focused &&
                (ReferenceEquals(focused, CreateButton()) || ReferenceEquals(focused, CloseCreationButton())));
            Check(fixture.Creations.Count == 0, "名前のEnterはダイアログ内でフォーカスを移動するだけで送信しない");
            await FocusTransferControl(name);
            Check(name.Text == "  保持する家計簿  ", "Enter移動と入力欄の再フォーカスで貼り付けた名前を保持する");
            fixture.FailCreation = true;
            await PressReceiptKey(0x0D, 0x11);
            await Wait(() => name.IsReadOnly && Equals(TransferRuntime("busy"), false));
            using (var sent = JsonDocument.Parse(fixture.Creations[0]))
                Check(sent.RootElement.GetProperty("name").GetString() == "保持する家計簿",
                    "Ctrl+Enterで貼り付けた家計簿名を正規化して送信する");
            Check(page.PrimaryButtonText == "再試行" && page.CloseButtonText == "結果未確認のまま閉じる",
                "結果不明の操作は標準フッターに表示する");
            fixture.FailCreation = false;
            var before = fixture.Requests.Count;
            await InvokeAsync(CreateButton);
            await Wait(() => CreationClosed() && Equals(TransferRuntime("busy"), false));
            Check(fixture.Creations.Count == 2 && fixture.Creations[0] == fixture.Creations[1] &&
                fixture.Requests.Skip(before).SequenceEqual(new[] { "/ledgers" }) &&
                Find<ListView>(root, "LedgerChoices").SelectedItem is null && TransferRuntime("currentLedger") is null,
                "作成再試行はrequestIdを保持し、成功応答から未選択の一覧に戻る");
        }
        using (var fixture = new SyntheticConnection(saved: true))
        {
            var root = await OpenSyntheticWindow(fixture);
            await StartSyntheticAsync();
            await StartLedgerAdditionFromListAsync(root);
            var name = Find<TextBox>(CreationDialog(), "NewLedgerName");
            name.Text = "結果未確認の家計簿";
            fixture.CreationStoreUnavailable = true;
            await InvokeAsync(CreateButton);
            await Wait(() => fixture.Creations.Count == 1 && Equals(TransferRuntime("busy"), false));
            Check(!name.IsReadOnly && name.Text == "結果未確認の家計簿" && CreationDraft() is null &&
                Find<InfoBar>(CreationDialog(), "CreationNotice").Message.Contains("一時的に利用できません", StringComparison.Ordinal),
                "家計簿作成の初回の保存先503は入力を残し、編集と明示操作での登録を許可する");

            fixture.CreationStoreUnavailable = false;
            fixture.CreationFailure = HttpStatusCode.ServiceUnavailable;
            await InvokeAsync(CreateButton);
            await Wait(() => fixture.Creations.Count == 2 && Equals(TransferRuntime("busy"), false));
            Check(name.IsReadOnly && Equals(CreateButton().Content, "再試行"),
                "結果不明中の名前は読み取り専用で、元の要求だけを明示再送する");

            fixture.CreationStoreUnavailable = true;
            await InvokeAsync(CreateButton);
            await Wait(() => fixture.Creations.Count == 3 && Equals(TransferRuntime("busy"), false));
            Check(name.IsReadOnly && name.Text == "結果未確認の家計簿" && fixture.Creations[1] == fixture.Creations[2] &&
                Equals(CreateButton().Content, "再試行") &&
                Find<InfoBar>(CreationDialog(), "CreationNotice").Message.Contains("作成結果は未確認", StringComparison.Ordinal),
                "家計簿作成の結果不明後の保存先503では同じID・本文を保持し、自動再送しない");

            fixture.CreationStoreUnavailable = false;
            fixture.CreationFailure = HttpStatusCode.NotFound;
            var before = fixture.Requests.Count;
            await InvokeAsync(CreateButton);
            await Wait(() => fixture.Creations.Count == 4 && Equals(TransferRuntime("busy"), false));
            Check(fixture.Creations[2] == fixture.Creations[3] && name.IsReadOnly && CreationDraft() is null &&
                fixture.Requests.Skip(before).SequenceEqual(new[] { "/ledgers", "/ledgers" }) &&
                CreationDialog().PrimaryButtonText.Length == 0,
                "作成再送の404では個別GETを行わず所属一覧を1回取得し、名前を保持して旧要求を終了する");
            await InvokeAsync(CloseCreationButton);
            await Wait(() => CreationClosed() && Visible(root, "LedgerChoicePage"));
        }
        foreach (var (differentAccount, changeEndpoint) in new[] { (false, false), (true, false), (false, true) })
        {
            using var fixture = new SyntheticConnection(saved: true);
            var root = await OpenSyntheticWindow(fixture);
            await StartSyntheticAsync();
            await StartLedgerAdditionFromListAsync(root);
            var old = CreationDialog();
            var name = Find<TextBox>(old, "NewLedgerName");
            name.Text = "401で保持する家計簿名";
            await FocusTransferControl(name);
            name.Select(3, 4);
            fixture.RejectSession = true;
            await PressReceiptKey(0x0D, 0x11);
            await Wait(() => Visible(root, "LoginPage") && CreationClosed() && Equals(TransferRuntime("busy"), false));
            Check(fixture.Creations.Count == 0, "確定401で送信を止め、ログインへ移動する");
            fixture.RejectSession = false;
            fixture.CompleteLogin = true;
            if (differentAccount)
                fixture.AccountId = Guid.NewGuid();
            var before = fixture.Requests.Count;
            if (changeEndpoint)
            {
                fixture.Settings.Save(Monetail.Windows.Authentication.ApiEndpoint.Parse("https://other.example.test/"));
                fixture.Tokens.Current = new("synthetic-access", "synthetic-refresh", DateTimeOffset.UtcNow.AddMinutes(10));
                await StartSyntheticAsync(reloadSettings: true);
            }
            else
                await InvokeAsync(() => Find<Button>(root, "LoginButton"));
            if (differentAccount || changeEndpoint)
            {
                await Wait(() => Visible(root, "LedgerChoicePage") && Equals(TransferRuntime("busy"), false));
                Check(CreationScreen() is null && CreationDraft() is null && fixture.Creations.Count == 0,
                    "本人または接続先が変わったときに旧ダイアログや作成要求を引き継がない");
                await StartLedgerAdditionFromListAsync(root);
                Check(Find<TextBox>(CreationDialog(), "NewLedgerName").Text.Length == 0,
                    "新しい認証コンテキストの明示追加は空欄から開始する");
                continue;
            }
            await WaitForCreationAsync();
            var restored = Find<TextBox>(CreationDialog(), "NewLedgerName");
            Check(!ReferenceEquals(CreationDialog(), old) && restored.Text == "401で保持する家計簿名",
                "認証復帰で新しいダイアログへ入力を戻す");
            try
            {
                await Wait(() => restored.SelectionStart == 3 && restored.SelectionLength == 4);
            }
            catch (OperationCanceledException error)
            {
                throw new InvalidOperationException(
                    $"選択範囲を復元できません。開始={restored.SelectionStart}、長さ={restored.SelectionLength}", error);
            }
            Check(true, "認証復帰で入力の選択範囲を復元する");
            Check(fixture.Creations.Count == 0 && !fixture.Requests.Skip(before).Contains("/ledgers"),
                "認証復帰で作成も所属確認も自動実行しない");
        }
        using (var fixture = new SyntheticConnection(saved: true) { CreationFailure = HttpStatusCode.RequestEntityTooLarge })
        {
            var root = await OpenSyntheticWindow(fixture);
            await StartSyntheticAsync();
            await StartLedgerAdditionFromListAsync(root);
            var name = Find<TextBox>(CreationDialog(), "NewLedgerName");
            var create = CreateButton();
            name.Text = "  ああ  ";
            await InvokeAsync(() => create);
            await Wait(() => fixture.Creations.Count == 1 && Equals(TransferRuntime("busy"), false));
            Check(!create.IsEnabled && !name.IsReadOnly && name.Text == "  ああ  " &&
                Find<InfoBar>(CreationDialog(), "CreationNotice").Message.Contains("短く", StringComparison.Ordinal),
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
            Check(!name.IsReadOnly && create.IsEnabled && CreationDraft() is null &&
                Find<InfoBar>(CreationDialog(), "CreationNotice").Message.Contains("形式", StringComparison.Ordinal),
                "容量を減らした明示操作で送信し、415では形式通知のみを表示する");
            fixture.CreationFailure = HttpStatusCode.BadGateway;
            await InvokeAsync(() => create);
            await Wait(() => fixture.Creations.Count == 3 && name.IsReadOnly && Equals(TransferRuntime("busy"), false));
            var draft = CreationDraft();
            fixture.CreationFailure = HttpStatusCode.RequestEntityTooLarge;
            await InvokeAsync(() => create);
            await Wait(() => fixture.Creations.Count == 4 && Equals(TransferRuntime("busy"), false));
            Check(draft is not null && ReferenceEquals(draft, CreationDraft()) &&
                fixture.Creations[2] == fixture.Creations[3] && name.IsReadOnly && !create.IsEnabled &&
                Find<InfoBar>(CreationDialog(), "CreationNotice").Message.Contains("未確認", StringComparison.Ordinal),
                "作成結果不明後の413では元の要求を保持したまま同じ本文の再送を止める");
        }
        using (var fixture = new SyntheticConnection(saved: true) { CreationFailure = HttpStatusCode.NotFound })
        {
            var root = await OpenSyntheticWindow(fixture);
            await StartSyntheticAsync();
            await StartLedgerAdditionFromListAsync(root);
            var name = Find<TextBox>(CreationDialog(), "NewLedgerName");
            name.Text = "未確認の作成要求";
            var before = fixture.Requests.Count;
            await InvokeAsync(CreateButton);
            await Wait(() => fixture.Creations.Count == 1 && Equals(TransferRuntime("busy"), false));
            var draft = CreationDraft();
            Check(draft is not null && name.IsReadOnly && Equals(CreateButton().Content, "再試行") &&
                fixture.Requests.Skip(before).SequenceEqual(new[] { "/ledgers" }),
                "正規404でも初回作成の応答なら結果不明として元要求を保持する");
            fixture.MalformedLedgerNotFound = true;
            await InvokeAsync(CreateButton);
            await Wait(() => fixture.Creations.Count == 2 && Equals(TransferRuntime("busy"), false));
            Check(ReferenceEquals(draft, CreationDraft()) && name.Text == "未確認の作成要求" && name.IsReadOnly &&
                fixture.Creations[0] == fixture.Creations[1] && fixture.Requests.Skip(before).SequenceEqual(new[] { "/ledgers", "/ledgers" }),
                "再送時も不正404は元要求と入力を保持し所属一覧を自動取得しない");
            fixture.MalformedLedgerNotFound = false;
            fixture.ChoiceCount = 1;
            await InvokeAsync(CreateButton);
            await Wait(() => fixture.Creations.Count == 3 && Equals(TransferRuntime("busy"), false));
            Check(name.Text == "未確認の作成要求" && name.IsReadOnly && CreationDraft() is null &&
                fixture.Creations[1] == fixture.Creations[2] && CreationDialog().PrimaryButtonText.Length == 0 &&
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
            var page = CreationScreen();
            var name = Find<TextBox>(CreationDialog(), "NewLedgerName");
            name.Text = "終了済みの作成要求";
            if (wasUnknown)
            {
                fixture.CreationFailure = HttpStatusCode.ServiceUnavailable;
                await InvokeAsync(CreateButton);
                await Wait(() => fixture.Creations.Count == 1 && Equals(TransferRuntime("busy"), false));
            }
            fixture.CreationFailure = terminalStatus;
            fixture.RejectMembershipAfterRemoval = true;
            var beforeTerminal = fixture.Requests.Count;
            await InvokeAsync(CreateButton);
            if (terminalStatus == HttpStatusCode.UnprocessableEntity)
            {
                var attempts = wasUnknown ? 2 : 1;
                await Wait(() => fixture.Creations.Count == attempts && Equals(TransferRuntime("busy"), false));
                var notice = Find<InfoBar>(CreationDialog(), "CreationNotice");
                Check(!Visible(root, "LoginPage") && Find<Button>(CreationDialog(), "RetryMembership").Visibility == Visibility.Collapsed &&
                    name.IsReadOnly && name.Text == "終了済みの作成要求" &&
                    CreationDialog().PrimaryButtonText == "新しい家計簿を作成" &&
                    notice.Message.Contains(wasUnknown ? "結果を確認できません" : "内容が一致しません", StringComparison.Ordinal) &&
                    fixture.Requests.Skip(beforeTerminal).SequenceEqual(new[] { "/ledgers" }),
                    "422は初回と結果不明後を区別して入力を保持し、書込を終了して所属一覧を取得しない");
                if (wasUnknown)
                    Check(fixture.Creations[0] == fixture.Creations[1], "422までの明示再送は元の要求IDと本文を維持する");
                var oldRequest = JsonDocument.Parse(fixture.Creations[0]);
                using (oldRequest)
                {
                    var oldId = oldRequest.RootElement.GetProperty("requestId").GetGuid();
                    var startNew = CreateButton();
                    Check(Equals(startNew.Content, "新しい家計簿を作成"), "所属0件でも新しい作成操作へ明示的に進める");
                    fixture.RejectMembershipAfterRemoval = false;
                    await InvokeAsync(() => startNew);
                    await Wait(() => !ReferenceEquals(CreationScreen(), page));
                    await WaitForCreationAsync();
                    var next = Find<TextBox>(CreationDialog(), "NewLedgerName");
                    Check(next.Text.Length == 0 && !next.IsReadOnly &&
                        fixture.Creations.Count == attempts && CreationDraft() is null, "新規作成を明示すると旧ダイアログを解放し、未送信の空の入力から開始する");
                    fixture.CreationFailure = null;
                    next.Text = "終了済みの作成要求";
                    await InvokeAsync(CreateButton);
                    await Wait(() => CreationClosed() && Visible(root, "LedgerChoicePage") && Equals(TransferRuntime("busy"), false));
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
            await WaitForCreationAsync();
            Check(!ReferenceEquals(CreationScreen(), page) && Find<TextBox>(CreationDialog(), "NewLedgerName").IsReadOnly &&
                CreationDialog().PrimaryButtonText.Length == 0 &&
                !Find<Button>(root, "LedgerOrderButton").IsEnabled &&
                !fixture.Requests.Skip(beforeLogin).Any(path => path.StartsWith("/ledgers", StringComparison.Ordinal)),
                "再送404後の401からは再送終了状態に戻り、所属一覧の取得も明示操作まで行わない");
            var beforeRetry = fixture.Requests.Count;
            await InvokeAsync(() => Find<Button>(CreationDialog(), "RetryMembership"));
            await Wait(() => fixture.Requests.Count > beforeRetry && Equals(TransferRuntime("busy"), false));
            Check(fixture.Requests.Skip(beforeRetry).SequenceEqual(new[] { "/ledgers" }) &&
                fixture.Creations.Count == 2 && fixture.Creations[0] == fixture.Creations[1] &&
                Find<Button>(CreationDialog(), "RetryMembership").Visibility == Visibility.Collapsed && CreationDraft() is null,
                "再認証後の明示再試行は所属一覧GETだけを行い、終了済みの作成要求を復活させない");
        }
        foreach (var (count, previous) in new[] { (1, false), (2, false), (1, true) })
        {
            using var fixture = new SyntheticConnection(saved: true);
            var root = await OpenSyntheticWindow(fixture);
            await StartSyntheticAsync();
            await StartLedgerAdditionFromListAsync(root);
            Find<TextBox>(CreationDialog(), "NewLedgerName").Text = "更新前の入力";
            await InvokeAsync(CloseCreationButton);
            await Wait(CreationClosed);
            fixture.ChoiceCount = count;
            fixture.HasPreviousLedger = previous;
            var reads = fixture.Requests.Count;
            await InvokeAsync(() => Find<Button>(root, "RefreshLedgerListButton"));
            await Wait(() => Find<ListView>(root, "LedgerChoices").Items.Count == count && Equals(TransferRuntime("busy"), false));
            Check(Find<ListView>(root, "LedgerChoices").SelectedItem is null &&
                fixture.Requests.Skip(reads).SequenceEqual(new[] { "/ledgers" }),
                $"所属{count}件・最終家計簿{previous}でも一覧更新で自動オープンしない");
        }
        using (var fixture = new SyntheticConnection(saved: true))
        {
            var root = await OpenSyntheticWindow(fixture);
            await StartSyntheticAsync();
            await StartLedgerAdditionFromListAsync(root);
            var name = Find<TextBox>(CreationDialog(), "NewLedgerName");
            name.Text = "破棄する保留要求";
            fixture.FailCreation = true;
            await InvokeAsync(CreateButton);
            await Wait(() => CreationDialog().CloseButtonText == "結果未確認のまま閉じる" && Equals(TransferRuntime("busy"), false));
            Check(ReferenceEquals(FocusManager.GetFocusedElement(root.XamlRoot), name),
                "結果不明の通知後もフォーカスをダイアログ内に戻す");
            await PressReceiptKey(0x1B);
            await Wait(CreationClosed);
            Check(CreationDraft() is null && fixture.Creations.Count == 1, "Escで保留要求を破棄し、確認や通信を追加しない");
            await InvokeAsync(() => Find<Button>(root, "LogoutLedgerListButton"));
            await Wait(() => Visible(root, "LoginPage") && Equals(TransferRuntime("busy"), false));
            Check(fixture.Tokens.Current is null, "所属0件でも一覧からログアウトできる");
        }
        using (var fixture = new SyntheticConnection(saved: true) { HasPreviousLedger = true, ChoiceCount = 1 })
        {
            var root = await OpenSyntheticWindow(fixture);
            await StartSyntheticAsync();
            var ledger = TransferRuntime("currentLedger");
            await OpenLedgerAdditionAsync(root);
            var first = CreationScreen() ?? throw new InvalidOperationException("追加ダイアログがありません。");
            Check(Equals(first.Title, "家計簿の作成") && ManagementVisible(root, "AddLedgerButton"),
                "管理画面でも同じ作成ダイアログを一覧に重ねる");
            Find<TextBox>(CreationDialog(), "NewLedgerName").Text = "追加を取消";
            await InvokeAsync(CloseCreationButton);
            await Wait(() => CreationClosed() && ManagementVisible(root, "AddLedgerButton"));
            Check(CreationScreen() is null && Equals(TransferRuntime("currentLedger"), ledger),
                "追加キャンセルは元の家計簿へ戻り、ダイアログ参照を解放する");
            await OpenLedgerAdditionAsync(root);
            var second = CreationScreen() ?? throw new InvalidOperationException("再訪ダイアログがありません。");
            var name = Find<TextBox>(CreationDialog(), "NewLedgerName");
            Check(!ReferenceEquals(first, second) && name.Text.Length == 0,
                "作成ダイアログの通常再訪は新しい入力で開始する");
            name.Text = "追加の家計簿";
            fixture.CreationFailure = HttpStatusCode.UnprocessableEntity;
            await InvokeAsync(CreateButton);
            await Wait(() => fixture.Creations.Count == 1 && Equals(TransferRuntime("busy"), false));
            Check(name.IsReadOnly && name.Text == "追加の家計簿" &&
                Equals(CloseCreationButton().Content, "閉じる"), "所属ありの初回422でも入力を保持して終了する");
            await InvokeAsync(CloseCreationButton);
            await Wait(() => Visible(root, "HomePage"));
            Check(Equals(TransferRuntime("currentLedger"), ledger),
                "終了済みの作成ダイアログを閉じると元家計簿へ戻る");
            await OpenLedgerAdditionAsync(root);
            name = Find<TextBox>(CreationDialog(), "NewLedgerName");
            Check(name.Text.Length == 0 && fixture.Creations.Count == 1, "新たな追加操作では空の入力から始まり未送信");
            fixture.CreationFailure = null;
            name.Text = "追加の家計簿";
            await ActivateReceiptInputWindowAsync();
            await FocusTransferControl(name);
            var before = fixture.Requests.Count;
            await PressReceiptKey(0x0D, 0x11);
            await Wait(() => CreationClosed() && ManagementVisible(root, "AddLedgerButton") && Equals(TransferRuntime("busy"), false));
            using var oldRequest = JsonDocument.Parse(fixture.Creations[0]);
            using var newRequest = JsonDocument.Parse(fixture.Creations[1]);
            Check(fixture.Creations.Count == 2 &&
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
            Find<TextBox>(CreationDialog(), "NewLedgerName").Text = "遅延応答";
            fixture.FailCreation = true;
            await InvokeAsync(CreateButton);
            await Wait(() => CreationDialog().PrimaryButtonText == "再試行" && Equals(TransferRuntime("busy"), false));
            fixture.FailCreation = false;
            fixture.CreationFailure = HttpStatusCode.NotFound;
            fixture.LedgerReadGate = new(TaskCreationOptions.RunContinuationsAsynchronously);
            var reads = fixture.Requests.Count;
            await InvokeAsync(CreateButton);
            await Wait(() => fixture.Requests.Count == reads + 2);
            Check(!CreationDialog().IsEnabled && Equals(TransferRuntime("busy"), true),
                "再送404後の所属GET中はダイアログの操作を停止する");
            var active = CreationDialog();
            await PressReceiptKey(0x1B);
            var dispatched = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            if (!active.DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, dispatched.SetResult))
                throw new InvalidOperationException("Esc後のUI処理を確認できません。");
            await dispatched.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Check(ReferenceEquals(CreationScreen(), active) && active.IsLoaded && fixture.Requests.Count == reads + 2,
                "所属GETが進行中ならEscでも閉じず、重ねて通信しない");
            using var next = new SyntheticConnection();
            if (closing)
                await OpenSyntheticWindow(next);
            else
                typeof(MainWindow).GetMethod("OpenConnectionSetup", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(window, []);
            fixture.LedgerReadGate.SetResult(true);
            var busyField = typeof(MainWindow).GetField("busy", BindingFlags.NonPublic | BindingFlags.Instance)!;
            await Wait(() => Equals(busyField.GetValue(current), false));
            Check(CreationScreen() is null && (closing || ConnectionSetupVisible(root) && !Find<InfoBar>(root, "ErrorNotice").IsOpen),
                "遅延した所属GETはWindow終了・接続設定への移動後に一覧や通知を反映しない");
        }
    }

    private async Task CheckLedgerLossWhileCreationClosesAsync()
    {
        using var fixture = new SyntheticConnection(saved: true) { ChoiceCount = 1, HasPreviousLedger = true };
        var root = await OpenSyntheticWindow(fixture);
        await StartSyntheticAsync();
        await OpenLedgerAdditionAsync(root);
        var old = CreationDialog();
        Find<TextBox>(old, "NewLedgerName").Text = "追加する家計簿";
        fixture.RemoveFirstMembership();
        var before = fixture.Requests.Count;
        ContentDialogClosingDeferral? closing = null;
        void HoldClosing(ContentDialog sender, ContentDialogClosingEventArgs args) => closing ??= args.GetDeferral();
        old.Closing += HoldClosing;
        try
        {
            await InvokeAsync(CreateButton);
            await Wait(() => closing is not null && Visible(root, "LedgerChoicePage") && Equals(TransferRuntime("busy"), false));
            var next = Find<Monetail.WinUI.Views.LedgerChoiceView>(root, "LedgerChoicePage");
            Check(next.SelectedId is null && next.Ledgers.Count == 1 && next.MayStart?.Invoke() == false &&
                fixture.Requests.Skip(before).SequenceEqual(new[] { "/ledgers" }),
                "作成応答で現在の家計簿の参加喪失が判明した場合も、旧ダイアログの閉鎖中は新しい一覧で再入しない");
        }
        finally
        {
            old.Closing -= HoldClosing;
            closing?.Complete();
        }
        await Wait(CreationClosed);
        await StartLedgerAdditionFromListAsync(root);
        Check(!ReferenceEquals(old, CreationDialog()) && Find<TextBox>(CreationDialog(), "NewLedgerName").Text == "" &&
            fixture.Creations.Count == 1, "閉鎖完了後の追加は新しい空の入力で開始し、旧POSTを送らない");
        await InvokeAsync(CloseCreationButton);
        await Wait(CreationClosed);
    }

    private async Task CheckTerminalCreationListFailureAsync()
    {
        using var fixture = new SyntheticConnection(saved: true) { ChoiceCount = 2, FailCreation = true };
        var root = await OpenSyntheticWindow(fixture);
        await StartSyntheticAsync();
        await StartLedgerAdditionFromListAsync(root);
        Find<TextBox>(CreationDialog(), "NewLedgerName").Text = "所属確認待ち";
        await InvokeAsync(CreateButton);
        await Wait(() => CreationDialog().PrimaryButtonText == "再試行" && Equals(TransferRuntime("busy"), false));
        fixture.FailCreation = false;
        fixture.CreationFailure = HttpStatusCode.NotFound;
        fixture.FailLedgerRead = true;
        await InvokeAsync(CreateButton);
        await Wait(() => CreationDialog().Model.NeedsMembership && Equals(TransferRuntime("busy"), false));
        await InvokeAsync(CloseCreationButton);
        await Wait(CreationClosed);
        var notice = Find<InfoBar>(root, "ErrorNotice");
        var order = Find<Button>(root, "LedgerOrderButton");
        var retry = Find<Button>(root, "RefreshLedgerListButton");
        Check(notice.IsOpen && notice.Message.Contains("一覧を取得できませんでした") &&
            !order.IsEnabled && Equals(retry.Content, "再試行") && fixture.Creations.Count == 2,
            "終端の作成を閉じても一覧に取得失敗と再試行を残し、古い順序での保存を許さない");
        var attempts = fixture.Requests.Count;
        await StartLedgerAdditionFromListAsync(root);
        await InvokeAsync(CreateButton);
        await Wait(() => Find<TextBlock>(CreationDialog(), "LedgerNameError").Visibility == Visibility.Visible);
        await InvokeAsync(CloseCreationButton);
        await Wait(CreationClosed);
        Check(notice.IsOpen && !order.IsEnabled && fixture.Requests.Count == attempts,
            "新しい追加の入力不備は欄だけに表示し、背後の一覧取得失敗の通知を消さず通信しない");
        fixture.FailLedgerRead = false;
        var before = fixture.Requests.Count;
        await InvokeAsync(() => retry);
        await Wait(() => order.IsEnabled && Equals(TransferRuntime("busy"), false));
        Check(fixture.Creations.Count == 2 && fixture.Requests.Skip(before).SequenceEqual(new[] { "/ledgers" }) &&
            CreationScreen() is null, "回復後は一覧GETだけを実行し、旧要求と追加ダイアログを復元しない");
    }

    private object? CreationDraft() => CreationScreen()?.Model.Draft;
}
