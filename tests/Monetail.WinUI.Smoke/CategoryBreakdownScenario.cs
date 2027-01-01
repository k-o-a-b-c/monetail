using System.Globalization;
using System.Net;
using System.Reflection;
using Windows.UI.ViewManagement;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Monetail.WinUI.Views.Reports;

namespace Monetail.WinUI.Smoke;

public partial class App
{
    private async Task CheckCategoryBreakdown()
    {
        using var fixture = new SyntheticConnection(saved: true) { HasPreviousLedger = true };
        var categories = Enumerable.Range(1, 40).Select(i => new
        {
            categoryId = Guid.NewGuid(), name = $"科目{i}", incomeExpense = "Expense", taxCategoryCode = "Standard",
            validFrom = (string?)null, validTo = (string?)null, revision = Guid.NewGuid()
        }).ToArray();
        var breakdownReads = new List<Dictionary<string, string>>();
        var summaryReads = 0;
        var owner = Guid.NewGuid();
        var payment = Guid.NewGuid();
        var failDetails = true;
        const int row = 3, column = 2;
        var category = categories[row];
        fixture.CategoriesHandler = (request, _) =>
        {
            var uri = request.RequestUri!;
            if (uri.AbsolutePath.EndsWith("/reports/categories/breakdown", StringComparison.Ordinal))
            {
                var query = TransferQueryValues(uri);
                breakdownReads.Add(query);
                var details = query.ContainsKey("details");
                if (details && failDetails)
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
                var firstPage = !details && !query.ContainsKey("cursor");
                var rows = Enumerable.Range(1, firstPage ? 100 : 1).Select(i => new
                {
                    receiptId = Guid.NewGuid(), groupId = Guid.NewGuid(), category.categoryId,
                    transactionAt = $"{query["year"]}-{column + 1:D2}-01T12:00:00",
                    shopName = "青果店", shopLocation = "駅前", paymentMethodId = payment,
                    ownerPersonId = owner, ownerName = "花子", paymentMethodName = "現金", isProvisional = false,
                    receiptMemo = "レシート全体のメモ", categoryName = category.name, groupMemo = "科目グループのメモ",
                    detailId = details ? (Guid?)Guid.NewGuid() : null, name = details ? "みかん" : null,
                    quantity = details ? (int?)int.MaxValue : null, detailMemo = details ? "みかんのメモ" : null,
                    referenceAmount = details ? "-9223372036854775808" : "460"
                });
                return Task.FromResult(PaymentServer.Json(new { rows, nextCursor = firstPage ? "next" : null }));
            }
            if (!uri.AbsolutePath.EndsWith("/reports/categories", StringComparison.Ordinal))
                return Task.FromResult(PaymentServer.Json(new { categories, orderRevision = Guid.NewGuid() }));
            summaryReads++;
            var months = Enumerable.Repeat("0", 12).ToArray();
            return Task.FromResult(PaymentServer.Json(new { categories = categories.Select(c => new { c.categoryId, months, annual = "0" }),
                total = new { months, annual = "0" } }));
        };

        var root = await OpenSyntheticWindow(fixture);
        await StartSyntheticAsync();
        await InvokeAsync(() => Find<Button>(root, "AnalyticsButton"));
        var host = Find<Frame>(root, "WorkspaceHost");
        await Wait(() => host.Content is ReportsPage { ViewModel.Table: not null });
        var page = (ReportsPage)host.Content;
        var model = page.ViewModel!;
        var table = model.Table;
        var year = (TextBox)page.FindName("ReportYear");
        var body = (ItemsRepeater)page.FindName("AmountTable");
        var scroll = (ScrollViewer)page.FindName("AmountScroll");
        var pane = (Grid)page.FindName("BreakdownPane");
        var back = (Button)page.FindName("BreakdownBack");
        var list = (ListView)page.FindName("BreakdownList");
        ContentControl? Cell() => (body.TryGetElement(row) as StackPanel)?.Children.ElementAtOrDefault(column) as ContentControl;
        StackPanel? FirstLine() => list.ContainerFromIndex(0) is ListViewItem item
            ? All(item).OfType<StackPanel>().FirstOrDefault(p => p.Children.FirstOrDefault() is TextBlock) : null;
        await ActivateReceiptInputWindowAsync();
        year.Text = "20"; // 未確定の年を内訳GETへ渡さない。
        await Wait(() => scroll.ScrollableWidth > 100 && scroll.ScrollableHeight > 60 && model.YearText == "20");
        scroll.ChangeView(100, 60, null, true);
        await Wait(() => scroll.HorizontalOffset > 0 && scroll.VerticalOffset > 0 && Cell() is not null);
        await FocusTransferControl(Cell()!);
        var x = scroll.HorizontalOffset;
        var y = scroll.VerticalOffset;
        await PressReceiptKey(0x0D);
        await Wait(() => pane.Visibility == Visibility.Visible && ReferenceEquals(FocusManager.GetFocusedElement(root.XamlRoot), back) &&
            list.Items.Count == 100 && FirstLine() is not null);
        Check(summaryReads == 1 && breakdownReads.Count == 1 && breakdownReads[0]["year"] == model.AppliedYear.ToString("D4") &&
            breakdownReads[0]["month"] == (column + 1).ToString(CultureInfo.InvariantCulture) &&
            breakdownReads[0]["categoryId"] == category.categoryId.ToString("D") && !breakdownReads[0].ContainsKey("details"),
            "0円セルのEnterで確定年・選択月・科目IDを引き継ぎ、100行の先頭ページだけを開く");

        static string[] Columns(StackPanel panel) => panel.Children.OfType<TextBlock>()
            .Where(t => t.Visibility == Visibility.Visible).Select(t => t.Text).ToArray();
        string[] Headers() => Columns((StackPanel)list.Header);
        string[] FirstRow() => Columns(FirstLine()!);
        string[] commonHeaders = ["日時", "店名", "所在地", "支払方法", "レシートメモ", "科目名", "科目メモ"];
        string[] commonValues = [$"{model.AppliedYear:D4}/{column + 1:D2}/01 12:00:00", "青果店", "駅前", "（花子）現金",
            "レシート全体のメモ", category.name, "科目グループのメモ"];
        Check(Headers().SequenceEqual(commonHeaders.Append("科目参考額")) && FirstRow().SequenceEqual(commonValues.Append("460")),
            "グループ行には2種のメモと科目参考額だけが対応する列に表示される");
        const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Instance;
        var source = (UISettings)typeof(ReportsPage).GetField("uiSettings", flags)!.GetValue(page)!;
        var notify = typeof(ReportsPage).GetMethod("QueueTextScaleChange", flags)!;
        var headers = ((StackPanel)list.Header).Children.Cast<TextBlock>().ToArray();
        async Task Scale(double factor)
        {
            var before = headers[0].Width;
            await Task.Run(() => notify.Invoke(page, new object[] { source, (Func<double>)(() => factor) }));
            await Wait(() => headers[0].Width != before && FirstLine() is { } line &&
                headers.Where(h => h.Visibility == Visibility.Visible).All(h => Math.Abs(h.RenderSize.Width - h.Width) <= 1) &&
                line.Children.Cast<TextBlock>().Where(c => c.Visibility == Visibility.Visible).Select(c => c.RenderSize.Width)
                    .SequenceEqual(headers.Where(h => h.Visibility == Visibility.Visible).Select(h => h.RenderSize.Width)));
        }
        var enlarged = source.TextScaleFactor * 2;
        await Scale(enlarged);
        Check(breakdownReads.Count == 1 && list.Items.Count == 100 && FirstLine()!.Children.Cast<TextBlock>()
            .Where(c => c.Visibility == Visibility.Visible).Select(c => c.RenderSize.Width)
            .SequenceEqual(headers.Where(c => c.Visibility == Visibility.Visible).Select(c => c.RenderSize.Width)),
            "文字倍率変更で追加GETを行わず、取得済み科目行と見出しを同じ列幅に拡大する");
        await InvokeAsync(() => (Button)page.FindName("BreakdownMore"));
        await Wait(() => list.Items.Count == 101);
        Check(breakdownReads.Count == 2 && breakdownReads[1]["cursor"] == "next", "明示操作でのみ続きの行を追加する");

        var mode = (CheckBox)page.FindName("BreakdownDetails");
        await FocusTransferControl(mode);
        await PressReceiptKey(0x20);
        await Wait(() => ((InfoBar)page.FindName("BreakdownError")).IsOpen && list.Items.Count == 0);
        Check(breakdownReads.Count == 3 && breakdownReads[2]["details"] == "true" && !breakdownReads[2].ContainsKey("cursor"),
            "明細取得の失敗時は旧科目行を表示せず、続きでなく先頭から再試行できる");
        failDetails = false;
        await InvokeAsync(() => (Button)page.FindName("BreakdownRetry"));
        await Wait(() => list.Items.Count == 1 && FirstLine() is not null &&
            !((InfoBar)page.FindName("BreakdownError")).IsOpen);
        string[] extraHeaders = ["品名", "数量", "明細メモ", "明細参考額"];
        string[] extraValues = ["みかん", int.MaxValue.ToString(CultureInfo.CurrentCulture), "みかんのメモ", long.MinValue.ToString("N0", CultureInfo.CurrentCulture)];
        Check(Headers().SequenceEqual(commonHeaders.Concat(extraHeaders)) && FirstRow().SequenceEqual(commonValues.Concat(extraValues)),
            "明細表示は科目参考額を残さず、レシート・科目・明細のメモと明細参考額だけを対応する列に示す");

        void CheckNumericColumns(double factor)
        {
            var cells = FirstLine()!.Children.Cast<TextBlock>().ToArray();
            foreach (var i in new[] { 0, 8, 10 })
            {
                var cell = cells[i];
                var sample = new TextBlock { Text = cell.Text, FontSize = cell.FontSize * factor, IsTextScaleFactorEnabled = false };
                sample.Measure(new global::Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
                Check(cell.RenderSize.Width == headers[i].RenderSize.Width && cell.RenderSize.Width >= sample.DesiredSize.Width,
                    $"倍率{factor}で日時・最大桁の数量／金額が見出しと揃い全文が収まる（{cell.Text}: {cell.RenderSize.Width}/{sample.DesiredSize.Width}）");
            }
        }
        await Wait(() => ((TextBlock)FirstLine()!.Children[8]).RenderSize.Width > 0);
        CheckNumericColumns(enlarged);
        await Scale(source.TextScaleFactor);
        CheckNumericColumns(source.TextScaleFactor);

        await InvokeAsync(() => back);
        await Wait(() => pane.Visibility == Visibility.Collapsed && Cell() is { } target &&
            ReferenceEquals(FocusManager.GetFocusedElement(root.XamlRoot), target) &&
            Math.Abs(scroll.HorizontalOffset - x) <= 1 && Math.Abs(scroll.VerticalOffset - y) <= 1);
        Check(summaryReads == 1 && breakdownReads.Count == 4 && ReferenceEquals(table, model.Table) && year.Text == "20",
            "戻ると親GETなしで元の表・未確定年と選択セルへのフォーカス・縦横位置が戻る");
    }
}
