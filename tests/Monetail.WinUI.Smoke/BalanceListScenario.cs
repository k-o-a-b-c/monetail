using System.Net;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Monetail.WinUI.Views.Balances;
using Monetail.Windows.Presentation.Balances;

namespace Monetail.WinUI.Smoke;

public partial class App
{
    // 本番APIと同じJSON契約（Int64金額は文字列）を、通信DTOのシリアライズに依存せず返す。
    private static object BalanceSmokeRow(DateOnly date, Guid paymentMethodId, int id = 1) => new
    {
        balanceId = Guid.Parse(id.ToString("x32")), date, paymentMethodId, balance = "0", valuationAmount = (string?)null,
        memo = (string?)null, revision = Guid.NewGuid()
    };

    private async Task CheckBalanceList()
    {
        using var fixture = new SyntheticConnection(saved: true) { HasPreviousLedger = true };
        var requests = new List<Uri>();
        var today = DateOnly.FromDateTime(DateTime.Today);
        var newest = new DateOnly(today.Year, today.Month, 3);
        var method = Guid.NewGuid();
        var failure = false;
        var empty = false;
        fixture.BalancesHandler = (request, _) =>
        {
            requests.Add(request.RequestUri!);
            if (failure)
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
            var all = TransferQueryValues(request.RequestUri!)["month"] == "all";
            var rows = Enumerable.Range(0, empty ? 0 : all ? 100 : 3)
                .Select(i => BalanceSmokeRow(newest.AddDays(-i), method, i + 2)).ToList();
            if (rows.Count > 0)
                rows.Insert(1, BalanceSmokeRow(newest, Guid.NewGuid()));
            return Task.FromResult(PaymentServer.Json(new { balances = rows, nextCursor = (string?)null }));
        };
        var root = await OpenSyntheticWindow(fixture);
        await StartSyntheticAsync();
        var view = Find<BalanceListView>(root, "BalancesView");
        var list = Find<ListView>(root, "BalanceList");
        var state = view.ViewModel!;
        await Wait(() => list.Items.Count == 3 && list.ContainerFromIndex(0) is ListViewItem &&
            All(list).OfType<TextBlock>().Any(t => t.Text == newest.ToString("yyyy/MM/dd", System.Globalization.CultureInfo.InvariantCulture)));
        Check(list.SelectionMode == ListViewSelectionMode.Single && list.ItemsPanelRoot is ItemsStackPanel &&
            list.Header is TextBlock { Text: "登録日" } && list.Items.Cast<BalanceListItem>().Select(r => r.Date)
                .SequenceEqual(new[] { newest, newest.AddDays(-1), newest.AddDays(-2) }) &&
            All(list).OfType<TextBlock>().Any(t => t.Text == newest.ToString("yyyy/MM/dd", System.Globalization.CultureInfo.InvariantCulture)),
            "残高は標準の単一選択・仮想化一覧で、同日複数支払方法を登録日1列の1行として表示");
        await ActivateReceiptInputWindowAsync();
        list.SelectedIndex = 0;
        await FocusTransferControl((ListViewItem)list.ContainerFromIndex(0));
        await PressReceiptKey(0x28);
        await Wait(() => state.SelectedDate == newest.AddDays(-1));
        var selected = list.SelectedItem;
        Find<TextBox>(root, "RecordKeyword").Text = "残高には適用しない";
        await InvokeAsync(() => Find<Button>(root, "RecordKeywordSearch"));
        await Wait(() => window!.ReceiptHomeReady);
        Check(requests.Count == 1 && ReferenceEquals(selected, list.SelectedItem), "キーワードだけの変更では残高を取得せず、矢印で選択した登録日を維持");
        await InvokeAsync(() => Find<Button>(root, "RecordKeywordSearch"));
        await Wait(() => requests.Count == 2 && !state.IsLoading && state.SelectedDate == newest.AddDays(-1));
        Check(!ReferenceEquals(selected, list.SelectedItem) && !TransferQueryValues(requests[^1]).ContainsKey("q"),
            "同条件の明示検索は残高を先頭から取得し、旧行の参照ではなく登録日で選択を復元");

        Find<RadioButton>(root, "ReceiptAllPeriods").IsChecked = true;
        await Wait(() => list.Items.Count == 100 && !state.IsLoading);
        var scroller = All(list).OfType<ScrollViewer>().First();
        var filter = Find<ScrollViewer>(root, "RecordFilterScroller");
        var other = All(Find<ListView>(root, "TransferList")).OfType<ScrollViewer>().First();
        var horizontal = filter.HorizontalOffset;
        var vertical = other.VerticalOffset;
        list.ScrollIntoView(list.Items[65]);
        await Wait(() => scroller.VerticalOffset > 0);
        Check(filter.HorizontalOffset == horizontal && other.VerticalOffset == vertical && state.SelectedDate is null,
            "期間変更は選択を解除し、残高一覧だけを縦スクロールできる");
        failure = true;
        await InvokeAsync(() => Find<Button>(root, "RecordKeywordSearch"));
        await Wait(() => window!.ReceiptHomeReady && state.IsInitialFailure && Find<StackPanel>(root, "BalanceInitialFailure").Visibility == Visibility.Visible);
        failure = false;
        empty = true;
        var beforeRetry = fixture.Requests.Count;
        await InvokeAsync(() => Find<Button>(root, "BalanceInitialRetry"));
        await Wait(() => state.HasLoaded && state.Failure is null && Find<TextBlock>(root, "BalanceEmpty").Visibility == Visibility.Visible);
        Check(list.Items.Count == 0 && fixture.Requests.Skip(beforeRetry).All(path => path.EndsWith("/balances", StringComparison.Ordinal)),
            "残高の再試行だけを行い、0件の中央表示へ復帰");
        // 残高だけの401で既存の認証画面に戻り、古いPage・モデルの購読を解放する。
        fixture.RejectSession = true;
        await state.StartAsync(new("all"));
        await Wait(() => Visible(root, "LoginPage") && view.ViewModel is null);
        Check(true, "残高の認証失効でログインへ戻り古い一覧を切り離す");
    }
}
