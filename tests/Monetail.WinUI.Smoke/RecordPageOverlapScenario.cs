using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Monetail.Windows.Client.Transport;
using Monetail.Windows.Presentation.Receipts;
using Monetail.Windows.Presentation.Transfers;

namespace Monetail.WinUI.Smoke;

public partial class App
{
    private async Task CheckRecordPageOverlap()
    {
        await CheckRecordPageOverlap(receipts: true);
        await CheckRecordPageOverlap(receipts: false);
    }

    private async Task CheckRecordPageOverlap(bool receipts)
    {
        using var fixture = new SyntheticConnection(saved: true) { HasPreviousLedger = true };
        var masters = new PaymentServer();
        fixture.PeopleHandler = (_, _) => Task.FromResult(PaymentServer.Json(masters.People()));
        fixture.UsePaymentPermissions(masters);
        fixture.PaymentsHandler = masters.HandleAsync;
        var reads = new List<string>();
        var firstFill = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var finish = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        async Task<HttpResponseMessage> Page(HttpRequestMessage request, CancellationToken token)
        {
            var query = TransferQueryValues(request.RequestUri!);
            var cursor = query.GetValueOrDefault("cursor", "first");
            int[] numbers = [];
            string? next = null;
            if (query["month"] == "all")
            {
                reads.Add(cursor);
                (numbers, next) = cursor switch
                {
                    "first" => (Enumerable.Range(1, 100).ToArray(), "fill1"),
                    "fill1" when receipts => (Enumerable.Range(1, 98).Append(107).Append(103).ToArray(), "overlap"),
                    "fill1" => (Enumerable.Range(1, 100).ToArray(), "overlap"),
                    "overlap" => (Enumerable.Range(1, 100).ToArray(), "manual"),
                    "manual" => (new[] { 1, 101 }, null),
                    _ => throw new InvalidOperationException($"予期しないカーソル：{cursor}")
                };
                if (cursor == "fill1")
                    await firstFill.Task.WaitAsync(token);
                if (cursor == "manual")
                    await finish.Task.WaitAsync(token);
            }
            var date = new DateTime(2026, 11, 10, 12, 0, 0);
            return receipts
                ? PaymentServer.Json(new ReceiptListInfo(numbers.Select(i => new ReceiptSummaryInfo(RowId(i), date,
                    $"{cursor}{i}", null, masters.ActiveId, i, null, false)).ToArray(), next))
                : PaymentServer.Json(new TransferListInfo(numbers.Select(i => new TransferSummaryInfo(RowId(i), date,
                    $"{cursor}{i}", masters.ActiveId, masters.OtherActiveId, i, null)).ToArray(), next));
        }
        if (receipts)
            fixture.ReceiptsHandler = Page;
        else
            fixture.TransfersHandler = Page;

        var root = await OpenSyntheticWindow(fixture);
        await StartSyntheticAsync();
        var prefix = receipts ? "Receipt" : "Transfer";
        Find<RadioButton>(root, "ReceiptAllPeriods").IsChecked = true;
        var view = Find<UserControl>(root, receipts ? "ReceiptsView" : "TransfersView");
        var list = Find<ListView>(root, prefix + "List");
        await Wait(() => list.Items.Count == 100 && reads.Count == 1);
        list.SelectedIndex = 0;
        var original = list.SelectedItem;
        var more = Find<Button>(root, prefix + "Continue");
        // 既存の各一覧のスモークと同じ合成表示領域。自動補充の予算はレイアウト変更で増えない。
        view.Height = 20000;
        // 初回補充を保留し、取得が始まってから応答だけ返す。以後はサイズ変更・スクロールしない。
        try
        {
            await Wait(() => reads.Count == 2 && reads[^1] == "fill1");
        }
        finally
        {
            firstFill.TrySetResult(true);
        }
        var expectedNumbers = Enumerable.Range(1, 100);
        if (receipts)
            expectedNumbers = expectedNumbers.Append(107).Append(103);
        var expected = expectedNumbers.Select(RowId).ToArray();
        await Wait(() => reads.Count == 3 && list.Items.Count == expected.Length &&
            more.Visibility == Visibility.Visible && more.IsEnabled);
        static Guid RowId(int value) => Guid.Parse(value.ToString("x32"));
        Guid Id(object item) => item switch
        {
            ReceiptListItem receipt => receipt.Receipt.ReceiptId,
            TransferListItem transfer => transfer.TransferId,
            _ => throw new InvalidOperationException("記録一覧の行がありません。")
        };
        Check(reads.SequenceEqual(new[] { "first", "fill1", "overlap" }) &&
            list.Items.Cast<object>().Select(Id).SequenceEqual(expected) && ReferenceEquals(original, list.Items[0]) &&
            ReferenceEquals(original, list.SelectedItem), prefix + "：2回の補充で重複キーは既存行・選択を維持し、新規だけを応答順に追記");

        // 末尾ボタン実操作中も重複だけだったページのカーソルを1回だけ使う。
        await InvokeAsync(() => more);
        try
        {
            await Wait(() => reads.Count == 4 && !more.IsEnabled);
            Check(reads[^1] == "manual" && list.Items.Count == expected.Length && ReferenceEquals(list.SelectedItem, original),
                prefix + "：続きを読み込む操作は全行重複後の次カーソルを1回だけ送り、取得中も行と選択を維持");
        }
        finally
        {
            finish.TrySetResult(true);
        }
        await Wait(() => list.Items.Count == expected.Length + 1 && more.Visibility == Visibility.Collapsed);
        Check(list.Items.Cast<object>().Select(Id).SequenceEqual(expected.Append(RowId(101))) &&
            reads.Count == 4 && ReferenceEquals(original, list.SelectedItem),
            prefix + "：重複を含む最終ページを一度だけ取り込み、対象探索や余分な補充をしない");
    }
}
