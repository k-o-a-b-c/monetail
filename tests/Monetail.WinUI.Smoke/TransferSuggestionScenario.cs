using System.Net;
using System.Reflection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Monetail.Domain.Text;
using Monetail.WinUI.Input;
using Monetail.Windows.Client.Ledgers;
using Monetail.Windows.Client.Transfers;
using Monetail.Windows.Client.Transport;

namespace Monetail.WinUI.Smoke;

public partial class App
{
    private async Task CheckTransferSuggestions()
    {
        using var fixture = new SyntheticConnection(saved: true) { HasPreviousLedger = true };
        var masters = new PaymentServer();
        var server = new TransferInputServer(masters);
        fixture.PeopleHandler = (_, _) => Task.FromResult(PaymentServer.Json(masters.People()));
        fixture.UsePaymentPermissions(masters); fixture.PaymentsHandler = masters.HandleAsync;
        var longQuery = new string('x', 101);
        const string oversizedErrorQuery = "応答エラー";
        var oversizedAutofill = false;
        string[] history = ["ATM", "ＡＴＭ", "ATM入金", "銀行振替"];
        string? lastSearch = null;
        fixture.TransfersHandler = (request, token) =>
        {
            var uri = request.RequestUri!;
            if (uri.AbsolutePath.EndsWith("/transfers/suggestions"))
            {
                var query = lastSearch = TransferQueryValues(uri).GetValueOrDefault("q") ?? "";
                server.Suggestions++;
                if (query == longQuery)
                    return Task.FromResult(OversizedTransferResponse(HttpStatusCode.OK));
                if (query == oversizedErrorQuery)
                    return Task.FromResult(OversizedTransferResponse(HttpStatusCode.ServiceUnavailable));
                return Task.FromResult(PaymentServer.Json(new TransferSuggestionsInfo(history.Where(label => SearchText.Contains(label, query)).ToArray(), false)));
            }
            if (oversizedAutofill && uri.AbsolutePath.EndsWith("/transfers/autofill"))
                return Task.FromResult(OversizedTransferResponse(HttpStatusCode.OK));
            return server.HandleAsync(request, token);
        };
        var root = await OpenSyntheticWindow(fixture);
        await StartSyntheticAsync();
        await window!.OpenTransferEditorAsync(null);
        var name = Find<AutoSuggestBox>(root, "TransferName");
        await Wait(() => name.IsLoaded && name.ActualWidth > 0 && All(name).OfType<TextBox>().Any(t => t.IsLoaded));
        var nameInput = All(name).OfType<TextBox>().First(t => t.IsLoaded);
        var from = Find<ComboBox>(root, "TransferFrom");
        var amount = Find<TextBox>(root, "TransferAmount");
        await FocusTransferControl(nameInput);
        const string typedName = "AT";
        bool HasNameFocus() => ReferenceEquals(FocusManager.GetFocusedElement(root.XamlRoot), nameInput);
        var matches = history.Where(label => SearchText.Contains(label, typedName)).ToArray();
        ListViewBase? CandidateList() => ReceiptCandidates(root, matches[0]);
        string Snapshot()
        {
            var focused = FocusManager.GetFocusedElement(root.XamlRoot) as FrameworkElement;
            var page = TransferView;
            object? Field(string field) => page.GetType().GetField(field, BindingFlags.NonPublic | BindingFlags.Instance)?.GetValue(page);
            var popup = CandidateList();
            var rows = popup is null ? "なし" : string.Join(", ", Enumerable.Range(0, popup.Items.Count).Select(i =>
                $"{i}:{popup.Items[i]}:{(popup.ContainerFromIndex(i) as FrameworkElement)?.ActualHeight}"));
            return $"rows=[{rows}]; text='{name.Text}'; draft='{TransferEditing?.Draft.Name}'; selected='{popup?.SelectedItem}'({popup?.SelectedIndex}); open={name.IsSuggestionListOpen}; query='{lastSearch}'; " +
                $"focus={focused?.GetType().Name}:{focused?.Name}; hasNameFocus={HasNameFocus()}; fromFocus={from.FocusState}; " +
                $"nameFocusFlag={Field("transferNameHasFocus")}; suppressed={Field("transferSuggestionsSuppressed")}; generation={Field("transferSuggestionGeneration")}; " +
                $"searchPending={Field("transferSuggestionCancellation") is not null}; requests={server.Suggestions}; autofills={server.Autofills}; error={Find<TextBlock>(root, "TransferSuggestionError").Text}";
        }

        async Task WaitForNameState(string phase, Func<bool> ready)
        {
            try
            {
                await Wait(ready);
            }
            catch (OperationCanceledException error)
            {
                throw new InvalidOperationException($"{phase}: {Snapshot()}", error);
            }
        }

        async Task<string> PreviewCandidate(string phase)
        {
            await WaitForNameState($"{phase}の候補一覧", () => HasNameFocus() && name.IsSuggestionListOpen && CandidateList() is { } popup &&
                name.ItemsSource is string[] source && source.SequenceEqual(matches, StringComparer.Ordinal) &&
                popup.Items.Count == matches.Length &&
                // 標準AutoSuggestBoxは入力欄の上に開く場合だけ内部一覧を逆順にする。業務側の候補順は常に固定。
                (Enumerable.Range(0, matches.Length).All(i => Equals(popup.Items[i], matches[i])) ||
                 Enumerable.Range(0, matches.Length).All(i => Equals(popup.Items[i], matches[^(i + 1)]))));
            var list = CandidateList()!;
            list.UpdateLayout();
            // 合成HTTP応答の期待文字列から行を逆引きせず、表示中の一覧のインデックスで実行時の行を確認する。
            await WaitForNameState($"{phase}の行生成", () => ReferenceEquals(list, CandidateList()) &&
                Enumerable.Range(0, matches.Length).Any(i => list.ContainerFromIndex(i) is ListViewItem { IsLoaded: true, ActualHeight: > 0 }));
            var previous = list.SelectedItem as string;
            var previousIndex = list.SelectedIndex;
            var searches = server.Suggestions;
            var fills = server.Autofills;
            var writes = server.Writes.Count;
            // 初期選択は標準コントロールに任せ、端なら内側へ。それ以外は↓を一度だけ送る。
            SendReceiptKey(previousIndex == list.Items.Count - 1 ? (ushort)0x26 : (ushort)0x28);
            await WaitForNameState($"{phase}（移動前={previousIndex}:{previous}）", () => ReferenceEquals(list, CandidateList()) &&
                list.SelectedIndex != previousIndex && list.SelectedItem is string current && current != previous &&
                list.ContainerFromIndex(list.SelectedIndex) is ListViewItem { IsLoaded: true, ActualHeight: > 0 } row && Equals(list.ItemFromContainer(row), current));
            var selected = (string)list.SelectedItem;
            Check(!name.UpdateTextOnSelect && HasNameFocus() && nameInput.Text == typedName && name.Text == typedName &&
                TransferEditing!.Draft.Name == typedName && server.Suggestions == searches && server.Autofills == fills && server.Writes.Count == writes,
                $"{phase}で選択を'{previous}'→'{selected}'に移しても入力・業務値・通信を変更しない: {Snapshot()}");
            return selected;
        }

        Task FreeInputReady(string text) => WaitForNameState($"自由入力'{text}'の確定前", () => HasNameFocus() && nameInput.Text == text &&
            TransferEditing!.Draft.Name == text && lastSearch == text && name.ItemsSource is string[] { Length: 0 } && !name.IsSuggestionListOpen);

        await WaitForNameState("初回候補", () => server.Suggestions > 0 && name.IsSuggestionListOpen);
        Check(TransferEditing!.Draft.Name == "" && !TransferEditing.HasUnsavedChanges && server.Autofills == 0, "空欄フォーカスで最近の振替名を取得し、表示だけで確定・補完しない");
        const string sizeReason = "取得データ量が上限を超えています。";
        var notice = Find<TextBlock>(root, "TransferSuggestionError");
        await PasteSavedInput(nameInput, longQuery, longQuery);
        await WaitForNameState("100字超の候補検索は実行・成功本文の超過は絞り込み案内", () =>
            notice.Text == sizeReason + "検索条件を絞り込んでください。");
        Check(!name.IsSuggestionListOpen && TransferEditing.Draft.Name == longQuery && HasNameFocus() && server.Autofills == 0,
            "候補超過では一覧を表示せず入力とフォーカスを保ち、補完しない");
        await PasteSavedInput(nameInput, oversizedErrorQuery, oversizedErrorQuery);
        await WaitForNameState("候補のエラー本文超過は絞り込みを案内しない", () => notice.Text == sizeReason);
        Check(!name.IsSuggestionListOpen && TransferEditing.Draft.Name == oversizedErrorQuery && HasNameFocus(),
            "候補エラー本文の超過でも入力とフォーカスを維持");
        await TypeTransferName(root, typedName, replaceExisting: true);
        await WaitForNameState("入力後の候補", () => name.IsSuggestionListOpen && server.Suggestions >= 2 && name.Text == typedName);
        var before = server.Autofills;
        await PreviewCandidate("Esc前の矢印プレビュー");
        Check(server.Autofills == before, $"矢印プレビューだけでは補完しない: {Snapshot()}");
        SendReceiptKey(0x1B);
        await WaitForNameState("Escで候補を閉じ表示を復元", () => !name.IsSuggestionListOpen && name.Text == typedName);
        Check(TransferEditing.Draft.Name == typedName && HasNameFocus(), $"Escは入力を維持して候補だけ閉じる: {Snapshot()}");
        await FocusTransferControl(amount);
        await WaitForNameState("名前欄の離脱後の補完", () => server.Autofills > before);
        await FocusTransferControl(nameInput);
        await WaitForNameState("Tab前の候補", () => HasNameFocus() && name.IsSuggestionListOpen);
        var searches = server.Suggestions;
        await PreviewCandidate("Tab前の矢印プレビュー");
        SendReceiptKey(0x09);
        await WaitForNameState("Tabで振替元に移り、プレビューを破棄", () =>
            ReferenceEquals(FocusManager.GetFocusedElement(root.XamlRoot), from) && !name.IsSuggestionListOpen && nameInput.Text == typedName && name.Text == typedName);
        Check(TransferEditing.Draft.Name == typedName && server.Suggestions == searches, $"Tabは候補を確定せず自由入力と候補キャッシュを維持: {Snapshot()}");
        await FocusTransferControl(nameInput);
        await WaitForNameState("Enter前の候補", () => HasNameFocus() && name.IsSuggestionListOpen);
        var selected = await PreviewCandidate("Enter前の矢印プレビュー");
        var selectedSearches = server.Suggestions;
        var selectedFills = server.Autofills;
        SendReceiptKey(0x0D);
        await WaitForNameState("候補確定時の補完", () => !name.IsSuggestionListOpen && TransferEditing.Draft.Name == selected &&
            server.Autofills == selectedFills + 1 && TransferEditing.Draft.To.PaymentMethodId is not null);
        Check(HasNameFocus() && name.Text == selected && server.LastAutofill == (selected, (Guid?)null) &&
            server.Suggestions == selectedSearches && server.Writes.Count == 0, "候補確定Enterは元表記で1回だけ補完し、振替名に留まる");
        SendReceiptKey(0x0D);
        await WaitForNameState("候補確定後のEnterで振替元へ", () => ReferenceEquals(FocusManager.GetFocusedElement(root.XamlRoot), from));
        Check(server.Autofills == selectedFills + 1 && server.Suggestions == selectedSearches && server.Writes.Count == 0,
            "次のEnterは振替元へ移るだけで、同じ条件の再検索・再補完・保存をしない");
        var failedCount = server.Autofills;
        server.RejectAutofill = true;
        await TypeTransferName(root, "再試行", replaceExisting: true);
        await FocusTransferControl(amount);
        await WaitForNameState("補完失敗と旧値解除", () => server.Autofills > failedCount &&
            Find<TextBlock>(root, "TransferSuggestionError").Text.Contains("補完", StringComparison.Ordinal));
        Check(TransferEditing.Draft.From.PaymentMethodId is null && TransferEditing.Draft.To.PaymentMethodId is null,
            "新条件の失敗で旧自動値が残らない");
        var retryCount = server.Autofills;
        server.RejectAutofill = false;
        await FocusTransferControl(nameInput);
        await FreeInputReady("再試行");
        await PressReceiptKey(0x0D);
        await WaitForNameState("同じ名前を明示確定すると補完を再試行", () =>
            server.Autofills == retryCount + 1 && server.LastAutofill == ("再試行", (Guid?)null) && TransferEditing.Draft.To.PaymentMethodId is not null);
        oversizedAutofill = true;
        from.SelectedItem = from.Items.Cast<Monetail.Windows.Presentation.Transfers.TransferPaymentChoice>().Single(c => c.Id == masters.OtherActiveId);
        await WaitForNameState("補完の容量超過は絞り込みを案内しない", () => notice.Text == sizeReason);
        Check(TransferEditing.Draft.From.Source == TransferSelectionSource.Manual && TransferEditing.Draft.From.PaymentMethodId == masters.OtherActiveId &&
            TransferEditing.Draft.To.PaymentMethodId is null && server.Writes.Count == 0,
            "補完失敗でも振替元の手動選択を保ち、旧自動値を復活させず保存しない");
        oversizedAutofill = false;
        var date = Find<DateInputBox>(root, "TransferDate");
        var activeFill = TransferView.ViewModel!.GetType().GetField("pendingAutofill", BindingFlags.NonPublic | BindingFlags.Instance)
            ?? throw new InvalidOperationException("進行中の振替補完Taskがありません。");
        // 未保存の確認中に結果を受ける。適用しなかった条件を成功済みにせず、編集に戻って明示確定した時だけ再取得する。
        var beforeDialog = server.Autofills;
        var duringDialog = server.AutofillGate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            await TypeTransferName(root, "Dialog", replaceExisting: true);
            await FocusTransferControl(Find<TextBox>(root, "TransferAmount"));
            await WaitForNameState("確認前の補完要求到着", () => server.Autofills == beforeDialog + 1 &&
                server.LastAutofill == ("Dialog", masters.OtherActiveId) && activeFill.GetValue(TransferView.ViewModel) is Task);
            var applying = (Task)activeFill.GetValue(TransferView.ViewModel)!;
            await InvokeAsync(() => Find<Button>(root, "TransferBack"));
            await WaitTransferDialog(root, "未保存の内容があります");
            duringDialog.SetResult(true);
            await WaitForNameState("確認ダイアログ中の補完完了", () => applying.IsCompleted);
            await applying;
            Check(TransferView.HasDialog && TransferEditing.Draft.To.PaymentMethodId is null && server.Autofills == beforeDialog + 1,
                "未保存確認中に到着した補完は入力に適用しない");
            await ConfirmTransfer(root, ContentDialogResult.None);
            await FocusTransferControl(nameInput);
            await FreeInputReady("Dialog");
            Check(TransferEditing.Draft.Name == "Dialog" && TransferEditing.Draft.To.PaymentMethodId is null && server.Autofills == beforeDialog + 1,
                "編集に戻っただけでは補完を自動再送しない");
            await PressReceiptKey(0x0D);
            await WaitForNameState("未適用の同名を再確定して補完", () => server.Autofills == beforeDialog + 2 &&
                TransferEditing.Draft.To.PaymentMethodId == masters.ActiveId);
            Check(server.LastAutofill == ("Dialog", masters.OtherActiveId) && server.Writes.Count == 0 &&
                TransferEditing.Draft.From.Source == TransferSelectionSource.Manual && TransferEditing.Draft.To.Source == TransferSelectionSource.Automatic,
                "同名の明示再確定は新しいGETを1件だけ送り、手動元を守って振替先に適用する");
        }
        finally
        {
            duringDialog.TrySetResult(true);
            server.AutofillGate = null;
        }
        var yesterday = masters.Today.AddDays(-1);
        await PasteSavedInput(date, yesterday.ToString("yyyy/MM/dd"), yesterday.ToString("yyyy/MM/dd"));
        await Wait(() => TransferEditing.Draft.TransactionDate == yesterday);
        // 同一の手動元・正常な補完応答で、適用時の日付だけを変える（開始時の日付では判定しない）。
        await DelayedFill("New", masters.Today.ToString("yyyy/MM/dd"), validDate: true);
        await DelayedFill("Late", "未確定", validDate: false);

        async Task DelayedFill(string requestedName, string text, bool validDate)
        {
            var count = server.Autofills;
            var gate = server.AutofillGate = new(TaskCreationOptions.RunContinuationsAsynchronously);
            try
            {
                await TypeTransferName(root, requestedName, replaceExisting: true);
                await FocusTransferControl(Find<TextBox>(root, "TransferAmount"));
                await WaitForNameState("名前確定の補完要求到着", () => server.Autofills == count + 1 &&
                    server.LastAutofill == (requestedName, masters.OtherActiveId) && activeFill.GetValue(TransferView.ViewModel) is Task);
                var apply = (Task)activeFill.GetValue(TransferView.ViewModel)!;
                Check(TransferEditing.Draft.To.PaymentMethodId is null, "新しい補完条件では前の自動値を解除する");
                await PasteSavedInput(date, text, text);
                await WaitForNameState("応答解放前の日付反映", () => validDate
                    ? TransferEditing.Draft.TransactionDate == masters.Today && TransferEditing.Draft.UnresolvedDateText is null
                    : TransferEditing.Draft.TransactionDate is null && TransferEditing.Draft.UnresolvedDateText == text);
                gate.SetResult(true);
                // HTTPハンドラの完了だけでは、WinUI継続での応答処理は完了していない。
                await WaitForNameState("補完の画面処理完了", () => apply.IsCompleted);
                await apply;
                var draft = TransferEditing.Draft;
                Check(date.Text == text && draft.UnresolvedDateText == (validDate ? null : text) &&
                    draft.From.PaymentMethodId == masters.OtherActiveId && draft.From.Source == TransferSelectionSource.Manual &&
                    draft.To.PaymentMethodId == (validDate ? masters.ActiveId : (Guid?)null) &&
                    draft.To.Source == (validDate ? TransferSelectionSource.Automatic : TransferSelectionSource.Unselected) &&
                    string.IsNullOrEmpty(notice.Text) && server.Autofills == count + 1 && server.Writes.Count == 0,
                    $"正常な遅延補完は手動元と生入力を保ち、適用時点で有効な候補だけを反映。追加の補完・保存なし（有効日={validDate}）");
            }
            finally
            {
                gate.TrySetResult(true);
                server.AutofillGate = null;
            }
        }
        var keyboard = (FormKeyboard)typeof(Monetail.WinUI.Views.Transfers.TransferEditorPage).GetField("transferKeyboard", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(TransferView)!;
        var composing = (HashSet<TextBox>)typeof(FormKeyboard).GetField("composing", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(keyboard)!;
        var inner = All(name).OfType<TextBox>().First();
        composing.Add(inner);
        var writes = server.Writes.Count;
        Check(keyboard.HandleEnter(true, false) is null && server.Writes.Count == writes, "IME合成中のCtrl+Enterは振替保存を実行しない");
        composing.Clear();
        await InvokeAsync(() => Find<Button>(root, "TransferBack"));
        await ConfirmTransfer(root, ContentDialogResult.None);
        Check(Find<DateInputBox>(root, "TransferDate").Text == "未確定", "離脱取消は日付を共通補完せず元の生入力を保持");
        await InvokeAsync(() => Find<Button>(root, "TransferBack"));
        await ConfirmTransfer(root, ContentDialogResult.Secondary);
        await Wait(() => TransferEditing is null);
        Check(server.Writes.Count == 0, "明示破棄は画面内だけを閉じ、候補や補完から保存しない");
    }
}
