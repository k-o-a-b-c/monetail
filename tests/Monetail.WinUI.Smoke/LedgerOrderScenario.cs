using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Monetail.Domain.Ledgers;
using Monetail.Windows.Client.Transport;
using Monetail.WinUI.Views;
using Monetail.WinUI.Views.Ledgers;
using Monetail.WinUI.Views.Workspace;

namespace Monetail.WinUI.Smoke;

public partial class App
{
    private async Task CheckRetainedLedgerOrderDeparture(bool closeDuringLogin)
    {
        // 実Windowの終了を検証してもスモークのプロセスを終わらせない。
        var previous = window;
        if (closeDuringLogin)
            window = null;
        using var fixture = new SyntheticConnection(saved: true) { ChoiceCount = 2 };
        var root = await OpenSyntheticWindow(fixture);
        await StartSyntheticAsync();
        var choices = Find<LedgerChoiceView>(root, "LedgerChoicePage");
        await InvokeAsync(() => Find<Button>(choices, "LedgerOrderButton"));
        var order = (LedgerOrderView)Find<ContentControl>(choices, "OrderHost").Content;
        var rows = Find<ListView>(order, "LedgerOrderRows");
        rows.SelectedIndex = 0;
        await InvokeAsync(() => Find<Button>(order, "MoveLedgerDown"));
        var selected = rows.SelectedItem;
        fixture.LoseOrderReply = true;
        if (closeDuringLogin)
            fixture.OrderWriteGate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        await InvokeAsync(() => Find<Button>(order, "SaveLedgerOrder"));
        if (fixture.OrderWriteGate is { } writing)
        {
            await Wait(() => fixture.OrderWrites.Count == 1);
            SendEditorWindowMessage(WinRT.Interop.WindowNative.GetWindowHandle(window!), 0x0010, IntPtr.Zero, IntPtr.Zero);
            Check(Equals(TransferRuntime("closed"), false) && TransferRuntime("orderLeaveDialog") is null &&
                Equals(TransferRuntime("busy"), true), "順序PUT中のWindow終了は確認を開かず拒否する");
            writing.SetResult(true);
        }
        await Wait(() => order.Model.IsResultUnknown && Equals(TransferRuntime("busy"), false));
        fixture.RejectSession = true;
        await InvokeAsync(() => Find<Button>(order, "SaveLedgerOrder"));
        await Wait(() => Visible(root, "LoginPage") && Equals(TransferRuntime("busy"), false));
        fixture.RejectSession = false;
        if (closeDuringLogin)
        {
            await InvokeAsync(() => Find<Button>(root, "LoginButton"));
            await Wait(() => BrowserLoginWaiting(root) && fixture.BrowserOpens == 1);
        }

        SendEditorWindowMessage(WinRT.Interop.WindowNative.GetWindowHandle(window!), 0x0010, IntPtr.Zero, IntPtr.Zero);
        var dialog = await LedgerSwitchConfirmationAsync();
        Check(Equals(dialog.Title, "並び順の保存結果を確認できていません") &&
            dialog.PrimaryButtonText == "結果未確認のまま離れる" && dialog.CloseButtonText == "結果の確認に戻る" &&
            dialog.DefaultButton == ContentDialogButton.Close,
            "認証退避中のWindow終了も結果未確認専用の確認を使い、結果の確認に戻る操作を既定にする");
        if (closeDuringLogin)
        {
            SendEditorWindowMessage(WinRT.Interop.WindowNative.GetWindowHandle(window!), 0x0010, IntPtr.Zero, IntPtr.Zero);
            Check(ReferenceEquals(dialog, TransferRuntime("orderLeaveDialog")), "連続した終了要求は同じ確認だけを表示する");
        }
        await InvokeAsync(() => LedgerSwitchFooter(dialog, false));
        await Wait(() => TransferRuntime("orderLeaveDialog") is null);
        Check((closeDuringLogin ? BrowserLoginWaiting(root) : Visible(root, "LoginPage")) &&
            ReferenceEquals(choices.Order, order.Model) &&
            order.Model.IsResultUnknown && ReferenceEquals(rows.SelectedItem, selected),
            "退避中の終了取消は同じ版・順序・選択と結果未確認の要求を保持する");

        if (closeDuringLogin)
        {
            // 取消後は同じブラウザー要求を続行できる。本人確認の応答を終了後に返す。
            var originalUri = fixture.AuthorizationUri;
            var before = fixture.Requests.Count;
            fixture.CompleteLogin = true;
            fixture.IgnoreConnectionCancellation = true;
            fixture.ConnectionGate = new(TaskCreationOptions.RunContinuationsAsynchronously);
            await InvokeAsync(() => Find<Button>(root, "ReopenBrowserButton"));
            await Wait(() => fixture.Requests.Skip(before).Contains("/auth/me"));
            Check(fixture.BrowserOpens == 2 && Equals(originalUri, fixture.AuthorizationUri) && fixture.OrderWrites.Count == 1,
                "終了取消後も同じ認証要求を再表示し、未確認の順序PUTを送らない");
            var login = LoginScreen(root)!;
            var host = Find<ContentControl>(root, "AuthenticationHost");
            await PressReceiptKey(0x73, 0x12); // Alt+F4
            dialog = await LedgerSwitchConfirmationAsync();
            await InvokeAsync(() => LedgerSwitchFooter(dialog, true));
            await Wait(() => Equals(TransferRuntime("closed"), true));
            fixture.ConnectionGate.SetResult(true);
            await fixture.CallbackTask!;
            await Wait(() => Equals(TransferRuntime("busy"), false));
            Check(host.Content is null && LoginDetached(login) &&
                !fixture.Requests.Skip(before).Any(path => path.StartsWith("/ledgers", StringComparison.Ordinal)) &&
                fixture.OrderWrites.Count == 1,
                "終了承認でログインを解放し、遅い本人確認でも家計簿を開いたり並び順を再送したりしない");
            window = previous;
            return;
        }

        // 終了確認中に認証が先に拒否された場合も、確認を閉じた後にログインし直せる。
        var beforeLogin = fixture.Requests.Count;
        fixture.CompleteLogin = true;
        fixture.ConnectionGate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        await InvokeAsync(() => Find<Button>(root, "LoginButton"));
        await Wait(() => fixture.Requests.Skip(beforeLogin).Contains("/auth/me"));
        RequestEditorWindowClose();
        dialog = await LedgerSwitchConfirmationAsync();
        fixture.RejectAuthentication = true;
        fixture.ConnectionGate.SetResult(true);
        await fixture.CallbackTask!;
        await Wait(() => Equals(TransferRuntime("busy"), false) && Visible(root, "LoginPage"));
        await InvokeAsync(() => LedgerSwitchFooter(dialog, false));
        await Wait(() => Find<Button>(root, "LoginButton").IsEnabled);
        Check(ReferenceEquals(choices.Order, order.Model) && order.Model.IsResultUnknown && fixture.OrderWrites.Count == 1,
            "認証拒否が終了確認より先に届いても、退避順序を保ってログインと接続先変更を再開する");
        fixture.RejectAuthentication = false;
        fixture.ConnectionGate = null;

        await FocusTransferControl(Find<HyperlinkButton>(root, "LoginChangeConnection"));
        await PressReceiptKey(0x0D);
        await Wait(() => ConnectionSetupVisible(root));
        const string candidate = "https://order-departure.example.test/";
        Find<TextBox>(root, "ServerUrl").Text = candidate;
        await InvokeAsync(() => Find<Button>(root, "ConnectButton"));
        dialog = await LedgerSwitchConfirmationAsync();
        await InvokeAsync(() => LedgerSwitchFooter(dialog, false));
        await Wait(() => TransferRuntime("orderLeaveDialog") is null && Find<Button>(root, "ConnectButton").IsEnabled);
        Check(fixture.OtherServerRequests.Count == 0 && ReferenceEquals(choices.Order, order.Model),
            "退避中の接続先変更を取り消しても通信や編集破棄を行わない");

        fixture.FailConnection = true;
        await InvokeAsync(() => Find<Button>(root, "ConnectButton"));
        dialog = await LedgerSwitchConfirmationAsync();
        await InvokeAsync(() => LedgerSwitchFooter(dialog, true));
        await Wait(() => FailureScreen(root) is not null && Equals(TransferRuntime("busy"), false));
        Check(fixture.Settings.Load()!.Equals(SyntheticConnection.Endpoint) && ReferenceEquals(choices.Order, order.Model) &&
            order.Model.IsResultUnknown && ReferenceEquals(rows.SelectedItem, selected) && fixture.OtherServerRequests.Count == 1,
            "接続先確認に失敗したら同じ順序と結果未確認の要求を保持する");

        await InvokeAsync(() => Find<Button>(root, "FailureExit"));
        dialog = await LedgerSwitchConfirmationAsync();
        await InvokeAsync(() => LedgerSwitchFooter(dialog, false));
        await Wait(() => TransferRuntime("orderLeaveDialog") is null);
        Check(FailureScreen(root) is not null && ReferenceEquals(choices.Order, order.Model),
            "接続失敗画面にも同じ終了確認を適用する");

        fixture.FailConnection = false;
        await InvokeAsync(() => Find<Button>(root, "RetryButton"));
        dialog = await LedgerSwitchConfirmationAsync();
        await InvokeAsync(() => LedgerSwitchFooter(dialog, true));
        await Wait(() => Visible(root, "LoginPage") && Equals(TransferRuntime("busy"), false));
        Check(fixture.Settings.Load()!.Value == candidate && choices.Order is null &&
            fixture.OrderWrites.Count == 1 && fixture.OtherServerRequests.Count == 2,
            "接続先変更が成功した時だけ退避順序を破棄し、順序PUTを再送しない");
    }

    private async Task CheckAccountLedgerOrder()
    {
        await CheckRetainedLedgerOrderDeparture(closeDuringLogin: false);
        await CheckRetainedLedgerOrderDeparture(closeDuringLogin: true);
        foreach (var managed in new[] { false, true })
        {
            using var fixture = new SyntheticConnection(saved: true) { ChoiceCount = 2, HasPreviousLedger = managed };
            fixture.LedgerPermissions = ledger => ledger with { Role = LedgerRole.Viewer };
            var root = await OpenSyntheticWindow(fixture);
            await StartSyntheticAsync();
            LedgerChoiceView choices;
            if (managed)
            {
                await InvokeAsync(() => Find<Button>(root, "SettingsButton"));
                await Wait(() => Visible(root, "ManagementPage") && Equals(TransferRuntime("busy"), false));
                var settings = Find<ManagementPage>(root, "ManagementPage");
                Find<NavigationView>(root, "ManagementNavigation").SelectedItem = Find<NavigationViewItem>(root, "LedgersNavigation");
                await Wait(() => settings.LedgerChoices?.Ledgers.Count == 2 && Equals(TransferRuntime("busy"), false));
                choices = settings.LedgerChoices!;
                Check(Find<Button>(choices, "OpenLedgerButton").Visibility == Visibility.Collapsed,
                    "管理のViewerも本人の家計簿一覧を使用でき、開く操作は表示しない");
            }
            else
                choices = Find<LedgerChoiceView>(root, "LedgerChoicePage");

            var opened = TransferRuntime("currentLedger");
            var choiceList = Find<ListView>(choices, "LedgerChoices");
            choiceList.SelectedIndex = 0;
            var selected = (LedgerInfo)choiceList.SelectedItem;
            var start = fixture.Requests.Count;
            // 両入口で同じ一覧を使う。閉鎖の途中は次の追加・並び順を開始しない。
            await StartLedgerAdditionFromListAsync(root);
            var adding = CreationDialog();
            Find<TextBox>(adding, "NewLedgerName").Text = "破棄する入力";
            ContentDialogClosingDeferral? closing = null;
            void HoldClosing(ContentDialog sender, ContentDialogClosingEventArgs args) => closing ??= args.GetDeferral();
            adding.Closing += HoldClosing;
            try
            {
                await InvokeAsync(CloseCreationButton);
                await Wait(() => closing is not null);
                Check(choices.Creation is null && !choices.CreationClosing.IsCompleted &&
                    choices.HasListDialog && choices.MayStart?.Invoke() == false,
                    "作成の取消で入力の退避を終了し、閉鎖完了までは別の操作を開始しない");
            }
            finally
            {
                adding.Closing -= HoldClosing;
                closing?.Complete();
            }
            await Wait(CreationClosed);
            await InvokeAsync(() => Find<Button>(choices, "LedgerOrderButton"));
            var cancelled = (LedgerOrderView)Find<ContentControl>(choices, "OrderHost").Content;
            await InvokeAsync(() => Find<Button>(cancelled, "CancelLedgerOrder"));
            await Wait(() => choices.Order is null);
            Check(choices.SelectedId == selected.LedgerId && fixture.Requests.Count == start,
                "追加を閉じて並び順を開始・取消しても通信せず元の行選択を保つ");
            await InvokeAsync(() => Find<Button>(choices, "LedgerOrderButton"));
            var order = (LedgerOrderView)Find<ContentControl>(choices, "OrderHost").Content;
            var rows = Find<ListView>(order, "LedgerOrderRows");
            rows.SelectedIndex = 0;
            await InvokeAsync(() => Find<Button>(order, "MoveLedgerDown"));
            await Wait(() => rows.SelectedIndex == 1);
            Check(((LedgerInfo)rows.SelectedItem).LedgerId == selected.LedgerId && fixture.Requests.Count == start,
                "上下移動は通信せず移動した家計簿の選択を保つ");

            if (managed)
            {
                await InvokeAsync(() => Find<Button>(root, "RecordButton"));
                var dialog = await LedgerSwitchConfirmationAsync();
                await InvokeAsync(() => LedgerSwitchFooter(dialog, false));
                await Wait(() => TransferRuntime("orderLeaveDialog") is null);
                Check(ReferenceEquals(choices.Order, order.Model) && rows.SelectedIndex == 1,
                    "管理からの離脱取消で家計簿の編集順と選択を保つ");
            }

            // ヘッダーからの一覧取得失敗でも、編集中の順序は有効な最新版として扱わない。
            if (managed)
                await CheckOrderMembershipFailureAndRetryAsync(root, fixture, choices, order, useHeaderRetry: true);

            fixture.LoseOrderReply = true;
            await InvokeAsync(() => Find<Button>(order, "SaveLedgerOrder"));
            await Wait(() => order.Model.IsResultUnknown && Equals(TransferRuntime("busy"), false));
            Check(Equals(Find<Button>(order, "SaveLedgerOrder").Content, "再試行") &&
                !Find<Button>(order, "MoveLedgerUp").IsEnabled && fixture.OrderWrites.Count == 1,
                "順序保存後の断線を成功とみなさず、編集停止で明示再試行を待つ");

            if (managed)
                await CheckOrderMembershipFailureAndRetryAsync(root, fixture, choices, order, useHeaderRetry: false);

            {
                fixture.RejectSession = true;
                await InvokeAsync(() => Find<Button>(order, "SaveLedgerOrder"));
                await Wait(() => Visible(root, "LoginPage"));
                fixture.RejectSession = false;
                fixture.CompleteLogin = true;
                if (managed)
                    fixture.LedgerPermissions = ledger => ledger with { Role = LedgerRole.Admin };
                var beforeRecovery = fixture.Requests.Count;
                if (!managed)
                    fixture.ConnectionGate = new(TaskCreationOptions.RunContinuationsAsynchronously);
                await InvokeAsync(() => Find<Button>(root, "LoginButton"));
                ContentDialog? oldConfirmation = null;
                if (fixture.ConnectionGate is { } verifying)
                {
                    await Wait(() => fixture.Requests.Skip(beforeRecovery).Contains("/auth/me"));
                    RequestEditorWindowClose();
                    oldConfirmation = await LedgerSwitchConfirmationAsync();
                    verifying.SetResult(true);
                }
                await Wait(() => Visible(root, managed ? "ManagementPage" : "LedgerChoicePage") && Equals(TransferRuntime("busy"), false));
                await fixture.CallbackTask!;
                if (oldConfirmation is not null)
                {
                    await InvokeAsync(() => LedgerSwitchFooter(oldConfirmation, true));
                    await Wait(() => TransferRuntime("orderLeaveDialog") is null);
                    Check(Equals(TransferRuntime("closed"), false) && Visible(root, "LedgerChoicePage"),
                        "終了確認中に本人確認が完了した場合、旧確認の破棄承認で復帰先のWindowを閉じない");
                }
                Check(ReferenceEquals(choices.Order, order.Model) && order.Model.IsResultUnknown && rows.SelectedIndex == 1 &&
                    fixture.Requests.Skip(beforeRecovery).Where(path => path.StartsWith("/ledgers", StringComparison.Ordinal))
                        .SequenceEqual(new[] { "/ledgers" }),
                    "同じ本人の復帰では所属確認だけ行い、要求・順序・選択を保持してPUTや開くPOSTを送らない");
                if (managed)
                {
                    var settings = Find<ManagementPage>(root, "ManagementPage").ViewModel;
                    Check(settings.PeopleEnabled && settings.CategoriesEnabled && settings.ParticipantsVisible,
                        "管理側の復帰では開いていた家計簿の最新権限を復元し、人物・科目・参加者の入口を有効にする");
                }
            }

            var beforeRetry = fixture.Requests.Count;
            await InvokeAsync(() => Find<Button>(order, "SaveLedgerOrder"));
            await Wait(() => order.Model.IsConflicted && Equals(TransferRuntime("busy"), false));
            var reload = Find<Button>(order, "ReloadLedgerOrder");
            Check(fixture.OrderWrites.Count == 2 && fixture.OrderWrites[0] == fixture.OrderWrites[1] &&
                rows.SelectedIndex == 1 && ((LedgerInfo)rows.Items[1]).LedgerId == selected.LedgerId &&
                !Find<Button>(order, "SaveLedgerOrder").IsEnabled && !Find<Button>(order, "MoveLedgerUp").IsEnabled &&
                Equals(reload.Content, "入力を破棄して再読込") && fixture.Requests.Skip(beforeRetry).SequenceEqual(new[] { "/ledgers/order" }),
                "正規409でも旧順序・選択を保持し、明示操作までGETもPUTもしない");
            fixture.FailLedgerRead = true;
            await InvokeAsync(() => reload);
            await Wait(() => Equals(TransferRuntime("busy"), false) && order.Model.Notice?.Contains("再読込できません") == true);
            Check(!Find<Button>(order, "SaveLedgerOrder").IsEnabled && rows.SelectedIndex == 1 &&
                fixture.OrderWrites.Count == 2, "失敗した再読込は元の編集状態を維持する");
            fixture.FailLedgerRead = false;
            await InvokeAsync(() => reload);
            await Wait(() => !order.Model.IsConflicted && Equals(TransferRuntime("busy"), false));
            Check(rows.SelectedIndex == -1 && !order.Model.HasOrderChanges && fixture.OrderWrites.Count == 2 &&
                ((LedgerInfo)rows.Items[1]).LedgerId == selected.LedgerId,
                "一覧GETの成功だけで再読込を確定し、最新の保存順を未選択で表示する");
            await InvokeAsync(() => Find<Button>(order, "SaveLedgerOrder"));
            await Wait(() => choices.Order is null && Equals(TransferRuntime("busy"), false));
            Check(choiceList.SelectedIndex == -1 && ((LedgerInfo)choiceList.Items[1]).LedgerId == selected.LedgerId &&
                Equals(opened, TransferRuntime("currentLedger")) && fixture.Requests.Skip(beforeRetry).SequenceEqual(
                    new[] { "/ledgers/order", "/ledgers", "/ledgers", "/ledgers/order" }),
                "保存成功時は所属一覧へ未選択で戻り、開いている家計簿を変えない");

            if (managed)
            {
                await InvokeAsync(() => Find<Button>(choices, "LedgerOrderButton"));
                order = (LedgerOrderView)Find<ContentControl>(choices, "OrderHost").Content;
                Find<ListView>(order, "LedgerOrderRows").SelectedIndex = 0;
                await InvokeAsync(() => Find<Button>(order, "MoveLedgerDown"));
                var beforeCancel = fixture.Requests.Count;
                fixture.FailLedgerRead = true;
                await InvokeAsync(() => Find<Button>(root, "LedgerSelector"));
                await Wait(() => Find<InfoBar>(root, "ErrorNotice").IsOpen && Equals(TransferRuntime("busy"), false));
                await InvokeAsync(() => Find<Button>(order, "CancelLedgerOrder"));
                await Wait(() => choices.Order is null && Equals(TransferRuntime("busy"), false));
                Check(!Find<Button>(choices, "LedgerOrderButton").IsEnabled &&
                    Equals(Find<Button>(choices, "RefreshLedgerListButton").Content, "再試行") &&
                    choiceList.Items.Count == 2 && fixture.Requests.Skip(beforeCancel).SequenceEqual(new[] { "/ledgers" }) &&
                    fixture.OrderWrites.Count == 3, "取得失敗中の順序編集キャンセルは旧一覧の閲覧だけに戻り、未確認を維持して追加通信しない");
            }
            else
            {
                await InvokeAsync(() => Find<Button>(choices, "LedgerOrderButton"));
                order = (LedgerOrderView)Find<ContentControl>(choices, "OrderHost").Content;
                fixture.ChangeAccountOrder();
                await InvokeAsync(() => Find<Button>(order, "SaveLedgerOrder"));
                await Wait(() => order.Model.IsConflicted && Equals(TransferRuntime("busy"), false));
                var beforeClose = fixture.Requests.Count;
                await InvokeAsync(() => Find<Button>(order, "CancelLedgerOrder"));
                await Wait(() => choices.Order is null);
                Check(!Find<Button>(choices, "LedgerOrderButton").IsEnabled && fixture.Requests.Count == beforeClose,
                    "競合後のキャンセルでは古い一覧から順序変更を再開せず、通信しない");
                await InvokeAsync(() => Find<Button>(choices, "RefreshLedgerListButton"));
                await Wait(() => Equals(TransferRuntime("busy"), false) && Find<Button>(choices, "LedgerOrderButton").IsEnabled);
                Check(fixture.Requests.Skip(beforeClose).SequenceEqual(new[] { "/ledgers" }),
                    "通常の一覧更新で順序変更を再開し、PUTは送信しない");
            }
        }

        foreach (var changeEndpoint in new[] { false, true })
        {
            using var fixture = new SyntheticConnection(saved: true) { ChoiceCount = 2 };
            var root = await OpenSyntheticWindow(fixture);
            await StartSyntheticAsync();
            var old = Find<LedgerChoiceView>(root, "LedgerChoicePage");
            await InvokeAsync(() => Find<Button>(old, "LedgerOrderButton"));
            var order = (LedgerOrderView)Find<ContentControl>(old, "OrderHost").Content;
            Find<ListView>(order, "LedgerOrderRows").SelectedIndex = 0;
            await InvokeAsync(() => Find<Button>(order, "MoveLedgerDown"));
            fixture.RejectSession = true;
            await InvokeAsync(() => Find<Button>(order, "SaveLedgerOrder"));
            await Wait(() => Visible(root, "LoginPage") && Find<Button>(root, "LoginButton").IsEnabled);
            fixture.RejectSession = false;
            var before = fixture.Requests.Count;
            if (changeEndpoint)
            {
                fixture.Settings.Save(Monetail.Windows.Authentication.ApiEndpoint.Parse("https://other.example.test/"));
                fixture.Tokens.Current = new("synthetic-access", "synthetic-refresh", DateTimeOffset.UtcNow.AddMinutes(10));
                await StartSyntheticAsync(reloadSettings: true);
            }
            else
            {
                fixture.AccountId = Guid.NewGuid();
                fixture.CompleteLogin = true;
                await InvokeAsync(() => Find<Button>(root, "LoginButton"));
                await Wait(() => Visible(root, "LedgerChoicePage") && Equals(TransferRuntime("busy"), false));
                await fixture.CallbackTask!;
            }
            var current = Find<LedgerChoiceView>(root, "LedgerChoicePage");
            Check(!ReferenceEquals(old, current) && old.Order is null && current.Order is null &&
                fixture.Requests.Skip(before).Count(path => path == "/ledgers/open-last") == 1 &&
                !fixture.Requests.Skip(before).Contains("/ledgers/order"),
                changeEndpoint ? "接続先変更で旧家計簿の編集を破棄して通常の起動先へ進む"
                    : "別本人のログインでは元の家計簿の編集を破棄して通常の起動先へ進む");
        }
    }
    private async Task CheckOrderMembershipFailureAndRetryAsync(FrameworkElement root, SyntheticConnection fixture,
        LedgerChoiceView choices, LedgerOrderView order, bool useHeaderRetry)
    {
        var rows = Find<ListView>(order, "LedgerOrderRows");
        var model = order.Model;
        var ids = model.Rows.Select(row => row.LedgerId).ToArray();
        var selected = rows.SelectedItem;
        var revision = model.Baseline.OrderRevision;
        var unknown = model.IsResultUnknown;
        var writes = fixture.OrderWrites.ToArray();
        var before = fixture.Requests.Count;
        fixture.FailLedgerRead = true;
        await InvokeAsync(() => Find<Button>(root, "LedgerSelector"));
        await Wait(() => Find<InfoBar>(root, "ErrorNotice").IsOpen && Equals(TransferRuntime("busy"), false));
        Check(ReferenceEquals(choices.Order, model) &&
            model.Rows.Select(row => row.LedgerId).SequenceEqual(ids) && ReferenceEquals(rows.SelectedItem, selected) &&
            model.Baseline.OrderRevision == revision && model.IsResultUnknown == unknown &&
            !Find<Button>(order, "MoveLedgerUp").IsEnabled && !Find<Button>(order, "MoveLedgerDown").IsEnabled &&
            !Find<Button>(order, "SaveLedgerOrder").IsEnabled && Find<Button>(order, "CancelLedgerOrder").IsEnabled &&
            fixture.Requests.Skip(before).SequenceEqual(new[] { "/ledgers" }) && fixture.OrderWrites.SequenceEqual(writes),
            unknown ? "結果未確認の順序保存もヘッダー取得失敗後は元入力・版を保持し再試行送信を停止する" :
                "順序編集中のヘッダー取得503は入力・選択・版を保持し移動と保存を停止する");
        Check(TransferRuntime("ledgerMenu") is null && Find<Button>(order, "RetryLedgerOrderMembership") is { IsEnabled: true, Visibility: Visibility.Visible },
            "順序編集内に一覧取得の明示再試行を表示し、保存の再試行とは区別する");
        fixture.FailLedgerRead = false;
        if (useHeaderRetry)
        {
            await InvokeAsync(() => Find<Button>(root, "LedgerSelector"));
            await Wait(() => TransferRuntime("ledgerMenu") is MenuFlyout { IsOpen: true } && Equals(TransferRuntime("busy"), false));
            var menu = (MenuFlyout)TransferRuntime("ledgerMenu")!;
            await ActivateReceiptInputWindowAsync();
            await PressReceiptKey(0x1B);
            await Wait(() => !menu.IsOpen && TransferRuntime("ledgerMenu") is null);
        }
        else
        {
            await InvokeAsync(() => Find<Button>(order, "RetryLedgerOrderMembership"));
            await Wait(() => Find<Button>(order, "SaveLedgerOrder").IsEnabled && Equals(TransferRuntime("busy"), false));
        }
        Check(ReferenceEquals(choices.Order, model) && model.Rows.Select(row => row.LedgerId).SequenceEqual(ids) &&
            ReferenceEquals(rows.SelectedItem, selected) && model.IsResultUnknown == unknown &&
            Find<Button>(order, "SaveLedgerOrder").IsEnabled &&
            Find<Button>(order, "MoveLedgerUp").IsEnabled == !unknown &&
            Find<Button>(order, "RetryLedgerOrderMembership").Visibility == Visibility.Collapsed &&
            fixture.Requests.Skip(before).SequenceEqual(new[] { "/ledgers", "/ledgers" }) && fixture.OrderWrites.SequenceEqual(writes),
            unknown ? "一覧取得の明示再試行成功後も結果未確認の要求は自動送信せず、保存の明示再試行だけを再開する" :
                "ヘッダーから明示再取得しメニューを閉じると元の順序編集を復帰し、自動PUTしない");
    }
}
