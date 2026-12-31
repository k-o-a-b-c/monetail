using System.Net;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Monetail.WinUI.Input;
using Monetail.Windows.Client.Transport;
using Monetail.Windows.Presentation.Receipts;
using Windows.System;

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
        await FocusTransferControl(time);
        time.Text = "9:x";
        await Wait(() => !Find<Button>(root, "ReceiptRegister").IsEnabled);
        var memo = Find<TextBox>(root, "ReceiptMemo");
        await ActivateReceiptInputWindowAsync();
        await FocusTransferControl(memo);
        var enterReleased = false;
        KeyEventHandler onKeyUp = (_, args) =>
        {
            if (args.Key == VirtualKey.Enter) enterReleased = true;
        };
        root.AddHandler(UIElement.KeyUpEvent, onKeyUp, true);
        try
        {
            await PressReceiptKey(0x0D, 0x11);
            await Wait(() => enterReleased);
            Check(ReferenceEquals(FocusManager.GetFocusedElement(root.XamlRoot), memo) &&
                time.Text == "9:x" && !Find<Button>(root, "ReceiptRegister").IsEnabled && store.Writes.Count == 0,
                "登録不可のCtrl＋Enterでは保存検証を開始せず、不正時刻と現在の入力欄のフォーカスを保持");
        }
        finally { root.RemoveHandler(UIElement.KeyUpEvent, onKeyUp); }
        await InvokeAsync(() => Find<Button>(root, "SettingsButton"));
        await Wait(() => DialogInputReady(EditorDialog(root, "ReceiptConfirmationDialog")));
        var leave = Find<ContentDialog>(root, "ReceiptConfirmationDialog");
        Check(leave.PrimaryButtonText == "保存して移動" && leave.SecondaryButtonText == "破棄して移動" &&
            leave.DefaultButton == ContentDialogButton.Close, "通常編集の離脱は保存・破棄・編集に戻るの3択");
        await InvokeAsync(() => All(leave).OfType<Button>().Single(b => Equals(b.Content, leave.PrimaryButtonText) && b.IsLoaded && b.ActualWidth > 0));
        await Wait(() => ReceiptEditing is not null && !ReceiptView.HasDialog && time.Text == "9:x" && time.Description is not null);
        Check(!Visible(root, "ManagementPage") && store.Writes.Count == 0, "不正時刻を保存して移動しても0時に直さず、書込も遷移もしない");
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
        var shop = ReceiptHistoryInput(root, "ReceiptShopName");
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
        var historyReads = fixture.Requests.Count(path => path.EndsWith("/receipts/suggestions") || path.EndsWith("/receipts/autofill"));
        var blocked = ReceiptHistoryInput(root, "ReceiptShopName");
        await FocusTransferControl(blocked);
        await PressReceiptKey(0x28);
        await Settle();
        Check(blocked.IsReadOnly && !Find<AutoSuggestBox>(root, "ReceiptShopName").IsSuggestionListOpen &&
            fixture.Requests.Count(path => path.EndsWith("/receipts/suggestions") || path.EndsWith("/receipts/autofill")) == historyReads &&
            store.Writes.Count == 3, "競合後に旧店名へフォーカスしても候補のGET・自動補完・書込を開始しない");
        await InvokeAsync(() => Find<Button>(root, "ReceiptLoadLatest"));
        await Wait(() => ReceiptEditing?.Header.Memo == "別の端末で更新" && !Find<TextBox>(root, "ReceiptMemo").IsReadOnly);
        Check(store.Writes.Count == 3 && store.DetailReads == reads + 1 &&
            Find<Button>(root, "ReceiptLoadLatest").Visibility == Visibility.Collapsed &&
            ReceiptEditing!.SelectedGroupKey is null && ReceiptEditing.SelectedDetailKey is null,
            "明示再読込に成功して初めて最新入力に置換し、選択を初期化して編集を再開");

        Find<TextBox>(root, "ReceiptMemo").Text = "認証後も保持";
        string? rejected = null;
        fixture.ReceiptsHandler = async (request, token) =>
        {
            if (request.Method == HttpMethod.Put && rejected is null)
            {
                rejected = await WriteRequestCapture.ReadReplayBodyAsync(request, token);
                fixture.RejectSession = true;
                return new HttpResponseMessage(System.Net.HttpStatusCode.Unauthorized);
            }
            return await store.HandleAsync(request, token);
        };
        await InvokeAsync(() => Find<Button>(root, "ReceiptUpdate"));
        await ConfirmReceipt(root, true);
        await Wait(() => Visible(root, "LoginPage") && Find<Button>(root, "LoginButton").IsEnabled);
        await CompleteReceiptLogin(fixture, root);
        await Wait(() => InvokeTargetReady(Find<Button>(root, "ReceiptRetryWrite")));
        Check(ReceiptView.ViewModel is { HasUnknownWrite: false, PendingRequest: not null } &&
            Find<TextBox>(root, "ReceiptMemo").Text == "認証後も保持" && store.Writes.Count == 3,
            "確定401は結果不明と区別し、同一本人の再ログイン後も入力・元要求を保持して自動書込しない");
        await InvokeAsync(() => Find<Button>(root, "ReceiptRetryWrite"));
        await Wait(() => Visible(root, "HomePage") && Find<ListView>(root, "ReceiptList").SelectedItem is ReceiptListItem);
        Check(store.Writes.Count == 4 && store.Writes[^1].Method == HttpMethod.Put && store.Writes[^1].Body.ToJsonString() == rejected &&
            store.Rows.Count == 1, "再認証後の明示再試行だけが同じ対象・版・要求IDと本文で保存する");

        await DoubleClickRecordRow(root, "ReceiptList");
        await Wait(() => ReceiptEditing?.ReceiptId == id);
        var missingMemo = Find<TextBox>(root, "ReceiptMemo");
        missingMemo.Text = "対象不在でも破棄しない";
        var membershipGets = fixture.Requests.Count(p => p == fixture.LedgerDetailsPath);
        var rejectedUpdates = 0;
        fixture.ReceiptsHandler = (request, token) =>
        {
            if (request.Method != HttpMethod.Put) return store.HandleAsync(request, token);
            rejectedUpdates++;
            return Task.FromResult(NotFoundProblem());
        };
        await InvokeAsync(() => Find<Button>(root, "ReceiptUpdate"));
        await ConfirmReceipt(root, true);
        await Wait(() => ReceiptView.ViewModel?.IsMissing == true &&
            Equals(Find<Button>(root, "ReceiptBack").Content, "一覧に戻る"));
        Check(rejectedUpdates == 1 && fixture.Requests.Count(p => p == fixture.LedgerDetailsPath) == membershipGets + 1 &&
            missingMemo.IsReadOnly && missingMemo.Text == "対象不在でも破棄しない",
            "更新404の後は所属を1回確認し、参加が継続していれば編集内容を読み取り専用で保持");
        await InvokeAsync(() => Find<Button>(root, "ReceiptBack"));
        await Wait(() => DialogInputReady(EditorDialog(root, "ReceiptConfirmationDialog")));
        var discard = Find<ContentDialog>(root, "ReceiptConfirmationDialog");
        Check(discard.PrimaryButtonText == "破棄して閉じる" && string.IsNullOrEmpty(discard.SecondaryButtonText) &&
            discard.CloseButtonText == "編集に戻る" && discard.DefaultButton == ContentDialogButton.Close,
            "対象不在でも未保存の変更があれば破棄確認を表示し、既定は編集に戻る");
        await ConfirmReceipt(root, false);
        Check(Visible(root, "ReceiptEditorPage") && missingMemo.Text == "対象不在でも破棄しない" &&
            missingMemo.IsReadOnly && rejectedUpdates == 1, "取消は変更した入力を保持し、再送しない");
        await InvokeAsync(() => Find<Button>(root, "ReceiptBack"));
        await ConfirmReceipt(root, true);
        await Wait(() => Visible(root, "HomePage") && ReceiptEditing is null);
        Check(rejectedUpdates == 1 && store.Writes.Count == 4, "明示破棄だけが一覧へ戻り、POSTもPUTも再送しない");
    }

    private async Task CheckReceiptConflictMissing()
    {
        foreach (var login in new[] { false, true })
        {
            using var fixture = new SyntheticConnection(saved: true) { HasPreviousLedger = true };
            var server = new ReceiptRecoveryServer(fixture);
            var detail = fixture.ReceiptsHandler!;
            var writes = 0;
            var missingReads = 0;
            fixture.ReceiptsHandler = (request, token) =>
            {
                if (request.Method == HttpMethod.Delete)
                {
                    writes++;
                    return Task.FromResult(RevisionProblem());
                }
                if (request.RequestUri!.AbsolutePath.EndsWith("/receipts", StringComparison.Ordinal))
                    return Task.FromResult(PaymentServer.Json(new ReceiptListInfo(writes == 0
                        ? [new(server.Id, DateTime.SpecifyKind(DateTime.Today, DateTimeKind.Unspecified), "既存",
                            null, server.Payments.ActiveId, 100, null, false)] : [], null)));
                if (writes == 0) return detail(request, token);
                missingReads++;
                fixture.LedgerPermissionFailure = login ? HttpStatusCode.Unauthorized : HttpStatusCode.InternalServerError;
                fixture.RejectAuthentication = login;
                return Task.FromResult(NotFoundProblem());
            };
            var root = await OpenSyntheticWindow(fixture);
            await StartSyntheticAsync();
            Find<ListView>(root, "ReceiptList").SelectedIndex = 0;
            await DoubleClickRecordRow(root, "ReceiptList");
            await Wait(() => ReceiptEditing?.ReceiptId == server.Id);
            var memo = Find<TextBox>(root, "ReceiptMemo");
            memo.Text = "破棄は対象の確認後";
            await InvokeAsync(() => Find<Button>(root, "ReceiptDeleteButton"));
            await ConfirmReceipt(root, true);
            await Wait(() => InvokeTargetReady(Find<Button>(root, "ReceiptLoadLatest")));
            var panel = (Monetail.WinUI.Views.PaymentMemos.PaymentMemoPanel)root.FindName("MemoPanel");
            var memos = panel.ViewModel;
            var reads = fixture.Requests.Count(p => p == fixture.LedgerDetailsPath);
            await InvokeAsync(() => Find<Button>(root, "ReceiptLoadLatest"));
            if (login)
                await Wait(() => Visible(root, "LoginPage") && Find<Button>(root, "LoginButton").IsEnabled);
            else
                await Wait(() => InvokeTargetReady(Find<Button>(root, "ReceiptMasterRetry")));
            Check(ReceiptView.ViewModel is { IsMissing: false, IsReadOnly: true } &&
                memo.Text == "破棄は対象の確認後" && writes == 1 && missingReads == 1,
                "競合後の詳細404だけでは一覧に戻らず、権限の確認中は元入力を保持する");
            fixture.LedgerPermissionFailure = null;
            if (login)
                await CompleteReceiptLogin(fixture, root, editorRetained: false);
            else
                await InvokeAsync(() => Find<Button>(root, "ReceiptMasterRetry"));
            await Wait(() => Visible(root, "HomePage") && window!.ReceiptHomeReady &&
                Find<ListView>(root, "ReceiptList").Items.Count == 0 &&
                Find<TextBlock>(root, "ReceiptOpenMessage").Text.Contains("アクセスできなくなりました"));
            Check(ReceiptEditing is null && writes == 1 && missingReads == 1 &&
                fixture.Requests.Count(p => p == fixture.LedgerDetailsPath) == reads + 2 &&
                memos is { AwaitingLogin: false } && ReferenceEquals(memos, panel.ViewModel) && panel.Visibility == Visibility.Visible,
                "確認GETの再試行・同一本人の再ログイン後も、追加の破棄確認や詳細GET・書込なしで一覧へ戻る");
        }
    }
}
