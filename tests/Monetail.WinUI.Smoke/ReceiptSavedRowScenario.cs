using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Monetail.Domain.Receipts;
using Monetail.Windows.Client.Ledgers;
using Monetail.Windows.Client.Transport;
using Monetail.Windows.Presentation.Workspace;
using Monetail.WinUI.Views.Workspace;
using Windows.Foundation;

namespace Monetail.WinUI.Smoke;

public partial class App
{
    private async Task CheckReceiptSavedRows()
    {
        using var fixture = new SyntheticConnection(saved: true) { HasPreviousLedger = true };
        var masters = new PaymentServer();
        var methods = new PaymentMethodsInfo(masters.Rows.ToArray(),
            masters.People().People.Select(p => new PaymentOwnerOrderInfo(p.PersonId, Guid.NewGuid())).ToArray());
        var saved = new ReceiptSnapshot(new(2026, 11, 10), "店舗", null, masters.ActiveId,
            TaxInclusionMode.Inclusive, TaxRoundingMode.Floor, null, null, null,
            [new(null, Guid.NewGuid(), null, [new(null, 0, "品名", 1, 1, 0, 0, null, ExpenseType.Variable, OccurrenceType.Regular, null, [masters.Mine])])], false);
        var rows = Enumerable.Range(1, 450).Select(i => new ReceiptSummaryInfo(Guid.Parse(i.ToString("x32")),
            saved.TransactionAt.AddSeconds(450 - i), saved.ShopName, null, saved.PaymentMethodId, 1, null, false)).ToArray();
        var reads = new List<Dictionary<string, string>>();
        var committed = false;
        fixture.PeopleHandler = (_, _) => Task.FromResult(PaymentServer.Json(masters.People()));
        fixture.UsePaymentPermissions(masters);
        fixture.PaymentsHandler = masters.HandleAsync;
        fixture.ReceiptsHandler = (request, _) =>
        {
            var query = TransferQueryValues(request.RequestUri!);
            if (request.Method != HttpMethod.Get || !request.RequestUri!.AbsolutePath.EndsWith("/receipts") ||
                query.ContainsKey("cursor") || query.ContainsKey("focusReceiptId"))
                throw new InvalidOperationException("この復帰に必要なのは通常の一覧GETだけです。");
            reads.Add(query);
            return Task.FromResult(PaymentServer.Json(new ReceiptListInfo(committed && query["month"] == "2026-11" ? rows : [], null)));
        };
        var root = await OpenSyntheticWindow(fixture);
        await StartSyntheticAsync();
        var home = Find<RecordHomePage>(root, "HomePage").ViewModel ?? throw new InvalidOperationException("ホームVMがありません。");
        var list = Find<ListView>(root, "ReceiptList");
        Find<RadioButton>(root, "ReceiptAllPeriods").IsChecked = true;
        await Wait(() => reads.Count == 2 && window!.ReceiptHomeReady);
        var owner = Find<ComboBox>(root, "ReceiptOwner");
        owner.SelectedItem = owner.Items.Cast<RecordFilterChoice>().Single(choice => choice.Id == masters.Mine);
        await Wait(() => reads.Count == 3 && window!.ReceiptHomeReady);
        var keyword = Find<TextBox>(root, "RecordKeyword");
        keyword.Text = "別の店名";
        await InvokeAsync(() => Find<Button>(root, "RecordKeywordSearch"));
        await Wait(() => reads.Count == 4 && window!.ReceiptHomeReady);
        Check(reads[^1]["month"] == "all" && reads[^1]["q"] == keyword.Text, "保存前は全期間と入力した店名が確定済み");

        // 大量行の位置復元を独立に検証。保存済みIDを受け取るホームの入口から、実際のGET・ListViewを確認する。
        committed = true;
        var id = rows[^1].ReceiptId;
        var before = reads.Count;
        await home.ShowSavedReceiptAsync(id, saved, methods);
        var scroll = All(list).OfType<ScrollViewer>().First();
        await Wait(() => home.Receipts.SelectedReceiptId == id && list.SelectedItem is not null &&
            list.ContainerFromItem(list.SelectedItem) is FrameworkElement { IsLoaded: true, ActualHeight: > 0 } item &&
            item.TransformToVisual(scroll).TransformPoint(new Point()).Y >= 0 &&
            item.TransformToVisual(scroll).TransformPoint(new Point()).Y < scroll.ViewportHeight);
        Check(reads.Count == before + 1 && reads[^1]["month"] == "2026-11" &&
            reads[^1]["ownerPersonId"] == masters.Mine.ToString("D") && string.IsNullOrEmpty(reads[^1].GetValueOrDefault("q")) &&
            Find<TextBox>(root, "ReceiptMonth").Text == "2026-11" && keyword.Text == "" && list.Items.Count == rows.Length &&
            ReferenceEquals(list.SelectedItem, home.Receipts.SelectedItem),
            "全期間から取引月へ戻り、一致する人物だけを残す。月全件GETの450行目を選択して画面内に表示");

        before = reads.Count;
        await home.ShowSavedReceiptAsync(Guid.NewGuid(), saved, methods);
        await Settle();
        Check(reads.Count == before + 1 && home.Receipts.Failure is null && list.SelectedItem is null && list.Items.Count == rows.Length,
            "同じ月でも保存IDが見つからなければ追加GETせず、別の行を選ばない");
    }
}
