using Monetail.Windows.Presentation.Management;
using Monetail.Windows.Presentation.Receipts;
using System.Net;
using System.Text.Json;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Monetail.Windows.Client.Receipts;
using Windows.Graphics;

namespace Monetail.WinUI.Smoke;

public partial class App
{
    private static HttpResponseMessage TaxHistoryResponse() => PaymentServer.Json(new { rates = new[] {
        new { taxCategoryCode = "Standard", validFrom = "2026-11-10", validTo = (string?)"2026-11-10", rate = (string?)"10.00" },
        new { taxCategoryCode = "Standard", validFrom = "2026-11-11", validTo = (string?)null, rate = (string?)"1" },
        new { taxCategoryCode = "ReducedFood", validFrom = "2026-11-10", validTo = (string?)null, rate = (string?)"8.00" },
        new { taxCategoryCode = "ReducedNewspaper", validFrom = "2026-11-10", validTo = (string?)null, rate = (string?)"8" },
        new { taxCategoryCode = "ReducedFood", validFrom = "2026-11-09", validTo = (string?)"2026-11-09", rate = (string?)"0" }
    } });
    private static void SelectReceiptTax(ComboBox box, decimal? rate) => box.SelectedItem = box.Items.OfType<ComboBoxItem>()
        .Single(i => i.Tag is ReceiptTaxSelection { IsSelected: true } t && t.Rate == rate);

    private async Task CheckReceiptTaxCalculation()
    {
        using var fixture = new SyntheticConnection(saved: true) { HasPreviousLedger = true };
        var categories = new CategoryServer();
        for (var i = 0; i < categories.Rows.Count; i++) categories.Rows[i] = categories.Rows[i] with { TaxCategoryCode = "Standard" };
        fixture.CategoriesHandler = categories.HandleAsync;
        var payments = new PaymentServer(); fixture.UsePaymentPermissions(payments); fixture.PaymentsHandler = payments.HandleAsync;
        fixture.PeopleHandler = (_, _) => Task.FromResult(PaymentServer.Json(payments.People()));
        fixture.TaxRatesHandler = (_, _) => Task.FromResult(TaxHistoryResponse());
        var writes = 0; fixture.ReceiptsHandler = (request, _) => { if (request.Method != HttpMethod.Get) writes++; return Task.FromResult(PaymentServer.Json(new { receipts = Array.Empty<object>(), nextCursor = (string?)null })); };
        var root = await OpenSyntheticWindow(fixture); await StartSyntheticAsync(); await window!.OpenReceiptEditorAsync(null);
        await Wait(() => Find<Button>(root, "ReceiptBack").IsLoaded);
        Check(All(root).OfType<TextBlock>().All(t => !t.Text.Contains("税率履歴は未接続")), "接続済みの税率履歴を未接続と説明する旧表示を残さない");
        var date = Find<TextBox>(root, "ReceiptDate"); date.Text = "2026/11/10";
        await EnterReceiptHistoryText(root, "ReceiptShopName", "計算確認");
        await PressReceiptKey(0x09);
        await WaitForHistory(() => ReferenceEquals(FocusManager.GetFocusedElement(root.XamlRoot), ReceiptHistoryInput(root, "ReceiptShopLocation")));
        await SelectReceiptRadio(root, "ReceiptTaxExcluded", keyboard: true);
        Find<ComboBox>(root, "ReceiptCategoryChoice").SelectedIndex = 0;
        await InvokeAsync(() => Find<Button>(root, "ReceiptCategoryAdd"));
        var editor = ReceiptEditing!; var tax = Find<ComboBox>(root, "ReceiptItemTax");
        Check(tax.Items.OfType<ComboBoxItem>().Select(i => (ReceiptTaxSelection)i.Tag).SequenceEqual(new[] {
            ReceiptTaxSelection.Exempt, ReceiptTaxSelection.Taxed(8), ReceiptTaxSelection.Taxed(10) }) &&
            editor.Draft!.Tax == ReceiptTaxSelection.Taxed(10) && ((ComboBoxItem)tax.SelectedItem).Content!.ToString() == "10%",
            "全区分の税率候補は非課税と数値昇順・同率除去、初期税率は科目と取引日、末尾ゼロ省略");
        var price = Find<TextBox>(root, "ReceiptItemPrice");
        await EnterReceiptHistoryText(root, "ReceiptItemName", "A");
        price.Text = "19";
        await InvokeAsync(() => Find<Button>(root, "ReceiptDetailApply"));
        await EnterReceiptHistoryText(root, "ReceiptItemName", "B");
        price.Text = "19";
        await InvokeAsync(() => Find<Button>(root, "ReceiptDetailApply"));
        var group = editor.Groups[0];
        Check(editor.Draft!.Tax == ReceiptTaxSelection.Taxed(10) && Find<TextBlock>(root, "ReceiptAccountingTotal").Text.EndsWith("41") &&
            Find<ListView>(root, "ReceiptDetailsList").Items.OfType<ReceiptDetailRow>().All(r => r.ReferenceAmount == "20") &&
            Find<ListView>(root, "ReceiptCategories").Items.OfType<ReceiptCategoryRow>().Single().ReferenceAmount.EndsWith("41"),
            "正式表示は共通計算の明細20円ずつ・グループ41円・会計41円、次の新規も科目初期値");
        var location = ReceiptHistoryInput(root, "ReceiptShopLocation");
        var total = Find<TextBlock>(root, "ReceiptAccountingTotal");
        var notice = Find<TextBlock>(root, "ReceiptCalculationNotice");
        var padded = " " + new string('地', 100) + " ";
        await EnterReceiptHistoryText(root, "ReceiptShopLocation", padded);
        await Wait(() => editor.Header.ShopLocation == padded && total.Text.EndsWith("41"));
        Check(location.Text == padded, "正規化後100文字の所在地は原入力を保持して正式額を表示");
        await EnterReceiptHistoryText(root, "ReceiptShopLocation", new string('地', 101));
        await Wait(() => total.Text.EndsWith("未計算") && notice.Text == "所在地は100文字以内で入力してください。");
        await EnterReceiptHistoryText(root, "ReceiptShopLocation", "");
        await Wait(() => total.Text.EndsWith("41"));
        await EnterReceiptHistoryText(root, "ReceiptShopName", " ");
        await Wait(() => total.Text.EndsWith("未計算") && notice.Text == "店名を入力してください。");
        await EnterReceiptHistoryText(root, "ReceiptShopName", "計算確認");
        await Wait(() => total.Text.EndsWith("41"));
        var groupMemo = Find<TextBox>(root, "ReceiptCategoryMemo");
        groupMemo.Text = new string('メ', 101);
        await Wait(() => total.Text.EndsWith("未計算") && notice.Text == "科目メモは100文字以内で入力してください。");
        groupMemo.Text = "";
        await Wait(() => total.Text.EndsWith("41"));
        Check(writes == 0, "所在地・店名・科目メモは修正だけで正式額へ復帰し、APIへ送信しない");
        Find<RadioButton>(root, "ReceiptTaxHalfUp").IsChecked = true;
        Check(Find<TextBlock>(root, "ReceiptAccountingTotal").Text.EndsWith("42"), "税端数方式変更で会計合計を共通計算し直す");
        Find<RadioButton>(root, "ReceiptTaxIncluded").IsChecked = true;
        Check(Find<TextBlock>(root, "ReceiptAccountingTotal").Text.EndsWith("38"), "税込へ切替時は外税を加算しない");
        Find<RadioButton>(root, "ReceiptTaxExcluded").IsChecked = true; Find<RadioButton>(root, "ReceiptTaxFloor").IsChecked = true;
        Check(Find<TextBlock>(root, "ReceiptAccountingTotal").Text.EndsWith("41"), "税抜/floorへ戻すと正式合計を復元");
        var rows = Find<ListView>(root, "ReceiptDetailsList"); rows.SelectedIndex = 0;
        await Wait(() => editor.SelectedDetailKey == group.Details[0].Key);
        var selected = editor.SelectedDetailKey; var draft = editor.Draft; var rowObjects = rows.Items.Cast<object>().ToArray();
        await ActivateReceiptInputWindowAsync(); price.Focus(FocusState.Keyboard);
        await Wait(() => ReferenceEquals(FocusManager.GetFocusedElement(root.XamlRoot), price));
        price.Text = "不正な生文字列";
        await Wait(() => Find<TextBlock>(root, "ReceiptDetailError").Text.Contains("Int32"));
        Check(Find<TextBlock>(root, "ReceiptAccountingTotal").Text.EndsWith("41") && group.Details.Count == 2 &&
            editor.SelectedDetailKey == selected && ReferenceEquals(draft, editor.Draft) && rows.Items.Cast<object>().SequenceEqual(rowObjects),
            "未反映の不正文字列は正式合計へ入れず、再計算で行・選択・下書きを再生成しない");
        date.Text = "2026/11/09";
        await Wait(() => editor.Header.TransactionAt?.Date == new DateTime(2026, 11, 9));
        Check(tax.Items.OfType<ComboBoxItem>().Any(i => i.Tag is ReceiptTaxSelection { IsSelected: true, Rate: 0m }) &&
            tax.Items.OfType<ComboBoxItem>().Any(i => i.Tag is ReceiptTaxSelection { IsSelected: true, Rate: null }),
            "課税0%と非課税を異なる候補として表示");
        date.Text = "2026/11/11";
        await Wait(() => editor.Header.TransactionAt?.Date == new DateTime(2026, 11, 11));
        Check(((ReceiptTaxSelection)((ComboBoxItem)tax.SelectedItem).Tag).Rate == 10 &&
            ((ComboBoxItem)tax.SelectedItem).Content!.ToString()!.Contains("要再選択") && price.Text == "不正な生文字列" &&
            rows.Items.OfType<ReceiptDetailRow>().All(r => r.TaxWarning == "要再選択" && r.ReferenceAmount == "未計算") &&
            Find<TextBlock>(root, "ReceiptAccountingTotal").Text.EndsWith("未計算"), "日付変更は全明細を照合し期限外値・下書きを保持、行とフォームで再選択を表示");
        date.Text = "未確定";
        await Wait(() => rows.Items.OfType<ReceiptDetailRow>().All(r => r.TaxWarning == "未判定"));
        Check(Find<TextBlock>(root, "ReceiptAccountingTotal").Text.EndsWith("未計算") && rows.Items.OfType<ReceiptDetailRow>().All(r => r.TaxWarning == "未判定"),
            "未確定日付では前の有効日付を現在の確定結果として表示しない");
        date.Text = "2026/11/10";
        await Wait(() => editor.Header.TransactionAt?.Date == new DateTime(2026, 11, 10));
        Check(Find<TextBlock>(root, "ReceiptAccountingTotal").Text.EndsWith("41") && fixture.TaxRatesRequests == 1 &&
            group.Details.All(d => d.Values.Tax == ReceiptTaxSelection.Taxed(10)) && price.Text == "不正な生文字列",
            "日付を戻すと反映済みの正式額を復元し、追加GET・税率書換え・下書き破棄なし");
        // 税率と一般入力のエラーを同時に発生させ、それぞれ独立して解消する。
        date.Text = "2026/11/11";
        await Wait(() => editor.Header.TransactionAt?.Date == new DateTime(2026, 11, 11));
        var taxWarning = Find<TextBlock>(root, "ReceiptItemTaxWarning"); var inputError = Find<TextBlock>(root, "ReceiptDetailError");
        var stored = JsonSerializer.Serialize(editor.Groups); var official = Find<TextBlock>(root, "ReceiptAccountingTotal").Text;
        Check(taxWarning.Visibility == Visibility.Visible && taxWarning.Text.Contains("適用できません") && !taxWarning.Text.Contains("Int32") &&
            inputError.Visibility == Visibility.Visible && inputError.Text.Contains("Int32") && price.Text == "不正な生文字列" &&
            editor.SelectedDetailKey == selected && ReferenceEquals(draft, editor.Draft) && ReferenceEquals(FocusManager.GetFocusedElement(root.XamlRoot), price),
            "税率不一致と単価不正は別領域に同時表示し、生文字列・下書き・選択・フォーカスを保持");
        price.Text = "19"; await Wait(() => inputError.Visibility == Visibility.Collapsed);
        Check(taxWarning.Visibility == Visibility.Visible && taxWarning.Text.Contains("適用できません") && inputError.Text == "" &&
            stored == JsonSerializer.Serialize(editor.Groups) && official == Find<TextBlock>(root, "ReceiptAccountingTotal").Text &&
            ReferenceEquals(FocusManager.GetFocusedElement(root.XamlRoot), price), "単価修正は一般エラーだけを消し、税率警告・保存済み明細・正式結果を変更しない");
        SelectReceiptTax(tax, 1); await Wait(() => taxWarning.Visibility == Visibility.Collapsed);
        Check(taxWarning.Text == "" && inputError.Visibility == Visibility.Collapsed && stored == JsonSerializer.Serialize(editor.Groups) &&
            official == Find<TextBlock>(root, "ReceiptAccountingTotal").Text && editor.Draft!.Tax == ReceiptTaxSelection.Taxed(1) && editor.HasUnappliedChanges,
            "税率修正は税率警告を消すが、未反映の税率を保存済み明細や正式結果へ混ぜない");
        date.Text = "2026/11/10"; await Wait(() => editor.Header.TransactionAt?.Date == new DateTime(2026, 11, 10));
        SelectReceiptTax(tax, 10); await Wait(() => taxWarning.Visibility == Visibility.Collapsed);
        var quantity = Find<TextBox>(root, "ReceiptItemQuantity"); quantity.Text = "0"; await Wait(() => editor.Draft!.Quantity == 0);
        await InvokeAsync(() => Find<Button>(root, "ReceiptDetailApply"));
        Check(inputError.Visibility == Visibility.Visible && taxWarning.Visibility == Visibility.Collapsed && stored == JsonSerializer.Serialize(editor.Groups) &&
            Find<TextBlock>(root, "ReceiptAccountingTotal").Text.EndsWith("41"), "数量の追加/更新検証エラーも一般領域へ表示し、明細と正式額を保持");
        quantity.Focus(FocusState.Keyboard); await Wait(() => ReferenceEquals(FocusManager.GetFocusedElement(root.XamlRoot), quantity));
        quantity.Text = "1"; await Wait(() => inputError.Visibility == Visibility.Collapsed);
        Check(inputError.Text == "" && taxWarning.Visibility == Visibility.Collapsed && editor.SelectedDetailKey == selected && ReferenceEquals(draft, editor.Draft) &&
            !editor.HasUnappliedChanges && stored == JsonSerializer.Serialize(editor.Groups) && ReferenceEquals(FocusManager.GetFocusedElement(root.XamlRoot), quantity),
            "数量修正後は同じ検証で不要なエラーを消し、未反映判定・選択・フォーカスを保持");
        window.AppWindow.ResizeClient(new SizeInt32(780, 650)); await Settle();
        Check(Find<TextBlock>(root, "ReceiptAccountingTotal").ActualWidth > 0 && Find<ComboBox>(root, "ReceiptItemTax").ActualWidth > 0 &&
            Find<Button>(root, "ReceiptRegister").Visibility == Visibility.Visible && writes == 0,
            "狭幅でも会計合計と税率に到達でき、明細計算やサイズ変更だけでは保存APIを呼ばない");
        await InvokeAsync(() => Find<Button>(root, "ReceiptBack")); await ConfirmReceipt(root, true);
        await Wait(() => ReceiptEditing is null); await window.OpenReceiptEditorAsync(null);
        Check(fixture.TaxRatesRequests == 1 && !ReceiptEditing!.NeedsLeaveConfirmation, "再開時はログイン検証を経たセッション税率キャッシュを再利用し初期表示だけでは未変更");
    }

    private async Task CheckReceiptTaxLoading()
    {
        using (var fixture = new SyntheticConnection(saved: true) { HasPreviousLedger = true })
        {
            var categories = new CategoryServer(); categories.Rows[0] = categories.Rows[0] with { TaxCategoryCode = "Exempt", ValidFrom = null, ValidTo = null };
            fixture.CategoriesHandler = categories.HandleAsync;
            var payments = new PaymentServer(); fixture.UsePaymentPermissions(payments); fixture.PaymentsHandler = payments.HandleAsync;
            fixture.TaxRatesHandler = (_, _) => Task.FromResult(fixture.TaxRatesRequests == 1 ? new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) : PaymentServer.Json(new { rates = Array.Empty<object>() }));
            var root = await OpenSyntheticWindow(fixture); await StartSyntheticAsync(); await window!.OpenReceiptEditorAsync(null);
            Check(ReceiptEditing is null && Find<Button>(root, "ReceiptOpenRetry").Visibility == Visibility.Visible &&
                !Find<ProgressRing>(root, "ReceiptOpenProgress").IsActive && fixture.TaxRatesRequests == 1,
                "税率取得失敗は空履歴で代用せず、リング停止・明示再試行を表示し自動再送しない");
            await InvokeAsync(() => Find<Button>(root, "ReceiptOpenRetry")); await Wait(() => ReceiptEditing is not null);
            Check(fixture.TaxRatesRequests == 2, "税率取得の再試行は明示操作だけで実行");
            Find<ComboBox>(root, "ReceiptCategoryChoice").SelectedIndex = 0; await InvokeAsync(() => Find<Button>(root, "ReceiptCategoryAdd"));
            Check(ReceiptEditing!.Draft!.Tax == ReceiptTaxSelection.Exempt && Find<ComboBox>(root, "ReceiptItemTax").Items.Count == 1 &&
                !ReceiptEditing.HasUnappliedChanges, "履歴0件でもExempt科目は非課税を初期選択し、初期値だけでは下書き未変更");
            await InvokeAsync(() => Find<Button>(root, "ReceiptBack")); await ConfirmReceipt(root, true);
            await Wait(() => ReceiptEditing is null);
        }
        using (var fixture = new SyntheticConnection(saved: true) { HasPreviousLedger = true })
        {
            var categories = new CategoryServer();
            fixture.CategoriesHandler = categories.HandleAsync;
            var payments = new PaymentServer();
            fixture.UsePaymentPermissions(payments);
            fixture.PaymentsHandler = payments.HandleAsync;
            fixture.TaxRatesHandler = (_, _) => Task.FromResult(fixture.TaxRatesRequests == 1
                ? new HttpResponseMessage(HttpStatusCode.Forbidden) : TaxHistoryResponse());
            var root = await OpenSyntheticWindow(fixture);
            await StartSyntheticAsync();
            var before = fixture.Requests.Count;
            await window!.OpenReceiptEditorAsync(null);
            var attempts = fixture.Requests.Skip(before).Count(path => path == fixture.LedgerDetailsPath);
            Check(ReceiptEditing is null && fixture.TaxRatesRequests == 1 && attempts == 0 &&
                Find<Button>(root, "ReceiptOpenRetry").Visibility == Visibility.Visible,
                "共通税率の拒否では家計簿権限を再確認せず、自動で再試行しない");

            await InvokeAsync(() => Find<Button>(root, "ReceiptOpenRetry"));
            await Wait(() => ReceiptEditing is not null);
            var reads = fixture.Requests.Skip(before).ToArray();
            Check(fixture.TaxRatesRequests == 2 && reads.Count(path => path == "/tax-rates") == 2 &&
                !reads.Contains(fixture.LedgerDetailsPath),
                "画面の明示再試行は家計簿権限を失効させず税率を再取得し、編集を開く");
        }
        using (var fixture = new SyntheticConnection(saved: true) { HasPreviousLedger = true })
        {
            var categories = new CategoryServer(); fixture.CategoriesHandler = categories.HandleAsync;
            var payments = new PaymentServer(); fixture.UsePaymentPermissions(payments); fixture.PaymentsHandler = payments.HandleAsync;
            var pending = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
            CancellationToken shared = default;
            fixture.TaxRatesHandler = (_, token) =>
            {
                if (fixture.TaxRatesRequests != 1)
                    return Task.FromResult(TaxHistoryResponse());
                shared = token;
                return pending.Task;
            };
            var root = await OpenSyntheticWindow(fixture);
            await StartSyntheticAsync();
            var opening = window!.OpenReceiptEditorAsync(null);
            await Wait(() => fixture.TaxRatesRequests == 1);
            var openingProgress = Find<ProgressRing>(root, "ReceiptOpenProgress");
            await InvokeAsync(() => Find<Button>(root, "SettingsButton"));
            await Wait(() => Visible(root, "ManagementPage"));
            await opening;
            Check(!shared.IsCancellationRequested && ReceiptEditing is null && !openingProgress.IsActive,
                "税率取得中の離脱は画面の待機を終了し、共有通信を継続する");

            pending.SetResult(TaxHistoryResponse());
            await InvokeAsync(() => Find<Button>(root, "RecordButton"));
            await Wait(() => Visible(root, "HomePage"));
            Check(ReceiptEditing is null, "離脱した開く操作の税率応答で編集画面を開かない");
            await window.OpenReceiptEditorAsync(null);
            Check(ReceiptEditing is not null && fixture.TaxRatesRequests == 1,
                "同じ認証と家計簿で開き直したときは先に開始した税率取得を再利用する");
        }
        using (var fixture = new SyntheticConnection(saved: true) { HasPreviousLedger = true })
        {
            var categories = new CategoryServer(); fixture.CategoriesHandler = categories.HandleAsync;
            var payments = new PaymentServer(); fixture.UsePaymentPermissions(payments); fixture.PaymentsHandler = payments.HandleAsync;
            fixture.TaxRatesHandler = (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized));
            var root = await OpenSyntheticWindow(fixture);
            await StartSyntheticAsync();
            var openingProgress = Find<ProgressRing>(root, "ReceiptOpenProgress");
            await window!.OpenReceiptEditorAsync(null);
            await Wait(() => Visible(root, "LoginPage"));
            Check(ReceiptEditing is null && !openingProgress.IsActive,
                "税率取得の401は既存の認証更新/ログイン処理へ接続し、未取得のまま編集を開始しない");
        }

    }
}
