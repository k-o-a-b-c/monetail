using Monetail.Domain.Receipts;
using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Monetail.WinUI.Input;
using Monetail.Windows.Client.Transport;
using Monetail.Windows.Client.Receipts;
using Monetail.Windows.Presentation.Receipts;

namespace Monetail.WinUI.Smoke;

public partial class App
{
    private async Task CheckReceiptEditorLoading()
    {
        using var fixture = new SyntheticConnection(saved: true) { HasPreviousLedger = true };
        var categories = new CategoryServer(); fixture.CategoriesHandler = categories.HandleAsync;
        var payments = new PaymentServer(); fixture.PeopleHandler = (_, _) => Task.FromResult(PaymentServer.Json(payments.People())); fixture.UsePaymentPermissions(payments); fixture.PaymentsHandler = payments.HandleAsync;
        var date = DateTime.SpecifyKind(DateTime.Today.AddDays(-1).AddHours(13).AddMinutes(24).AddSeconds(35), DateTimeKind.Unspecified);
        var summaries = Enumerable.Range(1, 100).Select(i => new ReceiptSummaryInfo(Guid.Parse(i.ToString("x32")), date, "保存店" + i, null, payments.ExpiredId, i, null, i == 80)).ToArray();
        var noRecurrence = false;
        ReceiptInfo Detail(Guid id) => new(id, date, "保存店", "保存所在地", payments.ExpiredId, true, TaxInclusionMode.Exclusive, TaxRoundingMode.Floor, noRecurrence ? null : 2, noRecurrence ? null : RecurrenceUnit.Month, null, Guid.NewGuid(), [
            new(Guid.NewGuid(), categories.Rows[1].CategoryId, null, [new(Guid.NewGuid(), 0, "保存明細", 100, 1, 0, 0, null, ExpenseType.Excluded, noRecurrence ? OccurrenceType.Irregular : OccurrenceType.Regular, null, [])]),
            new(Guid.NewGuid(), categories.Rows[0].CategoryId, "保存科目メモ", [new(Guid.NewGuid(), 0, "別明細", -20, 2, 0, 0, 0, ExpenseType.Variable, OccurrenceType.Irregular, null, [])])]);
        var reads = new List<Guid>(); var listReads = 0; var fail = false;
        TaskCompletionSource<bool>? gate = null; var cancelled = false;
        fixture.ReceiptsHandler = async (request, token) =>
        {
            if (request.Method != HttpMethod.Get) throw new InvalidOperationException("保存APIを呼んではいけません。");
            if (request.RequestUri!.AbsolutePath.EndsWith("/receipts")) { listReads++; return PaymentServer.Json(new ReceiptListInfo(summaries, null)); }
            var id = Guid.Parse(request.RequestUri.Segments[^1]); reads.Add(id);
            if (gate is { } waiting) { gate = null; using var registration = token.Register(() => cancelled = true); await waiting.Task; }
            if (fail) { fail = false; return new(HttpStatusCode.ServiceUnavailable); }
            var info = Detail(id);
            // 実APIと同じくDecimalは文字列、日時はオフセットなし、NULLは省略しない。
            return new(HttpStatusCode.OK) { Content = JsonContent.Create(new {
                info.ReceiptId, transactionAt = info.TransactionAt.ToString("yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture),
                info.ShopName, info.ShopLocation, info.PaymentMethodId, info.IsProvisional, TaxInclusionMode = (int)info.TaxInclusionMode,
                TaxRoundingMode = info.TaxRoundingMode == TaxRoundingMode.Floor ? "floor" : "half_up",
                info.RecurrenceInterval, RecurrenceUnit = info.RecurrenceUnit?.ToString(), info.Memo, info.Revision,
                groups = info.Groups.Select(g => new { g.GroupId, g.CategoryId, g.Memo, details = g.Details.Select(d => new {
                    d.DetailId, d.DisplayOrder, d.Name, d.UnitPrice, d.Quantity, d.DiscountAmount,
                    discountRate = d.DiscountRate.ToString(CultureInfo.InvariantCulture), taxRate = d.TaxRate?.ToString(CultureInfo.InvariantCulture),
                    ExpenseType = d.ExpenseType.ToString(), OccurrenceType = d.OccurrenceType.ToString(), d.Memo, d.PersonIds
                }) })
            }) };
        };
        var root = await OpenSyntheticWindow(fixture); await StartSyntheticAsync();
        var list = Find<ListView>(root, "ReceiptList");
        await Wait(() => list.Items.Count == 100);
        await Wait(() => list.ActualHeight > 0 && All(list).OfType<ScrollViewer>().Any(s => s.ScrollableHeight > 0));
        var scroll = All(list).OfType<ScrollViewer>().First(); var selected = list.Items[79]; list.SelectedItem = selected;
        Check(selected is ReceiptListItem { DisplayShopName: "［仮登録］保存店80", ShopName: "保存店80" },
            "仮登録の店名接頭辞は一覧表示だけに付く");
        Check(reads.Count == 0, "一覧の単一選択では詳細GETを行わない");
        list.ScrollIntoView(selected, ScrollIntoViewAlignment.Leading); await Wait(() => scroll.VerticalOffset > 0); await Settle(); var offset = scroll.VerticalOffset;
        Check(offset > 0, "編集前に標準ListViewの非先頭スクロール位置が確定していることを確認");
        Check(All(list).OfType<TextBlock>().Any(text => text.Text == "［仮登録］保存店80"),
            "実際の店名列に仮登録の接頭辞を表示する");
        // ダブルクリックのイベントと同じ共通入口を使用（物理ポインター操作とは区別）。
        await window!.OpenReceiptEditorAsync(summaries[79].ReceiptId);
        Check(ReceiptEditing is not null, "詳細APIのDecimal文字列・NULL・全階層を受信して編集モデルを作成する");
        await Wait(() => Find<Button>(root, "ReceiptBack").ActualWidth > 0);
        var editor = ReceiptEditing!; var originalGroup = editor.Groups[0]; var originalDetail = originalGroup.Details[0];
        Check(reads.Count == 1 && editor.ReceiptId == summaries[79].ReceiptId && editor.Header.TransactionAt == date &&
            Find<TimeInputBox>(root, "ReceiptTime").Text == "13:24:35" && Find<DateInputBox>(root, "ReceiptDate").Text == date.ToString("yyyy/MM/dd", CultureInfo.InvariantCulture),
            "既存編集は詳細GET一回で保存済み取引日時を再現し新規初期値を適用しない");
        Check(editor.Header.ShopName == "保存店" && editor.Header.ShopLocation == "保存所在地" && editor.Header.PaymentMethodId == payments.ExpiredId &&
            editor.Header.TaxInclusionMode == TaxInclusionMode.Exclusive && Find<RadioButton>(root, "ReceiptTaxExcluded").IsChecked == true &&
            editor.Header.TaxRoundingMode == TaxRoundingMode.Floor && editor.Header.RecurrenceInterval == 2 && editor.Header.RecurrenceUnit == RecurrenceUnit.Month && editor.Header.Memo is null && !editor.NeedsLeaveConfirmation,
            "既存親情報・NULL・税区分・周期を保持し、開いただけでは未変更");
        Check(ParentInput.TaxInclusionSource == ReceiptInputSource.Saved && !ParentInput.CanAutofillTaxInclusion && !ParentInput.CanAutofillTaxRounding,
            "既存レシートの税設定は保存済み由来として両項目の自動補完を禁止");
        Check(Find<Button>(root, "ReceiptRegister").Visibility == Visibility.Collapsed && Find<Button>(root, "ReceiptUpdate").Visibility == Visibility.Visible &&
            Find<Button>(root, "ReceiptReuse").Visibility == Visibility.Visible && !Find<Button>(root, "ReceiptUpdate").IsEnabled && !Find<Button>(root, "ReceiptReuse").IsEnabled,
            "既存画面は更新/流用登録だけを無効状態で表示し保存成功を偽装しない");
        ReceiptView.ActivateReceiptCategory(originalGroup.Key);
        Check(!editor.NeedsLeaveConfirmation && originalGroup.Details[0].Key == originalDetail.Key && originalGroup.Details[0].DetailId == originalDetail.DetailId &&
            originalDetail.Values.Tax.IsSelected && originalDetail.Values.Tax.Rate is null, "科目選択でも保存済み明細ID・実税率とNULLメモを変更しない");
        var provisional = Find<CheckBox>(root, "ReceiptProvisional");
        Check(provisional.IsChecked == true && editor.Header.IsProvisional && !editor.NeedsLeaveConfirmation,
            "保存済み仮登録を表示し、初期表示で未保存変更にしない");
        provisional.IsChecked = false;
        await Wait(() => !editor.Header.IsProvisional);
        Check(editor.NeedsLeaveConfirmation, "チェック解除を未保存変更として扱う");
        provisional.IsChecked = true;
        await Wait(() => editor.Header.IsProvisional);
        Check(!editor.NeedsLeaveConfirmation, "チェックを元に戻すと未保存変更が解消される");
        Find<TextBox>(root, "ReceiptMemo").Text = "一時編集"; await Wait(() => editor.Header.Memo == "一時編集");
        Find<TextBox>(root, "ReceiptMemo").Text = ""; await Wait(() => editor.Header.Memo is null);
        Find<TextBox>(root, "ReceiptCategoryMemo").Text = "一時科目メモ"; await Wait(() => originalGroup.Memo == "一時科目メモ");
        Find<TextBox>(root, "ReceiptCategoryMemo").Text = ""; await Wait(() => originalGroup.Memo is null);
        Check(!editor.NeedsLeaveConfirmation, "NULLの親/科目メモを編集して空欄へ戻すと元のNULLと未変更状態へ戻る");
        await InvokeAsync(() => Find<Button>(root, "ReceiptBack")); await Wait(() => ReceiptEditing is null && Visible(root, "RecordContent")); await Settle();
        Check(ReferenceEquals(list.SelectedItem, selected) && Math.Abs(scroll.VerticalOffset - offset) < 1 && listReads == 1 && list.Items.Count == 100,
            "無変更編集から一覧へ戻ると追加GETなしで検索・選択・非先頭スクロールを保持");
        // 失敗は一覧を残し、明示的に開き直したときだけ再試行。
        fail = true; await window.OpenReceiptEditorAsync(summaries[0].ReceiptId); var failedReads = reads.Count; await Settle();
        Check(ReceiptEditing is null && Visible(root, "RecordContent") && Find<StackPanel>(root, "ReceiptOpenNotice").Visibility == Visibility.Visible &&
            !Find<ProgressRing>(root, "ReceiptOpenProgress").IsActive && reads.Count == failedReads, "詳細GET失敗は一覧を保持しリング停止・エラー表示、自動再試行しない");
        // サーバーが取消を無視して応答しても旧要求を反映しない。
        var pending = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously); gate = pending;
        var old = window.OpenReceiptEditorAsync(summaries[1].ReceiptId); await Wait(() => reads.Count == failedReads + 1);
        await window.OpenReceiptEditorAsync(summaries[2].ReceiptId);
        Check(reads.Count == failedReads + 1 && Find<ProgressRing>(root, "ReceiptOpenProgress").IsActive, "詳細GET中の二重起動は追加要求を送らない");
        var openingProgress = Find<ProgressRing>(root, "ReceiptOpenProgress");
        await InvokeAsync(() => Find<Button>(root, "SettingsButton")); await Wait(() => Visible(root, "ManagementPage"));
        Check(cancelled && !openingProgress.IsActive, "詳細GETの画面離脱は要求を中断しリング停止");
        // 既存ClientSessionは操作を直列化する。取消を無視する合成応答を解放してから、次の認証操作完了を待つ。
        pending.SetResult(true); await old;
        await Wait(() => Find<ContentControl>(root, "Operations").IsEnabled);
        Check(ReceiptEditing is null && Visible(root, "ManagementPage"), "中断要求の遅延応答は離脱後に編集画面を開かない");
        await InvokeAsync(() => Find<Button>(root, "RecordButton")); await Wait(() => Visible(root, "HomePage"));
        noRecurrence = true;
        await window.OpenReceiptEditorAsync(summaries[2].ReceiptId); await Wait(() => ReceiptEditing is not null);
        Check(ReceiptEditing!.Header.RecurrenceInterval is null && ReceiptEditing.Header.RecurrenceUnit is null &&
            ((ComboBoxItem)Find<ComboBox>(root, "ReceiptUnit").SelectedItem).Tag.ToString() == "Month" && !ReceiptEditing.NeedsLeaveConfirmation,
            "既存の周期なしも表示月・保存値NULLのまま未変更で復元する");
        Check(ReceiptEditing!.ReceiptId == summaries[2].ReceiptId, "中断要求の終了後は別レシートを明示的に開ける");
        await Wait(() => Find<Button>(root, "ReceiptBack").ActualWidth > 0); await InvokeAsync(() => Find<Button>(root, "ReceiptBack"));
        await Wait(() => ReceiptEditing is null);
        openingProgress = Find<ProgressRing>(root, "ReceiptOpenProgress");
        fixture.RejectSession = true; await window.OpenReceiptEditorAsync(summaries[0].ReceiptId);
        await Wait(() => Visible(root, "LoginPage"));
        Check(ReceiptEditing is null && !openingProgress.IsActive, "詳細GET中の認証失効は既存ログイン画面へ戻し編集を開始しない");
    }
}
