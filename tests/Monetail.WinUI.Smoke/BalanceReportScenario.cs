using System.Reflection;
using Microsoft.UI.Xaml;
using Windows.UI.ViewManagement;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Monetail.Windows.Presentation.Reports;
using Monetail.WinUI.Views.Reports;
using Monetail.WinUI.Views.Workspace;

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
        Check(((TextBlock)page.FindName("NameHeading")).Text == "支払方法（円）" && ((TextBlock)headers.Children[12]).Text == "前年比" &&
            AutomationProperties.GetName((Grid)labels.Children[0]) == "（父）現金" &&
            AutomationProperties.GetName(longLabel) == fullName && ((TextBlock)labels.Children[2]).Text == "計",
            "支払方法は固定1列の登録画面と同じ表記、金額は12か月と前年比の13列");
        var prefix = (TextBlock)longLabel.Children[0];
        var method = (TextBlock)longLabel.Children[1];
        await Wait(() => longLabel.RenderSize.Width > 0 && prefix.ActualWidth > 0 && method.ActualWidth > 0);
        double NaturalWidth(TextBlock displayed)
        {
            var probe = new TextBlock { Text = displayed.Text, FontSize = displayed.FontSize, FontFamily = displayed.FontFamily };
            probe.Measure(new global::Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
            return probe.DesiredSize.Width;
        }
        var prefixWidth = prefix.RenderSize.Width;
        var prefixNatural = NaturalWidth(prefix);
        var methodWidth = method.RenderSize.Width;
        var methodNatural = NaturalWidth(method);
        Check(prefix.TextTrimming == TextTrimming.CharacterEllipsis && prefix.TextWrapping == TextWrapping.NoWrap &&
            method.TextWrapping == TextWrapping.NoWrap && prefixWidth <= longLabel.RenderSize.Width / 2 + 1 &&
            prefixWidth < prefixNatural && methodWidth + 1 >= methodNatural && method.Text == "）現金" &&
            longLabel.Height == CellAt(1, 0).Height && Equals(ToolTipService.GetToolTip(longLabel), fullName) &&
            AutomationProperties.GetName(CellAt(1, 0)) == $"{fullName} 1月 0",
            $"長い所有者名は半幅内で省略し、支払方法名は全文を表示（列{longLabel.RenderSize.Width}、所有者{prefixWidth}/{prefixNatural}（IsTextTrimmed={prefix.IsTextTrimmed}）、方法{methodWidth}/{methodNatural}）");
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
        // 固定見出しを含まない本文の可視領域（ScrollViewer座標、DIP）だけを比べる。
        double Y(FrameworkElement element) => element.TransformToVisual(scroll).TransformPoint(default).Y;
        (double Top, double Bottom) Viewport()
        {
            var fixedHeader = (FrameworkElement)scroll.TopLeftHeader;
            var top = Math.Max(Y(fixedHeader) + fixedHeader.RenderSize.Height, Y(headers) + headers.RenderSize.Height);
            return (top, Math.Min(scroll.ActualHeight, top + scroll.ViewportHeight));
        }
        bool InView(FrameworkElement? row)
        {
            if (row is null || row.RenderSize.Height <= 0)
                return false;
            var (top, bottom) = Viewport();
            var y = Y(row);
            return Math.Min(y + row.RenderSize.Height, bottom) - Math.Max(y, top) > 1;
        }
        FrameworkElement Label(int i) => (FrameworkElement)labels.Children[i];
        StackPanel? Line(int i) => body.TryGetElement(i) as StackPanel;
        // 中間行は左の見出しだけから選ぶ。右の行が偶然揃ったところを拾わない。
        int MiddleIndex()
        {
            var (top, bottom) = Viewport();
            return Enumerable.Range(1, total - 1)
                .Where(i => i >= total / 4 && i <= total * 3 / 4 && InView(Label(i)))
                .OrderBy(i => Math.Abs(Y(Label(i)) + Label(i).RenderSize.Height / 2 - (top + bottom) / 2))
                .DefaultIfEmpty(-1).First();
        }

        async Task CheckRow(int? edge)
        {
            // 途中の正確なオフセットは仮想化後の実測・アンカー補正で変わってよい。
            var requested = edge == 0 ? 0 : edge == total ? scroll.ScrollableHeight : scroll.ScrollableHeight / 2;
            int Index() => edge ?? MiddleIndex();
            bool AtPosition() => scroll.HorizontalOffset > 0 && scroll.ScrollableHeight > 0 && (edge switch
            {
                0 => scroll.VerticalOffset <= 1,
                total => scroll.ScrollableHeight - scroll.VerticalOffset <= 1,
                _ => scroll.VerticalOffset >= scroll.ScrollableHeight / 4 && scroll.VerticalOffset <= scroll.ScrollableHeight * 3 / 4
            });
            try
            {
                scroll.ChangeView(Math.Min(80, scroll.ScrollableWidth), requested, null, true);
                await Wait(() =>
                {
                    // 終端だけは実測によるextent変更後の本当の末尾まで移動する。
                    if (edge == total && Math.Abs(scroll.ScrollableHeight - requested) > 1)
                    {
                        requested = scroll.ScrollableHeight;
                        scroll.ChangeView(null, requested, null, true);
                    }
                    var i = Index();
                    return AtPosition() && i >= 0 && InView(Label(i)) && Line(i) is { Children.Count: 13 } candidate && InView(candidate);
                });
                await Settle();
                var index = Index();
                if (!AtPosition() || index < 0 || !InView(Label(index)) || Line(index) is not { Children.Count: 13 } line || !InView(line))
                    throw new InvalidOperationException("レイアウト確定後の対象行が可視領域にありません。");
                var label = Label(index);
                var amount = (TextBlock)line.Children[0];
                var name = label is TextBlock text ? text.Text : AutomationProperties.GetName(label);
                var headerX = ((FrameworkElement)headers.Children[0]).TransformToVisual(scroll).TransformPoint(default).X;
                var cellX = amount.TransformToVisual(scroll).TransformPoint(default).X;
                Check(AutomationProperties.GetName(amount) == $"{name} 1月 {amount.Text}" && Math.Abs(Y(label) - Y(line)) <= 1 &&
                    label.RenderSize.Height == line.RenderSize.Height && Math.Abs(headerX - cellX) <= 1,
                    $"可視行{index}の名前と同じ金額行が一致する（{name}、1月のX={headerX}/{cellX}、Y={Y(label)}/{Y(line)}）");
            }
            catch (Exception error)
            {
                var index = Index();
                var sample = index < 0 ? total / 2 : index;
                var left = Label(sample);
                var right = Line(sample);
                var indices = Enumerable.Range(0, total + 1).ToArray();
                var leftVisible = string.Join(",", indices.Where(i => InView(Label(i))));
                var rightVisible = string.Join(",", indices.Where(i => InView(Line(i))));
                throw new InvalidOperationException(
                    $"残高表のスクロール: 目標={edge?.ToString() ?? "中間"}、要求Y={requested}、実測XY={scroll.HorizontalOffset}/{scroll.VerticalOffset}、" +
                    $"scrollable={scroll.ScrollableHeight}、extent={scroll.ExtentHeight}、viewport={scroll.ViewportHeight}/{Viewport()}、" +
                    $"選択index={index}、診断行={sample}、生成={right is not null}、左Y/高={Y(left)}/{left.RenderSize.Height}、" +
                    $"右Y/高={(right is null ? "未生成" : $"{Y(right)}/{right.RenderSize.Height}")}、可視index左=[{leftVisible}] 右=[{rightVisible}]。{error.Message}", error);
            }
        }
        async Task CheckScroll()
        {
            await CheckRow(null);
            await CheckRow(total);
            Check(AutomationProperties.GetName(CellAt(total, 1)) == "計 2月 46（推算・繰越含む）",
                "末尾の計を識別でき、混在する合計の由来も読み上げに含める");
            await CheckRow(0);
        }
        await CheckScroll();
        await ResizeLayoutHost(root, 1024, 720);
        var boundary = (Control)page.FindName("ReportNameBoundary");
        var range = BoundaryRange(boundary);
        var corner = (Grid)scroll.TopLeftHeader;
        var year = (TextBox)page.FindName("ReportYear");
        year.Text = "20"; // 未確定。幅の変更で確定・再取得させない。
        var originalTable = page.ViewModel!.Table;
        var originalYear = page.ViewModel.AppliedYear;
        var requests = fixture.Requests.Count;
        double NameWidth() => labels.RenderSize.Width;
        var originalWidth = NameWidth();
        var amountWidth = CellAt(0, 0).RenderSize.Width;
        var normalHeight = ((Grid)labels.Children[0]).RenderSize.Height;
        Check(boundary.IsTabStop && !range.IsReadOnly && AutomationProperties.GetAutomationId(boundary) == "ReportNameBoundary" &&
            !string.IsNullOrWhiteSpace(AutomationProperties.GetName(boundary)), "名前列の境界はTab移動・読み上げ・標準RangeValueから操作できる");

        await FocusTransferControl(boundary);
        await PressReceiptKey(0x27);
        await Wait(() => NameWidth() > originalWidth + 2);
        var keyWidth = NameWidth();
        var file = Path.Combine(fixture.LayoutDirectory, "layout.json");
        var keySettings = File.ReadAllBytes(file);
        var pointer = await PositionTransferPointer(root, boundary, boundary.ActualWidth / 2, boundary.ActualHeight / 2);
        var pressed = false;
        Microsoft.UI.Xaml.Input.PointerEventHandler press = (_, _) => pressed = true;
        boundary.AddHandler(UIElement.PointerPressedEvent, press, true);
        try
        {
            SendTransferMouse(0x0002);
            try
            {
                await Wait(() => pressed);
                MoveTransferMouse(pointer.X + (int)Math.Round(32 * root.XamlRoot.RasterizationScale), pointer.Y);
                await Wait(() => NameWidth() > keyWidth + 10);
                Check(File.ReadAllBytes(file).SequenceEqual(keySettings), "ドラッグを確定するまでは希望幅を保存しない");
            }
            finally { SendTransferMouse(0x0004); }
        }
        finally { boundary.RemoveHandler(UIElement.PointerPressedEvent, press); }
        var settings = new HomeLayoutSettings(fixture.LayoutDirectory);
        var scale = new UISettings().TextScaleFactor;
        await Wait(() => !File.ReadAllBytes(file).SequenceEqual(keySettings) && Math.Abs(settings.ReportNameWidth * scale - NameWidth()) <= 1);
        var dragValue = range.Value;
        var dragWidth = NameWidth();
        Check(Math.Abs(corner.RenderSize.Width - dragWidth) <= 1 &&
            Math.Abs(((Grid)labels.Children[0]).RenderSize.Height - normalHeight) <= 1 &&
            Math.Abs(CellAt(0, 0).RenderSize.Width - amountWidth) <= 1,
            "ドラッグで固定見出しと名前列だけが広がり、金額幅と均一行高は不変");

        range.SetValue(range.Maximum);
        await Wait(() => NameWidth() > dragWidth + 10);
        var wide = NameWidth();
        var wideSettings = File.ReadAllBytes(file);
        await ResizeLayoutHost(root, 720, 620);
        await Wait(() => NameWidth() < wide - 10);
        Check(File.ReadAllBytes(file).SequenceEqual(wideSettings), "狭いWindowに合わせた一時的な制限で保存ファイルを更新しない");
        await ResizeLayoutHost(root, 1024, 720);
        await Wait(() => Math.Abs(NameWidth() - wide) <= 1);
        range.SetValue(dragValue);
        await Wait(() => Math.Abs(NameWidth() - dragWidth) <= 1);
        var savedSettings = File.ReadAllBytes(file);
        await CheckScroll();
        const BindingFlags binding = BindingFlags.Instance | BindingFlags.NonPublic;
        var source = (UISettings)typeof(ReportsPage).GetField("uiSettings", binding)!.GetValue(page)!;
        var beforeHeight = ((FrameworkElement)labels.Children[0]).Height;
        typeof(ReportsPage).GetMethod("QueueTextScaleChange", binding)!.Invoke(page,
            new object[] { source, (Func<double>)(() => source.TextScaleFactor * 1.5) });
        await Wait(() => Label(0).RenderSize.Height > beforeHeight && Math.Abs(Label(0).RenderSize.Height - Label(0).Height) <= 1);
        await CheckScroll();
        Check(File.ReadAllBytes(file).SequenceEqual(savedSettings) && year.Text == "20" &&
            page.ViewModel!.AppliedYear == originalYear && ReferenceEquals(originalTable, page.ViewModel.Table) &&
            fixture.Requests.Count == requests && reads.Count == 2,
            "拡大・幅調整・スクロールでは手動希望幅、未確定年、適用年と集計結果を保持し、追加GETを送らない");

        selector.SelectedItem = selector.Items[0];
        await Wait(() => page.ViewModel is { Filters.Kind: ReportKind.Categories, Table: not null });
        await Wait(() => Math.Abs(NameWidth() - dragWidth) <= 1);
        Check(true, "残高表で設定した幅を科目別表でも使う");
        await InvokeAsync(() => Find<Button>(root, "RecordButton"));
        await Wait(() => window!.ReceiptHomeReady && host.Content is not ReportsPage);
        async Task CheckReopenedWidth(FrameworkElement shell)
        {
            await InvokeAsync(() => Find<Button>(shell, "AnalyticsButton"));
            var frame = Find<Frame>(shell, "WorkspaceHost");
            await Wait(() => frame.Content is ReportsPage { ViewModel.Table: not null });
            var reopened = (ReportsPage)frame.Content;
            var reopenedScroll = (ScrollViewer)reopened.FindName("AmountScroll");
            await Wait(() => Math.Abs(((StackPanel)reopenedScroll.LeftHeader).RenderSize.Width - dragWidth) <= 1);
        }
        await CheckReopenedWidth(root);
        using var next = new SyntheticConnection(saved: true) { HasPreviousLedger = true };
        next.CategoriesHandler = fixture.CategoriesHandler;
        root = await OpenSyntheticWindow(next, layoutDirectory: fixture.LayoutDirectory);
        await StartSyntheticAsync();
        await CheckReopenedWidth(root);
        Check(true, "ページ再入場と別のWindow・家計簿からも同一Windowsユーザーの名前列幅を復元する");
    }
}
