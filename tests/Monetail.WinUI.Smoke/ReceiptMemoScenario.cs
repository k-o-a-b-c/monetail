using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Monetail.WinUI.Input;
using Monetail.Windows.Client.Receipts;
using Monetail.Windows.Client.Ledgers;

namespace Monetail.WinUI.Smoke;

public partial class App
{
    private async Task CheckReceiptMemos()
    {
        using var fixture = new SyntheticConnection(saved: true) { HasPreviousLedger = true };
        var categories = new CategoryServer();
        fixture.CategoriesHandler = categories.HandleAsync;
        var payments = new PaymentServer();
        fixture.UsePaymentPermissions(payments); fixture.PaymentsHandler = payments.HandleAsync;
        fixture.PeopleHandler = (_, _) => Task.FromResult(PaymentServer.Json(payments.People()));
        var id = Guid.NewGuid();
        var groupId = Guid.NewGuid();
        var detailId = Guid.NewGuid();
        var revision = Guid.NewGuid();
        var writes = 0;
        const string parentMemo = "親メモ", groupMemo = "科目メモ", detailMemo = "明細メモ";
        fixture.ReceiptsHandler = (request, _) =>
        {
            if (request.Method != HttpMethod.Get)
            {
                writes++;
                throw new InvalidOperationException("全体保存不可");
            }
            if (request.RequestUri!.AbsolutePath.EndsWith("/receipts"))
                return Task.FromResult(PaymentServer.Json(new
                {
                    receipts = Array.Empty<object>(),
                    nextCursor = (string?)null
                }));
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(new
                {
                    receiptId = id,
                    transactionAt = DateTime.Today.ToString("yyyy-MM-dd") + "T00:00:00",
                    shopName = "メモの確認", isProvisional = false,
                    shopLocation = (string?)null,
                    paymentMethodId = payments.ActiveId,
                    taxInclusionMode = "Inclusive",
                    taxRoundingMode = "Floor",
                    recurrenceInterval = (int?)null,
                    recurrenceUnit = (string?)null,
                    memo = parentMemo,
                    revision,
                    groups = new[] { new { groupId, categoryId = categories.Rows[0].CategoryId, memo = groupMemo, details = new[] {
                    new { detailId, displayOrder = 0, name = "明細", unitPrice = 100, quantity = 1, discountAmount = 0, discountRate = "0", taxRate = (string?)null,
                        expenseType = "Variable", occurrenceType = "Irregular", memo = detailMemo, personIds = Array.Empty<Guid>() }
                } } }
                })
            });
        };
        var root = await OpenSyntheticWindow(fixture);
        await StartSyntheticAsync();
        await window!.OpenReceiptEditorAsync(id);
        var editor = ReceiptEditing!;
        var group = editor.Groups.Single();
        ReceiptView.ActivateReceiptCategory(group.Key);
        Find<ListView>(root, "ReceiptDetailsList").SelectedIndex = 0;
        await Wait(() => editor.SelectedDetailKey == group.Details[0].Key);
        var keyboard = (FormKeyboard)typeof(Monetail.WinUI.Views.Receipts.ReceiptEditorPage).GetField("receiptEditorKeyboard", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(ReceiptView)!;
        var composing = (HashSet<TextBox>)typeof(FormKeyboard).GetField("composing", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(keyboard)!;
        bool Dirty() => ReceiptView.NeedsLeaveConfirmation;
        Check(!Dirty() && editor.Header.Memo == parentMemo && group.Memo == groupMemo && editor.Draft!.Memo == detailMemo,
            "通常の1行メモを表示して選択するだけでは未保存変更にしない");
        var memos = new[] { Find<TextBox>(root, "ReceiptMemo"), Find<TextBox>(root, "ReceiptCategoryMemo"), Find<TextBox>(root, "ReceiptItemMemo") };
        await Wait(() => memos.All(memo => memo.IsLoaded && memo.ActualWidth > 0));
        var next = new Control[] { Find<ComboBox>(root, "ReceiptCategoryChoice"), Find<Button>(root, "ReceiptCategoryRemove"), Find<Button>(root, "ReceiptDetailApply") };
        for (var index = 0; index < memos.Length; index++)
        {
            var memo = memos[index];
            var initialText = memo.Text;
            Check(!memo.AcceptsReturn && memo.TextWrapping == TextWrapping.NoWrap && memo.ReadLocalValue(FrameworkElement.MinHeightProperty) == DependencyProperty.UnsetValue,
                $"{memo.Name}は複数行用の高さを持たない標準1行TextBox");
            await ActivateReceiptInputWindowAsync();
            memo.Focus(FocusState.Keyboard);
            await Wait(() => ReferenceEquals(FocusManager.GetFocusedElement(root.XamlRoot), memo));
            memo.Text = "入力" + index;
            await WaitForReceiptInput(root, memo.Name, () => (index == 0 ? editor.Header.Memo : index == 1 ? group.Memo : editor.Draft!.Memo) == "入力" + index);
            Check(Dirty() && (index == 0 ? editor.Header.Memo : index == 1 ? group.Memo : editor.Draft!.Memo) == "入力" + index,
                $"{memo.Name}の入力を対応するモデルと未保存判定へ反映");
            await ActivateReceiptInputWindowAsync();
            memo.Focus(FocusState.Keyboard);
            await Wait(() => ReferenceEquals(FocusManager.GetFocusedElement(root.XamlRoot), memo));
            var options = new FindNextElementOptions { SearchRoot = root.XamlRoot.Content };
            var previous = FocusManager.FindNextElement(FocusNavigationDirection.Previous, options);
            var lostFocus = false;
            var gotFocus = false;
            var receivedEnter = false;
            var composingAtEnter = false;
            var handle = WinRT.Interop.WindowNative.GetWindowHandle(window!);
            var completingWithEnter = typeof(FormKeyboard).GetField("completingWithEnter", BindingFlags.NonPublic | BindingFlags.Instance)!;
            RoutedEventHandler onLostFocus = (_, _) => lostFocus = true;
            RoutedEventHandler onGotFocus = (_, _) => gotFocus = true;
            KeyEventHandler onEnter = (_, args) =>
            {
                if (args.Key != global::Windows.System.VirtualKey.Enter ||
                    !ReferenceEquals(FocusManager.GetFocusedElement(root.XamlRoot), memo)) return;
                receivedEnter = true;
                composingAtEnter = keyboard.IsComposing;
            };
            string InputState() => $"{memo.Name}: lostFocus={lostFocus}; gotFocus={gotFocus}; receivedEnter={receivedEnter}; composingAtEnter={composingAtEnter}; composing={keyboard.IsComposing}; active={GetForegroundWindow() == handle}; focus={(FocusManager.GetFocusedElement(root.XamlRoot) as FrameworkElement)?.Name}; details={group.Details.Count}; savedMemoUnchanged={group.Details.Count == 1 && group.Details[0].Values.Memo == detailMemo}";
            memo.LostFocus += onLostFocus;
            try
            {
                await PressReceiptKey(0x0D, 0x10);
                await Wait(() => lostFocus && ReferenceEquals(FocusManager.GetFocusedElement(root.XamlRoot), previous));

                memo.GotFocus += onGotFocus;
                try
                {
                    await ActivateReceiptInputWindowAsync();
                    memo.Focus(FocusState.Keyboard);
                    await Wait(() => gotFocus && GetForegroundWindow() == handle &&
                        ReferenceEquals(FocusManager.GetFocusedElement(root.XamlRoot), memo));
                }
                finally
                {
                    memo.GotFocus -= onGotFocus;
                }

                memo.AddHandler(UIElement.KeyDownEvent, onEnter, true);
                try
                {
                    // 実際のフォーカス通知を受け取った後に擬似合成を始める。
                    composing.Add(memo);
                    SendReceiptKey(0x0D);
                    await Wait(() => receivedEnter);
                    await Settle();
                    Check(composingAtEnter && ReferenceEquals(FocusManager.GetFocusedElement(root.XamlRoot), memo) &&
                        group.Details.Count == 1 && group.Details[0].Values.Memo == detailMemo,
                        $"IME変換確定Enterはフォーカス移動も明細反映もしない: {InputState()}");

                    composing.Remove(memo);
                    // 合成終了がKeyDownに先行する場合も既存の共通ガードを通す。
                    completingWithEnter.SetValue(keyboard, true);
                    Check(keyboard.HandleEnter(false, false) is null, $"{memo.Name}の変換終了直後のEnterも移動しない");
                }
                finally
                {
                    memo.RemoveHandler(UIElement.KeyDownEvent, onEnter);
                    composing.Remove(memo);
                    completingWithEnter.SetValue(keyboard, false);
                }
            }
            catch
            {
                TraceInvocation(InputState());
                throw;
            }
            finally
            {
                memo.LostFocus -= onLostFocus;
            }
            await PressReceiptKey(0x0D);
            await Wait(() => ReferenceEquals(FocusManager.GetFocusedElement(root.XamlRoot), next[index]));
            Check(group.Details.Count == 1 && editor.SelectedDetailKey == group.Details[0].Key && group.Details[0].Values.Memo == detailMemo,
                $"{memo.Name}のEnterは次の項目へ移動するだけで追加/更新を実行しない");
            // 空欄はモデル上のnullへ統一。元の値へ戻せば未保存変更を解除。
            memo.Text = "";
            await WaitForReceiptInput(root, memo.Name, () =>
                (index == 0 ? editor.Header.Memo : index == 1 ? group.Memo : editor.Draft!.Memo) is null);
            Check(Dirty(), $"{memo.Name}を消すと空欄はnullで、元の値との差は未保存になる");
            // ボタン上のEnterは実行操作なので、ここではメモへ明示的に戻して値戻しを確認する。
            memo.Focus(FocusState.Keyboard);
            await Wait(() => ReferenceEquals(FocusManager.GetFocusedElement(root.XamlRoot), memo));
            memo.Text = initialText;
            await WaitForReceiptInput(root, memo.Name, () => (index == 0 ? editor.Header.Memo : index == 1 ? group.Memo : editor.Draft!.Memo) == (index == 0 ? parentMemo : index == 1 ? groupMemo : detailMemo));
            Check(!Dirty() && editor.Header.Memo == parentMemo && group.Memo == groupMemo && editor.Draft!.Memo == detailMemo,
                $"{memo.Name}を表示時の値へ戻すと保存済み文字列と未変更判定を復元");
        }
        var parentError = Find<TextBlock>(root, "ReceiptMemoError");
        memos[0].Text = new string('x', 101);
        await Wait(() => editor.Header.Memo?.Length == 101 && parentError.Visibility == Visibility.Visible);
        Check(memos[0].Text.Length == 101, "親メモの超過値は切り詰めず入力欄に保持する");
        memos[0].Text = parentMemo;
        await Wait(() => editor.Header.Memo == parentMemo && parentError.Visibility == Visibility.Collapsed);
        Check(!Dirty(), "親メモを元の値へ戻すとエラーと未保存変更が消える");
        // 他項目のイベント・再描画ではメモの値を変更しない。
        await EnterReceiptHistoryText(root, "ReceiptShopName", "一時変更");
        await Wait(() => editor.Header.ShopName == "一時変更");
        await EnterReceiptHistoryText(root, "ReceiptShopName", "メモの確認");
        await Wait(() => editor.Header.ShopName == "メモの確認");
        ReceiptView.RenderTaxValues();
        Check(!Dirty() && editor.Header.Memo == parentMemo && group.Memo == groupMemo && editor.Draft!.Memo == detailMemo,
            "他項目変更/再描画では元のメモと未変更状態を維持");
        memos[2].Text = "ショートカット更新";
        memos[2].Focus(FocusState.Keyboard);
        await Wait(() => ReferenceEquals(FocusManager.GetFocusedElement(root.XamlRoot), memos[2]));
        await PressReceiptKey(0x0D, 0x12);
        await Wait(() => editor.SelectedDetailKey is null && group.Details[0].Values.Memo == "ショートカット更新");
        Check(group.Details.Count == 1 && group.Details[0].DetailId == detailId && editor.Revision == revision && writes == 0 &&
            ReferenceEquals(FocusManager.GetFocusedElement(root.XamlRoot), ReceiptHistoryInput(root, "ReceiptItemName")),
            "明細メモのAlt+Enterは既存の画面内更新だけ実行し、ID/版と全体保存禁止を維持");
        await InvokeAsync(() => Find<Button>(root, "ReceiptBack"));
        await ConfirmReceipt(root, true);
        await Wait(() => ReceiptEditing is null);
    }
    private async Task WaitForReceiptInput(FrameworkElement root, string name, Func<bool> ready)
    {
        try
        {
            await Wait(ready);
        }
        catch (OperationCanceledException error)
        {
            var flags = BindingFlags.NonPublic | BindingFlags.Instance;
            var input = ReceiptView.ViewModel?.DetailInput;
            var rendering = (bool)typeof(Monetail.WinUI.Views.Receipts.ReceiptEditorPage).GetField("rendering", flags)!.GetValue(ReceiptView)!;
            var box = Find<Control>(root, name);
            var parsed = "none";
            try
            {
                if (input is not null)
                {
                    input.Read();
                    parsed = "valid";
                }
            }
            catch (ReceiptInputException invalid) { parsed = invalid.Field; }
            // 操作状態だけを記録し、入力文字列やアカウント/家計簿情報は出力しない。
            throw new InvalidOperationException($"Receipt input not reflected: control={name}; loaded={box.IsLoaded}; enabled={box.IsEnabled}; rendering={rendering}; parsing={parsed}", error);
        }
    }

}
