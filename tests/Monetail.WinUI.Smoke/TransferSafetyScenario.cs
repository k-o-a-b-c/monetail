using System.Net;
using System.Reflection;
using System.Runtime.InteropServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Monetail.Windows.Client.Transfers;

namespace Monetail.WinUI.Smoke;

public partial class App
{
    private async Task CheckTransferSafety()
    {
        using (var fixture = new SyntheticConnection(saved: true) { HasPreviousLedger = true, ChoiceCount = 2 })
        {
            var masters = new PaymentServer();
            var server = new TransferInputServer(masters) { LoseResponse = true };
            fixture.PeopleHandler = (_, _) => Task.FromResult(PaymentServer.Json(masters.People()));
            fixture.UsePaymentPermissions(masters); fixture.PaymentsHandler = masters.HandleAsync;
            fixture.TransfersHandler = server.HandleAsync;
            var root = await OpenSyntheticWindow(fixture);
            await StartSyntheticAsync();
            await window!.OpenTransferEditorAsync(null);
            await FillTransfer(root, masters);
            await InvokeAsync(() => Find<Button>(root, "TransferSave"));
            try
            {
                await Wait(() => Find<Button>(root, "TransferWriteRetry").Visibility == Visibility.Visible || DialogInputReady(EditorDialog(root, "TransferConfirmationDialog")) || Find<InfoBar>(root, "TransferEditorNotice").IsOpen || TransferEditing is null);
            }
            catch (TaskCanceledException error)
            {
                var model = TransferView.ViewModel;
                var flags = $"sending={model?.IsSending},dialog={(CurrentTransferPage?.HasDialog ?? false)},stopped={model?.IsStopped},unknown={model?.IsUnknown}";
                throw new InvalidOperationException($"結果不明待機: {flags}; writes={server.Writes.Count}; rows={server.Rows.Count}; saveEnabled={Find<Button>(root, "TransferSave").IsEnabled}; time={TransferEditing?.Draft.TransactionTime}; amount={TransferEditing?.Draft.Amount}; popup={Find<AutoSuggestBox>(root, "TransferName").IsSuggestionListOpen}", error);
            }
            if (Find<Button>(root, "TransferWriteRetry").Visibility != Visibility.Visible)
                throw new InvalidOperationException($"結果不明診断: writes={server.Writes.Count}; rows={server.Rows.Count}; notice={Find<InfoBar>(root, "TransferEditorNotice").Message}; dialog={Find<ContentDialog>(root, "TransferConfirmationDialog").Content}; time={TransferEditing?.Draft.TransactionTime}; from={TransferEditing?.Draft.From.Source}; to={TransferEditing?.Draft.To.Source}");
            var pending = TransferView.ViewModel?.PendingRequest;
            Check(server.Rows.Count == 1 && server.Writes.Count == 1 && !Find<Button>(root, "TransferSave").IsEnabled && Find<TextBox>(root, "TransferAmount").IsReadOnly,
                "応答喪失では登録済みか断定せず入力・元要求を保持して編集と別保存を禁止");
            Check(Find<Button>(root, "TransferLoadLatest").Visibility == Visibility.Collapsed, "通信結果不明では競合用の最新採用を提示しない");
            await InvokeAsync(() => Find<Button>(root, "TransferBack"));
            await ConfirmTransfer(root, ContentDialogResult.None);
            Check(ReferenceEquals(pending, TransferView.ViewModel?.PendingRequest), "結果未確認の離脱取消は元のrequestId付き要求を保持");
            var menu = await OpenManagementLedgerMenuAsync(root);
            fixture.RemoveSecondMembership();
            var beforeOpen = fixture.Requests.Count;
            await ChooseManagementLedgerMenuItemAsync(menu, "もう一つの家計簿");
            await ConfirmTransfer(root, ContentDialogResult.Primary);
            await Wait(() => Find<InfoBar>(root, "ErrorNotice").IsOpen && Equals(TransferRuntime("busy"), false));
            var requests = fixture.Requests.Skip(beforeOpen).ToArray();
            Check(ReferenceEquals(pending, TransferView.ViewModel?.PendingRequest) && server.Writes.Count == 1 &&
                requests.Length == 2 && requests[0].EndsWith("/open") && requests[1] == "/ledgers",
                "結果不明のまま切替が404でも、所属一覧の再取得後は同じ要求を保持し自動再送しない");
            await InvokeAsync(() => Find<Button>(root, "TransferWriteRetry"));
            await Wait(() => TransferEditing is null);
            Check(server.Rows.Count == 1 && server.Writes.Count == 2 && server.Writes[0].Body == server.Writes[1].Body, "結果不明の明示再試行は同じJSONで二重登録せず成功行へ戻る");
        }
        foreach (var error in new[] { HttpStatusCode.Forbidden, HttpStatusCode.NotFound, HttpStatusCode.Conflict, HttpStatusCode.Unauthorized })
        {
            using var fixture = new SyntheticConnection(saved: true) { HasPreviousLedger = true };
            var masters = new PaymentServer();
            var server = new TransferInputServer(masters);
            var saved = server.Add();
            fixture.PeopleHandler = (_, _) => Task.FromResult(PaymentServer.Json(masters.People()));
            fixture.UsePaymentPermissions(masters); fixture.PaymentsHandler = masters.HandleAsync;
            fixture.TransfersHandler = server.HandleAsync;
            var root = await OpenSyntheticWindow(fixture);
            await StartSyntheticAsync();
            await window!.OpenTransferEditorAsync(saved.TransferId);
            await SetAndLeaveTransferAmount(root, 2000);
            server.WriteError = error;
            if (error == HttpStatusCode.Unauthorized)
                fixture.RejectSession = true;
            await InvokeAsync(() => Find<Button>(root, "TransferSave"));
            await ConfirmTransfer(root, ContentDialogResult.Primary);
            if (error == HttpStatusCode.Unauthorized)
            {
                await Wait(() => Visible(root, "LoginPage"));
                Check(Find<TextBox>(root, "TransferAmount").Text == "2,000" && TransferEditing?.Revision == saved.Revision && !VisibleAncestors(Find<Monetail.WinUI.Views.Transfers.TransferEditorPage>(root, "TransferEditorPage")), "401は入力と旧版を保持して専用の再ログイン画面へ退避する");
                await CompleteTransferLogin(fixture, root);
                Check(Equals(TransferView.ViewModel?.IsUnknown, false) && Find<Button>(root, "TransferWriteRetry").Visibility == Visibility.Visible, "確定401の復帰は結果不明にせず、保持した要求の明示再試行を提示する");
            }
            await Wait(() => Find<InfoBar>(root, "TransferEditorNotice").IsOpen && Find<TextBox>(root, "TransferAmount").IsReadOnly);
            Check(TransferEditing!.Revision == saved.Revision && Find<TextBox>(root, "TransferAmount").Text == "2,000" && !Find<Button>(root, "TransferSave").IsEnabled && !Find<Button>(root, "TransferDelete").IsEnabled,
                $"振替{(int)error}は入力と旧版を保持し書込を安全に停止");
            Check(Find<Monetail.WinUI.Views.Transfers.TransferEditorPage>(root, "TransferEditorPage").Visibility == Visibility.Visible && (Find<Button>(root, "TransferWriteRetry").Visibility == Visibility.Visible) == (error == HttpStatusCode.Unauthorized), $"確定した{(int)error}を結果不明の再送や自動ログインと混同しない");
            Check((Find<Button>(root, "TransferLoadLatest").Visibility == Visibility.Visible) == (error == HttpStatusCode.Conflict), "最新版の採用はrevision_conflictだけに提示する");
            await InvokeAsync(() => Find<Button>(root, "TransferBack"));
            await Wait(() => DialogInputReady(EditorDialog(root, "TransferConfirmationDialog")));
            Check(Find<ContentDialog>(root, "TransferConfirmationDialog").SecondaryButtonText == "" && Find<ContentDialog>(root, "TransferConfirmationDialog").PrimaryButtonText == "破棄して閉じる", "停止後の離脱では保存して移動を提示しない");
            await ConfirmTransfer(root, ContentDialogResult.Primary);
            await Wait(() => TransferEditing is null);
        }
        foreach (var role in new[] { "Viewer", "Editor" })
        {
            using var fixture = new SyntheticConnection(saved: true) { HasPreviousLedger = true };
            var masters = new PaymentServer { Role = role };
            var server = new TransferInputServer(masters);
            var saved = server.Add();
            fixture.PeopleHandler = (_, _) => Task.FromResult(PaymentServer.Json(masters.People()));
            fixture.UsePaymentPermissions(masters); fixture.PaymentsHandler = masters.HandleAsync;
            fixture.TransfersHandler = server.HandleAsync;
            var root = await OpenSyntheticWindow(fixture);
            await StartSyntheticAsync();
            Check(Find<Button>(root, "TransferRegisterPlaceholder").IsEnabled == (role == "Editor"), "Viewerと人物対応Editorの新規登録権限を分離");
            await window!.OpenTransferEditorAsync(saved.TransferId);
            Check(TransferEditing!.IsReadOnly && Find<TextBox>(root, "TransferNameReadOnly").IsReadOnly && Find<TextBox>(root, "TransferFromReadOnly").Text.Length > 0 && Find<Button>(root, "TransferSave").Visibility == Visibility.Collapsed && Find<Button>(root, "TransferReuse").Visibility == Visibility.Collapsed && Find<Button>(root, "TransferDelete").Visibility == Visibility.Collapsed,
                "Viewer・片側だけ本人のEditorは操作を非表示にし値の選択・コピーが可能な読み取り専用表示");
            await InvokeAsync(() => Find<Button>(root, "TransferBack"));
            await Wait(() => TransferEditing is null);
            Check(server.Writes.Count == 0, "読み取り専用を開いて戻るだけでは確認も書込も行わない");
        }
        await CheckTransferChangedMasterRecovery();
        await CheckTransferSavedNavigationAuthentication();
        await CheckTransferSavedLedgerSwitchAsync();
    }
    private async Task CheckTransferChangedMasterRecovery()
    {
        using var fixture = new SyntheticConnection(saved: true) { HasPreviousLedger = true };
        var masters = new PaymentServer();
        var server = new TransferInputServer(masters);
        var saved = server.Add();
        var people = 0;
        var failPeople = false;
        fixture.PeopleHandler = (_, _) =>
        {
            people++;
            return Task.FromResult(failPeople ? new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) : PaymentServer.Json(masters.People()));
        };
        fixture.UsePaymentPermissions(masters);
        fixture.PaymentsHandler = masters.HandleAsync;
        fixture.TransfersHandler = server.HandleAsync;
        var root = await OpenSyntheticWindow(fixture);
        await StartSyntheticAsync();
        await window!.OpenTransferEditorAsync(saved.TransferId);
        var editor = TransferEditing!;
        await Wait(() => InvokeTargetReady(Find<Button>(root, "TransferSave")));
        var amount = Find<TextBox>(root, "TransferAmount");
        await FocusTransferControl(amount);
        amount.Text = "2000";
        var beforePeople = people;
        var beforePayments = masters.Reads;
        var reads = server.Reads.Count;
        var index = masters.Rows.FindIndex(p => p.PaymentMethodId == saved.ToPaymentMethodId);
        masters.Rows[index] = masters.Rows[index] with { ValidFrom = null, ValidTo = DateOnly.FromDateTime(saved.TransactionAt).AddDays(-1) };
        server.WriteError = HttpStatusCode.BadRequest;
        server.WriteErrorCode = "master_changed";
        failPeople = true;
        await InvokeAsync(() => Find<Button>(root, "TransferSave"));
        await ConfirmTransfer(root, ContentDialogResult.Primary);
        await Wait(() => InvokeTargetReady(Find<Button>(root, "TransferMasterRetry")));
        Check(amount.IsReadOnly && server.Writes.Count == 1 && people == beforePeople + 1 && masters.Reads == beforePayments,
            "マスタ変更後の人物取得失敗は入力を読み取り専用で保持し、保存を再送しない");
        failPeople = false;
        await InvokeAsync(() => Find<Button>(root, "TransferMasterRetry"));
        await Wait(() => !amount.IsReadOnly && CurrentTransferPage?.ViewModel?.RecoveryBlocked == false);
        Check(editor.Draft.To.PaymentMethodId == saved.ToPaymentMethodId && editor.Draft.Amount == 2000 &&
            !Find<Button>(root, "TransferSave").IsEnabled && Find<TextBlock>(root, "TransferToError").Visibility == Visibility.Visible && !string.IsNullOrEmpty(Find<TextBlock>(root, "TransferToError").Text),
            "再取得後は編集に戻り、期限外の振替先を保持してエラーを表示し、修正まで保存を禁止");
        Check(server.Writes.Count == 1 && server.Reads.Count == reads && people == beforePeople + 2 && masters.Reads == beforePayments + 1,
            "マスタ再試行は人物・支払方法のみを取得し、詳細GET・自動PUTをしない");
    }
    [DllImport("user32.dll", EntryPoint = "SendMessageW", ExactSpelling = true)]
    private static extern IntPtr SendEditorWindowMessage(IntPtr hwnd, uint message, IntPtr wparam, IntPtr lparam);

    private async Task CheckTransferSavedLedgerSwitchAsync()
    {
        foreach (var (save, fail) in new[] { (true, true), (true, false), (false, false) })
        {
            using var fixture = new SyntheticConnection(saved: true) { HasPreviousLedger = true, ChoiceCount = 2 };
            var masters = new PaymentServer();
            var server = new TransferInputServer(masters);
            var saved = server.Add();
            fixture.PeopleHandler = (_, _) => Task.FromResult(PaymentServer.Json(masters.People()));
            fixture.UsePaymentPermissions(masters);
            fixture.PaymentsHandler = masters.HandleAsync;
            fixture.TransfersHandler = server.HandleAsync;
            var root = await OpenSyntheticWindow(fixture);
            await StartSyntheticAsync();
            await window!.OpenTransferEditorAsync(saved.TransferId);
            await SetAndLeaveTransferAmount(root, 2000);
            if (!save)
                fixture.LedgerSwitchGate = new(TaskCreationOptions.RunContinuationsAsynchronously);
            var menu = await OpenManagementLedgerMenuAsync(root);
            var reads = fixture.Requests.Count(path => path == "/ledgers");
            if (fail)
                fixture.RemoveSecondMembership();
            await ChooseManagementLedgerMenuItemAsync(menu, "もう一つの家計簿");
            await WaitTransferDialog(root, "未保存の内容があります");
            if (save)
            {
                await InvokeAsync(() => TransferDialogFooter(root, ContentDialogResult.Primary));
                await WaitTransferDialog(root, "更新の確認");
                await ConfirmTransfer(root, ContentDialogResult.Primary);
            }
            else
            {
                await ConfirmTransfer(root, ContentDialogResult.Secondary);
                await Wait(() => fixture.Requests.Any(path => path.EndsWith("/open", StringComparison.Ordinal)));
                var editor = CurrentTransferPage!;
                try
                {
                    // 取消済みのClosingは後続購読者へ届かない。実WindowのWM_CLOSE処理完了後の状態を直接確かめる。
                    SendEditorWindowMessage(WinRT.Interop.WindowNative.GetWindowHandle(window!), 0x0010, IntPtr.Zero, IntPtr.Zero);
                    await Settle();
                    Check(Equals(TransferRuntime("closed"), false) && ReferenceEquals(editor, CurrentTransferPage) && !editor.HasDialog &&
                        Find<TextBox>(root, "TransferAmount").Text == "2,000" && server.Writes.Count == 0,
                        "切替先openの待機中はWindow終了を取り消し、再確認・振替保存・元編集の解放をしない");
                }
                finally
                {
                    fixture.LedgerSwitchGate!.TrySetResult(true);
                }
            }
            await Wait(() => Visible(root, "HomePage") && Equals(TransferRuntime("busy"), false) &&
                (fail ? Find<InfoBar>(root, "ErrorNotice").IsOpen : Find<TextBlock>(root, "LedgerName").Text == "もう一つの家計簿"));
            Check(server.Writes.Count == (save ? 1 : 0) && server.Rows[saved.TransferId].Amount == (save ? 2000 : saved.Amount) && CurrentTransferPage is null &&
                fixture.Requests.Count(path => path.EndsWith("/open", StringComparison.Ordinal)) == 1 &&
                fixture.Requests.Count(path => path == "/ledgers") == reads + (fail ? 1 : 0) &&
                Find<TextBlock>(root, "LedgerName").Text == (fail ? "家族の家計簿" : "もう一つの家計簿"),
                $"切替完了まで二重操作せず保存後の切替失敗では元家計簿の一覧に留まる：保存={save}、失敗={fail}");
        }
    }

    private async Task CheckTransferSavedNavigationAuthentication()
    {
        foreach (var leave in new[] { false, true })
        {
            using var fixture = new SyntheticConnection(saved: true) { HasPreviousLedger = true };
            var masters = new PaymentServer();
            var server = new TransferInputServer(masters);
            var saved = server.Add();
            fixture.PeopleHandler = (_, _) => Task.FromResult(PaymentServer.Json(masters.People()));
            fixture.UsePaymentPermissions(masters); fixture.PaymentsHandler = masters.HandleAsync;
            fixture.TransfersHandler = async (request, token) =>
            {
                var response = await server.HandleAsync(request, token);
                if (request.Method == HttpMethod.Put)
                    fixture.RejectSession = fixture.RejectAuthentication = true;
                return response;
            };
            var root = await OpenSyntheticWindow(fixture);
            await StartSyntheticAsync();
            await window!.OpenTransferEditorAsync(saved.TransferId);
            TraceInvocation($"savedNavigation: leave={leave}; loaded={TransferView.IsLoaded}; rootPresent={TransferView.XamlRoot is not null}; phase=before-ready");
            await Wait(() => TransferView.IsLoaded && TransferView.XamlRoot is not null);
            Find<TextBox>(root, "TransferAmount").Text = "2000";
            if (leave)
            {
                await InvokeAsync(() => Find<Button>(root, "SettingsButton"));
                await Wait(() => DialogInputReady(EditorDialog(root, "TransferConfirmationDialog")));
                var leaving = EditorDialog(root, "TransferConfirmationDialog");
                await InvokeAsync(() => TransferDialogFooter(root, ContentDialogResult.Primary));
                await Wait(() => EditorDialog(root, "TransferConfirmationDialog") is { Title: "更新の確認" } saving &&
                    !ReferenceEquals(saving, leaving) && DialogInputReady(saving));
            }
            else
                await InvokeAsync(() => Find<Button>(root, "TransferSave"));
            await ConfirmTransfer(root, ContentDialogResult.Primary);
            await Wait(() => Visible(root, "LoginPage"));
            await Settle();
            Check(CurrentTransferPage is null && !Visible(root, "ManagementPage") && Visible(root, "LoginPage") && TransferRuntime("account") is null,
                $"保存後の一覧401はログインへ移動し、保存して移動の後続画面で上書きしない: leave={leave}");
            Check(server.Writes.Count == 1 && server.Rows[saved.TransferId].Amount == 2000 && server.Details == 1,
                "保存成功後の再取得失敗は再保存・自動再送・詳細再取得を行わない");
        }
    }

}
