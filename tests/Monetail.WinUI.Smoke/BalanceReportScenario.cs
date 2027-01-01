using System.Reflection;
using Microsoft.UI.Xaml;
using Windows.UI.ViewManagement;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Monetail.Windows.Presentation.Reports;
using Monetail.WinUI.Views.Reports;

namespace Monetail.WinUI.Smoke;

public partial class App
{
    private async Task CheckBalanceReport()
    {
        using var fixture = new SyntheticConnection(saved: true) { HasPreviousLedger = true };
        const int extraRows = 60;
        var reads = new List<string>();
        var longOwner = new string('長', 32) + " / 母";
        fixture.CategoriesHandler = (request, _) =>
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("/reports/categories", StringComparison.Ordinal))
                return Task.FromResult(PaymentServer.Json(new { categories = Array.Empty<object>(),
                    total = new { months = Enumerable.Repeat("0", 12), annual = "0" } }));
            return Task.FromResult(PaymentServer.Json(new { categories = Array.Empty<object>(), orderRevision = Guid.NewGuid() }));
        };
        fixture.BalancesHandler = (request, _) =>
        {
            var uri = request.RequestUri!;
            if (!uri.AbsolutePath.EndsWith("/reports/balances", StringComparison.Ordinal))
                return Task.FromResult(PaymentServer.Json(new { balances = Array.Empty<object>(), nextCursor = (string?)null }));
            reads.Add(uri.Query);
            var valuation = TransferQueryValues(uri).ContainsKey("valuation");
            object Cell(string? amount, string? source) => new { amount, source };
            var months = Enumerable.Repeat(Cell(null, null), 12).ToArray();
            months[0] = Cell("0", "recorded");
            months[1] = Cell("23", valuation ? "carried" : "estimated");
            months[3] = Cell("31", "recorded");
            var change = Cell("11", "estimated");
            var totals = months.ToArray();
            totals[1] = Cell("46", valuation ? "estimated_and_carried" : "estimated");
            var second = months.ToArray();
            second[1] = Cell("23", "estimated");
            var zeros = Enumerable.Repeat(Cell(null, null), 12).ToArray();
            zeros[0] = zeros[1] = zeros[3] = Cell("0", "recorded");
            var rows = new[] { (Owner: "父", Months: months), (Owner: longOwner, Months: second) }
                .Concat(Enumerable.Range(1, valuation ? extraRows : 0).Select(i => (Owner: $"人物{i}", Months: zeros)))
                .Select((r, i) => new { paymentMethodId = Guid.NewGuid(), ownerPersonId = Guid.NewGuid(), ownerName = r.Owner,
                    name = "現金", months = r.Months, yearOverYear = i < 2 ? change : Cell("0", "recorded") });
            return Task.FromResult(PaymentServer.Json(new { comparisonMonth = 2, paymentMethods = rows,
                total = new { months = totals, yearOverYear = Cell("22", "estimated") } }));
        };
        var root = await OpenSyntheticWindow(fixture);
        await StartSyntheticAsync();
        var host = Find<Frame>(root, "WorkspaceHost");
        await InvokeAsync(() => Find<Button>(root, "AnalyticsButton"));
        await Wait(() => host.Content is ReportsPage { ViewModel.Table: not null });
        var page = (ReportsPage)host.Content;
        var selector = (SelectorBar)page.FindName("ReportSelector");
        selector.SelectedItem = selector.Items[2];
        await Wait(() => reads.Count == 1 && page.ViewModel is { Filters.Kind: ReportKind.Balances, Table: not null });
        var scroll = (ScrollViewer)page.FindName("AmountScroll");
        var headers = (StackPanel)scroll.TopHeader;
        var labels = (StackPanel)scroll.LeftHeader;
        var body = (ItemsRepeater)page.FindName("AmountTable");
        await Wait(() => body.TryGetElement(0) is StackPanel { Children.Count: 13 });
        TextBlock CellAt(int row, int column) => (TextBlock)((StackPanel)body.TryGetElement(row)).Children[column];
        var longLabel = (Grid)labels.Children[1];
        var fullName = $"（{longOwner}）現金";
        Check(((TextBlock)scroll.TopLeftHeader).Text == "支払方法（円）" && ((TextBlock)headers.Children[12]).Text == "前年比" &&
            AutomationProperties.GetName((Grid)labels.Children[0]) == "（父）現金" &&
            AutomationProperties.GetName(longLabel) == fullName && ((TextBlock)labels.Children[2]).Text == "計",
            "支払方法は固定1列の登録画面と同じ表記、金額は12か月と前年比の13列");
        var prefix = (TextBlock)longLabel.Children[0];
        var method = (TextBlock)longLabel.Children[1];
        await Wait(() => prefix.IsTextTrimmed && method.ActualWidth > 0);
        Check(!method.IsTextTrimmed && method.Text == "）現金" && longLabel.Height == CellAt(1, 0).Height &&
            Equals(ToolTipService.GetToolTip(longLabel), fullName) && AutomationProperties.GetName(CellAt(1, 0)) == $"{fullName} 1月 0",
            "長い所有者名だけを省略して支払方法名の表示幅を残し、ツールチップと読み上げに全文を使う");
        Check(CellAt(0, 0).Text == "0" && CellAt(0, 1).Text == "23（推算）" && CellAt(0, 2).Text == "—" &&
            CellAt(0, 3).Text == "31" && CellAt(0, 12).Text == "11（推算）" &&
            ((TextBlock)page.FindName("ComparisonMonth")).Text == "前年比の比較月：2月",
            "0円・当月推算・欠測・登録済み月末額を区別し、表示月と前年比の比較月を分ける");
        var before = fixture.Requests.Count;
        await ActivateReceiptInputWindowAsync();
        await FocusTransferControl((CheckBox)page.FindName("Valuation"));
        await PressReceiptKey(0x20);
        await Wait(() => reads.Count == 2 && page.ViewModel?.Table is not null && body.TryGetElement(2) is StackPanel { Children.Count: 13 });
        Check(reads[1] == reads[0] + "&valuation=true" && fixture.Requests.Count == before + 1 &&
            ((StackPanel)page.FindName("CategoryFilters")).Visibility == Visibility.Collapsed,
            "評価額モード切替は同一年の年次GET 1回だけで科目別条件を送らない");
        Check(CellAt(0, 1).Text == "23（繰越）" && CellAt(1, 1).Text == "23（推算）", "評価額の繰越と推算を区別する");

        const int total = 2 + extraRows;
        await Wait(() => labels.Children.Count == total + 1 && scroll.ScrollableHeight > 0);
        async Task CheckRow(int index, double offset)
        {
            scroll.ChangeView(null, offset, null, true);
            await Wait(() => Math.Abs(scroll.VerticalOffset - Math.Min(offset, scroll.ScrollableHeight)) <= 1 &&
                body.TryGetElement(index) is StackPanel { ActualHeight: > 0 });
            await Settle();
            var label = (FrameworkElement)labels.Children[index];
            var line = (StackPanel)body.TryGetElement(index);
            var left = label.TransformToVisual(page).TransformPoint(default).Y;
            var right = line.TransformToVisual(page).TransformPoint(default).Y;
            Check(Math.Abs(left - right) <= 1 && label.RenderSize.Height == line.RenderSize.Height,
                $"固定見出しと各月の縦位置・行高が一致する（行{index}、Y={left}/{right}）");
        }
        async Task CheckScroll()
        {
            await CheckRow(total / 2, ((FrameworkElement)labels.Children[0]).Height * (total / 2));
            await CheckRow(total, scroll.ScrollableHeight);
            Check(AutomationProperties.GetName(CellAt(total, 1)) == "計 2月 46（推算・繰越含む）",
                "末尾の計を識別でき、混在する合計の由来も読み上げに含める");
            await CheckRow(0, 0);
        }
        await CheckScroll();
        const BindingFlags binding = BindingFlags.Instance | BindingFlags.NonPublic;
        var source = (UISettings)typeof(ReportsPage).GetField("uiSettings", binding)!.GetValue(page)!;
        var beforeHeight = ((FrameworkElement)labels.Children[0]).Height;
        typeof(ReportsPage).GetMethod("QueueTextScaleChange", binding)!.Invoke(page,
            new object[] { source, (Func<double>)(() => source.TextScaleFactor * 1.5) });
        await Wait(() => ((FrameworkElement)labels.Children[0]).Height > beforeHeight);
        await Settle();
        await CheckScroll();
        Check(reads.Count == 2, "表のスクロールや文字倍率の変化で集計を再取得しない");
    }
}
