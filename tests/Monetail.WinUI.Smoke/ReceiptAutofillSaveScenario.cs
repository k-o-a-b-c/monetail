using System.Net;
using System.Text.Json.Nodes;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Monetail.Windows.Client.Receipts;
using Monetail.Windows.Client.Transport;

namespace Monetail.WinUI.Smoke;

public partial class App
{
    private async Task CheckReceiptAutofillSave()
    {
        using var fixture = new SyntheticConnection(saved: true) { HasPreviousLedger = true };
        var master = new ReceiptRecoveryServer(fixture);
        var payments = master.Payments;
        var alternative = Guid.NewGuid();
        payments.Rows.Add(new(alternative, payments.Mine, "別の有効な支払方法", null, null, Guid.NewGuid()));
        var store = new SmokeReceiptStore();
        fixture.ReceiptsHandler = store.HandleAsync;
        var root = await OpenSyntheticWindow(fixture);
        await StartSyntheticAsync();
        JsonObject? expected = null;

        async Task Save(bool tab, bool delayed, HttpStatusCode status)
        {
            var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var gets = 0;
            fixture.ReceiptHistoryHandler = async (request, token) =>
            {
                var uri = request.RequestUri!;
                if (uri.AbsolutePath.EndsWith("/suggestions", StringComparison.Ordinal))
                    return PaymentServer.Json(new ReceiptSuggestionsInfo([], false));
                var shopName = TransferQueryValues(uri)["shopName"];
                if (shopName == "日用品店") return PaymentServer.Json(new {
                    shopLocation = "旧所在地", paymentMethodId = (Guid?)null, taxInclusionMode = "Inclusive", taxRoundingMode = "Floor"
                });
                if (request.Method != HttpMethod.Get || shopName != "7") throw new InvalidOperationException("想定外の店の補完");
                Interlocked.Increment(ref gets);
                if (delayed) await gate.Task.WaitAsync(token);
                if (status == HttpStatusCode.Unauthorized) fixture.RejectAuthentication = true;
                return status == HttpStatusCode.OK ? PaymentServer.Json(new {
                    shopLocation = "新所在地", paymentMethodId = alternative, taxInclusionMode = "Exclusive", taxRoundingMode = "HalfUp"
                }) : new HttpResponseMessage(status);
            };

            await InvokeAsync(() => Find<Button>(root, "NewReceiptButton"));
            await WaitForHistory(() => ReceiptEditing is not null);
            await FillReceiptForWrite(root, payments);
            var editor = ReceiptEditing!;
            await WaitForHistory(() => editor.Header.ShopLocation == "旧所在地");
            var shop = ReceiptHistoryInput(root, "ReceiptShopName");
            var location = ReceiptHistoryInput(root, "ReceiptShopLocation");
            var register = Find<Button>(root, "ReceiptRegister");
            var before = store.Writes.Count;
            await ActivateReceiptInputWindowAsync();
            await FocusTransferControl(shop);
            Check(!Find<AutoSuggestBox>(root, "ReceiptShopName").IsSuggestionListOpen && register.IsEnabled &&
                ParentInput.PaymentSource == ReceiptInputSource.Manual, "有効な手動支払方法・旧店所在地を持つ状態から保存を開始");
            shop.SelectAll();
            try
            {
                SendReceiptKey(0x37);
                if (tab)
                {
                    SendReceiptKey(0x09);
                    await WaitForHistory(() => gets == 1 && ReferenceEquals(FocusManager.GetFocusedElement(root.XamlRoot), location));
                }
                // Tabを使わない場合は、最後の文字とCtrl+Enterの間にUIターンを挟まない。
                SendReceiptKey(0x0D, 0x11);
                if (delayed)
                {
                    await WaitForHistory(() => gets == 1 && !register.IsEnabled);
                    Check(store.Writes.Count == before && shop.Text == "7", "自動補完の受信前は編集を保護し、書込を始めない");
                    gate.SetResult();
                }
                if (status == HttpStatusCode.Unauthorized)
                {
                    await WaitForHistory(() => Visible(root, "LoginPage") && Find<Button>(root, "LoginButton").IsEnabled);
                    await CompleteReceiptLogin(fixture, root);
                    await WaitForHistory(() => Visible(root, "ReceiptEditorPage") && !ReceiptView.ViewModel!.IsReadOnly);
                    Check(store.Writes.Count == before && gets == 1 && ReferenceEquals(editor, ReceiptEditing) &&
                        editor.Header.ShopName == "7" && editor.Header.PaymentMethodId == payments.ActiveId,
                        "補完401は保存を中止し、同一本人への復帰だけでは書込・補完を再送しない");
                    return;
                }
                await WaitForHistory(() => Visible(root, "HomePage") && window!.ReceiptHomeReady &&
                    store.Writes.Count == before + 1);
                var (method, _, body) = store.Writes[before];
                var success = status == HttpStatusCode.OK;
                Check(gets == 1 && method == HttpMethod.Post && body["shopName"]!.GetValue<string>() == "7" &&
                    body["shopLocation"]?.GetValue<string>() == (success ? "新所在地" : null) &&
                    body["paymentMethodId"]!.GetValue<Guid>() == payments.ActiveId &&
                    body["taxInclusionMode"]!.GetValue<string>() == (success ? "Exclusive" : "Inclusive") &&
                    body["taxRoundingMode"]!.GetValue<string>() == (success ? "HalfUp" : "Floor"),
                    $"補完GETとPOSTは各1回。手動支払方法を守り、成功時は新店の補完値、通常失敗時も旧所在地を使わず保存（Tab={tab}, 遅延={delayed}, HTTP={(int)status}）");
                if (success)
                {
                    var payload = body.DeepClone().AsObject();
                    payload.Remove("requestId");
                    if (expected is null) expected = payload;
                    else Check(JsonNode.DeepEquals(expected, payload), "要求ID以外の保存本文は、応答速度・店名確定の操作によらず一致");
                }
            }
            finally { gate.TrySetResult(); }
        }

        await Save(tab: false, delayed: false, HttpStatusCode.OK);
        await Save(tab: false, delayed: true, HttpStatusCode.OK);
        await Save(tab: true, delayed: true, HttpStatusCode.OK);
        await Save(tab: false, delayed: false, HttpStatusCode.TooManyRequests);
        await Save(tab: false, delayed: false, HttpStatusCode.Unauthorized);
    }
}
