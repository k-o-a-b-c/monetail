using Monetail.Windows.Presentation.Receipts;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Monetail.Windows.Client.Receipts;

namespace Monetail.WinUI.Smoke;

public partial class App
{
    private async Task CheckReceiptDetails()
    {
        using var fixture = new SyntheticConnection(saved: true) { HasPreviousLedger = true };
        var categories = new CategoryServer();
        fixture.CategoriesHandler = categories.HandleAsync;
        var payments = new PaymentServer();
        fixture.PeopleHandler = (_, _) => Task.FromResult(PaymentServer.Json(payments.People()));
        fixture.UsePaymentPermissions(payments); fixture.PaymentsHandler = payments.HandleAsync;
        var writes = 0;
        fixture.ReceiptsHandler = (request, _) => { if (request.Method != HttpMethod.Get) writes++; return Task.FromResult(PaymentServer.Json(new { receipts = Array.Empty<object>(), nextCursor = (string?)null })); };
        var root = await OpenSyntheticWindow(fixture);
        await StartSyntheticAsync();
        await window!.OpenReceiptEditorAsync(null);
        await Wait(() => Find<Button>(root, "ReceiptBack").ActualWidth > 0);
        Find<ComboBox>(root, "ReceiptCategoryChoice").SelectedIndex = 0;
        await InvokeAsync(() => Find<Button>(root, "ReceiptCategoryAdd"));
        await Wait(() => ReceiptEditing!.Groups.Count == 1 && Find<Button>(root, "ReceiptDetailApply").IsLoaded);
        var editor = ReceiptEditing!;
        var group = editor.Groups[0];
        var name = ReceiptHistoryInput(root, "ReceiptItemName");
        var price = Find<TextBox>(root, "ReceiptItemPrice");
        var tax = Find<ComboBox>(root, "ReceiptItemTax");
        Check(Find<TextBox>(root, "ReceiptItemQuantity").Text == "1" && Find<TextBox>(root, "ReceiptItemDiscount").Text == "0" &&
            Find<TextBox>(root, "ReceiptItemRateDiscount").Text == "0" && tax.SelectedIndex == -1 && editor.Draft!.Tax == ReceiptTaxSelection.Unselected &&
            All(Find<StackPanel>(root, "ReceiptDetailPeople")).OfType<CheckBox>().All(c => c.IsChecked != true), "明細初期値・人物0人・税率未選択を維持");
        await EnterReceiptHistoryText(root, "ReceiptItemName", "明細A");
        price.Text = "不正";
        tax.SelectedIndex = 0;
        await InvokeAsync(() => Find<Button>(root, "ReceiptDetailApply"));
        Check(group.Details.Count == 0 && price.Text == "不正" && name.Text == "明細A" && Find<TextBlock>(root, "ReceiptDetailError").Visibility == Visibility.Visible, "不正入力は0へ補正せず追加拒否し入力を維持");
        price.Text = "100+20*3";
        await InvokeAsync(() => Find<Button>(root, "ReceiptDetailApply"));
        await Wait(() => group.Details.Count == 1);
        Check(group.Details[0].Values.UnitPrice == 160 && group.Details[0].DetailId is null && editor.SelectedDetailKey is null && name.Text == "" &&
            ReferenceEquals(FocusManager.GetFocusedElement(root.XamlRoot), name), "追加は画面内だけ・ID未採番、成功後は選択解除と品名フォーカス");
        var list = Find<ListView>(root, "ReceiptDetailsList");
        list.SelectedIndex = 0;
        await Wait(() => editor.SelectedDetailKey == group.Details[0].Key);
        Check(name.Text == "明細A" && price.Text == "160" && tax.SelectedIndex == 0 && !editor.HasUnappliedChanges, "単一選択で保存した値を復元し更新モード");
        await EnterReceiptHistoryText(root, "ReceiptItemName", "更新A");
        await InvokeAsync(() => Find<Button>(root, "ReceiptDetailApply"));
        Check(group.Details.Count == 1 && group.Details[0].Values.Name == "更新A" && list.SelectedItem is null, "更新は同一行だけ変更し選択解除");
        // 人物は常時表示。フォーカスと選択は別で、連続入力へ選択を引き継ぐ。
        var people = Find<StackPanel>(root, "ReceiptDetailPeople").Children.OfType<CheckBox>().ToArray();
        people[0].IsChecked = true;
        await EnterReceiptHistoryText(root, "ReceiptItemName", "B");
        price.Text = "200";
        tax.SelectedIndex = 0;
        await InvokeAsync(() => Find<Button>(root, "ReceiptDetailApply"));
        Check(group.Details.Count == 2 && group.Details[1].Values.PersonIds.Single() == (Guid)people[0].Tag &&
            Find<StackPanel>(root, "ReceiptDetailPeople").Children.OfType<CheckBox>().First().IsChecked == true, "追加後も人物集合を引継ぎ、他明細は変更しない");
        list.SelectedIndex = 0;
        await Wait(() => editor.SelectedDetailKey == group.Details[0].Key);
        var selected = editor.SelectedDetailKey;
        var draft = editor.Draft;
        price.Text = "途中";
        await EnterReceiptHistoryText(root, "ReceiptItemName", "並び替え中");
        await InvokeAsync(() => Find<Button>(root, "ReceiptDetailDown"));
        Check(editor.SelectedDetailKey == selected && ReferenceEquals(draft, editor.Draft) && group.Details[1].Key == selected &&
            price.Text == "途中" && name.Text == "並び替え中", "並び替えは同一対象と不正文字列を維持しフォームを再読込しない");
        list.SelectedIndex = 0;
        await ChooseReceiptDetailDraft(root, ContentDialogResult.None);
        Check(editor.SelectedDetailKey == selected && list.SelectedIndex == 1 && price.Text == "途中" && name.Text == "並び替え中", "切替取消で元選択と全入力を保持");
        list.SelectedIndex = 0;
        await ChooseReceiptDetailDraft(root, ContentDialogResult.Primary);
        await Wait(() => editor.SelectedDetailKey == group.Details[0].Key);
        Check(name.Text == "B" && group.Details[1].Values.Name == "更新A", "破棄して移動は未反映入力だけを破棄し登録済み明細を維持");
        list.SelectedIndex = 0;
        await Settle();
        Check(EditorDialog(root, "ReceiptConfirmationDialog") is not { IsLoaded: true } && !editor.HasUnappliedChanges, "フォーム未変更の再選択では確認を出さない");
        await EnterReceiptHistoryText(root, "ReceiptItemName", "B更新");
        list.SelectedIndex = 1;
        await ChooseReceiptDetailDraft(root, ContentDialogResult.Primary);
        Check(group.Details[0].Values.Name == "B" && editor.SelectedDetailKey == group.Details[1].Key, "有効な下書きも自動反映せず、元の行を保って指定先へ移動");
        price.Text = "3+";
        Find<TextBox>(root, "ReceiptItemMemo").Text = "流用メモ";
        await InvokeAsync(() => Find<Button>(root, "ReceiptDetailReuse"));
        Check(editor.SelectedDetailKey is null && list.SelectedItem is null && price.Text == "3+" && Find<TextBox>(root, "ReceiptItemMemo").Text == "流用メモ" &&
            group.Details.Count == 2 && group.Details[1].Values.Memo is null, "流用は不正文字列を含む入力全体を保持し元の行や件数を変えない");
        price.Text = "300";
        await InvokeAsync(() => Find<Button>(root, "ReceiptDetailApply"));
        Check(group.Details.Count == 3 && group.Details[2].Values.Memo == "流用メモ", "流用後の追加だけで新行を作成");
        list.SelectedIndex = 1;
        await Wait(() => editor.SelectedDetailKey is not null);
        await InvokeAsync(() => Find<Button>(root, "ReceiptDetailDelete"));
        Check(group.Details.Count == 2 && editor.SelectedDetailKey is null && list.SelectedItem is null && !Find<Button>(root, "ReceiptDetailDelete").IsEnabled, "削除後は必ず選択解除し次の行を自動選択しない");
        // 無効な削除ボタンの実装メソッドも再実行し、連続操作で別明細まで消えないことを確認。
        typeof(Monetail.WinUI.Views.Receipts.ReceiptEditorPage).GetMethod("DeleteReceiptDetail", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.Invoke(ReceiptView, [null, new RoutedEventArgs()]);
        Check(group.Details.Count == 2, "削除の連続操作でも2件目は消えない");
        var categoryChoice = Find<ComboBox>(root, "ReceiptCategoryChoice");
        categoryChoice.SelectedItem = categoryChoice.Items.OfType<ReceiptPaymentChoice>().Single(c => c.Id == categories.Rows[1].CategoryId);
        Find<StackPanel>(root, "ReceiptDetailPeople").Children.OfType<CheckBox>().First().IsChecked = true;
        await EnterReceiptHistoryText(root, "ReceiptItemName", "切替前");
        price.Text = "7";
        tax.SelectedIndex = 0;
        await InvokeAsync(() => Find<Button>(root, "ReceiptCategoryAdd"));
        await ChooseReceiptDetailDraft(root, ContentDialogResult.None);
        Check(editor.Groups.Count == 1 && name.Text == "切替前", "科目追加の下書き確認取消では追加先へ移動しない");
        await InvokeAsync(() => Find<Button>(root, "ReceiptCategoryAdd"));
        await ChooseReceiptDetailDraft(root, ContentDialogResult.Primary);
        await Wait(() => editor.Groups.Count == 2);
        Check(group.Details.Count == 2 && group.Details.All(d => d.Values.Name != "切替前") && editor.SelectedGroupKey == editor.Groups[1].Key &&
            ((ComboBoxItem)Find<ComboBox>(root, "ReceiptItemExpense").SelectedItem).Tag.ToString() == "Excluded", "科目追加は未反映の明細を破棄し収入の初期費用区分を表示");
        var second = editor.Groups[1];
        await EnterReceiptHistoryText(root, "ReceiptItemName", "削除前");
        price.Text = "途中";
        await InvokeAsync(() => Find<Button>(root, "ReceiptCategoryRemove"));
        await Wait(() => EditorDialog(root, "ReceiptConfirmationDialog")?.Title?.ToString() == "科目を削除");
        await ConfirmReceipt(root, false);
        Check(editor.Groups.Count == 2 && editor.SelectedGroupKey == second.Key && name.Text == "削除前" && price.Text == "途中", "科目削除の確認は一度だけ、取消では科目と未反映の入力を保持");
        ReceiptView.ActivateReceiptCategory(group.Key);
        await ChooseReceiptDetailDraft(root, ContentDialogResult.Primary);
        await Wait(() => editor.SelectedGroupKey == group.Key);
        Check(group.Details.Count == 2 && list.Items.Count == 2 && name.Text == "", "科目切替後も他科目の登録済み明細を保持し新規フォームに戻る");
        await EnterReceiptHistoryText(root, "ReceiptItemName", "科目切替中");
        price.Text = "途中";
        ReceiptView.ActivateReceiptCategory(second.Key);
        await ChooseReceiptDetailDraft(root, ContentDialogResult.None);
        Check(editor.SelectedGroupKey == group.Key && name.Text == "科目切替中" && price.Text == "途中", "別科目への切替取消も選択/入力を保護");
        ReceiptView.ActivateReceiptCategory(second.Key);
        await ChooseReceiptDetailDraft(root, ContentDialogResult.Primary);
        Check(editor.SelectedGroupKey == second.Key && group.Details.Count == 2 && name.Text == "", "別科目への破棄移動は元科目の登録済み明細を保持");
        ReceiptView.ActivateReceiptCategory(group.Key);
        await Wait(() => editor.SelectedGroupKey == group.Key);
        await CheckReceiptDetailKeyboard(root);
        Check(writes == 0 && !Find<Button>(root, "ReceiptRegister").IsEnabled, "全体保存APIは呼ばず保存ボタンも無効");
        await InvokeAsync(() => Find<Button>(root, "ReceiptBack"));
        await ConfirmReceipt(root, true);
        await Wait(() => ReceiptEditing is null);
    }
    private async Task ChooseReceiptDetailDraft(FrameworkElement root, ContentDialogResult choice)
    {
        await Wait(() => DialogInputReady(EditorDialog(root, "ReceiptConfirmationDialog")));
        var dialog = Find<ContentDialog>(root, "ReceiptConfirmationDialog");
        string Label() => choice == ContentDialogResult.Primary ? dialog.PrimaryButtonText : dialog.CloseButtonText;
        Button Footer() => All(dialog).OfType<Button>().First(b => Equals(b.Content, Label()) && b.IsLoaded && b.ActualWidth > 0);
        await Wait(() => DialogInputReady(dialog) && dialog.Title?.ToString() == "未反映の明細があります" && All(dialog).OfType<Button>().Any(b => Equals(b.Content, Label()) && b.IsLoaded && b.ActualWidth > 0));
        Check(dialog.PrimaryButtonText == "入力を破棄して移動" && dialog.CloseButtonText == "編集に戻る" &&
            string.IsNullOrEmpty(dialog.SecondaryButtonText) && dialog.DefaultButton == ContentDialogButton.Close,
            "未反映の明細は破棄して移動するか編集に戻るだけで、既定は編集に戻る");
        await InvokeAsync(Footer);
        await Wait(() => CurrentReceiptPage?.ViewModel?.IsTransitioning != true || EditorDialog(root, "ReceiptConfirmationDialog") is { } next && !ReferenceEquals(next, dialog));
    }

}
