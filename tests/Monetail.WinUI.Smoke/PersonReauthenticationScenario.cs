using Monetail.Domain.Ledgers;
using Monetail.Windows.Authentication;
using Monetail.WinUI.Views.Management;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Monetail.WinUI.Input;
using Monetail.Windows.Client;

namespace Monetail.WinUI.Smoke;

public partial class App
{
    private async Task CheckPersonReauthentication(string output)
    {
        using (var fixture = new SyntheticConnection(saved: true))
        {
            var server = new PeopleServer();
            var root = await OpenPersonWindow(fixture, server);
            await InvokeAsync(() => Find<Button>(root, "AddPersonButton"));
            await WaitPersonEditorReady(root);
            Find<TextBox>(root, "PersonName").Text = "  再ログイン後に登録  ";
            Find<DateInputBox>(root, "PersonValidFrom").Text = "20260401";
            fixture.RejectSession = true;
            await WaitPersonEditorReady(root);
            await InvokeAsync(() => Find<Button>(root, "SavePersonButton"));
            await Wait(() => Visible(root, "LoginPage") && EditorClosed(root));
            Check(server.Writes.Count == 0 && fixture.Tokens.Current is null, "人物保存中のログイン失効は保存せずログインへ戻る");
            var rejectedBody = fixture.RejectedPeopleBodies.Single();
            await LoginAgain(fixture, root);
            Check(Find<TextBox>(root, "PersonName").Text == "  再ログイン後に登録  " &&
                Find<DateInputBox>(root, "PersonValidFrom").Text == "2026/04/01" &&
                Find<TextBlock>(root, "PersonRestoredNotice").Visibility == Visibility.Visible && server.Writes.Count == 0,
                "同じアカウントで再ログイン後に入力を復元し、自動保存しない");
            Check(fixture.Requests.Count(path => path == "/ledgers/open-last") == 1 &&
                fixture.Requests.Count(path => path == fixture.LedgerDetailsPath) == 1 &&
                !fixture.Requests.Any(path => path.EndsWith("/open", StringComparison.Ordinal)) && server.Reads == 3,
                "編集復帰は元の家計簿を直接開き、現在の人物と権限を確認");
            await WaitPersonEditorReady(root);
            await InvokeAsync(() => Find<Button>(root, "SavePersonButton"));
            await Wait(() => EditorClosed(root));
            Check(server.Writes.Single().Body == rejectedBody, "再ログイン後の明示的な登録も元の作成要求IDを維持");
        }

        using (var fixture = new SyntheticConnection(saved: true))
        {
            var server = new PeopleServer();
            var root = await OpenPersonWindow(fixture, server);
            var list = Find<ListView>(root, "PeopleList");
            list.SelectedIndex = 0;
            await InvokeAsync(() => Find<Button>(root, "EditPersonButton"));
            await WaitPersonEditorReady(root);
            Find<TextBox>(root, "PersonName").Text = "編集を継続する入力";
            fixture.RejectSession = true;
            await WaitPersonEditorReady(root);
            await InvokeAsync(() => Find<Button>(root, "SavePersonButton"));
            await Wait(() => Visible(root, "LoginPage") && EditorClosed(root));
            server.ChangeOwnPerson();
            await LoginAgain(fixture, root);
            await WaitPersonEditorReady(root);
            await InvokeAsync(() => Find<Button>(root, "SavePersonButton"));
            await Wait(() => Find<InfoBar>(root, "PersonConflict").IsOpen);
            Check(Find<TextBox>(root, "PersonName").Text == "編集を継続する入力" && !Find<Button>(root, "SavePersonButton").IsEnabled,
                "編集復帰でも元の更新版を維持し、他人の変更を上書きしない");
        }

        using (var fixture = new SyntheticConnection(saved: true))
        {
            var server = new PeopleServer();
            var root = await OpenPersonWindow(fixture, server);
            await InvokeAsync(() => Find<Button>(root, "AddPersonButton"));
            await WaitPersonEditorReady(root);
            var model = ((PeoplePage)ManagementFeature(root)!).ViewModel;
            Find<TextBox>(root, "PersonName").Text = "別サーバーへ渡さない入力";
            fixture.RejectSession = true;
            await WaitPersonEditorReady(root);
            await InvokeAsync(() => Find<Button>(root, "SavePersonButton"));
            await Wait(() => Visible(root, "LoginPage") && EditorClosed(root));
            fixture.RejectSession = false;
            fixture.Settings.Save(ApiEndpoint.Parse("https://other.example.test/"));
            // 別の起動が変更先でログイン済みの状態。IDが同じでも接続先を区別する。
            fixture.Tokens.Current = new("synthetic-access", "synthetic-refresh", DateTimeOffset.UtcNow.AddMinutes(10));
            await StartSyntheticAsync(reloadSettings: true);
            Check(Visible(root, "HomePage") && ManagementFeature(root) is null && model.Name == "" && !model.HasEditor && model.Creation is null && server.Writes.Count == 0 &&
                !fixture.OtherServerRequests.Any(path => path.EndsWith("/open", StringComparison.Ordinal)),
                "同じアカウントIDでも別のAPI接続先へ入力を引き継がない");
        }

        using (var fixture = new SyntheticConnection(saved: true))
        {
            var server = new PeopleServer();
            var root = await OpenPersonWindow(fixture, server);
            await InvokeAsync(() => Find<Button>(root, "AddPersonButton"));
            await WaitPersonEditorReady(root);
            var model = ((PeoplePage)ManagementFeature(root)!).ViewModel;
            Find<TextBox>(root, "PersonName").Text = "別アカウントへ渡さない入力";
            fixture.RejectSession = true;
            await WaitPersonEditorReady(root);
            await InvokeAsync(() => Find<Button>(root, "SavePersonButton"));
            await Wait(() => Visible(root, "LoginPage") && EditorClosed(root));
            fixture.AccountId = Guid.NewGuid();
            fixture.RejectSession = false;
            fixture.CompleteLogin = true;
            await InvokeAsync(() => Find<Button>(root, "LoginButton"));
            await Wait(() => Visible(root, "HomePage"));
            await fixture.CallbackTask!;
            Check(!ManagementDialogVisible(root, "PersonDialog") &&
                ManagementFeature(root) is null && model.Name == "" && !model.HasEditor && model.Creation is null && server.Writes.Count == 0 &&
                !fixture.Requests.Any(path => path.EndsWith("/open", StringComparison.Ordinal)),
                "別アカウントでは入力を引き継がず、元の編集家計簿も自動で開かない");
        }

        using (var fixture = new SyntheticConnection(saved: true))
        {
            var server = new PeopleServer();
            var root = await OpenPersonWindow(fixture, server);
            await InvokeAsync(() => Find<Button>(root, "AddPersonButton"));
            await WaitPersonEditorReady(root);
            Find<TextBox>(root, "PersonName").Text = "認証コンテキスト変更前の入力";
            var run = typeof(MainWindow).GetMethod("RunAsync", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
            Func<Task> changed = () => Task.FromException(new AuthenticationContextChangedException());
            await (Task)run.Invoke(window, [changed, null])!;
            await Wait(() => Visible(root, "LoginPage") && EditorClosed(root));
            await LoginAgain(fixture, root);
            Check(Find<TextBox>(root, "PersonName").Text == "認証コンテキスト変更前の入力" &&
                server.Writes.Count == 0 && fixture.Requests.Count(path => path == fixture.LedgerDetailsPath) == 1,
                "認証コンテキスト変更でも管理入力を非表示で退避し、同じ本人・接続先の確認後に復元する");
        }

        using (var fixture = new SyntheticConnection(saved: true))
        {
            var server = new PeopleServer();
            var root = await OpenPersonWindow(fixture, server);
            await InvokeAsync(() => Find<Button>(root, "AddPersonButton"));
            await WaitPersonEditorReady(root);
            await Wait(() => ReferenceEquals(Microsoft.UI.Xaml.Input.FocusManager.GetFocusedElement(root.XamlRoot), Find<TextBox>(root, "PersonName")));
            var date = Find<MasterPeriodBox>(root, "PersonValidTo");
            await ActivateReceiptInputWindowAsync();
            await FocusTransferControl(date);
            date.Text = "  未確定の日付  ";
            date.Select(2, 3);
            var scroll = Find<ScrollViewer>(root, "PersonEditorContent");
            var offset = scroll.VerticalOffset;
            var dialog = (ContentDialog)FindManagementElement(root, "PersonDialog")!;
            var flags = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
            var periodPosition = dialog.GetType().GetField("periodPosition", flags)!.GetValue(dialog)!;
            var saved = periodPosition.GetType().GetField("saved", flags)!;
            string RecoveryState() => $"saved={saved.GetValue(periodPosition)}; scroll={scroll.VerticalOffset}/{offset}; writes={server.Writes.Count}";
            using var trace = new RecoverySelectionTrace(output, root, date, dialog, RecoveryState);
            // 入力が不正なら保存自体は送れない。別の読取で401となる共通の認証退避入口を通す。
            await ExpireReceiptLogin(fixture);
            await Wait(() => Visible(root, "LoginPage") && EditorClosed(root));
            trace.Record("login page");
            fixture.RejectAuthentication = false;
            // ダイアログが開いたことと、元の欄へフォーカス・選択・表示位置を戻し終えたことは別。
            var restored = false;
            RoutedEventHandler onRestored = (_, _) => restored = true;
            date.GotFocus += onRestored;
            try
            {
                await LoginAgain(fixture, root);
                trace.Record("login completed");
                await Wait(() => restored && ReferenceEquals(Microsoft.UI.Xaml.Input.FocusManager.GetFocusedElement(root.XamlRoot), date) &&
                    date.SelectionStart == 2 && date.SelectionLength == 3 && Math.Abs(scroll.VerticalOffset - offset) < 1);
            }
            finally { date.GotFocus -= onRestored; }
            Check(ReferenceEquals(date, Find<MasterPeriodBox>(root, "PersonValidTo")) &&
                date.Text == "  未確定の日付  " && date.Description is null &&
                ReferenceEquals(Microsoft.UI.Xaml.Input.FocusManager.GetFocusedElement(root.XamlRoot), date) &&
                date.SelectionStart == 2 && date.SelectionLength == 3 && Math.Abs(scroll.VerticalOffset - offset) < 1 &&
                server.Writes.Count == 0, $"同じ本人の401復帰：生入力={date.Text}・エラー={date.Description}・フォーカス={date.FocusState}・選択={date.SelectionStart},{date.SelectionLength}・表示位置={offset}->{scroll.VerticalOffset}・送信={server.Writes.Count}");
            await PressReceiptKey(0x1B);
            await Wait(() => EditorClosed(root));
            Check(date.Text == "  未確定の日付  " && date.Description is null && server.Writes.Count == 0,
                "Escは不正な日付を検証／補完／送信せず破棄する");
        }

        foreach (var removed in new[] { false, true })
        {
            using var fixture = new SyntheticConnection(saved: true);
            var server = new PeopleServer();
            var root = await OpenPersonWindow(fixture, server);
            Find<ListView>(root, "PeopleList").SelectedIndex = 0;
            await InvokeAsync(() => Find<Button>(root, "EditPersonButton"));
            await WaitPersonEditorReady(root);
            Find<TextBox>(root, "PersonName").Text = "権限が変わっても入力は残す";
            fixture.RejectSession = true;
            await WaitPersonEditorReady(root);
            await InvokeAsync(() => Find<Button>(root, "SavePersonButton"));
            await Wait(() => Visible(root, "LoginPage") && EditorClosed(root));
            fixture.CannotOpenLedger = removed;
            server.Role = "Viewer";
            fixture.LedgerPermissions = ledger => ledger with { Role = LedgerRole.Viewer, MyPersonId = server.MyPersonId };
            if (removed)
            {
                fixture.RejectSession = false;
                fixture.CompleteLogin = true;
                await InvokeAsync(() => Find<Button>(root, "LoginButton"));
                await Wait(() => Visible(root, "LedgerChoicePage") && Equals(TransferRuntime("busy"), false));
                await fixture.CallbackTask!;
                Check(EditorClosed(root) && server.Writes.Count == 0 && server.Reads == 2 &&
                    fixture.Requests.Count(path => path == "/ledgers/open-last") == 1 && fixture.Requests.Contains("/ledgers"),
                    "参加解除が確定したら入力を破棄し、人物の再取得・自動オープンをせず家計簿一覧へ戻る");
                continue;
            }
            await LoginAgain(fixture, root);
            Check(Find<TextBox>(root, "PersonName").Text == "権限が変わっても入力は残す" &&
                !Find<Button>(root, "SavePersonButton").IsEnabled && server.Writes.Count == 0,
                "再ログイン後に期間編集権限がなければ入力を黙って部分保存しない");
        }
    }

    private async Task<FrameworkElement> OpenPersonWindow(SyntheticConnection fixture, PeopleServer server)
    {
        fixture.HasPreviousLedger = true;
        fixture.PeopleHandler = server.HandleAsync;
        fixture.LedgerPermissions = ledger => ledger with { Role = Enum.Parse<LedgerRole>(server.Role), MyPersonId = server.MyPersonId };
        var root = await OpenSyntheticWindow(fixture);
        await StartSyntheticAsync();
        await InvokeAsync(() => Find<Button>(root, "SettingsButton"));
        await Wait(() => Find<ListView>(root, "PeopleList").Items.Count == 2 && Find<Button>(root, "AddPersonButton").IsLoaded);
        return root;
    }

    private static async Task LoginAgain(SyntheticConnection fixture, FrameworkElement root)
    {
        fixture.RejectSession = false;
        fixture.CompleteLogin = true;
        await InvokeAsync(() => Find<Button>(root, "LoginButton"));
        await Wait(() => Find<ScrollViewer>(root, "PersonEditorContent").Visibility == Visibility.Visible);
        await fixture.CallbackTask!;
        await WaitPersonEditorReady(root);
    }
    private static Task WaitPersonEditorReady(FrameworkElement root) => Wait(() =>
        FindManagementElement(root, "PersonDialog") is ContentDialog dialog && DialogInputReady(dialog) &&
        Find<ContentControl>(root, "Operations").IsEnabled &&
        All(dialog).OfType<Button>().Any(button => button.IsLoaded && button.XamlRoot is not null &&
            Equals(button.Content, dialog.PrimaryButtonText)));
}
