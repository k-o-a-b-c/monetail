using System.Net;
using System.Net.Http.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Monetail.Windows.Client.Transport;
using Monetail.Windows.Presentation.Transfers;

namespace Monetail.WinUI.Smoke;

public partial class App
{
    private async Task CheckRecordWriteRecovery(bool repeatSave)
    {
        using var fixture = new SyntheticConnection(saved: true) { HasPreviousLedger = true };
        var masters = new PaymentServer();
        var server = new TransferInputServer(masters);
        var receiptReads = 0;
        var transferReads = 0;
        var failReceipts = false;
        var failTransfers = false;
        fixture.PeopleHandler = (_, _) => Task.FromResult(PaymentServer.Json(masters.People()));
        fixture.UsePaymentPermissions(masters);
        fixture.PaymentsHandler = masters.HandleAsync;
        fixture.ReceiptsHandler = (_, _) =>
        {
            receiptReads++;
            return Task.FromResult(failReceipts
                ? new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)
                {
                    Content = JsonContent.Create(new
                    {
                        type = "https://github.com/k-o-a-b-c/monetail/blob/main/docs/specs/api/common/errors.md#store_unavailable",
                        title = "一時停止", detail = "時間をおいてください。", status = 503
                    }, mediaType: new("application/problem+json"))
                }
                : PaymentServer.Json(new ReceiptListInfo([], null)));
        };
        fixture.TransfersHandler = async (request, token) =>
        {
            if (request.Method == HttpMethod.Get && request.RequestUri!.AbsolutePath.EndsWith("/transfers", StringComparison.Ordinal))
            {
                transferReads++;
                if (failTransfers)
                    return new(HttpStatusCode.TooManyRequests);
            }
            return await server.HandleAsync(request, token);
        };

        var root = await OpenSyntheticWindow(fixture);
        await StartSyntheticAsync();
        // 全期間からの登録で保存月に切り替え、成功した書込の後で指定した一覧の読取だけを失敗させる。
        Find<RadioButton>(root, "ReceiptAllPeriods").IsChecked = true;
        await Wait(() => window!.ReceiptHomeReady && window.TransferHomeReady &&
            receiptReads == 2 && transferReads == 2);
        await InvokeAsync(() => Find<Button>(root, "TransferRegisterPlaceholder"));
        await Wait(() => TransferEditing is not null);
        await FillTransfer(root, masters);
        failReceipts = true;
        failTransfers = !repeatSave;
        var before = (Receipts: receiptReads, Transfers: transferReads);
        await InvokeAsync(() => Find<Button>(root, "TransferSave"));
        InfoBar Notice() => Find<InfoBar>(root, "RecordWriteNotice");
        await Wait(() => Visible(root, "HomePage") && Notice().IsOpen && TransferRuntime("homeResume") is null);
        var id = server.Rows.Values.Single().TransferId;
        if (repeatSave)
        {
            ListView List() => Find<ListView>(root, "TransferList");
            // 復帰直後は新PageのLoaded前にもhomeResumeはnull。画面が接続されてから各状態を読む。
            bool Returned() => Find<Page>(root, "HomePage").IsLoaded && List().IsLoaded &&
                TransferRuntime("homeResume") is null;
            bool ReceiptRetryReady() => InvokeTargetReady(Find<Button>(root, "ReceiptInitialRetry"));
            bool TransferRetryHidden() => Find<StackPanel>(root, "TransferInitialFailure").Visibility == Visibility.Collapsed;
            string State() => $"receiptRetryReady={ReceiptRetryReady()}, transferFailure={Find<StackPanel>(root, "TransferInitialFailure").Visibility}, " +
                $"GET(receipt,transfer)=({receiptReads - before.Receipts},{transferReads - before.Transfers}), writes={string.Join(",", server.Writes.Select(write => write.Method.Method))}";
            await Wait(() => Returned() && List().SelectedItem is TransferListItem saved && saved.TransferId == id);
            Check(ReceiptRetryReady() && TransferRetryHidden() &&
                receiptReads == before.Receipts + 1 && transferReads == before.Transfers + 1 &&
                server.Writes.Count == 1 && server.Writes[0].Method == HttpMethod.Post,
                $"保存月への切替後、振替は復旧してもレシートの更新失敗と通知が残る：{State()}");

            await InvokeAsync(() => Find<Button>(root, "TransferRegisterPlaceholder"));
            await Wait(() => TransferEditing is not null);
            await FillTransfer(root, masters, "二回目");
            await InvokeAsync(() => Find<Button>(root, "TransferSave"));
            await Wait(() => Visible(root, "HomePage") && Returned() &&
                List().SelectedItem is TransferListItem second && second.TransferId != id && second.Name == "二回目");
            var secondId = server.Rows.Keys.Single(key => key != id);
            Check(Notice().IsOpen && Notice().Message == "保存しました。一覧を更新できませんでした" &&
                ReceiptRetryReady() && TransferRetryHidden() &&
                receiptReads == before.Receipts + 1 && transferReads == before.Transfers + 2 &&
                server.Writes.Count == 2 && server.Writes[1].Method == HttpMethod.Post,
                $"同条件の2回目の保存は振替だけを更新し、未解消のレシート失敗を通知から消さない：{State()}");

            failReceipts = false;
            await InvokeAsync(() => Find<Button>(root, "ReceiptInitialRetry"));
            await Wait(() => !Notice().IsOpen && Visible(root, "ReceiptEmpty"));
            Check(receiptReads == before.Receipts + 2 && transferReads == before.Transfers + 2 &&
                server.Writes.Count == 2 && List().SelectedItem is TransferListItem row && row.TransferId == secondId,
                "レシートの再試行で必要なGETを1回だけ実行し、選択を保ち、確定済みの2回のPOSTを再送しない");
            return;
        }
        Check(Notice().Message == "保存しました。一覧を更新できませんでした" && Notice().ActionButton is null &&
            server.Writes.Count == 1 && server.Writes[0].Method == HttpMethod.Post &&
            receiptReads == before.Receipts + 1 && transferReads == before.Transfers + 1 &&
            Visible(root, "ReceiptInitialRetry") && Visible(root, "TransferInitialRetry") &&
            !Visible(root, "ReceiptEmpty") && !Visible(root, "TransferEmpty"),
            "登録成功後の両一覧失敗は成功通知と一覧別再試行を表示し、失敗を0件にしない");

        Check(Visible(root, "ReceiptInitialError") && Visible(root, "TransferInitialError") &&
            Find<TextBlock>(root, "ReceiptInitialError").Text == "サーバーが一時的に利用できません。" &&
            Find<TextBlock>(root, "TransferInitialError").Text == "操作回数の上限に達しました。しばらく待って再試行してください。",
            "ホームの成功通知とは別に各一覧内に503と429の理由を表示する");

        failReceipts = false;
        await InvokeAsync(() => Find<Button>(root, "ReceiptInitialRetry"));
        await Wait(() => Visible(root, "ReceiptEmpty") && window!.ReceiptHomeReady);
        Check(Notice().IsOpen && Visible(root, "TransferInitialRetry") && !Visible(root, "ReceiptInitialRetry") &&
            receiptReads == before.Receipts + 2 && transferReads == before.Transfers + 1 && server.Writes.Count == 1,
            "レシートだけ復旧しても通知は残り、振替GETとPOSTは再送しない");

        failTransfers = false;
        await FocusTransferControl(Find<TextBox>(root, "RecordKeyword"));
        await PressReceiptKey(0x0D);
        await Wait(() => !Notice().IsOpen && Find<ListView>(root, "TransferList").SelectedItem is TransferListItem item && item.TransferId == id);
        Check(receiptReads == before.Receipts + 3 && transferReads == before.Transfers + 2 && server.Writes.Count == 1,
            "同条件の明示検索で両一覧を1回ずつ再取得し、保存した振替行を選択して通知終了");

        await window!.OpenTransferEditorAsync(id);
        await Wait(() => TransferEditing is not null && Find<Button>(root, "TransferDelete").IsEnabled);
        var beforeDelete = (Receipts: receiptReads, Transfers: transferReads);
        failTransfers = true;
        await InvokeAsync(() => Find<Button>(root, "TransferDelete"));
        await ConfirmTransfer(root, ContentDialogResult.Primary);
        await Wait(() => Visible(root, "HomePage") && Notice().IsOpen && Visible(root, "TransferInitialRetry"));
        Check(Notice().Message == "削除しました。一覧を更新できませんでした" && Notice().ActionButton is null &&
            server.Rows.Count == 0 && server.Writes.Count == 2 && server.Writes[1].Method == HttpMethod.Delete &&
            receiptReads == beforeDelete.Receipts && transferReads == beforeDelete.Transfers + 1,
            "削除は成功し、失敗した振替一覧にだけ再試行を表示する");
        failTransfers = false;
        await InvokeAsync(() => Find<Button>(root, "TransferInitialRetry"));
        await Wait(() => !Notice().IsOpen && Visible(root, "TransferEmpty"));
        Check(Find<ListView>(root, "TransferList").SelectedItem is null && server.Writes.Count == 2 &&
            receiptReads == beforeDelete.Receipts && transferReads == beforeDelete.Transfers + 2,
            "削除後の個別再試行は振替GETだけで復旧し、他一覧・DELETEを送らず未選択");
    }
}
