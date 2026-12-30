using System.Globalization;
using System.Net;
using Monetail.Domain.Text;
using System.Text.Json.Nodes;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Monetail.Windows.Client.Transport;
using Monetail.Windows.Presentation.Receipts;
using Monetail.WinUI.Input;

namespace Monetail.WinUI.Smoke;

public partial class App
{
    // 認証・通信・入力画面は製品経路を使い、サーバーの永続化だけを置換する。
    private sealed class SmokeReceiptStore
    {
        internal readonly Dictionary<Guid, JsonObject> Rows = [];
        internal readonly List<(HttpMethod Method, Guid Id, JsonObject Body)> Writes = [];
        internal int ListReads, DetailReads;
        internal string? LastMonth, LastShopQuery;
        internal bool LoseCreateResponse;
        private readonly Dictionary<Guid, Guid> successfulCreates = [];
        internal ReceiptSummaryInfo[] Summaries() => Rows.Select(pair =>
        {
            var row = pair.Value;
            return new ReceiptSummaryInfo(pair.Key, row["transactionAt"]!.GetValue<DateTime>(),
                row["shopName"]!.GetValue<string>(), null, row["paymentMethodId"]!.GetValue<Guid>(),
                100, null, row["isProvisional"]!.GetValue<bool>());
        }).OrderByDescending(r => r.TransactionAt).ThenByDescending(r => r.ReceiptId).ToArray();
        internal async Task<HttpResponseMessage> HandleAsync(HttpRequestMessage request, CancellationToken token)
        {
            var uri = request.RequestUri!;
            var list = uri.AbsolutePath.EndsWith("/receipts", StringComparison.Ordinal);
            if (request.Method == HttpMethod.Get && list)
            {
                ListReads++;
                var query = TransferQueryValues(uri);
                LastMonth = query["month"];
                LastShopQuery = query.GetValueOrDefault("q");
                var matches = Summaries().Where(r => (LastMonth == "all" ||
                    r.TransactionAt.ToString("yyyy-MM", CultureInfo.InvariantCulture) == LastMonth) &&
                    SearchText.Contains(r.ShopName, LastShopQuery));
                return PaymentServer.Json(new ReceiptListInfo(matches.ToArray(), null));
            }
            var id = list ? Guid.Empty : Guid.Parse(uri.Segments[^1]);
            if (request.Method == HttpMethod.Get)
            {
                DetailReads++;
                return Rows.TryGetValue(id, out var stored) ? PaymentServer.Json(stored) : NotFoundProblem();
            }
            var capture = request.Method == HttpMethod.Delete ? WriteRequestCapture.Read(request, replay: true)
                : await WriteRequestCapture.ReadReplayBodyAsync(request, token);
            var body = JsonNode.Parse(capture)!.AsObject();
            var requestId = body["requestId"]!.GetValue<Guid>();
            var replay = request.Method == HttpMethod.Post && successfulCreates.TryGetValue(requestId, out id);
            if (list && !replay) id = Guid.CreateVersion7();
            Writes.Add((request.Method, id, body));
            if (replay) return Created();
            HttpResponseMessage Created()
            {
                var response = new HttpResponseMessage(HttpStatusCode.Created);
                response.Headers.Location = new Uri(uri.AbsolutePath + "/" + id.ToString("D"), UriKind.Relative);
                return response;
            }
            if (!list && (!Rows.TryGetValue(id, out var previous) ||
                !JsonNode.DeepEquals(previous["revision"], body["revision"]))) return RevisionProblem();
            if (request.Method == HttpMethod.Delete)
            {
                Rows.Remove(id);
                return new(HttpStatusCode.NoContent);
            }
            var result = body.DeepClone().AsObject();
            result.Remove("requestId");
            result["receiptId"] = id;
            result["revision"] = Guid.NewGuid();
            foreach (var g in result["groups"]!.AsArray())
            {
                var group = g!.AsObject();
                group["groupId"] ??= Guid.NewGuid();
                foreach (var detail in group["details"]!.AsArray())
                    detail!.AsObject()["detailId"] ??= Guid.NewGuid();
            }
            Rows[id] = result;
            if (!list) return new(HttpStatusCode.NoContent);
            successfulCreates.Add(requestId, id);
            if (LoseCreateResponse)
            {
                LoseCreateResponse = false;
                throw new HttpRequestException("書込後に応答を喪失");
            }
            return Created();
        }
    }

    private async Task FillReceiptForWrite(FrameworkElement root, PaymentServer payments)
    {
        await EnterReceiptHistoryText(root, "ReceiptShopName", "日用品店");
        await PressReceiptKey(0x09);
        await WaitForHistory(() => ReceiptEditing!.Header.ShopName == "日用品店" &&
            ReferenceEquals(FocusManager.GetFocusedElement(root.XamlRoot), ReceiptHistoryInput(root, "ReceiptShopLocation")));
        var choice = Find<ComboBox>(root, "ReceiptEditorPayment");
        choice.SelectedItem = choice.Items.OfType<ReceiptPaymentChoice>().Single(c => c.Id == payments.ActiveId);
        await WaitForHistory(() => ReceiptEditing!.Header.PaymentMethodId == payments.ActiveId);
        var time = Find<TimeInputBox>(root, "ReceiptTime");
        time.Text = "12:30:00";
        time.Complete();
        Find<ComboBox>(root, "ReceiptCategoryChoice").SelectedIndex = 0;
        await InvokeAsync(() => Find<Button>(root, "ReceiptCategoryAdd"));
        await Wait(() => ReceiptEditing!.Groups.Count == 1);
        await EnterReceiptHistoryText(root, "ReceiptItemName", "品物");
        Find<TextBox>(root, "ReceiptItemPrice").Text = "100";
        SelectReceiptTax(Find<ComboBox>(root, "ReceiptItemTax"), null);
        await InvokeAsync(() => Find<Button>(root, "ReceiptDetailApply"));
        await WaitForHistory(() => ReceiptEditing!.SelectedGroup!.Details.Count == 1 &&
            ReceiptEditing.SelectedGroup.Details[0].Values.Name == "品物" && ReceiptEditing.SelectedGroup.Details[0].Values.UnitPrice == 100);
        await WaitForHistory(() => ReceiptEditing!.Header.PaymentMethodId == payments.ActiveId &&
            !ReceiptView.ViewModel!.HasUnappliedInput && Find<Button>(root, "ReceiptRegister").IsEnabled);
    }

    private async Task CheckReceiptWrites()
    {
        using var fixture = new SyntheticConnection(saved: true) { HasPreviousLedger = true };
        var master = new ReceiptRecoveryServer(fixture);
        var server = new SmokeReceiptStore();
        fixture.ReceiptsHandler = server.HandleAsync;
        var transferReads = 0;
        var failTransfer = false;
        fixture.TransfersHandler = (_, _) =>
        {
            transferReads++;
            return Task.FromResult(failTransfer ? new HttpResponseMessage(HttpStatusCode.TooManyRequests)
                : PaymentServer.Json(new TransferListInfo([], null)));
        };
        var root = await OpenSyntheticWindow(fixture);
        await StartSyntheticAsync();
        Find<RadioButton>(root, "ReceiptAllPeriods").IsChecked = true;
        await Wait(() => window!.ReceiptHomeReady && window.TransferHomeReady && transferReads == 2);
        Find<TextBox>(root, "RecordKeyword").Text = " 店";
        await InvokeAsync(() => Find<Button>(root, "RecordKeywordSearch"));
        await Wait(() => window!.ReceiptHomeReady && transferReads == 3 && server.LastShopQuery == " 店");
        var beforeSave = transferReads;
        ListView List() => Find<ListView>(root, "ReceiptList");
        InfoBar Notice() => Find<InfoBar>(root, "RecordWriteNotice");
        async Task<Guid> Saved()
        {
            await Wait(() => Visible(root, "HomePage") && List().IsLoaded && TransferRuntime("homeResume") is null &&
                List().SelectedItem is ReceiptListItem item && item.ReceiptId == server.Writes[^1].Id);
            return ((ReceiptListItem)List().SelectedItem).ReceiptId;
        }
        async Task OpenSelected()
        {
            await DoubleClickRecordRow(root, "ReceiptList");
            await Wait(() => ReceiptEditing?.ReceiptId is not null && Find<Button>(root, "ReceiptDeleteButton").IsLoaded);
        }
        await InvokeAsync(() => Find<Button>(root, "NewReceiptButton"));
        await Wait(() => ReceiptEditing is not null);
        await FillReceiptForWrite(root, master.Payments);
        await EnterReceiptHistoryText(root, "ReceiptShopName", " 店 ");
        var name = ReceiptHistoryInput(root, "ReceiptItemName");
        await ActivateReceiptInputWindowAsync();
        await FocusTransferControl(name);
        Check(name.Text == "" && !Find<AutoSuggestBox>(root, "ReceiptItemName").IsSuggestionListOpen &&
            Find<Button>(root, "ReceiptRegister").IsEnabled, "品名入力直前は明細反映済みで候補は閉じ、全体登録できる");
        // 実キーを続けて投入し、内部TextBox・外側の遅延通知・モデルのどれも途中で待たない。
        SendReceiptKey(0x37);
        SendReceiptKey(0x0D, 0x11);
        await WaitForHistory(() => ReceiptEditing?.HasUnappliedChanges == true && !Find<Button>(root, "ReceiptRegister").IsEnabled);
        Check(server.Writes.Count == 0 && name.Text == "7" && ReceiptEditing!.Draft?.Name == "7" &&
            ReceiptEditing.SelectedGroup!.Details.Single().Values.Name == "品物",
            "品名入力直後のCtrl+Enterでは登録せず、入力は未反映のまま既存明細を保持");
        await EnterReceiptHistoryText(root, "ReceiptItemName", "");
        await Wait(() => Find<Button>(root, "ReceiptRegister").IsEnabled);
        failTransfer = true;
        await InvokeAsync(() => Find<Button>(root, "ReceiptRegister"));
        var first = await Saved();
        await Wait(() => Notice().IsOpen && Visible(root, "TransferInitialRetry"));
        var firstGroup = server.Rows[first]["groups"]![0]!;
        Check(server.Writes.Count == 1 && server.Writes[0].Method == HttpMethod.Post && transferReads == beforeSave + 1 &&
            server.Writes[0].Body["shopName"]!.GetValue<string>() == "店" &&
            List().SelectedItem is ReceiptListItem saved && saved.ReceiptId == first && saved.ShopName == "店" &&
            server.LastMonth == server.Rows[first]["transactionAt"]!.GetValue<DateTime>().ToString("yyyy-MM", CultureInfo.InvariantCulture) &&
            string.IsNullOrEmpty(server.LastShopQuery) && string.IsNullOrEmpty(Find<TextBox>(root, "RecordKeyword").Text) && !Find<RadioButton>(root, "ReceiptAllPeriods").IsChecked.GetValueOrDefault(),
            "「 店 」は1 POSTで「店」として保存し、「 店」の検索条件を解除した月一覧GETで保存行を選択。振替GETの失敗で再送しない");
        await OpenSelected();
        await EnterReceiptHistoryText(root, "ReceiptShopName", "更新した店名");
        await InvokeAsync(() => Find<Button>(root, "ReceiptUpdate"));
        await ConfirmReceipt(root, false);
        Check(server.Writes.Count == 1 && ReceiptEditing!.Header.ShopName == "更新した店名",
            "更新確認を取り消すと要求を送らず編集を保持する");
        var shop = ReceiptHistoryInput(root, "ReceiptShopName");
        await ActivateReceiptInputWindowAsync();
        await FocusTransferControl(shop);
        Check(shop.Text == "更新した店名" && !Find<AutoSuggestBox>(root, "ReceiptShopName").IsSuggestionListOpen &&
            Find<Button>(root, "ReceiptUpdate").IsEnabled, "有効な既存レシートで店名候補が閉じた状態から更新できる");
        shop.Select(shop.Text.Length, 0);
        SendReceiptKey(0x37);
        SendReceiptKey(0x0D, 0x11);
        await ConfirmReceipt(root, true);
        await Saved();
        var update = server.Writes[1];
        Check(server.Writes.Count == 2 && update.Method == HttpMethod.Put && update.Id == first &&
            update.Body["shopName"]!.GetValue<string>() == "更新した店名7" && update.Body["revision"] is not null &&
            JsonNode.DeepEquals(firstGroup["groupId"], update.Body["groups"]![0]!["groupId"]) &&
            JsonNode.DeepEquals(firstGroup["details"]![0]!["detailId"], update.Body["groups"]![0]!["details"]![0]!["detailId"]) &&
            server.Rows.Count == 1 && Notice().IsOpen && Visible(root, "TransferInitialRetry") && transferReads == beforeSave + 1,
            "店名入力直後のCtrl+Enterは最新文字を含むPUTを1回だけ送り、版・子IDと未復旧の振替通知を維持");
        failTransfer = false;
        var receiptReads = server.ListReads;
        await InvokeAsync(() => Find<Button>(root, "TransferInitialRetry"));
        await Wait(() => !Notice().IsOpen && Visible(root, "TransferEmpty"));
        Check(transferReads == beforeSave + 2 && server.ListReads == receiptReads && server.Writes.Count == 2 &&
            List().SelectedItem is ReceiptListItem selected && selected.ReceiptId == first,
            "振替だけを1回再取得しレシートの行選択を保持、確定した書込は再送しない");

        await OpenSelected();
        await InvokeAsync(() => Find<Button>(root, "ReceiptReuse"));
        await ConfirmReceipt(root, true);
        var reused = await Saved();
        var reuse = server.Writes[2];
        Check(reused != first && server.Rows.Count == 2 && reuse.Method == HttpMethod.Post && !reuse.Body.ContainsKey("revision") &&
            reuse.Body["groups"]![0]!["groupId"] is null && reuse.Body["groups"]![0]!["details"]![0]!["detailId"] is null &&
            reuse.Body["shopName"]!.GetValue<string>() == "更新した店名7", "流用登録は無変更でも実行でき、元の版・親子IDを使わない別レシート");
        await OpenSelected();
        var version = server.Rows[reused]["revision"]!.DeepClone();
        await InvokeAsync(() => Find<Button>(root, "ReceiptDeleteButton"));
        await ConfirmReceipt(root, false);
        Check(server.Writes.Count == 3 && ReceiptEditing!.ReceiptId == reused, "削除取消は元の編集に戻り、DELETEしない");
        await InvokeAsync(() => Find<Button>(root, "ReceiptDeleteButton"));
        await ConfirmReceipt(root, true);
        await Wait(() => Visible(root, "HomePage") && List().IsLoaded && window!.ReceiptHomeReady && List().Items.Count == 1);
        Check(server.Writes.Count == 4 && server.Writes[3].Method == HttpMethod.Delete && server.Writes[3].Id == reused &&
            JsonNode.DeepEquals(server.Writes[3].Body["revision"], version) && server.Rows.ContainsKey(first) &&
            List().SelectedItem is null && transferReads == beforeSave + 2, "削除は表示中の版だけを使い、元のレシートを残して未選択で戻る");
    }
}
