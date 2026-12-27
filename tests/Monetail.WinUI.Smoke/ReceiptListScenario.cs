using Monetail.Windows.Presentation.Receipts;
using Monetail.WinUI.Views.Receipts;
using System.Globalization;
using System.Net;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Monetail.Windows.Client.Ledgers;
using Monetail.Windows.Client.Receipts;
using Monetail.Windows.Client.Transport;

namespace Monetail.WinUI.Smoke;

public partial class App
{
    private async Task CheckReceiptList()
    {
        await CheckReceiptMvvmBoundary();
        using var fixture = new SyntheticConnection(saved: true) { HasPreviousLedger = true, ChoiceCount = 2 };
        var masters = new PaymentServer(); var ownPayment = masters.ActiveId; var expiredPayment = masters.ExpiredId; var otherPayment = masters.OtherActiveId; var requests = new List<Uri>(); var fail = false; var count = 0;
        fixture.PeopleHandler = (_, _) => Task.FromResult(PaymentServer.Json(masters.People()));
        fixture.UsePaymentPermissions(masters); fixture.PaymentsHandler = masters.HandleAsync;
        fixture.ReceiptsHandler = (request, _) =>
        {
            requests.Add(request.RequestUri!);
            if (fail) { fail = false; return Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)); }
            var query = TransferQueryValues(request.RequestUri!);
            if (query.ContainsKey("cursor") || query.ContainsKey("focusReceiptId"))
                throw new InvalidOperationException("月指定の一覧要求にはcursorもfocusも不要です。");
            var rows = Enumerable.Range(0, count).Select(i => new ReceiptSummaryInfo(
                Guid.Parse((i + 1).ToString("x32")), new(2026, 12, 10, 12, 34, 56), "店" + i, i == 0 ? null : "所在地",
                i % 3 == 0 ? ownPayment : i % 3 == 1 ? expiredPayment : otherPayment, -12345, null, false)).ToArray();
            return Task.FromResult(PaymentServer.Json(new ReceiptListInfo(rows, null)));
        };
        var root = await OpenSyntheticWindow(fixture); await StartSyntheticAsync(); await Wait(() => window!.ReceiptHomeReady);
        var list = Find<ListView>(root, "ReceiptList");
        Check(Find<TextBlock>(root, "ReceiptEmpty").Visibility == Visibility.Visible && requests.Count == 1, "0件は中央表示で追加要求しない");
        var month = Find<TextBox>(root, "ReceiptMonth"); var shop = Find<TextBox>(root, "RecordKeyword");
        var current = DateTime.Now.ToString("yyyy-MM", CultureInfo.InvariantCulture);
        month.Text = "invalid"; shop.Text = "入力途中"; await InvokeAsync(() => Find<Button>(root, "RecordKeywordSearch"));
        Check(requests.Count == 1 && Find<TextBlock>(root, "ReceiptMonthError").Visibility == Visibility.Visible, "不正年月はAPIを呼ばず入力欄で案内");
        month.Text = "2026-12";
        Find<ComboBox>(root, "ReceiptOwner").SelectedIndex = 1; await Wait(() => window!.ReceiptHomeReady && requests.Count == 2);
        Check(requests[^1].Query.Contains("month=" + current) && !requests[^1].Query.Contains(Uri.EscapeDataString("入力途中")) && month.Text == "2026-12" && shop.Text == "入力途中", "選択変更は確定済み条件を使用し年月と店名の下書きを保持");
        count = 101; await InvokeAsync(() => Find<Button>(root, "RecordKeywordSearch")); await Wait(() => window!.ReceiptHomeReady && list.Items.Count == 101);
        Check(requests[^1].Query.Contains("month=2026-12") && requests[^1].Query.Contains(Uri.EscapeDataString("入力途中")), "検索ボタンで年月と店名を一括確定");
        await Wait(() => All(list).OfType<TextBlock>().Any(t => t.Text == "店0"));
        Check(All(list).OfType<TextBlock>().Any(t => t.Text == "2026/12/10 12:34:56") && All(list).OfType<TextBlock>().Any(t => t.Text == (-12345).ToString("N0", CultureInfo.CurrentCulture)), "一覧の実TextBlockへ日時・保存済み額をバインド");
        var first = (ReceiptListItem)list.Items[0]; list.SelectedItem = first;
        Check(first.TransactionAt == "2026/12/10 12:34:56" && first.TotalAmount == (-12345).ToString("N0", CultureInfo.CurrentCulture) && first.ShopLocation == "" && first.Memo == "", "ローカル秒精度・NULLと保存済み合計額を表示し再計算しない");
        Check(first.PaymentName == "本日有効" && ((ReceiptListItem)list.Items[1]).PaymentName == "終了済み", "過去の期間外支払方法も名称表示できる");
        Check(((ReceiptListItem)list.Items[2]).PaymentName == "（母）母の現金", "他人物所有は元の正式名称に人物名を付けて表示");
        var state = Find<ReceiptListView>(root, "ReceiptsView").ViewModel!;
        var monthReads = requests.Count;
        list.ScrollIntoView(list.Items[100]);
        await Settle();
        await state.ObserveViewportAsync(100, true, true);
        Check(monthReads == 3 && requests.Count == monthReads && ReferenceEquals(list.SelectedItem, first),
            "月の101件を1回で表示し、末尾までスクロールしても追加取得せず選択を維持");
        var cache = ((ClientConnection)typeof(MainWindow).GetField("connection", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(window)!).Api;
        var ledger = (((Guid LedgerId, string Name))typeof(MainWindow).GetField("currentLedger", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(window)!).LedgerId;
        var reads = masters.Reads; var histories = requests.Count;
        await InvokeAsync(() => Find<Button>(root, "SettingsButton"));
        await Wait(() => Visible(root, "ManagementPage") && Find<ContentControl>(root, "Operations").IsEnabled);
        masters.Rows[0] = masters.Rows[0] with { Name = "変更後の支払方法" };
        Find<NavigationView>(root, "ManagementNavigation").SelectedItem = Find<NavigationViewItem>(root, "PaymentsNavigation");
        await Wait(() => masters.Reads == reads + 1 && Find<ListView>(root, "PaymentsList").Items.Count == 2 && Find<ContentControl>(root, "Operations").IsEnabled);
        await InvokeAsync(() => Find<Button>(root, "RecordButton"));
        await Wait(() => Visible(root, "HomePage"));
        list = Find<ListView>(root, "ReceiptList");
        Check(first.PaymentName == "変更後の支払方法" && requests.Count == histories && list.Items.Count == 101 && ReferenceEquals(list.SelectedItem, first), "管理画面の再取得をキャッシュへ反映し、記録へ戻っても追加GETせず一覧・選択を維持");
        fail = true; await InvokeAsync(() => Find<Button>(root, "RecordKeywordSearch"));
        await Wait(() => Find<StackPanel>(root, "ReceiptInitialFailure").Visibility == Visibility.Visible);
        var failedReads = requests.Count; await Settle(); Check(requests.Count == failedReads && Find<Button>(root, "SettingsButton").IsEnabled &&
            Find<TextBlock>(root, "ReceiptEmpty").Visibility == Visibility.Collapsed,
            "月の取得失敗は0件表示と区別し、自動再試行せず他操作を妨げない");
        count = 1; await InvokeAsync(() => Find<Button>(root, "ReceiptInitialRetry")); await Wait(() => list.Items.Count == 1 && window!.ReceiptHomeReady);
        Check(Find<StackPanel>(root, "ReceiptInitialFailure").Visibility == Visibility.Collapsed, "明示再試行で初回エラーから復帰");
        // 本人・接続先を変える操作は既存の実画面操作を通し、旧キャッシュが残らないことを確認する。
        await InvokeAsync(() => Find<Button>(root, "SettingsButton")); await Wait(() => Find<ContentControl>(root, "Operations").IsEnabled);
        Find<NavigationView>(root, "ManagementNavigation").SelectedItem = Find<NavigationViewItem>(root, "LogoutNavigation");
        await Wait(() => Visible(root, "LoginPage"));
        Check(cache.CachedPeople(ledger) is null && cache.CachedPayments(ledger) is null && cache.CachedCategories(ledger) is null && list.Items.Count == 0, "ログアウトで全マスタと取得済みレシートを破棄");
    }
}
