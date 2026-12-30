using Microsoft.UI.Xaml.Controls;
using Monetail.Windows.Client.Transport;

namespace Monetail.WinUI.Smoke;

public partial class App
{
    private async Task CheckRecordMasterFailure()
    {
        // 一覧本体ではなく、その前に必要な人物・支払方法のHTTP要求を失敗させる。
        foreach (var failPeople in new[] { true, false })
        {
            using var fixture = new SyntheticConnection(saved: true) { HasPreviousLedger = true };
            var masters = new PaymentServer();
            var receiptGets = 0;
            var transferGets = 0;
            var fail = true;
            fixture.UsePaymentPermissions(masters);
            fixture.PeopleHandler = (_, _) => fail && failPeople
                ? Task.FromException<HttpResponseMessage>(new HttpRequestException("synthetic master network error"))
                : Task.FromResult(PaymentServer.Json(masters.People()));
            fixture.PaymentsHandler = (request, ct) => fail && !failPeople
                ? Task.FromException<HttpResponseMessage>(new TaskCanceledException("synthetic master response timeout"))
                : masters.HandleAsync(request, ct);
            fixture.ReceiptsHandler = (_, _) =>
            {
                receiptGets++;
                return Task.FromResult(PaymentServer.Json(new ReceiptListInfo([], null)));
            };
            fixture.TransfersHandler = (_, _) =>
            {
                transferGets++;
                return Task.FromResult(PaymentServer.Json(new TransferListInfo([], null)));
            };

            var root = await OpenSyntheticWindow(fixture);
            await StartSyntheticAsync();
            await Wait(() => Visible(root, "ReceiptInitialError") && Visible(root, "TransferInitialError"));
            var expected = failPeople ? "サーバーと通信できませんでした。" : "通信がタイムアウトしました。";
            Check(Find<TextBlock>(root, "ReceiptInitialError").Text == expected &&
                Find<TextBlock>(root, "TransferInitialError").Text == expected &&
                Visible(root, "ReceiptInitialRetry") && Visible(root, "TransferInitialRetry") &&
                receiptGets == 0 && transferGets == 0,
                $"先行マスタの失敗を両一覧に「{expected}」と表示し、記録GETは送信しない");

            fail = false;
            await InvokeAsync(() => Find<Button>(root, "ReceiptInitialRetry"));
            await Wait(() => Visible(root, "ReceiptEmpty"));
            Check(Visible(root, "TransferInitialError") && receiptGets == 1 && transferGets == 0,
                "先行マスタ復旧後もレシート個別再試行では振替GETを送らない");
            await InvokeAsync(() => Find<Button>(root, "TransferInitialRetry"));
            await Wait(() => Visible(root, "TransferEmpty"));
            Check(receiptGets == 1 && transferGets == 1, "続く振替の個別再試行でも必要な一覧GETだけを送る");
        }
    }
}
