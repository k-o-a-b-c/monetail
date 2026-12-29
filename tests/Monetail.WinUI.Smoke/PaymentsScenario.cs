using Monetail.Domain.Ledgers;
using Monetail.Windows.Presentation.Management;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Monetail.WinUI.Input;
using Monetail.Windows.Client.Transport;
using Windows.ApplicationModel.DataTransfer;

namespace Monetail.WinUI.Smoke;

public partial class App
{
    private static ContentDialog PaymentDialogFor(FrameworkElement root) => Find<ContentDialog>(root, "PaymentDialog");
    private static Button PaymentFooter(FrameworkElement root, bool save) => All(PaymentDialogFor(root)).OfType<Button>().OrderByDescending(b => b.IsLoaded)
        .First(b => Equals(b.Content, save ? PaymentDialogFor(root).PrimaryButtonText : PaymentDialogFor(root).CloseButtonText));
    private static bool PaymentEditorClosed(FrameworkElement root) => ManagementDialogClosed(root, "PaymentDialog");
    private static async Task PaymentDialogReady(FrameworkElement root) => await Wait(() => !PaymentEditorClosed(root) &&
        DialogInputReady(PaymentDialogFor(root)) && Find<ContentControl>(root, "Operations").IsEnabled && All(PaymentDialogFor(root)).OfType<Button>().Any(b => b.IsLoaded && b.XamlRoot is not null && Equals(b.Content, PaymentDialogFor(root).CloseButtonText)));
    private async Task<FrameworkElement> OpenPaymentsWindow(SyntheticConnection fixture, PaymentServer server)
    {
        fixture.HasPreviousLedger = true;
        fixture.PeopleHandler = (_, _) => Task.FromResult(PaymentServer.Json(server.People()));
        fixture.UsePaymentPermissions(server); fixture.PaymentsHandler = server.HandleAsync;
        var root = await OpenSyntheticWindow(fixture); await StartSyntheticAsync();
        await Wait(() => window!.ReceiptHomeReady);
        await InvokeAsync(() => Find<Button>(root, "SettingsButton"));
        await Wait(() => Find<ListView>(root, "PeopleList").Items.Count == 3);
        Find<NavigationView>(root, "ManagementNavigation").SelectedItem = Find<NavigationViewItem>(root, "PaymentsNavigation");
        await Wait(() => server.Reads == 2 && Find<ListView>(root, "PaymentsList").Items.Count == 2 && Find<ListView>(root, "PaymentsList").IsLoaded);
        await Settle(); return root;
    }
    private static async Task OpenPaymentDialog(FrameworkElement root, string button)
    {
        await InvokeAsync(() => Find<Button>(root, button));
        await PaymentDialogReady(root);
    }
    private static void ChoosePaymentOwner(FrameworkElement root, Guid owner)
    {
        var choice = Find<ComboBox>(root, "PaymentOwnerChoice"); choice.SelectedItem = ((IEnumerable<PersonRow>)choice.ItemsSource).Single(p => p.Person.PersonId == owner);
    }
    private static void SelectPaymentRow(FrameworkElement root, Guid id)
    {
        var list = Find<ListView>(root, "PaymentsList"); list.SelectedItem = list.Items.Cast<PaymentRow>().Single(r => r.Payment.PaymentMethodId == id);
    }
    private static async Task OpenOrderFor(FrameworkElement root, Guid owner)
    {
        var list = Find<ListView>(root, "PaymentsList");
        await Wait(() => All(list).OfType<Button>().Any(b => b.Tag is Guid id && id == owner));
        await InvokeAsync(() => All(list).OfType<Button>().Single(b => b.Tag is Guid id && id == owner));
        await Wait(() => Find<Grid>(root, "PaymentOrderContent").Visibility == Visibility.Visible && Find<Button>(root, "SavePaymentOrderButton").IsLoaded);
    }
    private async Task CheckPayments()
    {
        using (var fixture = new SyntheticConnection(saved: true))
        {
            var server = new PaymentServer(); var root = await OpenPaymentsWindow(fixture, server);
            var list = Find<ListView>(root, "PaymentsList");
            Check(list.GroupStyle.Count == 1 && list.Items[0] is PaymentRow first && first.Payment.OwnerPersonId == server.Mine,
                "支払方法は標準ListViewで本人グループを先頭に表示");
            Check(list.Items.Cast<PaymentRow>().All(r => r.Payment.PaymentMethodId != server.ExpiredId && r.Payment.ValidFrom != server.Tomorrow),
                "本日両端を含む有効期間で絞り込み、将来開始と終了済みを初期表示から除く");
            Check(!All(list).OfType<TextBlock>().Any(t => t.Text == "空人物"), "表示0件の人物見出しは非表示");
            Find<CheckBox>(root, "IncludeInactivePayments").IsChecked = true;
            Check(list.Items.Count == 4 && server.Reads == 2, "有効期間外表示は保持した全件を使い、追加通信しない");
            Check(!Find<Button>(root, "EditPaymentButton").IsEnabled && !Find<Button>(root, "DeletePaymentButton").IsEnabled, "未選択の編集と削除は無効");
            window!.AppWindow.ResizeClient(new global::Windows.Graphics.SizeInt32(900, 620)); await Settle();
            Check(list.ActualHeight > 0 && list.ActualWidth > 0, "支払方法一覧は狭いウィンドウでもスクロール領域を保持");
            await OpenPaymentDialog(root, "AddPaymentButton");
            await Wait(() => FitsHorizontally(Find<TextBox>(root, "PaymentName"), Find<ScrollViewer>(root, "PaymentEditorContent")));
            Check(FitsHorizontally(Find<DateInputBox>(root, "PaymentTo"), Find<ScrollViewer>(root, "PaymentEditorContent")), "支払方法の名称と日付入力はダイアログ幅に収まる");
            Check(Find<ComboBox>(root, "PaymentOwnerChoice").SelectedIndex == -1 && !PaymentDialogFor(root).IsPrimaryButtonEnabled,
                "管理者の追加所有者は未選択から始まり、選択前は登録不可");
            var valuation = Find<CheckBox>(root, "PaymentHasValuation");
            Check(valuation.IsChecked == false, "追加時の評価額属性はオフで始まる");
            valuation.IsChecked = true;
            ChoosePaymentOwner(root, server.Mine);
            await CheckPaymentNameMultilinePaste(root);
            var keyboard = (FormKeyboard)PaymentDialogFor(root).GetType().GetField("keyboard", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(PaymentDialogFor(root))!;
            Find<TextBox>(root, "PaymentName").Focus(FocusState.Programmatic);
            await keyboard.HandleEnter(false, false)!;
            Check(ReferenceEquals(FocusManager.GetFocusedElement(root.XamlRoot), Find<DateInputBox>(root, "PaymentFrom")), "支払方法ダイアログのEnterは保存せず次の日付欄へ移動");
            Find<TextBox>(root, "PaymentName").Text = new string('あ', 101);
            await InvokeAsync(() => PaymentFooter(root, true));
            await Wait(() => Find<TextBlock>(root, "PaymentNameError").Visibility == Visibility.Visible);
            Check(server.Writes.Count == 0 && !PaymentEditorClosed(root), "100文字超の登録は近傍エラーを表示し、入力とダイアログを維持");
            Find<TextBox>(root, "PaymentName").Text = "  登録  ";
            await CheckMasterPeriod(root, "Payment", () => PaymentFooter(root, true), () => fixture.Requests.Count);
            server.FailSave = true; await InvokeAsync(() => PaymentFooter(root, true));
            await Wait(() => Find<InfoBar>(root, "PaymentSaveError").IsOpen);
            Check(Find<TextBox>(root, "PaymentName").Text == "  登録  " && Find<DateInputBox>(root, "PaymentFrom").Text == "", "通信失敗は入力と意図的な空欄を保持");
            server.RejectFormat = true;
            await InvokeAsync(() => PaymentFooter(root, true));
            var unknown = Find<InfoBar>(root, "PaymentSaveError");
            await Wait(() => unknown.IsOpen && unknown.Message.Contains("形式") && PaymentDialogFor(root).IsPrimaryButtonEnabled);
            Check(unknown.Message.Contains("保存結果を確認できませんでした") && Find<TextBox>(root, "PaymentName").IsReadOnly &&
                !Find<ComboBox>(root, "PaymentOwnerChoice").IsEnabled && unknown.ActionButton is null,
                "支払方法の再送415は結果不明と拒否理由を示し、元の所有者と入力を固定");
            await InvokeAsync(() => PaymentFooter(root, true)); await Wait(() => PaymentEditorClosed(root));
            Check(server.Writes.Count == 3 && server.Writes.All(w => w.Body == server.Writes[0].Body) && server.Reads == 2,
                "作成の通信再試行は同じrequestIdと本文を維持し、成功応答だけで一覧を更新");
            var valued = server.Rows.Single(r => r.Name == "登録");
            SelectPaymentRow(root, valued.PaymentMethodId); await OpenPaymentDialog(root, "EditPaymentButton");
            Check(valued.HasValuation && Find<CheckBox>(root, "PaymentHasValuation").IsChecked == true && server.Reads == 2,
                "登録した評価額属性を事前照会なしで編集欄に表示");
            await InvokeAsync(() => PaymentFooter(root, false)); await Wait(() => PaymentEditorClosed(root));
            SelectPaymentRow(root, server.ActiveId);
            await OpenPaymentDialog(root, "EditPaymentButton");
            Check(Find<ComboBox>(root, "PaymentOwnerChoice").Visibility == Visibility.Collapsed && Find<TextBlock>(root, "PaymentOwnerName").Text == "父",
                "編集の所有者は読み取り専用の人物名");
            Find<TextBox>(root, "PaymentName").Text = "未保存の名前"; server.RowConflict = true; await InvokeAsync(() => PaymentFooter(root, true));
            await Wait(() => Find<InfoBar>(root, "PaymentConflict").IsOpen);
            Check(Find<TextBox>(root, "PaymentName").Text == "未保存の名前" && !PaymentDialogFor(root).IsPrimaryButtonEnabled && server.Reads == 2,
                "編集競合は保存を止め、明示操作までは未保存入力を保持");
            await InvokeAsync(() => (Button)Find<InfoBar>(root, "PaymentConflict").ActionButton);
            await Wait(() => Find<TextBox>(root, "PaymentName").Text == "最新名" && PaymentDialogFor(root).IsPrimaryButtonEnabled);
            Check(server.Reads == 3, "通常の対象GETから編集を開き直す");
            await Wait(() => ReferenceEquals(FocusManager.GetFocusedElement(root.XamlRoot), Find<TextBox>(root, "PaymentName")));
            await CheckMasterPeriod(root, "Payment", () => PaymentFooter(root, true), () => fixture.Requests.Count);
            await InvokeAsync(() => PaymentFooter(root, true)); await Wait(() => PaymentEditorClosed(root));
            SelectPaymentRow(root, server.ActiveId); await OpenPaymentDialog(root, "DeletePaymentButton");
            Check(PaymentDialogFor(root).DefaultButton == ContentDialogButton.Close && Find<TextBlock>(root, "PaymentDeleteNotice").Text.Contains("父") && Find<TextBlock>(root, "PaymentDeleteNotice").Text.Contains("最新名"),
                "削除はキャンセル既定の確認で所有者と支払方法名を表示");
            server.ReferenceDelete = true; await InvokeAsync(() => PaymentFooter(root, true)); await Wait(() => Find<InfoBar>(root, "PaymentSaveError").IsOpen);
            Check(Find<InfoBar>(root, "PaymentSaveError").Message.Contains("有効終了日") && list.Items.Count > 0, "参照拒否で一覧を維持し終了日による管理を案内");
            await InvokeAsync(() => PaymentFooter(root, false)); await Wait(() => PaymentEditorClosed(root));
            server.ReferenceDelete = false;
            var createdId = server.Rows.Single(r => r.Name == "登録").PaymentMethodId;
            SelectPaymentRow(root, createdId); await OpenPaymentDialog(root, "DeletePaymentButton");
            await InvokeAsync(() => PaymentFooter(root, true)); await Wait(() => PaymentEditorClosed(root));
            Check(!list.Items.Cast<PaymentRow>().Any(r => r.Payment.PaymentMethodId == createdId) && server.Reads == 3,
                "未使用の削除成功は応答だけで一覧へ反映");
            var reads = server.Reads;
            await OpenOrderFor(root, server.Mine);
            var order = Find<ListView>(root, "PaymentOrderList");
            Check(order.Items.Cast<PaymentRow>().Any(r => r.Payment.PaymentMethodId == server.ExpiredId) && Find<TextBlock>(root, "PaymentOrderOwner").Text == "父",
                "人物別専用画面は対象名を固定し、全期間の支払方法を表示");
            order.SelectedIndex = 0; Check(!Find<Button>(root, "MovePaymentUpButton").IsEnabled, "先頭は上へ移動不可");
            await InvokeAsync(() => Find<Button>(root, "MovePaymentDownButton")); server.OrderConflict = true; await InvokeAsync(() => Find<Button>(root, "SavePaymentOrderButton"));
            await Wait(() => Find<InfoBar>(root, "PaymentOrderNotice").IsOpen);
            Check(order.Items.Cast<PaymentRow>().All(r => r.Name != "競合時に追加された方法") &&
                !Find<Button>(root, "SavePaymentOrderButton").IsEnabled && server.Reads == reads, "対象所有者の未保存順は競合時に置換しない");
            await InvokeAsync(() => Find<Button>(root, "ReloadPaymentOrderButton"));
            await Wait(() => order.Items.Cast<PaymentRow>().First().Name == "競合時に追加された方法" && Find<Button>(root, "SavePaymentOrderButton").IsEnabled);
            reads++;
            Check(server.Reads == reads, "明示GETの後だけ最新順を採用する");
            var currentIds = order.Items.Cast<PaymentRow>().Select(r => r.Payment.PaymentMethodId).ToArray();
            await InvokeAsync(() => Find<Button>(root, "SavePaymentOrderButton")); await Wait(() => !ManagementVisible(root, "PaymentOrderContent"));
            using var savedOrder = JsonDocument.Parse(server.Writes.Last().Body);
            Check(savedOrder.RootElement.GetProperty("ownerPersonId").GetGuid() == server.Mine && savedOrder.RootElement.GetProperty("paymentMethodIds").EnumerateArray().Select(p => p.GetGuid()).SequenceEqual(currentIds),
                "競合後の保存は対象人物と新版・最新全IDを1要求で送信");
            var writes = server.Writes.Count;
            await OpenOrderFor(root, server.Mine); Find<ListView>(root, "PaymentOrderList").SelectedIndex = 0;
            await InvokeAsync(() => Find<Button>(root, "MovePaymentDownButton")); await InvokeAsync(() => Find<Button>(root, "CancelPaymentOrderButton"));
            Check(server.Reads == reads && server.Writes.Count == writes, "並び順キャンセルでは保存も追加GETもしない");
            await OpenOrderFor(root, server.Mine);
            Find<NavigationView>(root, "ManagementNavigation").SelectedItem = Find<NavigationViewItem>(root, "AccountNavigation");
            await Settle(); Check(!ManagementVisible(root, "PaymentOrderContent"), "未変更の支払方法順は左メニュー移動で確認しない");
        }
        foreach (var role in new[] { "Editor", "Viewer" })
        {
            using var fixture = new SyntheticConnection(saved: true); var server = new PaymentServer { Role = role };
            var root = await OpenPaymentsWindow(fixture, server); var list = Find<ListView>(root, "PaymentsList");
            Check(Find<Button>(root, "AddPaymentButton").IsEnabled == (role == "Editor"), "追加可否はEditor本人対応とViewerを区別");
            var buttons = All(list).OfType<Button>().Where(b => Equals(b.Content, "並び順変更") && b.Visibility == Visibility.Visible).ToArray();
            Check(role == "Viewer" ? buttons.Length == 0 : buttons.All(b => b.Tag is Guid id && id == server.Mine), "権限のない人物の並び順ボタンを非表示");
            SelectPaymentRow(root, server.OtherActiveId); Check(!Find<Button>(root, "EditPaymentButton").IsEnabled, "Editorも他人物の編集不可");
            if (role == "Editor")
            {
                await OpenPaymentDialog(root, "AddPaymentButton");
                Check(Find<ComboBox>(root, "PaymentOwnerChoice").Visibility == Visibility.Collapsed && Find<TextBlock>(root, "PaymentOwnerName").Text == "父", "Editor追加の所有者は本人に固定");
                await InvokeAsync(() => PaymentFooter(root, false)); await Wait(() => PaymentEditorClosed(root));
                SelectPaymentRow(root, server.ActiveId); await OpenPaymentDialog(root, "EditPaymentButton");
                Find<TextBox>(root, "PaymentName").Text = "拒否後も残す"; server.Deny = true; await InvokeAsync(() => PaymentFooter(root, true));
                await Wait(() => Find<InfoBar>(root, "PaymentSaveError").IsOpen);
                Check(!PaymentDialogFor(root).IsPrimaryButtonEnabled && Find<TextBox>(root, "PaymentName").Text == "拒否後も残す", "権限喪失は最新権限で保存不可とし入力維持");
                await InvokeAsync(() => PaymentFooter(root, false)); await Wait(() => PaymentEditorClosed(root));
                Check(!Find<Button>(root, "AddPaymentButton").IsEnabled && !Find<Button>(root, "EditPaymentButton").IsEnabled, "権限喪失後はダイアログを閉じても変更操作不可");
            }
        }
        using (var fixture = new SyntheticConnection(saved: true))
        {
            var server = new PaymentServer(ownerIdsOpposeDisplayOrder: true) { Role = "Editor", Mapped = false }; var root = await OpenPaymentsWindow(fixture, server);
            Check(!Find<Button>(root, "AddPaymentButton").IsEnabled && ((PaymentRow)Find<ListView>(root, "PaymentsList").Items[0]).Payment.OwnerPersonId == server.Other,
                "人物未対応Editorは追加不可、本人優先なしで人物共通順を表示");
        }
        foreach (var returnToList in new[] { false, true })
            await CheckMissingPaymentOrderOwner(returnToList);
        await CheckPaymentRecovery();
        await CheckUnselectedPaymentOwnerOnDemotion();
    }

    private async Task CheckUnselectedPaymentOwnerOnDemotion()
    {
        using var fixture = new SyntheticConnection(saved: true);
        var server = new PaymentServer();
        var root = await OpenPaymentsWindow(fixture, server);
        await OpenPaymentDialog(root, "AddPaymentButton");
        var dialog = PaymentDialogFor(root);
        var name = Find<TextBox>(root, "PaymentName");
        name.Text = "所有者を選ぶ前の入力";
        var valuation = Find<CheckBox>(root, "PaymentHasValuation");
        valuation.IsChecked = true;
        var notice = Find<InfoBar>(root, "PaymentSaveError");
        var context = ((Monetail.WinUI.Views.Management.PaymentMethodsPage)ManagementFeature(root)!).ViewModel.Context;
        var requests = fixture.Requests.Count;

        // 他の管理者による変更を、通常の家計簿GETから実際の画面へ反映する。
        server.Role = "Viewer";
        await context.Api.GetLedgerAsync(context.LedgerId);
        await Wait(() => dialog.CloseButtonText == "閉じる" && notice.IsOpen);
        Check(name.IsReadOnly && name.Text == "所有者を選ぶ前の入力" && !valuation.IsEnabled &&
            valuation.IsChecked == true && notice.Message.Contains("権限") && !dialog.IsPrimaryButtonEnabled,
            "所有者未選択の追加も、失権確認後は入力と理由を残して変更・登録を止める");

        server.Role = "Admin";
        await context.Api.GetLedgerAsync(context.LedgerId);
        Check(name.IsReadOnly && !dialog.IsPrimaryButtonEnabled && string.IsNullOrEmpty(dialog.PrimaryButtonText) &&
            fixture.Requests.Skip(requests).SequenceEqual(new[] { fixture.LedgerDetailsPath, fixture.LedgerDetailsPath }) &&
            server.Writes.Count == 0, "権限が戻っても追加を復活させず、権限確認以外の要求を送らない");
        await InvokeAsync(() => PaymentFooter(root, false));
        await Wait(() => PaymentEditorClosed(root));
        await OpenPaymentDialog(root, "AddPaymentButton");
        var fresh = Find<TextBox>(root, "PaymentName");
        Check(!fresh.IsReadOnly && fresh.Text == "" && Find<ComboBox>(root, "PaymentOwnerChoice").SelectedIndex == -1,
            "閉じて新しく追加したときだけ未選択・空欄から開始できる");
        fresh.Text = "新しく追加";
        var freshValuation = Find<CheckBox>(root, "PaymentHasValuation");
        freshValuation.IsChecked = true;
        requests = fixture.Requests.Count;
        server.Role = "Editor";
        await context.Api.GetLedgerAsync(context.LedgerId);
        await Wait(() => Find<ComboBox>(root, "PaymentOwnerChoice").Visibility == Visibility.Collapsed);
        Check(Find<TextBlock>(root, "PaymentOwnerName").Text == "父" && !fresh.IsReadOnly && fresh.Text == "新しく追加" &&
            freshValuation.IsEnabled && freshValuation.IsChecked == true && PaymentDialogFor(root).IsPrimaryButtonEnabled &&
            fixture.Requests.Skip(requests).SequenceEqual(new[] { fixture.LedgerDetailsPath }) && server.Writes.Count == 0,
            "未選択のまま本人対応Editorになると、本人に固定し、入力と登録を維持して追加通信しない");
        await InvokeAsync(() => PaymentFooter(root, true));
        await Wait(() => PaymentEditorClosed(root));
        Check(server.Writes.Count == 1 && server.Writes[0].Method == HttpMethod.Post &&
            server.Rows.Any(row => row.OwnerPersonId == server.Mine && row.Name == "新しく追加" && row.HasValuation) &&
            fixture.Requests.Skip(requests).SequenceEqual(new[] { fixture.LedgerDetailsPath, fixture.LedgerDetailsPath + "/payment-methods" }),
            "新規に開始した追加だけが、本人所有の入力内容で1回保存される");
    }
    private async Task CheckPaymentNameMultilinePaste(FrameworkElement root)
    {
        var name = Find<TextBox>(root, "PaymentName");
        await ActivateReceiptInputWindowAsync();
        name.Focus(FocusState.Keyboard);
        await Wait(() => ReferenceEquals(FocusManager.GetFocusedElement(root.XamlRoot), name));
        const string before = "前置換後";
        name.Text = before;
        name.Select(1, 2);
        var clipboard = new DataPackage();
        clipboard.SetText("家\r\n賃  台帳");
        Clipboard.SetContent(clipboard);
        try
        {
            await PressReceiptKey(0x56, 0x11);
            await Wait(() => name.Text != before);
            Check(name.Text == "前家賃  台帳後" && name.SelectionStart == "前家賃  台帳".Length && name.SelectionLength == 0, $"Ctrl+Vは全行を連結し内部空白を維持: text={JsonSerializer.Serialize(name.Text)}");
        }
        finally
        {
            Clipboard.Clear();
            name.Text = "";
        }
    }

    private async Task CheckPaymentRecovery()
    {
        foreach (var order in new[] { false, true })
        {
            using var fixture = new SyntheticConnection(saved: true); var server = new PaymentServer();
            fixture.LedgerPermissions = ledger => ledger with { Role = Enum.Parse<LedgerRole>(server.Role), MyPersonId = server.Mapped ? server.Mine : null };
            var root = await OpenPaymentsWindow(fixture, server);
            if (order)
            {
                await OpenOrderFor(root, server.Mine); Find<ListView>(root, "PaymentOrderList").SelectedIndex = 1;
                await InvokeAsync(() => Find<Button>(root, "MovePaymentUpButton"));
            }
            else
            {
                await OpenPaymentDialog(root, "AddPaymentButton"); ChoosePaymentOwner(root, server.Mine);
                Find<TextBox>(root, "PaymentName").Text = "再ログインで復元";
                Find<CheckBox>(root, "PaymentHasValuation").IsChecked = true;
            }
            fixture.RejectSession = true;
            await InvokeAsync(() => order ? Find<Button>(root, "SavePaymentOrderButton") : PaymentFooter(root, true));
            await Wait(() => Visible(root, "LoginPage") && Find<Button>(root, "LoginButton").IsEnabled);
            var rejected = fixture.RejectedManagementBodies.Single();
            fixture.RejectSession = false; fixture.CompleteLogin = true; await InvokeAsync(() => Find<Button>(root, "LoginButton"));
            await Wait(() => order ? Find<Grid>(root, "PaymentOrderContent").Visibility == Visibility.Visible && Find<Button>(root, "SavePaymentOrderButton").IsEnabled :
                !PaymentEditorClosed(root) && PaymentDialogFor(root).IsPrimaryButtonEnabled);
            await fixture.CallbackTask!;
            Check(server.Writes.Count == 0, "支払方法の同一アカウント再ログインは入力/未保存順を復元し、自動保存しない");
            if (!order)
            {
                await PaymentDialogReady(root);
                Check(Find<CheckBox>(root, "PaymentHasValuation").IsChecked == true, "同一本人の認証復帰で未保存の評価額属性を保持");
            }
            await InvokeAsync(() => order ? Find<Button>(root, "SavePaymentOrderButton") : PaymentFooter(root, true));
            await Wait(() => order ? !ManagementVisible(root, "PaymentOrderContent") : PaymentEditorClosed(root));
            Check(server.Writes.Single().Body == rejected, "再ログイン後も作成requestIdまたは旧順序版と全IDを維持");
        }
        using (var fixture = new SyntheticConnection(saved: true))
        {
            var server = new PaymentServer(); fixture.LedgerPermissions = ledger => ledger with { Role = Enum.Parse<LedgerRole>(server.Role), MyPersonId = server.Mapped ? server.Mine : null };
            var root = await OpenPaymentsWindow(fixture, server);
            await OpenPaymentDialog(root, "AddPaymentButton"); ChoosePaymentOwner(root, server.Other); Find<TextBox>(root, "PaymentName").Text = "元の所有者を維持";
            fixture.RejectSession = true; await InvokeAsync(() => PaymentFooter(root, true));
            await Wait(() => Visible(root, "LoginPage") && Find<Button>(root, "LoginButton").IsEnabled);
            server.Role = "Editor"; fixture.RejectSession = false; fixture.CompleteLogin = true; await InvokeAsync(() => Find<Button>(root, "LoginButton"));
            await Wait(() => Find<TextBlock>(root, "PaymentRestoredNotice").Visibility == Visibility.Visible); await fixture.CallbackTask!; await PaymentDialogReady(root);
            Check(!PaymentDialogFor(root).IsPrimaryButtonEnabled && Find<TextBlock>(root, "PaymentOwnerName").Text == "母" && Find<TextBox>(root, "PaymentName").Text == "元の所有者を維持",
                "認証待ち中に降格した場合は元の所有者と入力を保持し、本人へ割り替えず保存不可");
            await InvokeAsync(() => PaymentFooter(root, false)); await Wait(() => PaymentEditorClosed(root));
        }
        using (var fixture = new SyntheticConnection(saved: true))
        {
            var server = new PaymentServer(); fixture.LedgerPermissions = ledger => ledger with { Role = Enum.Parse<LedgerRole>(server.Role), MyPersonId = server.Mapped ? server.Mine : null };
            var root = await OpenPaymentsWindow(fixture, server);
            await OpenPaymentDialog(root, "AddPaymentButton"); ChoosePaymentOwner(root, server.Mine); Find<TextBox>(root, "PaymentName").Text = "別人には渡さない";
            fixture.RejectSession = true; await InvokeAsync(() => PaymentFooter(root, true));
            await Wait(() => Visible(root, "LoginPage") && Find<Button>(root, "LoginButton").IsEnabled);
            fixture.RejectSession = false; fixture.CompleteLogin = true; fixture.AccountId = Guid.NewGuid(); await InvokeAsync(() => Find<Button>(root, "LoginButton"));
            await Wait(() => Visible(root, "HomePage")); await fixture.CallbackTask!;
            Check(PaymentEditorClosed(root) && server.Writes.Count == 0, "別アカウントに支払方法の下書きを復元しない");
        }
    }

    private sealed class PaymentServer
    {
        internal readonly Guid Mine = Guid.NewGuid(), Other = Guid.NewGuid(), Empty = Guid.NewGuid();
        internal readonly DateOnly Today = DateOnly.FromDateTime(DateTime.Now);
        internal DateOnly Tomorrow => Today.AddDays(1);
        internal readonly List<PaymentMethodInfo> Rows = [];
        private readonly Dictionary<Guid, Guid> orders = [];
        private readonly HashSet<Guid> creates = [];
        internal readonly List<(HttpMethod Method, string Body)> Writes = [];
        internal int Reads;
        internal string Role = "Admin";
        internal bool FailSave, RejectFormat, RowConflict, ReferenceDelete, OrderConflict, Deny;
        internal bool Mapped = true;
        internal Guid ActiveId => Rows.Single(r => r.Name is "本日有効" or "最新名").PaymentMethodId;
        internal Guid OtherActiveId => Rows.Single(r => r.Name == "母の現金").PaymentMethodId;
        internal Guid ExpiredId => Rows.Single(r => r.Name == "終了済み").PaymentMethodId;
        internal PaymentServer(bool ownerIdsOpposeDisplayOrder = false)
        {
            if (ownerIdsOpposeDisplayOrder)
            {
                Mine = Guid.Parse("00000000-0000-4000-8000-000000000001");
                Other = Guid.Parse("00000000-0000-4000-8000-000000000002");
            }
            foreach (var owner in new[] { Other, Mine, Empty }) orders.Add(owner, Guid.NewGuid());
            Rows.Add(new(Guid.NewGuid(), Mine, "本日有効", Today, Today, Guid.NewGuid()));
            Rows.Add(new(Guid.NewGuid(), Mine, "終了済み", null, Today.AddDays(-1), Guid.NewGuid()));
            Rows.Add(new(Guid.NewGuid(), Other, "母の現金", null, null, Guid.NewGuid()));
            Rows.Add(new(Guid.NewGuid(), Other, "開始予定", Tomorrow, null, Guid.NewGuid()));
        }
        internal PeopleInfo People() => new([new(Other, "母", null, null, Guid.NewGuid()), new(Mine, "父", null, null, Guid.NewGuid()), new(Empty, "空人物", null, null, Guid.NewGuid())], Guid.NewGuid());
        private object Result() => new {
            paymentMethods = Rows.OrderBy(r => r.OwnerPersonId.ToString("N"), StringComparer.Ordinal).ToArray(),
            ownerOrderRevisions = new[] { Other, Mine, Empty }.OrderBy(p => p.ToString("N"), StringComparer.Ordinal).Select(p => new PaymentOwnerOrderInfo(p, orders[p])).ToArray()
        };
        internal static HttpResponseMessage Json(object value, HttpStatusCode status = HttpStatusCode.OK) => new(status) { Content = JsonContent.Create(value, options: BusinessJson) };
        internal async Task<HttpResponseMessage> HandleAsync(HttpRequestMessage request, CancellationToken token)
        {
            if (request.Method == HttpMethod.Get) { Reads++; return Json(Result()); }
            var text = request.Method == HttpMethod.Delete
                ? WriteRequestCapture.Read(request)
                : request.Method == HttpMethod.Post ? await WriteRequestCapture.ReadReplayBodyAsync(request, token)
                : await request.Content!.ReadAsStringAsync(token);
            Writes.Add((request.Method, text));
            using var json = JsonDocument.Parse(text); var body = json.RootElement;
            if (Deny) { Deny = false; Role = "Viewer"; return ForbiddenProblem(); }
            if (RejectFormat) { RejectFormat = false; return new(HttpStatusCode.UnsupportedMediaType); }
            if (FailSave) { FailSave = false; return new(HttpStatusCode.ServiceUnavailable); }
            if (request.Method == HttpMethod.Post)
            {
                var owner = body.GetProperty("ownerPersonId").GetGuid(); var requestId = body.GetProperty("requestId").GetGuid();
                if (!creates.Add(requestId)) return Json(Result());
                var id = Guid.NewGuid();
                Rows.Add(new(id, owner, body.GetProperty("name").GetString()!, Date(body, "validFrom"), Date(body, "validTo"), Guid.NewGuid(),
                    body.TryGetProperty("hasValuation", out var valuation) && valuation.GetBoolean()));
                orders[owner] = Guid.NewGuid(); return Json(Result(), HttpStatusCode.Created);
            }
            if (request.Method == HttpMethod.Put)
            {
                var owner = body.GetProperty("ownerPersonId").GetGuid();
                if (OrderConflict)
                {
                    OrderConflict = false;
                    Rows.Insert(0, new(Guid.NewGuid(), owner, "競合時に追加された方法", Today, Today, Guid.NewGuid()));
                    orders[owner] = Guid.NewGuid();
                    return RevisionProblem();
                }
                if (body.GetProperty("revision").GetGuid() != orders[owner]) throw new InvalidOperationException("順序版が復元/更新されていません。");
                var ids = body.GetProperty("paymentMethodIds").EnumerateArray().Select(p => p.GetGuid()).ToArray();
                if (!ids.ToHashSet().SetEquals(Rows.Where(r => r.OwnerPersonId == owner).Select(r => r.PaymentMethodId))) throw new InvalidOperationException("全IDが必要です。");
                var ordered = ids.Select(id => Rows.Single(row => row.PaymentMethodId == id)).ToArray();
                Rows.RemoveAll(row => row.OwnerPersonId == owner);
                Rows.AddRange(ordered);
                orders[owner] = Guid.NewGuid(); return Json(Result());
            }
            var key = Guid.Parse(request.RequestUri!.Segments.Last()); var indexOf = Rows.FindIndex(r => r.PaymentMethodId == key); var selected = Rows[indexOf];
            if (RowConflict)
            {
                RowConflict = false; selected = selected with { Name = "最新名", Revision = Guid.NewGuid() }; Rows[indexOf] = selected;
                return RevisionProblem();
            }
            if (body.GetProperty("revision").GetGuid() != selected.Revision) throw new InvalidOperationException("行更新版が最新に切り替わっていません。");
            if (request.Method == HttpMethod.Delete)
            {
                if (ReferenceDelete)
                {
                    return new HttpResponseMessage(HttpStatusCode.Conflict)
                    {
                        Content = new StringContent("""{"type":"https://github.com/k-o-a-b-c/monetail/blob/main/docs/specs/api/common/errors.md#referenced","title":"参照が残っています。","status":409,"detail":"参照箇所を確認してください。"}""", System.Text.Encoding.UTF8, "application/problem+json")
                    };
                }
                Rows.RemoveAt(indexOf); orders[selected.OwnerPersonId] = Guid.NewGuid(); return Json(Result());
            }
            Rows[indexOf] = selected with { Name = body.GetProperty("name").GetString()!, ValidFrom = Date(body, "validFrom"), ValidTo = Date(body, "validTo"),
                HasValuation = body.TryGetProperty("hasValuation", out var flag) ? flag.GetBoolean() : selected.HasValuation, Revision = Guid.NewGuid() };
            return Json(Result());
        }
        private static DateOnly? Date(JsonElement body, string key) => body.GetProperty(key).ValueKind == JsonValueKind.Null ? null : DateOnly.Parse(body.GetProperty(key).GetString()!);
    }
}
