using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Monetail.WinUI.Input;
using Monetail.Windows.Presentation.Receipts;

namespace Monetail.WinUI.Smoke;

public partial class App
{
    private async Task CheckReceiptWriteSafety()
    {
        using var fixture = new SyntheticConnection(saved: true) { HasPreviousLedger = true };
        var masters = new ReceiptRecoveryServer(fixture);
        var store = new SmokeReceiptStore { LoseCreateResponse = true };
        fixture.ReceiptsHandler = store.HandleAsync;
        var root = await OpenSyntheticWindow(fixture);
        await StartSyntheticAsync();
        await InvokeAsync(() => Find<Button>(root, "NewReceiptButton"));
        await Wait(() => ReceiptEditing is not null);
        await FillReceiptForWrite(root, masters.Payments);
        var time = Find<TimeInputBox>(root, "ReceiptTime");
        time.Text = "00:00:00";
        time.Complete();
        await InvokeAsync(() => Find<Button>(root, "ReceiptRegister"));
        await Wait(() => DialogInputReady(EditorDialog(root, "ReceiptConfirmationDialog")));
        var confirmation = Find<ContentDialog>(root, "ReceiptConfirmationDialog");
        Check(confirmation.Content.ToString()!.Contains("00:00:00") && confirmation.DefaultButton == ContentDialogButton.Close &&
            store.Writes.Count == 0, "午前0時の新規登録は書込前に確認し、既定はキャンセル");
        await ConfirmReceipt(root, true);
        await Wait(() => InvokeTargetReady(Find<Button>(root, "ReceiptRetryWrite")));
        var original = ReceiptView.ViewModel!.PendingRequest;
        var shop = Find<TextBox>(root, "ReceiptShopName");
        Check(shop.IsReadOnly && store.Rows.Count == 1 && store.Writes.Count == 1 && original is not null &&
            Find<Button>(root, "ReceiptRegister").Visibility == Visibility.Collapsed &&
            Find<InfoBar>(root, "ReceiptWriteNotice").IsOpen, "応答喪失時は追加入力・別登録を止め、結果を断定しない");
        await InvokeAsync(() => Find<Button>(root, "ReceiptBack"));
        await ConfirmReceipt(root, false);
        Check(ReferenceEquals(original, ReceiptView.ViewModel.PendingRequest) && store.Writes.Count == 1 && shop.Text == "日用品店",
            "結果不明からの離脱取消は元の要求・入力を保持し、自動再送しない");
        await InvokeAsync(() => Find<Button>(root, "ReceiptRetryWrite"));
        await Wait(() => Visible(root, "HomePage") && Find<ListView>(root, "ReceiptList").SelectedItem is ReceiptListItem);
        var id = store.Rows.Keys.Single();
        Check(store.Writes.Count == 2 && store.Writes.All(w => w.Method == HttpMethod.Post && w.Id == id) &&
            store.Writes[0].Body.ToJsonString() == store.Writes[1].Body.ToJsonString(),
            "利用者の明示再試行だけが同一要求ID・同一JSONを一度送り、重複登録しない");

        await DoubleClickRecordRow(root, "ReceiptList");
        await Wait(() => ReceiptEditing?.ReceiptId == id);
        var input = Find<TextBox>(root, "ReceiptMemo");
        input.Text = "端末にしかない内容";
        var reads = store.DetailReads;
        store.Rows[id]["revision"] = Guid.NewGuid();
        store.Rows[id]["memo"] = "別の端末で更新";
        await InvokeAsync(() => Find<Button>(root, "ReceiptUpdate"));
        await ConfirmReceipt(root, true);
        await Wait(() => InvokeTargetReady(Find<Button>(root, "ReceiptLoadLatest")));
        Check(input.IsReadOnly && input.Text == "端末にしかない内容" && store.Writes.Count == 3 && store.DetailReads == reads &&
            !Find<Button>(root, "ReceiptDeleteButton").IsEnabled && Find<Button>(root, "ReceiptRetryWrite").Visibility == Visibility.Collapsed,
            "競合時は古い入力を保持して書込を止めるだけで、自動GET・再送をしない");
        await InvokeAsync(() => Find<Button>(root, "ReceiptLoadLatest"));
        await Wait(() => ReceiptEditing?.Header.Memo == "別の端末で更新" && !Find<TextBox>(root, "ReceiptMemo").IsReadOnly);
        Check(store.Writes.Count == 3 && store.DetailReads == reads + 1 &&
            Find<Button>(root, "ReceiptLoadLatest").Visibility == Visibility.Collapsed &&
            ReceiptEditing!.SelectedGroupKey is null && ReceiptEditing.SelectedDetailKey is null,
            "明示再読込に成功して初めて最新入力に置換し、選択を初期化して編集を再開");
    }
}
