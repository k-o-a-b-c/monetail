using System.Globalization;
using System.Net;
using System.Reflection;
using Windows.UI.ViewManagement;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Monetail.WinUI.Views.Reports;
using Monetail.WinUI.Views.Workspace;
using Monetail.Windows.Presentation.Workspace;

namespace Monetail.WinUI.Smoke;

public partial class App
{
    private async Task CheckCashFlowReport()
    {
        using var fixture = new SyntheticConnection(saved: true) { HasPreviousLedger = true };
        var reads = new List<Dictionary<string, string>>();
        var categories = Enumerable.Range(1, 40).Select(i => new
        {
            categoryId = Guid.NewGuid(), name = $"科目{i}", incomeExpense = "Expense", taxCategoryCode = "Standard",
            validFrom = (string?)null, validTo = (string?)null, revision = Guid.NewGuid()
        }).ToArray();
        var categoryQueries = new List<Dictionary<string, string>>();
        fixture.CategoriesHandler = (request, _) =>
        {
            if (!request.RequestUri!.AbsolutePath.EndsWith("/reports/categories", StringComparison.Ordinal))
                return Task.FromResult(PaymentServer.Json(new { categories, orderRevision = Guid.NewGuid() }));
            categoryQueries.Add(TransferQueryValues(request.RequestUri));
            var months = Enumerable.Repeat("0", 12).ToArray();
            var maximum = long.MinValue.ToString(CultureInfo.InvariantCulture);
            var amounts = months.ToArray();
            amounts[1] = maximum;
            return Task.FromResult(PaymentServer.Json(new
            {
                categories = categories.Select((c, i) => new { c.categoryId, months = i == 0 ? amounts : months, annual = i == 0 ? maximum : "0" }),
                total = new { months = amounts, annual = maximum }
            }));
        };
        var fail = false;
        var expire = false;
        var delayed = false;
        var expireGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finish = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.CashFlowHandler = async (request, _) =>
        {
            reads.Add(TransferQueryValues(request.RequestUri!));
            if (expire)
            {
                await expireGate.Task;
                fixture.RejectAuthentication = true;
                return new(HttpStatusCode.Unauthorized);
            }
            if (fail) return new(HttpStatusCode.ServiceUnavailable);
            if (delayed)
            {
                started.TrySetResult();
                await finish.Task;
            }
            return PaymentServer.Json(new
            {
                months = Enumerable.Range(1, 12).Select(_ => new { income = "9223372036854775807", expense = "0", net = "9223372036854775807" }),
                annual = new { income = (string?)null, expense = "0", net = (string?)null }
            });
        };
        var root = await OpenSyntheticWindow(fixture);
        await StartSyntheticAsync();
        var host = Find<Frame>(root, "WorkspaceHost");
        var home = (RecordHomePage)host.Content;
        var shared = home.ViewModel!.Search.Receipts;
        var month = shared.Month.Month;
        var year = shared.Month.Year;
        Find<RadioButton>(root, "ReceiptAllPeriods").IsChecked = true;
        await Wait(() => shared.AllPeriods && window!.ReceiptHomeReady);
        await InvokeAsync(() => Find<Button>(root, "SettingsButton"));
        await Wait(() => host.Content is ManagementPage && Equals(TransferRuntime("busy"), false));
        var settings = ((ManagementPage)host.Content).ViewModel.Context;
        var previousApi = settings.Api;
        await InvokeAsync(() => Find<Button>(root, "AnalyticsButton"));
        await Wait(() => host.Content is ReportsPage { ViewModel.Table: not null });
        var page = (ReportsPage)host.Content;
        var table = (Grid)page.FindName("AnnualTable");
        var selector = (SelectorBar)page.FindName("ReportSelector");
        var categoryScroll = (ScrollViewer)page.FindName("AmountScroll");
        var labels = (StackPanel)categoryScroll.LeftHeader;
        Check(selector.SelectedItem?.Text == "科目別集計" && reads.Count == 0 && categoryQueries.Count == 1 &&
            labels.Children.Count == 41 && ((TextBlock)labels.Children[40]).Text == "計", "初回は科目別だけを取得し全科目の末尾に計を表示する");
        await Wait(() => categoryScroll.ScrollableWidth > 0 && categoryScroll.ScrollableHeight > 0);
        var body = (ItemsRepeater)page.FindName("AmountTable");
        await Wait(() => body.TryGetElement(0) is StackPanel { Children.Count: 13 });
        var firstCell = (ContentControl)((StackPanel)body.TryGetElement(0)).Children[0];
        Check(firstCell.Content is TextBlock { Text: "0" } && AutomationProperties.GetName(firstCell) == "科目1 1月 0",
            "科目別の本文に科目・月と金額を読み上げられるセルを表示する");
        categoryScroll.ChangeView(100, 100, null, true);
        await Wait(() => categoryScroll.HorizontalOffset > 0 && categoryScroll.VerticalOffset > 0);
        Check(categoryScroll.TopHeader is StackPanel { Children.Count: 13 } && categoryScroll.TopLeftHeader is Grid,
            "科目列と13列の見出しを標準固定領域に置き縦横にスクロールできる");
        var people = (ListView)page.FindName("DetailPeople");
        people.SelectedItems.Add(people.Items[0]);
        await Wait(() => categoryQueries.Count == 2 && page.ViewModel?.Table is not null);
        await ActivateReceiptInputWindowAsync();
        await FocusTransferControl((CheckBox)page.FindName("Share"));
        await PressReceiptKey(0x20);
        await Wait(() => categoryQueries.Count == 3 && page.ViewModel?.Table is not null);
        Check(categoryQueries[2]["onePerson"] == "true" && categoryQueries[2].ContainsKey("personIds"), "1人選択で1人分を適用する");
        // Windows全体の設定は変更せず、別スレッドから倍率変更を通知する。
        const BindingFlags binding = BindingFlags.Instance | BindingFlags.NonPublic;
        var sourceField = typeof(ReportsPage).GetField("uiSettings", binding)!;
        var source = (UISettings)sourceField.GetValue(page)!;
        var notify = typeof(ReportsPage).GetMethod("QueueTextScaleChange", binding)!;
        var queue = page.DispatcherQueue;
        async Task NotifyScale(Func<double> readScale)
        {
            await Task.Run(() => notify.Invoke(page, new object[] { source, readScale }));
            var drained = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            Check(queue.TryEnqueue(() => drained.SetResult()), "倍率変更通知の処理を待機できる");
            await drained.Task;
        }

        await Wait(() => body.TryGetElement(0) is StackPanel { ActualHeight: > 0 });
        categoryScroll.ChangeView(40, 10, null, true);
        await Wait(() => categoryScroll.HorizontalOffset > 0 && categoryScroll.VerticalOffset > 0);
        await Settle();
        var x = categoryScroll.HorizontalOffset;
        var y = categoryScroll.VerticalOffset;
        var requests = fixture.Requests.Count;
        var model = page.ViewModel!;
        var rows = model.Table;
        var filters = model.Filters;
        var size = window!.AppWindow.ClientSize;
        var name = (TextBlock)labels.Children[0];
        var headers = (StackPanel)categoryScroll.TopHeader;
        // TextBlockのActualWidth/ActualHeightは文字自体の寸法。割り当てられたセル領域を比較する。
        var before = (Height: name.RenderSize.Height, Width: labels.RenderSize.Width, Amount: ((TextBlock)headers.Children[1]).RenderSize.Width);
        var larger = source.TextScaleFactor * 1.5;
        var onUI = false;
        await NotifyScale(() =>
        {
            onUI = queue.HasThreadAccess;
            return larger;
        });
        await Wait(() => name.RenderSize.Height > before.Height && labels.RenderSize.Width > before.Width &&
            body.TryGetElement(0) is StackPanel { Children.Count: 13 } row && row.RenderSize.Height == name.RenderSize.Height &&
            ((ContentControl)row.Children[1]).RenderSize.Width > before.Amount);
        var line = (StackPanel)body.TryGetElement(0);
        var amount = (TextBlock)((ContentControl)line.Children[1]).Content;
        void CheckFit(TextBlock cell)
        {
            var sample = new TextBlock { Text = cell.Text, FontSize = cell.FontSize * larger, IsTextScaleFactorEnabled = false };
            sample.Measure(new global::Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
            Check(cell.RenderSize.Width >= sample.DesiredSize.Width && cell.RenderSize.Height >= sample.DesiredSize.Height,
                $"倍率{larger}で{cell.Text}が収まる（実寸{cell.RenderSize.Width}×{cell.RenderSize.Height}、必要{sample.DesiredSize.Width}×{sample.DesiredSize.Height}）");
        }
        Check(onUI && window.AppWindow.ClientSize.Equals(size), "Window寸法不変で倍率通知をUIスレッドで処理する");
        Check(name.RenderSize.Height > before.Height && labels.RenderSize.Width > before.Width && amount.RenderSize.Width > before.Amount,
            $"行高・科目幅・金額幅を拡大する（{before} → {name.RenderSize.Height}, {labels.RenderSize.Width}, {amount.RenderSize.Width}）");
        Check(amount.Text == long.MinValue.ToString("N0", CultureInfo.CurrentCulture) && name.Text == "科目1",
            $"拡大後も最大桁の金額と科目名を保持する（{amount.Text}、{name.Text}）");
        CheckFit(amount);
        CheckFit(name);
        var corner = (Grid)categoryScroll.TopLeftHeader;
        Check(name.RenderSize.Height == line.RenderSize.Height && corner.RenderSize.Width == labels.RenderSize.Width &&
            Enumerable.Range(0, 13).All(i => ((TextBlock)headers.Children[i]).RenderSize.Width == ((ContentControl)line.Children[i]).RenderSize.Width),
            "拡大後も固定見出しと本文の列幅・行高が揃う");
        Check(categoryScroll.HorizontalOffset == x && categoryScroll.VerticalOffset == y &&
            model.AppliedYear == year && model.Filters == filters && people.SelectedItems.Count == 1 &&
            ReferenceEquals(model.Table, rows) && fixture.Requests.Count == requests,
            $"位置・年・人物条件・表を維持し追加取得しない（{x},{y} → {categoryScroll.HorizontalOffset},{categoryScroll.VerticalOffset}、通信{requests} → {fixture.Requests.Count}）");
        selector.SelectedItem = selector.Items[1];
        await Wait(() => page.ViewModel?.Report is not null);
        Check(selector.Items.Count == 3 && selector.SelectedItem?.Text == "収支集計" && selector.Items[0].IsEnabled && selector.Items[2].IsEnabled &&
            Find<Grid>(root, "WorkspaceHeader").Visibility == Visibility.Visible && ((FrameworkElement)root.FindName("MemoPanel")).Visibility == Visibility.Collapsed,
            "共通ヘッダーを保ち、固定3ビューを選択可能とし、支払メモを表示しない");
        var data = table.Children.OfType<ContentControl>().ToArray();
        Check(reads.Count == 1 && reads[0]["year"] == year.ToString("D4") && !reads[0].ContainsKey("ownerPersonId") &&
            table.ColumnDefinitions.Count == 14 && data.Any(t => AutomationProperties.GetName(t) == "12月 支出 0") &&
            data.Any(t => AutomationProperties.GetName(t) == "年計 差引 —"), "12か月＋年計を持つ3行を表示し、0円と算出不能を区別する");
        var scroll = (ScrollViewer)page.FindName("ReportScroll");
        await ResizeLayoutHost(root, 760, 620);
        await Wait(() => scroll.ScrollableWidth > 0);
        scroll.ChangeView(scroll.ScrollableWidth, null, null, true);
        await Wait(() => scroll.HorizontalOffset > 0);
        Check(scroll.IsTabStop, "狭い幅でもスクロール領域へフォーカスして年計まで参照できる");
        scroll.ChangeView(0, null, null, true);
        await ActivateReceiptInputWindowAsync();
        var input = (TextBox)page.FindName("ReportYear");
        async Task Enter(string value)
        {
            await FocusTransferControl(input);
            input.Text = value;
            await PressReceiptKey(0x0D);
        }
        await Enter("0000");
        await Wait(() => ((TextBlock)page.FindName("YearValidation")).Visibility == Visibility.Visible);
        Check(reads.Count == 1 && table.Visibility == Visibility.Visible && shared.Month.Year == year,
            "不正な年はEnterでエラーを示し、GETも適用年・表の変更もしない");
        await Enter("0001");
        await Wait(() => page.ViewModel?.Report is not null && reads[^1]["year"] == "0001");
        Check(!((Button)page.FindName("PreviousYear")).IsEnabled, "最小年では前年へ移動できない");
        await Enter("0000");
        await Wait(() => ((TextBlock)page.FindName("YearValidation")).Visibility == Visibility.Visible);
        await InvokeAsync(() => (Button)page.FindName("NextYear"));
        await Wait(() => page.ViewModel?.Report is not null && reads[^1]["year"] == "0002");
        Check(input.Text == "0000" && ((TextBlock)page.FindName("AppliedReportYear")).Text == "適用中：0002年",
            "不正な入力を保持して翌年へ移動しても、表の適用年は実際の取得年と一致する");
        await Enter("9999");
        await Wait(() => page.ViewModel?.Report is not null && reads[^1]["year"] == "9999");
        Check(!((Button)page.FindName("NextYear")).IsEnabled, "最大年では翌年へ移動できない");
        var combo = (ComboBox)page.FindName("ReportOwner");
        var person = combo.Items.OfType<RecordFilterChoice>().First(c => c.Id.HasValue);
        combo.SelectedItem = person;
        await Wait(() => page.ViewModel?.Report is not null && reads[^1].GetValueOrDefault("ownerPersonId") == person.Id!.Value.ToString("D"));
        fail = true;
        await InvokeAsync(() => (Button)page.FindName("PreviousYear"));
        await Wait(() => ((InfoBar)page.FindName("ReadError")).IsOpen);
        Check(table.Visibility == Visibility.Collapsed && shared.Month.Year == 9998, "取得失敗は旧表も0円の結果も出さず再試行を示す");
        fail = false;
        await InvokeAsync(() => (Button)page.FindName("RetryReport"));
        await Wait(() => page.ViewModel?.Report is not null && !((InfoBar)page.FindName("ReadError")).IsOpen);
        expire = true;
        await InvokeAsync(() => (Button)page.FindName("PreviousYear"));
        try
        {
            await Wait(() => reads[^1]["year"] == "9997");
            await FocusTransferControl(input);
            input.Text = "20";
            input.Select(1, 1);
        }
        finally { expireGate.TrySetResult(); }
        await Wait(() => Visible(root, "LoginPage") && Equals(TransferRuntime("busy"), false));
        await FocusTransferControl(Find<HyperlinkButton>(root, "LoginChangeConnection"));
        await PressReceiptKey(0x0D);
        await Wait(() => ConnectionSetupVisible(root));
        expire = fixture.RejectSession = fixture.RejectAuthentication = false;
        await InvokeAsync(() => Find<Button>(root, "ConnectButton"));
        await Wait(() => Visible(root, "LoginPage") && Equals(TransferRuntime("busy"), false));
        fixture.CompleteLogin = true;
        await InvokeAsync(() => Find<Button>(root, "LoginButton"));
        await Wait(() => !Visible(root, "LoginPage") && host.Content is ReportsPage { ViewModel.Report: not null } && Equals(TransferRuntime("busy"), false));
        await Wait(() => ReferenceEquals(FocusManager.GetFocusedElement(root.XamlRoot), input) && input.SelectionStart == 1 && input.SelectionLength == 1);
        Check(input.Text == "20" && page.ViewModel?.YearText == "20" && reads[^1]["year"] == "9997" && reads[^1]["ownerPersonId"] == person.Id!.Value.ToString("D"),
            "同一本人の復帰で年の下書き・フォーカス・選択範囲を戻し、取得には確定年・支払者だけを使う");
        Check(!ReferenceEquals(previousApi, settings.Api) && settings.Permissions?.CurrentRole is not null,
            "集計で同じ接続先に再接続したときは非表示の管理画面も復帰後のClientと権限を参照する");
        Check(page.ViewModel!.Filters.OnePerson && page.ViewModel.Filters.People.Count == 1 && categoryQueries.Count == 3,
            "収支の再認証時にも科目別の専用条件を保持し非選択の表は取得しない");
        await CheckCashFlowBreakdown(root, page, fixture, reads, person.Id!.Value);
        delayed = true;
        await InvokeAsync(() => Find<Button>(root, "PreviousYear"));
        await Wait(() => started.Task.IsCompleted);
        try
        {
            await InvokeAsync(() => Find<Button>(root, "RecordButton"));
            await Wait(() => host.Content is RecordHomePage);
        }
        finally { finish.TrySetResult(); }
        await Wait(() => window!.ReceiptHomeReady);
        await Settle();
        var stale = false;
        await NotifyScale(() =>
        {
            stale = true;
            return larger;
        });
        Check(sourceField.GetValue(page) is null && !stale, "離脱後は旧表への倍率通知を処理しない");
        Check(page.ViewModel is null && shared.AllPeriods && shared.Month.Year == 9996 && shared.Month.Month == month &&
            shared.OwnerPersonId == person.Id && Find<RadioButton>(root, "ReceiptAllPeriods").IsChecked == true &&
            !Visible(root, "LoginPage"), "集計離脱後の応答を採用せず、記録に同じ年・支払者・元の月・全期間モードで戻る");
    }
}
