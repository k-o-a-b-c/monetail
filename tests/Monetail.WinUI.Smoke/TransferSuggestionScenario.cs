using System.Reflection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Monetail.WinUI.Input;
using Monetail.Windows.Client.Ledgers;
using Monetail.Windows.Client.Transfers;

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
        fixture.TransfersHandler = server.HandleAsync;
        var root = await OpenSyntheticWindow(fixture);
        await StartSyntheticAsync();
        await window!.OpenTransferEditorAsync(null);
        var name = Find<AutoSuggestBox>(root, "TransferName");
        await Wait(() => name.IsLoaded && name.ActualWidth > 0 && All(name).OfType<TextBox>().Any(t => t.IsLoaded));
        await FocusTransferControl(All(name).OfType<TextBox>().First(t => t.IsLoaded));
        const string typedName = "AT";
        var viewType = typeof(Monetail.WinUI.Views.Transfers.TransferEditorPage);
        var previewField = viewType.GetField("transferNamePreview", BindingFlags.NonPublic | BindingFlags.Instance)!;
        var suppressionField = viewType.GetField("transferSuggestionsSuppressed", BindingFlags.NonPublic | BindingFlags.Instance)!;
        var hasFocusMethod = viewType.GetMethod("TransferNameHasFocus", BindingFlags.NonPublic | BindingFlags.Instance)!;

        string? Preview() => previewField.GetValue(TransferView) as string;
        bool HasNameFocus() => hasFocusMethod.Invoke(TransferView, null) is true;
        string Snapshot() =>
            $"text='{name.Text}'; draft='{TransferEditing?.Draft.Name}'; preview='{Preview()}'; open={name.IsSuggestionListOpen}; " +
            $"hasFocus={HasNameFocus()}; suppressed={suppressionField.GetValue(TransferView)}; requests={server.Suggestions}; " +
            $"autofills={server.Autofills}; error={Find<TextBlock>(root, "TransferSuggestionError").Text}";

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
            await PressReceiptKey(0x28);
            await WaitForNameState(phase, () =>
                Preview() is { } value && value != typedName && name.Text == value && name.IsSuggestionListOpen);
            Check(TransferEditing!.Draft.Name == typedName, $"{phase}が業務値を変更しない: {Snapshot()}");
            return Preview()!;
        }

        await WaitForNameState("初回候補", () => server.Suggestions > 0 && name.IsSuggestionListOpen);
        Check(TransferEditing!.Draft.Name == "" && !TransferEditing.HasUnsavedChanges && server.Autofills == 0, "空欄フォーカスで最近の振替名を取得し、表示だけで確定・補完しない");
        await TypeTransferName(root, typedName);
        await WaitForNameState("入力後の候補", () => name.IsSuggestionListOpen && server.Suggestions >= 2 && name.Text == typedName);
        var before = server.Autofills;
        await PreviewCandidate("Esc前の矢印プレビュー");
        Check(server.Autofills == before, $"矢印プレビューだけでは補完しない: {Snapshot()}");
        await PressReceiptKey(0x1B);
        await WaitForNameState("Escで候補を閉じ表示を復元", () => !name.IsSuggestionListOpen && name.Text == typedName && Preview() is null);
        Check(TransferEditing.Draft.Name == typedName && HasNameFocus(), $"Escは入力を維持して候補だけ閉じる: {Snapshot()}");
        Find<TextBox>(root, "TransferAmount").Focus(FocusState.Programmatic);
        await WaitForNameState("名前欄の離脱後の補完", () => server.Autofills > before);
        name.Focus(FocusState.Keyboard);
        await WaitForNameState("Tab前の候補", () => HasNameFocus() && name.IsSuggestionListOpen);
        var searches = server.Suggestions;
        await PreviewCandidate("Tab前の矢印プレビュー");
        await PressReceiptKey(0x09);
        await WaitForNameState("Tabでフォーカスを移し表示を復元", () =>
            !HasNameFocus() && !name.IsSuggestionListOpen && name.Text == typedName && Preview() is null);
        Check(TransferEditing.Draft.Name == typedName && server.Suggestions == searches, $"Tabは候補を確定せず自由入力と候補キャッシュを維持: {Snapshot()}");
        name.Focus(FocusState.Keyboard);
        await WaitForNameState("Enter前の候補", () => HasNameFocus() && name.IsSuggestionListOpen);
        var selected = await PreviewCandidate("Enter前の矢印プレビュー");
        await PressReceiptKey(0x0D);
        await Wait(() => TransferEditing.Draft.Name == selected && !name.IsSuggestionListOpen);
        Check(Find<ComboBox>(root, "TransferFrom").FocusState != FocusState.Unfocused && server.Writes.Count == 0, "Enter確定は元表記を採用して次の振替元へ移動し保存しない");
        await Wait(() => TransferEditing.Draft.To.PaymentMethodId is not null);
        var failedCount = server.Autofills;
        server.RejectAutofill = true;
        name.Text = "";
        await TypeTransferName(root, "再試行");
        Find<TextBox>(root, "TransferAmount").Focus(FocusState.Programmatic);
        await WaitForNameState("補完失敗と旧値解除", () => server.Autofills > failedCount &&
            Find<TextBlock>(root, "TransferSuggestionError").Text.Contains("補完", StringComparison.Ordinal));
        Check(TransferEditing.Draft.From.PaymentMethodId is null && TransferEditing.Draft.To.PaymentMethodId is null,
            "新条件の失敗で旧自動値が残らない");
        var retryCount = server.Autofills;
        server.RejectAutofill = false;
        name.Focus(FocusState.Keyboard);
        await WaitForNameState("同じ名前を明示確定できる", HasNameFocus);
        await PressReceiptKey(0x0D);
        await WaitForNameState("同じ名前を明示確定すると補完を再試行", () =>
            server.Autofills == retryCount + 1 && TransferEditing.Draft.To.PaymentMethodId is not null);
        var from = Find<ComboBox>(root, "TransferFrom");
        from.SelectedItem = from.Items.Cast<Monetail.Windows.Presentation.Transfers.TransferPaymentChoice>().Single(c => c.Id == masters.OtherActiveId);
        Check(TransferEditing.Draft.From.Source == TransferSelectionSource.Manual, "振替元の明示選択は手動由来として保護");
        // 旧応答はモデルの文脈と画面世代でも拒否する。
        server.AutofillGate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        name.Text = "";
        await TypeTransferName(root, "New");
        Find<TextBox>(root, "TransferAmount").Focus(FocusState.Programmatic);
        await Settle();
        var manual = TransferEditing.Draft.From.PaymentMethodId;
        Find<DateInputBox>(root, "TransferDate").Text = "未確定";
        server.AutofillGate.SetResult(true);
        await Settle();
        Check(TransferEditing.Draft.From.PaymentMethodId == manual && TransferEditing.Draft.UnresolvedDateText == "未確定", "日付変更後の遅延補完は手動選択と未確定文字列を変更しない");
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
