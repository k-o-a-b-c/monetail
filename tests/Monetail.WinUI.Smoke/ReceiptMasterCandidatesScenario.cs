using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Monetail.Windows.Client.Transport;
using Monetail.Windows.Client.Ledgers;
using Monetail.Windows.Client.Receipts;
using Monetail.Windows.Presentation.Receipts;

namespace Monetail.WinUI.Smoke;

public partial class App
{
    private async Task CheckReceiptMasterCandidates()
    {
        await CheckReceiptMasterCandidates(existing: false);
        await CheckReceiptMasterCandidates(existing: true);
        await CheckMissingUnsavedReceiptCategory();
    }

    // 明示的に科目を開いたあと、品名欄にフォーカスが移る。日付変更・警告・削除にはGETを許さない。
    private static List<(HttpMethod Method, Uri Uri)> TrackItemHistory(SyntheticConnection fixture)
    {
        var calls = new List<(HttpMethod, Uri)>();
        fixture.ReceiptHistoryHandler = (request, _) =>
        {
            calls.Add((request.Method, request.RequestUri!));
            return Task.FromResult(PaymentServer.Json(new ReceiptSuggestionsInfo([], false)));
        };
        return calls;
    }

    private static bool IsEmptyItemSearch((HttpMethod Method, Uri Uri) call, SyntheticConnection fixture, string shop, Guid category)
    {
        var query = TransferQueryValues(call.Uri);
        return call.Method == HttpMethod.Get && call.Uri.AbsolutePath == fixture.LedgerDetailsPath + "/receipts/suggestions" &&
            query.Count == 4 && query.GetValueOrDefault("kind") == "itemName" && query.GetValueOrDefault("shopName") == shop &&
            query.GetValueOrDefault("categoryId") == category.ToString("D") && query.GetValueOrDefault("q") == "";
    }

    private async Task CheckReceiptMasterCandidates(bool existing)
    {
        using var fixture = new SyntheticConnection(saved: true) { HasPreviousLedger = true };
        var server = new ReceiptRecoveryServer(fixture);
        var methods = server.Payments;
        var categories = server.Categories;
        var today = methods.Today;
        var last = today.AddDays(1);
        methods.Role = existing ? "Admin" : "Editor";
        methods.Rows[0] = methods.Rows[0] with { ValidFrom = today, ValidTo = last };
        categories.Rows[0] = categories.Rows[0] with { ValidFrom = today, ValidTo = last };
        var people = methods.People();
        fixture.PeopleHandler = (_, _) => Task.FromResult(PaymentServer.Json(people with
        {
            People = people.People.Select(p => p.PersonId == methods.Mine ? p with { ValidTo = last } :
                p.PersonId == methods.Other ? p with { ValidTo = today } : p).ToArray()
        }));
        if (existing)
        {
            var handle = fixture.ReceiptsHandler!;
            fixture.ReceiptsHandler = (request, ct) =>
                request.Method == HttpMethod.Get && request.RequestUri!.AbsolutePath.EndsWith("/receipts", StringComparison.Ordinal)
                    ? Task.FromResult(PaymentServer.Json(new ReceiptListInfo([new(server.Id, today.ToDateTime(TimeOnly.MinValue),
                        "既存", null, methods.ActiveId, 100, null, false)], null)))
                    : handle(request, ct);
        }
        var root = await OpenSyntheticWindow(fixture);
        await StartSyntheticAsync();
        if (existing)
        {
            var list = Find<ListView>(root, "ReceiptList");
            list.SelectedIndex = 0;
            await DoubleClickRecordRow(root, "ReceiptList");
        }
        else
            await InvokeAsync(() => Find<Button>(root, "NewReceiptButton"));
        await Wait(() => ReceiptEditing is not null && Find<Button>(root, "ReceiptBack").IsLoaded);
        var editor = ReceiptEditing!;
        var requests = fixture.Requests.Count;
        var history = TrackItemHistory(fixture);
        var pay = Find<ComboBox>(root, "ReceiptEditorPayment");
        var choices = Find<ComboBox>(root, "ReceiptCategoryChoice");
        var day = Find<TextBox>(root, "ReceiptDate");
        static Guid?[] Ids(ComboBox combo) => combo.Items.OfType<ReceiptPaymentChoice>().Select(x => x.Id).ToArray();
        var active = methods.ActiveId;
        var category = categories.Rows[0].CategoryId;
        var unlimited = categories.Rows[1].CategoryId;
        var future = categories.Rows[3].CategoryId;
        var groupList = Find<ListView>(root, "ReceiptCategories");
        var notice = Find<TextBlock>(root, "ReceiptPaymentWarning");
        Check(Ids(pay).SequenceEqual(existing ? new Guid?[] { active, methods.OtherActiveId } : [active]) &&
            Ids(choices).SequenceEqual(existing ? new Guid?[] { unlimited } : [category, unlimited]),
            $"{methods.Role}：開始日は本人優先の権限内支払方法・有効未追加科目だけをマスタ順に表示");
        if (!existing)
        {
            pay.SelectedItem = pay.Items.OfType<ReceiptPaymentChoice>().Single(p => p.Id == active);
            choices.SelectedItem = choices.Items.OfType<ReceiptPaymentChoice>().Single(c => c.Id == category);
            var add = Find<Button>(root, "ReceiptCategoryAdd");
            var model = ReceiptView.ViewModel!;
            var validDate = day.Text;
            async Task EditDate(string raw, DateOnly? expected)
            {
                day.Text = raw;
                await Wait(() => model.ConfirmedDate == expected);
            }
            await EditDate("入力途中", null);
            Check((choices.SelectedItem as ReceiptPaymentChoice)?.Id == category &&
                Ids(choices).SequenceEqual(new Guid?[] { category }) && !add.IsEnabled && !model.CanAddCategory(category),
                "取引日の入力途中は追加予定の科目だけを保持し、以前の日付では追加できない");
            await EditDate(validDate, today);
            Check((choices.SelectedItem as ReceiptPaymentChoice)?.Id == category && add.IsEnabled,
                "有効な取引日に戻すと選び直さずに追加できる");
            await EditDate("", null);
            var outside = today.AddDays(-1);
            await EditDate(outside.ToString("yyyy/MM/dd", CultureInfo.InvariantCulture), outside);
            Check(choices.SelectedItem is null && !Ids(choices).Contains(category) && !add.IsEnabled && editor.Groups.Count == 0,
                "確定した取引日で期間外の追加予定科目を候補に戻さず、自動追加や代替選択をしない");
            await EditDate(validDate, today);
            choices.SelectedItem = choices.Items.OfType<ReceiptPaymentChoice>().Single(c => c.Id == category);
            await InvokeAsync(() => add);
        }
        else
        {
            ReceiptView.ActivateReceiptCategory(editor.Groups.Single().Key);
            await Wait(() => editor.SelectedGroup is not null);
            await WaitForHistory(() => history.Count == 1 && IsEmptyItemSearch(history[0], fixture, "既存", category));
            Find<ListView>(root, "ReceiptDetailsList").SelectedIndex = 0;
        }
        await Wait(() => editor.SelectedGroup is not null && (!existing || editor.SelectedDetailKey is not null));
        var group = editor.SelectedGroup!;
        var detailKey = editor.SelectedDetailKey;
        var peoplePanel = Find<StackPanel>(root, "ReceiptDetailPeople");
        CheckBox[] People() => peoplePanel.Children.OfType<CheckBox>().ToArray();
        CheckBox Mine() => People().Single(box => Equals(box.Tag, methods.Mine));
        if (!existing) Mine().IsChecked = true;
        var memo = Find<TextBox>(root, "ReceiptCategoryMemo");
        memo.Text = "保持するメモ";
        Check(People().Select(p => (Guid)p.Tag).SequenceEqual(new[] { methods.Mine, methods.Other, methods.Empty }) &&
            Mine().IsChecked == true && Ids(choices).SequenceEqual(new Guid?[] { unlimited }),
            "対象人物は本人先頭、追加済み科目は二重に選択できない");
        async Task Move(DateOnly value)
        {
            day.Text = value.ToString("yyyy/MM/dd", CultureInfo.InvariantCulture);
            await Wait(() => editor.Header.TransactionAt is DateTime date && DateOnly.FromDateTime(date) == value);
        }
        await Move(last);
        Check(Ids(pay).SequenceEqual(new Guid?[] { active }) && notice.Visibility == Visibility.Collapsed &&
            Ids(choices).SequenceEqual(new Guid?[] { unlimited, future }) &&
            People().Select(p => (Guid)p.Tag).SequenceEqual(new[] { methods.Mine, methods.Empty }),
            "終了日を含み、支払方法自体が有効でも所有人物の期間外なら候補に含めない");
        await Move(last.AddDays(1));
        bool MarkedCategory() => groupList.Items.OfType<ReceiptCategoryRow>().Single().Name.Contains("要修正");
        Check(editor.Header.PaymentMethodId == active && (pay.SelectedItem as ReceiptPaymentChoice)?.Id == active &&
            notice.Visibility == Visibility.Visible && notice.Text.Contains("要再選択") && MarkedCategory() && memo.Text == "保持するメモ" &&
            editor.SelectedGroupKey == group.Key && editor.SelectedDetailKey == detailKey &&
            Mine().IsChecked == true && Mine().IsEnabled && Mine().Content.ToString()!.Contains("要再選択"),
            "期間外の支払・既追加科目・選択人物に警告し、選択・メモ・明細を保持する");
        await Move(today);
        Check(notice.Visibility == Visibility.Collapsed && !MarkedCategory() && Mine().IsChecked == true &&
            !Mine().Content.ToString()!.Contains("要再選択"), "取引日を戻すだけで各警告が消え、選択は維持される");
        await Move(last.AddDays(1));
        Mine().IsChecked = false;
        await Wait(() => !People().Any(p => Equals(p.Tag, methods.Mine) && p.IsEnabled));
        Check(ReceiptView.ViewModel!.DetailInput is { } input && !input.Values.PersonIds.Contains(methods.Mine) &&
            (!existing || group.Details.Single().Values.PersonIds.SequenceEqual(new[] { methods.Mine })),
            "不適合人物をフォームで解除しても、再度選ぶことはできず、反映前の保存済み明細は変えない");
        Check(history.Count == (existing ? 1 : 0) && fixture.Requests.Count == requests + history.Count &&
            server.Writes == 0 && server.Details == (existing ? 1 : 0) &&
            !Find<Button>(root, existing ? "ReceiptUpdate" : "ReceiptRegister").IsEnabled,
            "既存科目を開くと品名の履歴GETだけを1回実行。店名未確定では履歴も取得せず、日付変更・警告・解除は追加通信なし");
    }

    private async Task CheckMissingUnsavedReceiptCategory()
    {
        using var fixture = new SyntheticConnection(saved: true) { HasPreviousLedger = true };
        var server = new ReceiptRecoveryServer(fixture);
        var a = server.Categories.Rows[0];
        var b = server.Categories.Rows[1];
        var root = await OpenSyntheticWindow(fixture);
        await StartSyntheticAsync();
        await InvokeAsync(() => Find<Button>(root, "NewReceiptButton"));
        await Wait(() => ReceiptEditing is not null && Find<Button>(root, "ReceiptBack").IsLoaded);
        var editor = ReceiptEditing!;
        var groupList = Find<ListView>(root, "ReceiptCategories");
        var detailList = Find<ListView>(root, "ReceiptDetailsList");
        var choices = Find<ComboBox>(root, "ReceiptCategoryChoice");
        var memo = Find<TextBox>(root, "ReceiptCategoryMemo");
        var itemName = ReceiptHistoryInput(root, "ReceiptItemName");
        var itemMemo = Find<TextBox>(root, "ReceiptItemMemo");

        await EnterReceiptHistoryText(root, "ReceiptShopName", "保持する店");
        var payment = Find<ComboBox>(root, "ReceiptEditorPayment");
        payment.SelectedItem = payment.Items.OfType<ReceiptPaymentChoice>().Single(c => c.Id == server.Payments.ActiveId);
        await Wait(() => editor.Header.ShopName == "保持する店" && editor.Header.PaymentMethodId == server.Payments.ActiveId);

        async Task AddGroup(Guid categoryId, string label)
        {
            choices.SelectedItem = choices.Items.OfType<ReceiptPaymentChoice>().Single(c => c.Id == categoryId);
            await InvokeAsync(() => Find<Button>(root, "ReceiptCategoryAdd"));
            await Wait(() => editor.SelectedGroup?.CategoryId == categoryId);
            memo.Text = label + "の科目メモ";
            await EnterReceiptHistoryText(root, "ReceiptItemName", label + "の明細");
            itemMemo.Text = label + "の明細メモ";
            Find<TextBox>(root, "ReceiptItemPrice").Text = "100";
            Find<ComboBox>(root, "ReceiptItemTax").SelectedIndex = 0;
            await InvokeAsync(() => Find<Button>(root, "ReceiptDetailApply"));
            await Wait(() => editor.SelectedGroup!.Details.Count == 1);
        }

        await AddGroup(a.CategoryId, "A");
        var first = editor.SelectedGroup!;
        await AddGroup(b.CategoryId, "B");
        var second = editor.SelectedGroup!;
        ReceiptView.ActivateReceiptCategory(first.Key);
        await Wait(() => editor.SelectedGroupKey == first.Key);
        Check(editor.PrepareSave(ReceiptSaveKind.Register).Snapshot.Groups.Count == 2,
            "マスタ消失前はA/Bを含めて保存準備できる");
        await ExpireReceiptLogin(fixture);
        var before = server.Categories.Reads;
        server.Categories.RemoveInOtherSession(b);
        await CompleteReceiptLogin(fixture, root);
        await Wait(() => ReceiptRecoveryPosition is null);
        var blocked = false;
        try { editor.PrepareSave(ReceiptSaveKind.Register); }
        catch (ReceiptInputException error) when (error.Field == "groups[1].categoryId") { blocked = true; }
        Check(blocked, "Aを選択中でも消失したBが残っている間は保存準備を拒否する");
        var reads = server.Categories.Reads;
        var requests = fixture.Requests.Count;
        var history = TrackItemHistory(fixture);
        var warned = groupList.Items.OfType<ReceiptCategoryRow>().Single(r => r.Key == second.Key);
        Check(reads == before + 1 && warned.Name.Contains("要修正") && editor.SelectedGroupKey == first.Key && memo.Text == "Aの科目メモ" &&
            choices.Items.OfType<ReceiptPaymentChoice>().All(c => c.Id != b.CategoryId),
            "再取得で不在が確定した未保存科目は新規候補に戻らず、警告付きで残り、Aの選択とメモは変わらない");
        groupList.ScrollIntoView(warned);
        await Wait(() => groupList.ContainerFromItem(warned) is ListViewItem { IsLoaded: true });
        await FocusTransferControl((ListViewItem)groupList.ContainerFromItem(warned));
        await PressReceiptKey(0x0D);
        await Wait(() => editor.SelectedGroupKey == second.Key);
        await WaitForHistory(() => history.Count == 1 && IsEmptyItemSearch(history[0], fixture, "保持する店", b.CategoryId));
        Check(memo.Text == "Bの科目メモ" && detailList.Items.OfType<ReceiptDetailRow>().Single().Name == "Bの明細" &&
            Find<Button>(root, "ReceiptCategoryRemove").IsEnabled,
            "通常のEnterで消失したBを開き、保持したメモ・明細と削除ボタンを表示する");
        detailList.SelectedIndex = 0;
        await Wait(() => editor.SelectedDetailKey == second.Details[0].Key);
        Check(itemName.Text == "Bの明細" && itemMemo.Text == "Bの明細メモ", "消失科目の反映済み明細をフォームでも確認できる");
        await FocusTransferControl(Find<Button>(root, "ReceiptCategoryRemove"));
        await InvokeAsync(() => Find<Button>(root, "ReceiptCategoryRemove"));
        await ConfirmReceipt(root, false);
        Check(editor.Groups.Count == 2 && editor.SelectedGroupKey == second.Key && editor.SelectedDetailKey == second.Details[0].Key &&
            memo.Text == "Bの科目メモ" && itemMemo.Text == "Bの明細メモ",
            "削除確認のキャンセルではBの科目・明細・メモ・選択を保持する");
        await InvokeAsync(() => Find<Button>(root, "ReceiptCategoryRemove"));
        await ConfirmReceipt(root, true);
        Check(editor.Groups.Single().Key == first.Key && groupList.Items.OfType<ReceiptCategoryRow>().Single().Key == first.Key &&
            editor.SelectedGroupKey is null && editor.SelectedDetailKey is null,
            "確認後はBだけを除き、残った科目を勝手に選択しない");
        ReceiptView.ActivateReceiptCategory(first.Key);
        await Wait(() => editor.SelectedGroupKey == first.Key);
        await WaitForHistory(() => history.Count == 2 && IsEmptyItemSearch(history[1], fixture, "保持する店", a.CategoryId));
        detailList.SelectedIndex = 0;
        await Wait(() => editor.SelectedDetailKey == first.Details[0].Key);
        Check(editor.PrepareSave(ReceiptSaveKind.Register).Snapshot.Groups.Single().CategoryId == a.CategoryId &&
            memo.Text == "Aの科目メモ" && itemName.Text == "Aの明細" && itemMemo.Text == "Aの明細メモ" &&
            server.Categories.Reads == reads && history.Count == 2 && fixture.Requests.Count == requests + history.Count &&
            server.Writes == 0 && server.Details == 0,
            "A/Bの入力を保持し、科目を開いた時の品名履歴GET以外に、マスタ再取得・補完・レシート書込は発生しない");
    }
}
