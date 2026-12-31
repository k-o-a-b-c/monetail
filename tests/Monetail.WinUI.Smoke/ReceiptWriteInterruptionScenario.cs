using System.Net;
using System.Reflection;
using System.Text.Json.Nodes;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Monetail.Windows.Client.Ledgers;
using Monetail.Windows.Client.Transport;
using Monetail.Windows.Presentation.Receipts;
using Monetail.Windows.Presentation.Transfers;
using Monetail.Windows.Presentation.Workspace;

namespace Monetail.WinUI.Smoke;

public partial class App
{
    private async Task CheckReceiptSaveInterruptedTransfer()
    {
        using var fixture = new SyntheticConnection(saved: true) { HasPreviousLedger = true };
        var masters = new ReceiptRecoveryServer(fixture);
        var store = new SmokeReceiptStore();
        fixture.ReceiptsHandler = store.HandleAsync;
        var reads = new List<string>();
        var late = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var staleId = Guid.NewGuid();
        var currentId = Guid.NewGuid();
        fixture.TransfersHandler = async (request, token) =>
        {
            reads.Add(request.RequestUri!.Query);
            var call = reads.Count;
            if (call == 2)
            {
                using var registration = token.Register(() => cancelled.TrySetResult());
                await late.Task; // 旧GETが離脱後に正常応答を返す。
            }
            return PaymentServer.Json(new TransferListInfo(call == 1 ? [] :
                [new(call == 2 ? staleId : currentId, DateTime.SpecifyKind(DateTime.Today, DateTimeKind.Unspecified), "同月の振替", masters.Payments.ActiveId,
                    masters.Payments.OtherActiveId, 100, null)], null));
        };
        var root = await OpenSyntheticWindow(fixture);
        await StartSyntheticAsync();
        // 編集に必要なマスタを取得済みにする。編集の開き直しは進行中の振替GETを待たない。
        await InvokeAsync(() => Find<Button>(root, "NewReceiptButton"));
        await Wait(() => ReceiptEditing is not null);
        await InvokeAsync(() => Find<Button>(root, "ReceiptBack"));
        await Wait(() => Visible(root, "HomePage") && TransferRuntime("homeResume") is null);
        await InvokeAsync(() => Find<Button>(root, "RecordKeywordSearch"));
        await Wait(() => reads.Count == 2 && Find<ProgressRing>(root, "TransferInitialProgress").IsActive);
        await InvokeAsync(() => Find<Button>(root, "NewReceiptButton"));
        try
        {
            await Wait(() => ReceiptEditing is not null && cancelled.Task.IsCompletedSuccessfully);
        }
        finally { late.TrySetResult(); }
        await FillReceiptForWrite(root, masters.Payments);
        await InvokeAsync(() => Find<Button>(root, "ReceiptRegister"));
        await Wait(() => Visible(root, "HomePage") && window!.ReceiptHomeReady &&
            Find<ListView>(root, "ReceiptList").SelectedItem is ReceiptListItem &&
            Find<ListView>(root, "TransferList").Items.Count == 1);
        var row = ((TransferListItem)Find<ListView>(root, "TransferList").Items[0]).TransferId;
        Check(store.Writes.Count == 1 && store.Writes[0].Method == HttpMethod.Post &&
            ((ReceiptListItem)Find<ListView>(root, "ReceiptList").SelectedItem).ReceiptId == store.Writes[0].Id &&
            reads.Count == 3 && reads[1] == reads[2] && !reads[2].Contains("cursor=", StringComparison.Ordinal) &&
            row == currentId && !Find<InfoBar>(root, "RecordWriteNotice").IsOpen,
            "実登録を1回だけ送信し、同月で中断した振替先頭GETだけ1回再開する。旧結果は行・選択・通知を変更しない");
    }

    private async Task CheckReceiptDeleteInterruptedCursor()
    {
        using var fixture = new SyntheticConnection(saved: true) { HasPreviousLedger = true };
        var server = new ReceiptRecoveryServer(fixture);
        var detail = fixture.ReceiptsHandler!;
        var writes = 0;
        fixture.ReceiptsHandler = (r, token) =>
        {
            if (r.Method == HttpMethod.Delete)
            {
                var body = JsonNode.Parse(WriteRequestCapture.Read(r, replay: true))!;
                if (body["revision"]!.GetValue<Guid>() != server.Revision || Guid.Parse(r.RequestUri!.Segments[^1]) != server.Id)
                    throw new InvalidOperationException("削除の対象/版が一致しません。");
                writes++;
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NoContent));
            }
            if (!r.RequestUri!.AbsolutePath.EndsWith("/receipts", StringComparison.Ordinal)) return detail(r, token);
            return Task.FromResult(PaymentServer.Json(new ReceiptListInfo(writes == 0 ?
                [new(server.Id, DateTime.SpecifyKind(DateTime.Today, DateTimeKind.Unspecified), "既存", null, server.Payments.ActiveId, 100, null, false)] : [], null)));
        };
        var reads = new List<Uri>();
        var currentId = Guid.NewGuid();
        var staleId = Guid.NewGuid();
        fixture.TransfersHandler = (r, _) =>
        {
            var uri = r.RequestUri!;
            reads.Add(uri);
            var query = TransferQueryValues(uri);
            TransferSummaryInfo Row(Guid id, string name) => new(id, DateTime.SpecifyKind(DateTime.Today, DateTimeKind.Unspecified), name, server.Payments.ActiveId, server.Payments.OtherActiveId, 100, null);
            var append = query.ContainsKey("cursor");
            return Task.FromResult(PaymentServer.Json(query["month"] != "all"
                ? new TransferListInfo([], null) : append
                ? new TransferListInfo([Row(reads.Count(x => x.Query.Contains("cursor=")) == 1 ? staleId : currentId, "続き")], null)
                : new TransferListInfo(Enumerable.Range(1, 100).Select(n => Row(Guid.Parse(n.ToString("x32")), "既存" + n)).ToArray(), "next")));
        };
        var root = await OpenSyntheticWindow(fixture);
        await StartSyntheticAsync();
        await Wait(() => TransferRuntime("homeResume") is null);
        // 実通信/詳細GETは同一のClientSession。最初の追加GETを受信してから一覧VMへ返す直前だけ
        // 保留することで、認証の排他を変えず、旧結果が新しい追加GETよりも後着する順序を決定的にする。
        var api = ((ClientConnection)TransferRuntime("connection")!).Api;
        var ledger = Guid.Parse(fixture.LedgerDetailsPath.Split('/')[2]);
        var late = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var appendStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var appendCount = 0;
        var search = new RecordSearchState(DateOnly.FromDateTime(DateTime.Today));
        var receipts = new ReceiptListViewModel((q, ct) => api.ListReceiptsAsync(ledger, q, ct), search, id => api.PaymentName(ledger, id));
        var transfers = new TransferListViewModel(async (q, ct) =>
        {
            var result = await api.ListTransfersAsync(ledger, q, ct);
            if (q.Cursor is not null && ++appendCount == 1)
            {
                appendStarted.SetResult();
                await late.Task;
            }
            return result;
        }, search, id => api.PaymentName(ledger, id));
        const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Instance;
        typeof(MainWindow).GetMethod("ResetRecordHome", flags)!.Invoke(window, []);
        var home = new RecordHomeViewModel(search, receipts, transfers, new((_, _) => Task.FromResult(new BalanceListInfo([], null))));
        receipts.OpenRequested += window!.OpenReceiptEditorAsync;
        typeof(MainWindow).GetField("recordHome", flags)!.SetValue(window, home);
        ShowHomeTestPage(root, "HomePage");
        await Wait(() => window.ReceiptHomeReady && TransferRuntime("homeResume") is null);
        Find<RadioButton>(root, "ReceiptAllPeriods").IsChecked = true;
        ListView List() => Find<ListView>(root, "TransferList");
        await Wait(() => List().Items.Count == 100 && !transfers.IsLoading);
        var rows = List().Items.Cast<TransferListItem>().ToArray();
        List().SelectedItem = rows[4];
        List().ScrollIntoView(rows[79]);
        await Settle();
        var pending = transfers.ObserveViewportAsync(79, true, true);
        try
        {
            await Wait(() => appendStarted.Task.IsCompletedSuccessfully);
            var offset = All(List()).OfType<ScrollViewer>().First().VerticalOffset;
            Check(offset > 0 && transfers.IsContinuationLoading, "非先頭位置で全期間の追加GETを保留");
            Find<ListView>(root, "ReceiptList").SelectedIndex = 0;
            await DoubleClickRecordRow(root, "ReceiptList");
            await Wait(() => ReceiptEditing?.ReceiptId == server.Id && !transfers.IsLoading);
            await InvokeAsync(() => Find<Button>(root, "ReceiptDeleteButton"));
            await ConfirmReceipt(root, true);
            await Wait(() => Visible(root, "HomePage") && List().IsLoaded && List().Items.Count == 101 && !transfers.IsLoading &&
                ReferenceEquals(List().SelectedItem, rows[4]) && Math.Abs(All(List()).OfType<ScrollViewer>().First().VerticalOffset - offset) < 1);
            late.SetResult();
            await pending;
            await Settle();
            var cursors = reads.Where(u => u.Query.Contains("cursor=", StringComparison.Ordinal)).ToArray();
            Check(writes == 1 && cursors.Length == 2 && cursors[0].Query == cursors[1].Query &&
                TransferQueryValues(cursors[1])["month"] == "all" && TransferQueryValues(cursors[1])["cursor"] == "next" &&
                rows.SequenceEqual(List().Items.Cast<TransferListItem>().Take(100)) &&
                List().Items.Count == 101 && ((TransferListItem)List().Items[100]).TransferId == currentId &&
                ReferenceEquals(List().SelectedItem, rows[4]) && Math.Abs(All(List()).OfType<ScrollViewer>().First().VerticalOffset - offset) < 1 &&
                Find<ListView>(root, "ReceiptList").SelectedItem is null,
                "実削除は1回、全期間の振替は同一カーソルを1回だけ再開。旧応答後も取得済み100行・選択・位置と正しい末尾1行を保つ");
        }
        finally { late.TrySetResult(); }
    }
}
