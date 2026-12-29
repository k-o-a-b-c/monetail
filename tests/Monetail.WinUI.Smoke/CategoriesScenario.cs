using Monetail.Domain.Masters;
using Monetail.Domain.Ledgers;
using Monetail.Windows.Presentation.Management;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Monetail.WinUI.Input;
using Monetail.Windows.Client.Transport;

namespace Monetail.WinUI.Smoke;

public partial class App
{
    private static Monetail.WinUI.Views.Management.CategoriesPage CategoryListRoot(FrameworkElement root) =>
        (Monetail.WinUI.Views.Management.CategoriesPage)ManagementFeature(root)!;
    private static ContentDialog CategoryDialogFor(FrameworkElement root) => Find<ContentDialog>(root, "CategoryDialog");
    private static Button CategoryFooter(FrameworkElement root, bool save) => All(CategoryDialogFor(root)).OfType<Button>()
        .OrderByDescending(b => b.IsLoaded).First(b => Equals(b.Content, save ? CategoryDialogFor(root).PrimaryButtonText : CategoryDialogFor(root).CloseButtonText));
    private static bool CategoryEditorClosed(FrameworkElement root) => ManagementDialogClosed(root, "CategoryDialog");
    private static async Task CategoryDialogReady(FrameworkElement root) => await Wait(() => !CategoryEditorClosed(root) && CategoryDialogFor(root).IsLoaded &&
        Find<ContentControl>(root, "Operations").IsEnabled && All(CategoryDialogFor(root)).OfType<Button>().Any(b => b.IsLoaded && b.XamlRoot is not null && Equals(b.Content, CategoryDialogFor(root).CloseButtonText)));
    private async Task<FrameworkElement> OpenCategoriesWindow(SyntheticConnection fixture, CategoryServer server)
    {
        fixture.HasPreviousLedger = true; fixture.CategoriesHandler = server.HandleAsync;
        fixture.LedgerPermissions = ledger => ledger with { Role = Enum.Parse<LedgerRole>(server.Role) };
        var root = await OpenSyntheticWindow(fixture); await StartSyntheticAsync();
        await InvokeAsync(() => Find<Button>(root, "SettingsButton"));
        await Wait(() => Find<ListView>(root, "PeopleList").Items.Count == 1);
        Find<NavigationView>(root, "ManagementNavigation").SelectedItem = Find<NavigationViewItem>(root, "CategoriesNavigation");
        await Wait(() => server.Reads == 1 && Find<ListView>(CategoryListRoot(root), "CategoriesList").IsLoaded && Find<ContentControl>(root, "Operations").IsEnabled);
        await Settle(); return root;
    }
    private static async Task OpenCategoryDialog(FrameworkElement root, string action, bool waitForOpened = false)
    {
        await InvokeAsync(() => Find<Button>(CategoryListRoot(root), action));
        if (waitForOpened)
        {
            // 最新一覧から直接開く日付検証。Invoke直後の同じUIターンで今回のダイアログを購読する。
            // 名前欄にはOpened前にも標準フォーカスが入るため、欄の一致を完了条件にしない。
            var dialog = CategoryDialogFor(root);
            var opened = false;
            void OnOpened(ContentDialog sender, ContentDialogOpenedEventArgs args) => opened = true;
            dialog.Opened += OnOpened;
            try
            {
                await Wait(() => opened);
            }
            finally
            {
                dialog.Opened -= OnOpened;
            }
        }
        await CategoryDialogReady(root);
    }
    private static void SelectCategoryRow(FrameworkElement root, Guid id)
    {
        var list = Find<ListView>(CategoryListRoot(root), "CategoriesList"); list.SelectedItem = list.Items.Cast<CategoryRow>().Single(r => r.Category.CategoryId == id);
    }
    private static void ChooseCategory(FrameworkElement root, string field, string code)
    {
        var combo = Find<ComboBox>(root, field); combo.SelectedItem = combo.Items.Cast<ComboBoxItem>().Single(i => Equals(i.Tag, code));
    }
    private static async Task OpenCategoryOrderScreen(FrameworkElement root)
    {
        await InvokeAsync(() => Find<Button>(CategoryListRoot(root), "CategoryOrderButton"));
        await Wait(() => Find<Grid>(root, "CategoryOrderContent").Visibility == Visibility.Visible && Find<Button>(root, "SaveCategoryOrderButton").IsLoaded);
    }
    private async Task CheckCategoryConflictPermissionLifetime()
    {
        using var fixture = new SyntheticConnection(saved: true);
        var server = new CategoryServer();
        var root = await OpenCategoriesWindow(fixture, server);
        var rows = Find<ListView>(CategoryListRoot(root), "CategoriesList");
        rows.SelectedIndex = 0;
        var id = ((CategoryRow)rows.SelectedItem).Category.CategoryId;
        await OpenCategoryDialog(root, "EditCategoryButton");
        var name = Find<TextBox>(root, "CategoryName");
        name.Text = "元の科目入力";
        server.RowConflict = true;
        await InvokeAsync(() => CategoryFooter(root, true));
        var notice = Find<InfoBar>(root, "CategoryConflict");
        await Wait(() => notice.IsOpen && ((Button)notice.ActionButton).IsEnabled);
        var context = CategoryListRoot(root).ViewModel.Context;
        server.Role = "Viewer";
        await context.Api.GetLedgerAsync(context.LedgerId);
        await Wait(() => context.Permissions?.CurrentRole == LedgerRole.Viewer && !((Button)notice.ActionButton).IsEnabled);
        server.Role = "Admin";
        await context.Api.GetLedgerAsync(context.LedgerId);
        await Wait(() => context.Permissions?.CurrentRole == LedgerRole.Admin);
        Check(!((Button)notice.ActionButton).IsEnabled && !CategoryDialogFor(root).IsPrimaryButtonEnabled &&
            name.IsReadOnly && name.Text == "元の科目入力" && server.Writes.Count == 1 && server.Reads == 1,
            "競合後に権限を失った科目編集は、権限が戻っても再読込・保存を再開せず元の入力を保持");
        await InvokeAsync(() => CategoryFooter(root, false));
        await Wait(() => CategoryEditorClosed(root));
        var other = server.Rows[1];
        SelectCategoryRow(root, other.CategoryId);
        await OpenCategoryDialog(root, "EditCategoryButton");
        Check(Find<TextBox>(root, "CategoryName").Text == other.Name && CategoryDialogFor(root).IsPrimaryButtonEnabled &&
            server.Reads == 1, "別の科目の編集は競合した行の再取得を待たずに開始できる");
        await InvokeAsync(() => CategoryFooter(root, false));
        await Wait(() => CategoryEditorClosed(root));
        SelectCategoryRow(root, id);
        await OpenCategoryDialog(root, "EditCategoryButton");
        Check(Find<TextBox>(root, "CategoryName").Text == "最新名" && CategoryDialogFor(root).IsPrimaryButtonEnabled &&
            server.Reads == 2 && server.Writes.Count == 1,
            "競合した編集を閉じ、新しい編集を開くと通常GETの行で開始し、自動保存しない");
        await InvokeAsync(() => CategoryFooter(root, false));
        await Wait(() => CategoryEditorClosed(root));
    }

    private async Task CheckCategoryCreateReplayDenied(string mode)
    {
        using var fixture = new SyntheticConnection(saved: true);
        var server = new CategoryServer();
        var root = await OpenCategoriesWindow(fixture, server);
        await OpenCategoryDialog(root, "AddCategoryButton");
        var name = Find<TextBox>(root, "CategoryName");
        name.Text = "結果不明の科目";
        server.LoseCreateResponse = true;
        await InvokeAsync(() => CategoryFooter(root, true));
        var unknown = Find<InfoBar>(root, "CategorySaveError");
        await Wait(() => unknown.IsOpen && CategoryDialogFor(root).IsPrimaryButtonEnabled && name.IsReadOnly);
        var permissions = fixture.Requests.Count(p => p == fixture.LedgerDetailsPath);
        var lists = fixture.Requests.Count(p => p == "/ledgers");
        server.Deny = true;
        var removed = mode.StartsWith("removed");
        if (removed)
        {
            fixture.RemoveFirstMembership();
            fixture.HasPreviousLedger = false;
        }
        fixture.RejectMembershipAfterRemoval = mode.StartsWith("removed-401");
        if (mode == "unconfirmed") fixture.LedgerPermissionFailure = HttpStatusCode.ServiceUnavailable;
        await InvokeAsync(() => CategoryFooter(root, true));
        if (mode == "unconfirmed")
        {
            await Wait(() => unknown.IsOpen && unknown.Message.Contains("権限を確認できませんでした") && CategoryDialogFor(root).IsPrimaryButtonEnabled);
            Check(unknown.Message.StartsWith("保存結果を確認できませんでした") && !Find<InfoBar>(root, "ErrorNotice").IsOpen &&
                name.IsReadOnly && server.Writes.Count == 2,
                "権限確認失敗は結果不明を優先し、ダイアログだけに理由を表示");
            fixture.LedgerPermissionFailure = null;
            server.Role = "Admin";
            server.Deny = false;
            await InvokeAsync(() => CategoryFooter(root, true));
            await Wait(() => unknown.Message == "保存結果を確認できませんでした。" && CategoryDialogFor(root).IsPrimaryButtonEnabled);
            Check(server.Writes.Count == 2 && fixture.Requests.Count(p => p == fixture.LedgerDetailsPath) == permissions + 2,
                "権限確認の再試行では個別GETだけで確認失敗の理由を解消し、旧要求は自動再送しない");
            await InvokeAsync(() => CategoryFooter(root, true));
            await Wait(() => CategoryEditorClosed(root));
            Check(server.Writes.Count == 3 && server.Writes.All(w => w.Body == server.Writes[0].Body) && server.Reads == 1,
                "権限回復後の明示再送だけが元のID・本文で成功");
            return;
        }
        if (removed)
        {
            var same = mode != "removed-401-account";
            if (fixture.RejectMembershipAfterRemoval)
            {
                await Wait(() => Visible(root, "LoginPage") && Find<Button>(root, "LoginButton").IsEnabled);
                var beforeLogin = fixture.Requests.Count;
                fixture.RejectMembershipAfterRemoval = fixture.RejectAuthentication = false;
                if (!same) fixture.AccountId = Guid.NewGuid();
                fixture.CompleteLogin = true;
                await InvokeAsync(() => Find<Button>(root, "LoginButton"));
                await Wait(() => Visible(root, "LedgerChoicePage") && Equals(TransferRuntime("busy"), false));
                await fixture.CallbackTask!;
                var afterLogin = fixture.Requests.Skip(beforeLogin).Where(p => p.StartsWith("/ledgers"));
                Check(afterLogin.SequenceEqual(same ? new[] { "/ledgers" } : new[] { "/ledgers/open-last", "/ledgers" }) &&
                    CategoryEditorClosed(root) && server.Writes.Count == 2 && server.Reads == 1,
                    "マスタ参加解除後の一覧401は同一本人だけを所属一覧へ復帰し旧編集・POSTを復元しない");
            }
            var destination = Find<InfoBar>(root, "ErrorNotice");
            await Wait(() => CategoryEditorClosed(root) && (!same || destination.IsOpen && destination.Message.Contains("参加していない")) &&
                fixture.Requests.Count(p => p == "/ledgers") == lists + (mode == "removed" ? 1 : 2));
            Check((destination.IsOpen && destination.Message.Contains("保存結果を確認できませんでした") && destination.Message.Contains("再試行できません")) == same,
                "科目の参加解除は入力を破棄し結果不明を家計簿一覧で通知");
        }
        else
        {
            await Wait(() => unknown.Message.Contains("現在の権限では再試行できません") && CategoryDialogFor(root).PrimaryButtonText == "");
            Check(unknown.IsOpen && !unknown.Message.Contains("保存されていません") && name.IsReadOnly && name.Text == "結果不明の科目" &&
                CategoryDialogFor(root).CloseButtonText == "閉じる" && fixture.Requests.Count(p => p == "/ledgers") == lists,
                "科目の再送403後の降格は未保存と断定せず、元入力を読み取り専用にして閉じるだけ");
            await InvokeAsync(() => CategoryFooter(root, false));
            await Wait(() => CategoryEditorClosed(root));
        }
        Check(server.Rows.Count(r => r.Name == "結果不明の科目") == 1 && server.Writes.Count == 2 &&
            server.Writes[0].Body == server.Writes[1].Body && server.Reads == 1 &&
            fixture.Requests.Count(p => p == fixture.LedgerDetailsPath) == permissions + 1,
            "科目の実登録後の応答喪失→明示再送→403は同一本文・ID、必要な個別GET1回だけ");
    }

    private async Task CheckCategories()
    {
        await CheckCategoryListBoundary();
        await CheckCategoryNotFoundDuringAuthentication();
        await CheckCategoryListRetryAfterDismissal();
        await CheckCategoryConflictPermissionLifetime();
        foreach (var result in new[] { "demoted", "unconfirmed", "removed", "removed-401", "removed-401-account" })
            await CheckCategoryCreateReplayDenied(result);
        // 最小成立ケースを先に確認し、その後に制約・競合・認証復帰へ広げる。
        using (var fixture = new SyntheticConnection(saved: true))
        {
            var server = new CategoryServer(); var root = await OpenCategoriesWindow(fixture, server);
            var list = Find<ListView>(CategoryListRoot(root), "CategoriesList");
            Check(list.Items.Cast<CategoryRow>().Select(r => r.Category.CategoryId).SequenceEqual(server.Rows.Take(2).Select(r => r.CategoryId)), "科目初期表示は本日両端とNULLを含み、APIの収支混在順を維持");
            Check(!Find<Button>(CategoryListRoot(root), "EditCategoryButton").IsEnabled && !Find<Button>(CategoryListRoot(root), "DeleteCategoryButton").IsEnabled, "科目未選択は編集削除不可");
            Check(((CategoryRow)list.Items[0]).IncomeExpense == "支出" && ((CategoryRow)list.Items[1]).IncomeExpense == "収入", "収支区分の日本語表示");
            Find<CheckBox>(CategoryListRoot(root), "IncludeInactiveCategories").IsChecked = true;
            Check(list.Items.Count == 4 && list.Items.Cast<CategoryRow>().Select(r => r.TaxCategory).SequenceEqual(new[] { "標準", "食品軽減", "新聞軽減", "非課税" }) && server.Reads == 1, "税区分4種類を日本語表示し、期間外切替に追加GETなし");
            SelectCategoryRow(root, server.Rows[2].CategoryId); Find<CheckBox>(CategoryListRoot(root), "IncludeInactiveCategories").IsChecked = false;
            Check(list.Items.Count == 2 && list.SelectedItem is null && !Find<Button>(CategoryListRoot(root), "EditCategoryButton").IsEnabled && server.Writes.Count == 0, "フィルターで隠れた選択を解除し、科目を更新削除しない");
            SelectCategoryRow(root, server.Rows[0].CategoryId);
            await OpenCategoryDialog(root, "AddCategoryButton");
            Check(Equals(((ComboBoxItem)Find<ComboBox>(root, "CategoryIncome").SelectedItem).Tag, "Expense") && Equals(((ComboBoxItem)Find<ComboBox>(root, "CategoryTax").SelectedItem).Tag, "Standard") && Find<DateInputBox>(root, "CategoryFrom").Text == "" && Find<DateInputBox>(root, "CategoryTo").Text == "", "科目追加の初期値は支出・標準・期間空欄");
            var keyboard = (FormKeyboard)CategoryDialogFor(root).GetType().GetField("keyboard", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(CategoryDialogFor(root))!;
            Find<TextBox>(root, "CategoryName").Focus(FocusState.Programmatic); await keyboard.HandleEnter(false, false)!;
            Check(ReferenceEquals(FocusManager.GetFocusedElement(root.XamlRoot), Find<ComboBox>(root, "CategoryIncome")) && server.Writes.Count == 0, "科目名のEnterは保存せず収支欄へ移動");
            Find<ComboBox>(root, "CategoryIncome").IsDropDownOpen = true;
            Check(keyboard.HandleEnter(true, false) is null && server.Writes.Count == 0, "科目ComboBox展開中のEnterは標準選択を優先して保存しない");
            Find<ComboBox>(root, "CategoryIncome").IsDropDownOpen = false;
            await Wait(() => FitsHorizontally(Find<DateInputBox>(root, "CategoryTo"), Find<ScrollViewer>(root, "CategoryEditorContent")));
            Check(FitsHorizontally(Find<ComboBox>(root, "CategoryTax"), Find<ScrollViewer>(root, "CategoryEditorContent")), "科目の選択欄と日付欄は標準ダイアログ幅に収まる");
            Find<TextBox>(root, "CategoryName").Text = "  登録  "; await InvokeAsync(() => CategoryFooter(root, true)); await Wait(() => CategoryEditorClosed(root));
            Check(server.Rows.Count == 5 && list.Items.Count == 3 && list.SelectedItem is null && server.Reads == 1, "科目作成は成功一覧を反映し追加GETなし");
            var created = server.Rows.Single(r => r.Name == "登録"); SelectCategoryRow(root, created.CategoryId);
            await OpenCategoryDialog(root, "DeleteCategoryButton");
            Check(CategoryDialogFor(root).DefaultButton == ContentDialogButton.Close && Find<TextBlock>(root, "CategoryDeleteNotice").Text.Contains("登録"), "科目削除確認は名称表示・キャンセル既定");
            await InvokeAsync(() => CategoryFooter(root, true)); await Wait(() => CategoryEditorClosed(root));
            Check(server.Rows.Count == 4 && list.SelectedItem is null && server.Reads == 1, "科目削除は応答一覧のみ反映");

            await OpenCategoryDialog(root, "AddCategoryButton", waitForOpened: true);
            TextBox name() => Find<TextBox>(root, "CategoryName");
            // Opened完了後の初期フォーカスと、保存検証による移動先は別に確認する。
            await Wait(() => ReferenceEquals(FocusManager.GetFocusedElement(root.XamlRoot), name()));
            name().Text = new string('あ', 101); var before = server.Writes.Count;
            await InvokeAsync(() => CategoryFooter(root, true)); await Wait(() => Find<TextBlock>(root, "CategoryNameError").Visibility == Visibility.Visible &&
                ReferenceEquals(FocusManager.GetFocusedElement(root.XamlRoot), name()));
            Check(server.Writes.Count == before && name().Text.Length == 101, "科目名100文字超は送信せず入力保持");
            name().Text = "期間逆転"; Find<DateInputBox>(root, "CategoryFrom").Text = server.Today.AddDays(1).ToString("yyyy/MM/dd"); Find<DateInputBox>(root, "CategoryTo").Text = server.Today.ToString("yyyy/MM/dd");
            await InvokeAsync(() => CategoryFooter(root, true)); await Wait(() => Find<TextBlock>(root, "CategoryPeriodError").Visibility == Visibility.Visible &&
                ReferenceEquals(FocusManager.GetFocusedElement(root.XamlRoot), Find<DateInputBox>(root, "CategoryTo")));
            Check(server.Writes.Count == before, "科目期間逆転は送信前に拒否");
            name().Text = "再試行";
            await CheckMasterPeriod(root, "Category", () => CategoryFooter(root, true), () => fixture.Requests.Count);
            Check(Find<TextBlock>(root, "CategoryPeriodError").Visibility == Visibility.Visible, "科目：形式修正は既存の期間前後エラーを消さない");
            ChooseCategory(root, "CategoryIncome", "Income"); ChooseCategory(root, "CategoryTax", "Exempt");
            server.LoseCreateResponse = true; await InvokeAsync(() => CategoryFooter(root, true)); await Wait(() => Find<InfoBar>(root, "CategorySaveError").IsOpen);
            Check(name().Text == "再試行" && Find<DateInputBox>(root, "CategoryFrom").Text == "", "応答喪失は入力と意図的な空欄を保持");
            var original = server.Writes[^1].Body;
            server.DuplicateName = true;
            await InvokeAsync(() => CategoryFooter(root, true));
            await Wait(() => Find<TextBlock>(root, "CategoryNameError").Visibility == Visibility.Visible && CategoryDialogFor(root).IsPrimaryButtonEnabled);
            var unknown = Find<InfoBar>(root, "CategorySaveError");
            Check(unknown.IsOpen && unknown.Message == "保存結果を確認できませんでした。" && unknown.ActionButton is null &&
                Find<TextBlock>(root, "CategoryNameError").Text.Contains("同じ名前") && name().IsReadOnly && server.Writes[^1].Body == original,
                "科目の再送で同名が返っても結果不明はInfoBar・同名理由は名前欄に一度ずつ表示");
            await InvokeAsync(() => CategoryFooter(root, true)); await Wait(() => CategoryEditorClosed(root));
            Check(server.Writes[^1].Body == server.Writes[^2].Body && server.Rows.Count(r => r.Name == "再試行") == 1 && server.Reads == 1, "応答喪失後は同じrequestIdと本文で重複作成を防止");
            created = server.Rows.Single(r => r.Name == "再試行");
            SelectCategoryRow(root, created.CategoryId);
            await OpenCategoryDialog(root, "EditCategoryButton", waitForOpened: true);
            Check(Equals(((ComboBoxItem)Find<ComboBox>(root, "CategoryIncome").SelectedItem).Tag, "Income") && Equals(((ComboBoxItem)Find<ComboBox>(root, "CategoryTax").SelectedItem).Tag, "Exempt"), "編集は追加時の初期値でなく保存済みの収支税区分を表示");
            name().Text = "未保存入力"; ChooseCategory(root, "CategoryIncome", "Expense"); ChooseCategory(root, "CategoryTax", "ReducedNewspaper");
            server.RowConflict = true;
            await InvokeAsync(() => CategoryFooter(root, true));
            await Wait(() => Find<InfoBar>(root, "CategoryConflict").IsOpen);
            Check(name().Text == "未保存入力" && !CategoryDialogFor(root).IsPrimaryButtonEnabled && server.Reads == 1,
                "科目の競合では入力・元版を保持して保存を止める");
            await InvokeAsync(() => (Button)Find<InfoBar>(root, "CategoryConflict").ActionButton);
            await Wait(() => name().Text == "最新名" && CategoryDialogFor(root).IsPrimaryButtonEnabled);
            Check(server.Reads == 2, "明示した一覧GETが成功したときだけ科目編集を初期化");
            await Wait(() => ReferenceEquals(FocusManager.GetFocusedElement(root.XamlRoot), name()));
            await CheckMasterPeriod(root, "Category", () => CategoryFooter(root, true), () => fixture.Requests.Count);
            ChooseCategory(root, "CategoryIncome", "Expense"); ChooseCategory(root, "CategoryTax", "ReducedNewspaper");
            Find<DateInputBox>(root, "CategoryFrom").Text = ""; Find<DateInputBox>(root, "CategoryTo").Text = "";
            await InvokeAsync(() => CategoryFooter(root, true)); await Wait(() => CategoryEditorClosed(root));
            Check(server.Rows.Single(r => r.CategoryId == created.CategoryId) is { IncomeExpense: IncomeExpenseKind.Expense, TaxCategoryCode: "ReducedNewspaper", ValidFrom: null, ValidTo: null } && list.SelectedItem is null && server.Reads == 2, "編集は収支税区分と期間の明示nullを保存し追加GETなし");
            SelectCategoryRow(root, created.CategoryId); await OpenCategoryDialog(root, "EditCategoryButton");
            name().Text = "保存前の科目名";
            ChooseCategory(root, "CategoryIncome", "Income");
            server.IncomeConflict = true;
            var incomeWrites = server.Writes.Count;
            await InvokeAsync(() => CategoryFooter(root, true));
            await Wait(() => Find<TextBlock>(root, "CategoryIncomeError").Visibility == Visibility.Visible);
            Check(Find<TextBlock>(root, "CategoryIncomeError").Text.Contains("使用済み") &&
                Find<TextBlock>(root, "CategoryTaxError").Visibility != Visibility.Visible && name().Text == "保存前の科目名" &&
                Equals(((ComboBoxItem)Find<ComboBox>(root, "CategoryIncome").SelectedItem).Tag, "Income") &&
                ((CategoryRow)list.SelectedItem).Category.CategoryId == created.CategoryId &&
                server.Rows.Single(r => r.CategoryId == created.CategoryId).IncomeExpense == IncomeExpenseKind.Expense &&
                CategoryDialogFor(root).IsPrimaryButtonEnabled && server.Writes.Count == incomeWrites + 1 && server.Reads == 2,
                "収支区分の競合は収支欄に表示し、選択・入力を保持して自動再送しない");
            ChooseCategory(root, "CategoryIncome", "Expense");
            name().Text = "期間変更の入力を保持";
            var periodText = server.Today.ToString("yyyy/MM/dd");
            Find<DateInputBox>(root, "CategoryFrom").Text = periodText;
            server.PeriodConflict = true;
            var periodWrites = server.Writes.Count;
            await InvokeAsync(() => CategoryFooter(root, true)); await Wait(() => Find<TextBlock>(root, "CategoryPeriodError").Visibility == Visibility.Visible);
            Check(Find<TextBlock>(root, "CategoryPeriodError").Text.Contains("期間外") && name().Text == "期間変更の入力を保持" &&
                Find<DateInputBox>(root, "CategoryFrom").Text == periodText && server.Rows.Single(r => r.CategoryId == created.CategoryId).ValidFrom is null &&
                server.Writes.Count == periodWrites + 1 && server.Reads == 2 && CategoryDialogFor(root).IsPrimaryButtonEnabled,
                "期間競合は入力欄の通知、元データと入力保持、追加GETや自動保存なし");
            await InvokeAsync(() => CategoryFooter(root, false)); await Wait(() => CategoryEditorClosed(root));
            SelectCategoryRow(root, created.CategoryId); await OpenCategoryDialog(root, "DeleteCategoryButton"); server.ReferenceDelete = true;
            await InvokeAsync(() => CategoryFooter(root, true)); await Wait(() => Find<InfoBar>(root, "CategorySaveError").IsOpen);
            Check(Find<InfoBar>(root, "CategorySaveError").Message.Contains("参照") && list.Items.Cast<CategoryRow>().Any(r => r.Category.CategoryId == created.CategoryId), "参照中科目は削除拒否し一覧保持");
            await InvokeAsync(() => CategoryFooter(root, false)); await Wait(() => CategoryEditorClosed(root));
            await OpenCategoryDialog(root, "AddCategoryButton"); name().Text = "重複"; server.DuplicateName = true;
            await InvokeAsync(() => CategoryFooter(root, true)); await Wait(() => Find<TextBlock>(root, "CategoryNameError").Visibility == Visibility.Visible);
            Check(name().Text == "重複" && Find<TextBlock>(root, "CategoryNameError").Text.Contains("同じ名前"), "重複名は近傍エラーと入力保持");
            await InvokeAsync(() => CategoryFooter(root, false)); await Wait(() => CategoryEditorClosed(root));

            SelectCategoryRow(root, server.Rows[0].CategoryId);
            await OpenCategoryOrderScreen(root); ListView order() => Find<ListView>(root, "CategoryOrderList");
            Check(order().Items.Count == server.Rows.Count && order().Items.Cast<CategoryRow>().Select(r => r.Category.CategoryId).SequenceEqual(server.Rows.Select(r => r.CategoryId)), "科目並び替えは全期間・収支混在の共通順");
            order().SelectedIndex = 0; await InvokeAsync(() => Find<Button>(root, "MoveCategoryDownButton")); server.OrderConflict = true; await InvokeAsync(() => Find<Button>(root, "SaveCategoryOrderButton"));
            await Wait(() => Find<InfoBar>(root, "CategoryOrderNotice").IsOpen);
            Check(!order().Items.Cast<CategoryRow>().Any(r => r.Name == "競合追加") && !Find<Button>(root, "SaveCategoryOrderButton").IsEnabled && server.Reads == 2,
                "科目順序の競合は元順を保持し、再取得を待つ");
            await InvokeAsync(() => Find<Button>(root, "ReloadCategoryOrderButton"));
            await Wait(() => ((CategoryRow)order().Items[0]).Name == "競合追加" && Find<Button>(root, "SaveCategoryOrderButton").IsEnabled);
            var ids = order().Items.Cast<CategoryRow>().Select(r => r.Category.CategoryId).ToArray();
            await InvokeAsync(() => Find<Button>(root, "SaveCategoryOrderButton")); await Wait(() => !ManagementVisible(root, "CategoryOrderContent"));
            using (var body = JsonDocument.Parse(server.Writes[^1].Body)) Check(body.RootElement.GetProperty("categoryIds").EnumerateArray().Select(r => r.GetGuid()).SequenceEqual(ids) && list.SelectedItem is null && server.Reads == 3, "順序保存は最新全ID・新版を送信し応答一覧へ復帰");
            before = server.Writes.Count; await OpenCategoryOrderScreen(root); order().SelectedIndex = 0; await InvokeAsync(() => Find<Button>(root, "MoveCategoryDownButton")); await InvokeAsync(() => Find<Button>(root, "CancelCategoryOrderButton"));
            Check(server.Writes.Count == before && server.Reads == 3, "並び替えキャンセルは通信なし");
            await OpenCategoryOrderScreen(root);
            order().SelectedIndex = 0;
            await InvokeAsync(() => Find<Button>(root, "MoveCategoryDownButton"));
            var navigation = Find<NavigationView>(root, "ManagementNavigation");
            var account = Find<NavigationViewItem>(root, "AccountNavigation");
            navigation.SelectedItem = account;
            var leave = await LedgerSwitchConfirmationAsync();
            await InvokeAsync(() => LedgerSwitchFooter(leave, true));
            await Wait(() => ReferenceEquals(navigation.SelectedItem, account) && !ManagementVisible(root, "CategoryOrderContent"));
            Check(server.Writes.Count == before && server.Reads == 3,
                "左メニューでは明示の離脱承認後にだけ未保存順を破棄し、追加通信しない");
        }
        foreach (var role in new[] { "Editor", "Viewer" })
        {
            using var fixture = new SyntheticConnection(saved: true); var server = new CategoryServer { Role = role }; var root = await OpenCategoriesWindow(fixture, server);
            SelectCategoryRow(root, server.Rows[0].CategoryId);
            Check(new[] { "AddCategoryButton", "EditCategoryButton", "DeleteCategoryButton", "CategoryOrderButton" }.All(n => !Find<Button>(CategoryListRoot(root), n).IsEnabled), "科目はEditor/Viewerも閲覧可能だが全変更不可");
        }
        using (var fixture = new SyntheticConnection(saved: true))
        {
            var server = new CategoryServer(); server.Rows.Clear(); var root = await OpenCategoriesWindow(fixture, server);
            Check(Find<TextBlock>(CategoryListRoot(root), "EmptyCategories").Visibility == Visibility.Visible && Find<Button>(CategoryListRoot(root), "AddCategoryButton").IsEnabled, "科目0件でも管理者は追加可能");
            await OpenCategoryOrderScreen(root); await InvokeAsync(() => Find<Button>(root, "SaveCategoryOrderButton")); await Wait(() => !ManagementVisible(root, "CategoryOrderContent"));
            using var body = JsonDocument.Parse(server.Writes.Single().Body); Check(body.RootElement.GetProperty("categoryIds").GetArrayLength() == 0, "科目0件の全件並び替えは空配列");
        }
        using (var fixture = new SyntheticConnection(saved: true))
        {
            var server = new CategoryServer(); var root = await OpenCategoriesWindow(fixture, server);
            SelectCategoryRow(root, server.Rows[0].CategoryId); await OpenCategoryDialog(root, "EditCategoryButton");
            Find<TextBox>(root, "CategoryName").Text = "保存不可でも残す"; server.Deny = true; await InvokeAsync(() => CategoryFooter(root, true));
            await Wait(() => Find<InfoBar>(root, "CategorySaveError").IsOpen);
            Check(!CategoryDialogFor(root).IsPrimaryButtonEnabled && Find<TextBox>(root, "CategoryName").Text == "保存不可でも残す" && server.Reads == 1, "科目権限喪失は入力保持・保存不可・再取得なし");
            await InvokeAsync(() => CategoryFooter(root, false)); await Wait(() => CategoryEditorClosed(root));
            Check(!Find<Button>(CategoryListRoot(root), "AddCategoryButton").IsEnabled, "権限喪失後も変更不可");
        }
        using (var fixture = new SyntheticConnection(saved: true))
        {
            var server = new CategoryServer(); var root = await OpenCategoriesWindow(fixture, server);
            await OpenCategoryOrderScreen(root); var list = Find<ListView>(root, "CategoryOrderList");
            list.SelectedIndex = 0; await InvokeAsync(() => Find<Button>(root, "MoveCategoryDownButton"));
            var unsaved = list.Items.Cast<CategoryRow>().Select(r => r.Category.CategoryId).ToArray(); server.Deny = true;
            await InvokeAsync(() => Find<Button>(root, "SaveCategoryOrderButton")); await Wait(() => Find<InfoBar>(root, "CategoryOrderNotice").IsOpen);
            Check(!Find<Button>(root, "SaveCategoryOrderButton").IsEnabled && list.Items.Cast<CategoryRow>().Select(r => r.Category.CategoryId).SequenceEqual(unsaved) && server.Reads == 1,
                "科目並び替え中の権限喪失は未保存順を保持して保存停止・追加GETなし");
            await InvokeAsync(() => Find<Button>(root, "CancelCategoryOrderButton"));
        }
        await CheckCategoryRecovery();
    }
    private async Task CheckCategoryListRetryAfterDismissal()
    {
        using var fixture = new SyntheticConnection(saved: true);
        var server = new CategoryServer();
        var root = await OpenCategoriesWindow(fixture, server);
        var page = CategoryListRoot(root);
        var list = Find<ListView>(page, "CategoriesList");
        var order = Find<Button>(page, "CategoryOrderButton");
        var target = server.Rows[0];
        SelectCategoryRow(root, target.CategoryId);
        await OpenCategoryDialog(root, "DeleteCategoryButton");
        server.RemoveInOtherSession(target);
        server.FailNextRead = true;
        await InvokeAsync(() => CategoryFooter(root, true));
        await Wait(() => server.Reads == 2 && Find<InfoBar>(root, "CategorySaveError").IsOpen);
        await InvokeAsync(() => CategoryFooter(root, false));
        await Wait(() => CategoryEditorClosed(root));
        var notice = Find<InfoBar>(page, "ErrorNotice");
        var retry = (Button)notice.ActionButton;
        await Wait(() => notice.IsOpen && retry.IsLoaded && retry.IsEnabled);
        SelectCategoryRow(root, target.CategoryId);
        Check(!order.IsEnabled && !Find<Button>(page, "EditCategoryButton").IsEnabled &&
            !Find<Button>(page, "DeleteCategoryButton").IsEnabled && !string.IsNullOrWhiteSpace(notice.Message),
            "404後の一覧取得失敗は削除確認を閉じても一覧に残り、古い科目の編集・削除と並び順変更を停止");
        var filter = Find<CheckBox>(page, "IncludeInactiveCategories");
        filter.IsChecked = true;
        await OpenCategoryDialog(root, "AddCategoryButton");
        await InvokeAsync(() => CategoryFooter(root, false));
        await Wait(() => CategoryEditorClosed(root));
        Check(notice.IsOpen && retry.IsEnabled && !order.IsEnabled && server.Reads == 2 && server.Writes.Count == 1,
            "期間切替と追加取消は一覧の再試行・並び順制限を解除せず、通信を増やさない");
        await InvokeAsync(() => retry);
        await Wait(() => server.Reads == 3 && order.IsEnabled && list.Items.Cast<CategoryRow>().All(row => row.Category.CategoryId != target.CategoryId));
        Check(!page.ViewModel.HasListRetry && server.Writes.Count == 1 && list.Items.Count == server.Rows.Count,
            "一覧の再試行成功で最新の科目と並び順を利用でき、削除は再送しない");
        await OpenCategoryOrderScreen(root);
        Check(Find<ListView>(root, "CategoryOrderList").Items.Cast<CategoryRow>().Select(row => row.Category.CategoryId)
            .SequenceEqual(server.Rows.Select(row => row.CategoryId)) && server.Reads == 3 && server.Writes.Count == 1,
            "再取得後の並び順変更には削除済み行がなく、開始時の追加GET・書込もない");
        await InvokeAsync(() => Find<Button>(root, "CancelCategoryOrderButton"));
    }

    private async Task CheckCategoryNotFoundDuringAuthentication()
    {
        foreach (var sameAccount in new[] { true, false })
        {
            using var fixture = new SyntheticConnection(saved: true);
            var server = new CategoryServer();
            var root = await OpenCategoriesWindow(fixture, server);
            var target = server.Rows[0];
            SelectCategoryRow(root, target.CategoryId);
            await OpenCategoryDialog(root, "EditCategoryButton");
            Find<TextBox>(root, "CategoryName").Text = "消えた科目の未保存入力";
            server.RemoveInOtherSession(target);
            fixture.LedgerPermissionFailure = HttpStatusCode.Unauthorized;
            fixture.RejectAuthentication = true;
            await InvokeAsync(() => CategoryFooter(root, true));
            await Wait(() => Visible(root, "LoginPage") && Find<Button>(root, "LoginButton").IsEnabled);
            Check(server.Writes.Count == 1 && server.Reads == 1, "科目の正規404後、権限確認で401なら一覧を取得せずログインへ戻る");

            fixture.LedgerPermissionFailure = null;
            fixture.RejectAuthentication = false;
            fixture.CompleteLogin = true;
            if (!sameAccount)
                fixture.AccountId = Guid.NewGuid();
            await InvokeAsync(() => Find<Button>(root, "LoginButton"));
            if (sameAccount)
            {
                await CategoryDialogReady(root);
                await fixture.CallbackTask!;
                Check(Find<TextBox>(root, "CategoryName").Text == "消えた科目の未保存入力" &&
                    !CategoryDialogFor(root).IsPrimaryButtonEnabled && CategoryListRoot(root).ViewModel.Selected is null &&
                    Find<InfoBar>(root, "CategorySaveError").IsOpen && server.Reads == 2 && server.Writes.Count == 1,
                    "同じ本人なら科目一覧だけを取り直して元入力を保持し、不在対象へ再送しない");
            }
            else
            {
                await Wait(() => Visible(root, "HomePage"));
                await fixture.CallbackTask!;
                Check(CategoryEditorClosed(root) && server.Reads == 1 && server.Writes.Count == 1,
                    "別の本人には科目の対象確認待ち・入力を渡さず、元の一覧取得や保存を行わない");
            }
        }
    }

    private async Task CheckCategoryRecovery()
    {
        foreach (var mode in new[] { "create", "edit", "order", "other", "demoted" })
        {
            using var fixture = new SyntheticConnection(saved: true); var server = new CategoryServer(); var root = await OpenCategoriesWindow(fixture, server);
            if (mode == "order") { await OpenCategoryOrderScreen(root); Find<ListView>(root, "CategoryOrderList").SelectedIndex = 0; await InvokeAsync(() => Find<Button>(root, "MoveCategoryDownButton")); }
            else
            {
                if (mode == "edit") SelectCategoryRow(root, server.Rows[0].CategoryId);
                await OpenCategoryDialog(root, mode == "edit" ? "EditCategoryButton" : "AddCategoryButton");
                Find<TextBox>(root, "CategoryName").Text = "復元する入力"; ChooseCategory(root, "CategoryIncome", "Income"); ChooseCategory(root, "CategoryTax", "Exempt");
            }
            fixture.RejectSession = true; await InvokeAsync(() => mode == "order" ? Find<Button>(root, "SaveCategoryOrderButton") : CategoryFooter(root, true));
            await Wait(() => Visible(root, "LoginPage") && Find<Button>(root, "LoginButton").IsEnabled);
            var rejected = fixture.RejectedManagementBodies.Single();
            fixture.RejectSession = false; fixture.CompleteLogin = true;
            if (mode == "other") fixture.AccountId = Guid.NewGuid();
            if (mode == "demoted") server.Role = "Viewer";
            await InvokeAsync(() => Find<Button>(root, "LoginButton"));
            if (mode == "other")
            {
                await Wait(() => Visible(root, "HomePage")); await fixture.CallbackTask!;
                Check(CategoryEditorClosed(root) && server.Writes.Count == 0, "科目下書きを別アカウントへ渡さない"); continue;
            }
            await Wait(() => mode == "order" ? Find<Grid>(root, "CategoryOrderContent").Visibility == Visibility.Visible && Find<Button>(root, "SaveCategoryOrderButton").IsEnabled : Find<TextBlock>(root, "CategoryRestoredNotice").Visibility == Visibility.Visible);
            await fixture.CallbackTask!;
            if (mode != "order") await CategoryDialogReady(root);
            Check(server.Writes.Count == 0, "再ログイン復元は自動保存しない");
            if (mode == "demoted")
            {
                Check(!CategoryDialogFor(root).IsPrimaryButtonEnabled && Find<TextBox>(root, "CategoryName").Text == "復元する入力", "再ログイン中の降格は入力保持・保存不可");
                await InvokeAsync(() => CategoryFooter(root, false)); await Wait(() => CategoryEditorClosed(root)); continue;
            }
            if (mode != "order") Check(Equals(((ComboBoxItem)Find<ComboBox>(root, "CategoryTax").SelectedItem).Tag, "Exempt"), "認証復帰は初期選択値で上書きしない");
            await InvokeAsync(() => mode == "order" ? Find<Button>(root, "SaveCategoryOrderButton") : CategoryFooter(root, true));
            await Wait(() => mode == "order" ? !ManagementVisible(root, "CategoryOrderContent") : CategoryEditorClosed(root));
            Check(server.Writes.Single().Body == rejected, "認証復帰後もrequestId・入力・行版または全ID・順序版を維持");
        }
    }

    private sealed class CategoryServer
    {
        internal readonly DateOnly Today = DateOnly.FromDateTime(DateTime.Now);
        internal readonly List<CategoryInfo> Rows = [];
        internal readonly List<(HttpMethod Method, string Body)> Writes = [];
        private readonly HashSet<Guid> creates = [];
        private Guid revision = Guid.NewGuid();
        internal int Reads;
        internal bool FailNextRead;
        internal string Role = "Admin";
        internal bool LoseCreateResponse, RowConflict, OrderConflict, ReferenceDelete, DuplicateName, Deny, PeriodConflict, IncomeConflict;
        internal CategoryServer()
        {
            Rows.Add(new(Guid.NewGuid(), "本日有効", IncomeExpenseKind.Expense, "Standard", Today, Today, Guid.NewGuid()));
            Rows.Add(new(Guid.NewGuid(), "無期限", IncomeExpenseKind.Income, "ReducedFood", null, null, Guid.NewGuid()));
            Rows.Add(new(Guid.NewGuid(), "終了済み", IncomeExpenseKind.Expense, "ReducedNewspaper", null, Today.AddDays(-1), Guid.NewGuid()));
            Rows.Add(new(Guid.NewGuid(), "開始前", IncomeExpenseKind.Income, "Exempt", Today.AddDays(1), null, Guid.NewGuid()));
        }
        internal void RemoveInOtherSession(CategoryInfo target)
        {
            Rows.Remove(target);
            revision = Guid.NewGuid();
        }
        private object Result() => new { categories = Rows.ToArray(), orderRevision = revision };
        private static HttpResponseMessage Json(object value, HttpStatusCode status = HttpStatusCode.OK) => new(status) { Content = JsonContent.Create(value, options: BusinessJson) };
        internal async Task<HttpResponseMessage> HandleAsync(HttpRequestMessage request, CancellationToken token)
        {
            if (request.Method == HttpMethod.Get)
            {
                Reads++;
                if (FailNextRead)
                {
                    FailNextRead = false;
                    return new(HttpStatusCode.BadGateway);
                }
                return Json(Result());
            }
            var text = request.Method == HttpMethod.Delete
                ? WriteRequestCapture.Read(request)
                : request.Method == HttpMethod.Post ? await WriteRequestCapture.ReadReplayBodyAsync(request, token)
                : await request.Content!.ReadAsStringAsync(token);
            Writes.Add((request.Method, text));
            using var json = JsonDocument.Parse(text); var body = json.RootElement;
            if (Deny) { Role = "Viewer"; return ForbiddenProblem(); }
            if (DuplicateName)
            {
                DuplicateName = false;
                return new HttpResponseMessage(HttpStatusCode.Conflict)
                {
                    Content = new StringContent("""{"type":"https://github.com/k-o-a-b-c/monetail/blob/main/docs/specs/api/common/errors.md#duplicate_name","title":"同じ名前","status":409,"detail":"名前を確認してください。","field":"name"}""", System.Text.Encoding.UTF8, "application/problem+json")
                };
            }
            if (request.Method == HttpMethod.Post)
            {
                var requestId = body.GetProperty("requestId").GetGuid();
                if (!creates.Add(requestId)) return Json(Result());
                var id = Guid.NewGuid();
                Rows.Add(new(id, body.GetProperty("name").GetString()!, Enum.Parse<IncomeExpenseKind>(body.GetProperty("incomeExpense").GetString()!), body.GetProperty("taxCategoryCode").GetString()!, Date(body, "validFrom"), Date(body, "validTo"), Guid.NewGuid()));
                revision = Guid.NewGuid();
                if (LoseCreateResponse) { LoseCreateResponse = false; throw new HttpRequestException("合成応答喪失"); }
                return Json(Result(), HttpStatusCode.Created);
            }
            if (request.Method == HttpMethod.Put)
            {
                if (OrderConflict)
                {
                    OrderConflict = false; Rows.Insert(0, new(Guid.NewGuid(), "競合追加", IncomeExpenseKind.Income, "Standard", null, null, Guid.NewGuid())); revision = Guid.NewGuid();
                    return RevisionProblem();
                }
                if (body.GetProperty("revision").GetGuid() != revision) throw new InvalidOperationException("科目順序版が維持/更新されていません。");
                var ids = body.GetProperty("categoryIds").EnumerateArray().Select(r => r.GetGuid()).ToArray();
                if (ids.Length != Rows.Count || !ids.ToHashSet().SetEquals(Rows.Select(r => r.CategoryId))) throw new InvalidOperationException("科目全IDが必要です。");
                var rows = ids.Select(id => Rows.Single(r => r.CategoryId == id)).ToArray();
                Rows.Clear();
                Rows.AddRange(rows);
                revision = Guid.NewGuid();
                return Json(Result());
            }
            var key = Guid.Parse(request.RequestUri!.Segments.Last());
            var index = Rows.FindIndex(r => r.CategoryId == key);
            if (index < 0)
                return NotFoundProblem();
            var selected = Rows[index];
            if (RowConflict)
            {
                RowConflict = false; selected = selected with { Name = "最新名", IncomeExpense = IncomeExpenseKind.Income, TaxCategoryCode = "ReducedFood", ValidFrom = Today, ValidTo = Today, Revision = Guid.NewGuid() }; Rows[index] = selected;
                return RevisionProblem();
            }
            if (body.GetProperty("revision").GetGuid() != selected.Revision) throw new InvalidOperationException("科目行版が維持/更新されていません。");
            if (request.Method == HttpMethod.Delete)
            {
                if (ReferenceDelete)
                {
                    return new HttpResponseMessage(HttpStatusCode.Conflict)
                    {
                        Content = new StringContent("""{"type":"https://github.com/k-o-a-b-c/monetail/blob/main/docs/specs/api/common/errors.md#referenced","title":"参照が残っています。","status":409,"detail":"参照箇所を確認してください。"}""", System.Text.Encoding.UTF8, "application/problem+json")
                    };
                }
                Rows.RemoveAt(index); revision = Guid.NewGuid(); return Json(Result());
            }
            if (IncomeConflict)
            {
                IncomeConflict = false;
                return new HttpResponseMessage(HttpStatusCode.Conflict)
                {
                    Content = new StringContent("""{"type":"https://github.com/k-o-a-b-c/monetail/blob/main/docs/specs/api/common/errors.md#category_income_expense_conflict","title":"収支区分の競合","status":409,"detail":"変更できません。","field":"incomeExpense"}""", System.Text.Encoding.UTF8, "application/problem+json")
                };
            }
            if (PeriodConflict)
            {
                PeriodConflict = false;
                return new HttpResponseMessage(HttpStatusCode.Conflict)
                {
                    Content = new StringContent("""{"type":"https://github.com/k-o-a-b-c/monetail/blob/main/docs/specs/api/common/errors.md#period_conflict","title":"期間競合","status":409,"detail":"期間を確認してください。","field":"validFrom"}""", System.Text.Encoding.UTF8, "application/problem+json")
                };
            }
            Rows[index] = selected with { Name = body.GetProperty("name").GetString()!, IncomeExpense = Enum.Parse<IncomeExpenseKind>(body.GetProperty("incomeExpense").GetString()!), TaxCategoryCode = body.GetProperty("taxCategoryCode").GetString()!, ValidFrom = Date(body, "validFrom"), ValidTo = Date(body, "validTo"), Revision = Guid.NewGuid() };
            return Json(Result());
        }
        private static DateOnly? Date(JsonElement body, string key) => body.GetProperty(key).ValueKind == JsonValueKind.Null ? null : DateOnly.Parse(body.GetProperty(key).GetString()!);
    }
}
