using System.Net;
using System.Reflection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Monetail.Domain.Receipts;
using Monetail.WinUI.Input;
using Monetail.Windows.Client.Ledgers;
using Monetail.Windows.Client.Receipts;
using Monetail.Windows.Client.Transport;

namespace Monetail.WinUI.Smoke;

public partial class App
{
    private async Task CheckReceiptHistoryRecovery()
    {
        using var fixture = new SyntheticConnection(saved: true) { HasPreviousLedger = true };
        var server = new ReceiptRecoveryServer(fixture);
        var fills = new List<string>();
        const string pendingName = "7";
        var pendingQuery = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var expireQuery = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var expireCandidates = true;
        var expiredResponses = 0;
        var searches = new List<string>();
        var delayed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var old = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.ReceiptHistoryHandler = async (request, token) =>
        {
            var query = TransferQueryValues(request.RequestUri!);
            if (request.RequestUri!.AbsolutePath.EndsWith("/suggestions", StringComparison.Ordinal))
            {
                var text = query.GetValueOrDefault("q") ?? "";
                searches.Add(text);
                if (text == "候補エラー")
                    return new HttpResponseMessage(HttpStatusCode.TooManyRequests);
                if (text == pendingName && expireCandidates)
                {
                    // 未確定店名を観測してから失効させる。置換されたGETだけでなく、現在のGETにも同じ認証状態を返す。
                    pendingQuery.TrySetResult(query["kind"]);
                    await expireQuery.Task.WaitAsync(token);
                    fixture.RejectAuthentication = true;
                    Interlocked.Increment(ref expiredResponses);
                    return new HttpResponseMessage(HttpStatusCode.Unauthorized);
                }
                return PaymentServer.Json(new ReceiptSuggestionsInfo([], false));
            }
            var name = query["shopName"];
            fills.Add(name);
            if (name == "到着待ち") await delayed.Task;
            if (name == "旧店舗") await old.Task;
            if (name == "再試行店" && fills.Count(n => n == name) == 1)
                return new HttpResponseMessage(HttpStatusCode.TooManyRequests);
            // 合成HTTPも実APIと同じ文字列の税設定を返す。内部enumの数値表現は応答異常。
            return PaymentServer.Json(new { paymentMethodId = server.Payments.ActiveId,
                taxInclusionMode = "Exclusive", taxRoundingMode = "HalfUp", shopLocation = name + "所在地" });
        };
        var root = await OpenSyntheticWindow(fixture);
        await StartSyntheticAsync();
        await InvokeAsync(() => Find<Button>(root, "NewReceiptButton"));
        await WaitForHistory(() => ReceiptEditing is not null && Find<AutoSuggestBox>(root, "ReceiptShopName").IsLoaded);
        var model = ReceiptView.ViewModel!;
        var editor = model.Editor;
        var shop = ReceiptHistoryInput(root, "ReceiptShopName");
        var location = ReceiptHistoryInput(root, "ReceiptShopLocation");
        var memo = Find<TextBox>(root, "ReceiptMemo");
        var autofillError = Find<TextBlock>(root, "ReceiptAutofillError");
        var searchError = Find<TextBlock>(root, "ReceiptShopNameHistoryError");
        async Task Confirm(string name)
        {
            await EnterReceiptHistoryText(root, "ReceiptShopName", name);
            await PressReceiptKey(0x0D);
            await WaitForHistory(() => ReferenceEquals(FocusManager.GetFocusedElement(root.XamlRoot), location));
        }
        try
        {
            // 日付だけでなく保存用の日時も観測するため、有効な時刻を先に入力する。
            var time = Find<TimeInputBox>(root, "ReceiptTime");
            await PasteSavedInput(time, "12:34:56", "12:34:56");
            await WaitForHistory(() => editor.Header.TransactionAt is { } initial && initial.TimeOfDay == new TimeSpan(12, 34, 56));
            // IMEの実装差に依存しないよう、変換セッションだけを合成。文字列とEnterは実コントロールから渡す。
            await FocusTransferControl(shop);
            var keyboard = (FormKeyboard)ReceiptView.GetType().GetField("receiptEditorKeyboard", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(ReceiptView)!;
            var composing = (HashSet<TextBox>)typeof(FormKeyboard).GetField("composing", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(keyboard)!;
            composing.Add(shop);
            try
            {
                await EnterReceiptHistoryText(root, "ReceiptShopName", "変換途中");
                await PressReceiptKey(0x0D);
                await Settle();
                Check(ReferenceEquals(FocusManager.GetFocusedElement(root.XamlRoot), shop) && !searches.Contains("変換途中") && fills.Count == 0,
                    "合成IMEの未確定文字では検索・補完をせず、Enterでフォーカスを動かさない");
            }
            finally { composing.Remove(shop); }

            await PasteSavedInput(shop, "候補エラー", "候補エラー");
            await WaitForHistory(() => searchError.Visibility == Visibility.Visible && !string.IsNullOrEmpty(searchError.Text));
            Check(shop.Text == "候補エラー" && !Find<AutoSuggestBox>(root, "ReceiptShopName").IsSuggestionListOpen && fills.Count == 0 &&
                !searches.Contains("変換途中") && searches.Count(t => t == "候補エラー") == 1, "候補429は非モーダル。文字入力を保ち、補完や自動再試行は行わない");
            // 現在値と同じ選択を明示して、もう一方の税設定だけが自動変更されることを確認する。
            await PasteSavedInput(shop, "到着待ち", "到着待ち");
            await WaitForHistory(() => searches.Contains("到着待ち") && searchError.Visibility != Visibility.Visible);
            await PressReceiptKey(0x0D);
            await WaitForHistory(() => fills.SequenceEqual(["到着待ち"]) && ReferenceEquals(FocusManager.GetFocusedElement(root.XamlRoot), location));
            await SelectReceiptRadio(root, "ReceiptTaxIncluded", keyboard: true);
            Check(ParentInput.TaxInclusionSource == ReceiptInputSource.Manual && ParentInput.CanAutofillTaxRounding,
                "遅着応答の前に、税込の同値選択だけが手動になっている");
            // TextBoxだけが空欄になった時点では完了ではない。各入力を業務値まで反映してから次へ進む。
            await EnterReceiptHistoryText(root, "ReceiptShopLocation", "手動入力");
            await EnterReceiptHistoryText(root, "ReceiptShopLocation", "");
            var date = Find<DateInputBox>(root, "ReceiptDate");
            var tomorrow = server.Payments.Tomorrow;
            var dateText = tomorrow.ToString("yyyy/MM/dd", System.Globalization.CultureInfo.InvariantCulture);
            await PasteSavedInput(date, dateText, dateText);
            await FocusTransferControl(memo);
            await WaitForHistory(() => ReceiptView.ViewModel!.ConfirmedDate == tomorrow &&
                editor.Header.TransactionAt is { } entered && DateOnly.FromDateTime(entered) == tomorrow);
            delayed.SetResult();
            await WaitForHistory(() => Find<RadioButton>(root, "ReceiptTaxHalfUp").IsChecked == true);
            Check(Find<RadioButton>(root, "ReceiptTaxIncluded").IsChecked == true && editor.Header.TaxInclusionMode == TaxInclusionMode.Inclusive,
                $"遅着補完後も手動の税込を維持する: source={ParentInput.TaxInclusionSource}, mode={editor.Header.TaxInclusionMode}");
            Check(location.Text == "" && string.IsNullOrEmpty(editor.Header.ShopLocation),
                $"遅着補完後も手動消去した所在地を空欄に保つ: view={location.Text}, model={editor.Header.ShopLocation}");
            Check(editor.Header.PaymentMethodId is null && ReceiptView.ViewModel!.ConfirmedDate == tomorrow &&
                editor.Header.TransactionAt is { } at && DateOnly.FromDateTime(at) == tomorrow,
                $"補完適用時の翌日に失効した支払方法を選ばない: payment={editor.Header.PaymentMethodId}, date={ReceiptView.ViewModel!.ConfirmedDate}, at={editor.Header.TransactionAt}");
            Check(fills.SequenceEqual(["到着待ち"]), "取引日や手動入力の変更では補完を再取得しない: " + string.Join(",", fills));
            await Confirm("旧店舗");
            await WaitForHistory(() => fills.Count == 2);
            await Confirm("新店舗");
            old.SetResult();
            await WaitForHistory(() => location.Text == "新店舗所在地");
            Check(fills.SequenceEqual(["到着待ち", "旧店舗", "新店舗"]) && editor.Header.ShopName == "新店舗" &&
                editor.Header.ShopLocation == "新店舗所在地" && server.Writes == 0, "新店確定後はキャンセルに遅れて届いた旧店の所在地を適用しない");

            await Confirm("再試行店");
            await WaitForHistory(() => autofillError.Visibility == Visibility.Visible && !string.IsNullOrEmpty(autofillError.Text));
            await EnterReceiptHistoryText(root, "ReceiptShopLocation", "再取得でも保護");
            await FocusTransferControl(memo);
            Check(fills.Count(n => n == "再試行店") == 1 && editor.Header.ShopLocation == "再取得でも保護",
                "補完失敗は旧自動値を復活させず、手動入力中の自動再試行もしない");
            await FocusTransferControl(shop);
            await PressReceiptKey(0x0D);
            await WaitForHistory(() => fills.Count(n => n == "再試行店") == 2 && autofillError.Visibility != Visibility.Visible &&
                Find<RadioButton>(root, "ReceiptTaxHalfUp").IsChecked == true);
            Check(location.Text == "再取得でも保護" && editor.Header.ShopLocation == location.Text && server.Writes == 0,
                "同じ店を明示的に再確定したときだけ補完を再試行し、手動所在地を保持する");
            await PasteSavedInput(memo, "認証復帰後も入力を保持", "認証復帰後も入力を保持");
            await WaitForHistory(() => editor.Header.Memo == "認証復帰後も入力を保持");
            await FocusTransferControl(shop);
            var before = fills.Count;
            shop.SelectAll();
            // フォーカス移動後にウィンドウを再Activateせず、標準TextBoxへ実数字キーを送るだけ。
            SendReceiptKey(0x37);
            await WaitForHistory(() => pendingQuery.Task.IsCompleted);
            var kind = await pendingQuery.Task;
            var focused = ReferenceEquals(FocusManager.GetFocusedElement(root.XamlRoot), shop);
            Check(kind == "shopName" && focused && shop.Text == pendingName && editor.Header.ShopName == pendingName &&
                model.HasUnconfirmedShop && fills.Count == before,
                $"401前の実入力: kind={kind}, q={pendingName}, 欄一致={shop.Text == pendingName}, " +
                $"モデル一致={editor.Header.ShopName == pendingName}, 未確定={model.HasUnconfirmedShop}, フォーカス={focused}, 補完増分={fills.Count - before}");
            var refreshBefore = fixture.Requests.Count(r => r == "/connect/token");
            expireQuery.SetResult();
            try { await WaitForHistory(() => Visible(root, "LoginPage") && Find<Button>(root, "LoginButton").IsEnabled); }
            catch (InvalidOperationException error)
            {
                throw new InvalidOperationException($"候補401の認証復帰を開始できない: GET={searches.Count(s => s == pendingName)}, 401={expiredResponses}, " +
                    $"refresh={fixture.Requests.Count(r => r == "/connect/token") - refreshBefore}, 退避={model.AwaitingLogin}, login={Visible(root, "LoginPage")}, " +
                    $"未確定={model.HasUnconfirmedShop}, 欄通知={model.HistoryError(ReceiptSuggestionKind.ShopName)}", error);
            }
            expireCandidates = false;
            Check(model.HasUnconfirmedShop && fills.Count == before, "候補401による退避は入力中の店名を確定・補完しない");
            var searchesBeforeLogin = searches.Count;
            await CompleteReceiptLogin(fixture, root);
            await WaitForHistory(() => Visible(root, "ReceiptEditorPage") && !ReceiptView.ViewModel!.IsReadOnly &&
                ReferenceEquals(FocusManager.GetFocusedElement(root.XamlRoot), shop));
            Check(ReferenceEquals(editor, ReceiptEditing), "同一本人で元のレシート編集へ復帰");
            Check(editor.Header.Memo == "認証復帰後も入力を保持", "認証前に入力したメモを保持");
            Check(shop.Text == pendingName && editor.Header.ShopName == shop.Text && ReceiptView.ViewModel!.HasUnconfirmedShop,
                $"候補401後の店名保持: 欄一致={shop.Text == pendingName}, モデル一致={editor.Header.ShopName == shop.Text}, 未確定={ReceiptView.ViewModel!.HasUnconfirmedShop}");
            Check(editor.Header.ShopLocation == "再取得でも保護" && location.Text == editor.Header.ShopLocation,
                $"候補401後の手動所在地保持: モデル一致={editor.Header.ShopLocation == "再取得でも保護"}, 欄一致={location.Text == editor.Header.ShopLocation}");
            Check(searches.Count == searchesBeforeLogin, $"フォーカス復帰で候補を再検索しない（増分: {searches.Count - searchesBeforeLogin}）");
            Check(fills.Count == before, $"復帰は店名確定ではなく補完を行わない（増分: {fills.Count - before}）");
            Check(server.Writes == 0, "候補401から復帰しても書込を行わない");
            // 再入力も明示Enterも行わない。復帰した店名欄をTabで離れる通常の確定が1回だけ働く。
            await PressReceiptKey(0x09);
            await WaitForHistory(() => ReferenceEquals(FocusManager.GetFocusedElement(root.XamlRoot), location) &&
                location.Text == pendingName + "所在地");
            Check(fills.Count == before + 1 && fills[^1] == pendingName && editor.Header.ShopLocation == location.Text &&
                editor.Header.Memo == "認証復帰後も入力を保持" && server.Writes == 0,
                "認証復帰後の未確定店名はTabだけで1回補完され、新しい店の所在地に置き換わる");
        }
        finally
        {
            delayed.TrySetResult();
            old.TrySetResult();
            expireQuery.TrySetResult();
        }
    }
}
