using System.Net;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Monetail.WinUI.Views.Reports;

namespace Monetail.WinUI.Smoke;

public partial class App
{
    private async Task CheckCashFlowBreakdown(FrameworkElement root, ReportsPage page, SyntheticConnection fixture,
        List<Dictionary<string, string>> summaryReads, Guid owner)
    {
        var summary = fixture.CashFlowHandler!;
        var queries = new List<Dictionary<string, string>>();
        var expire = false;
        fixture.CashFlowHandler = (request, token) =>
        {
            if (!request.RequestUri!.AbsolutePath.EndsWith("/breakdown", StringComparison.Ordinal))
                return summary(request, token);
            queries.Add(TransferQueryValues(request.RequestUri));
            if (expire)
            {
                fixture.RejectAuthentication = true;
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized));
            }
            return Task.FromResult(PaymentServer.Json(new { rows = Array.Empty<object>(), nextCursor = (string?)null }));
        };

        var year = (TextBox)page.FindName("ReportYear");
        var table = (Grid)page.FindName("AnnualTable");
        var scroll = (ScrollViewer)page.FindName("ReportScroll");
        var back = (Button)page.FindName("BreakdownBack");
        var details = (CheckBox)page.FindName("BreakdownDetails");
        var model = page.ViewModel!;
        var count = summaryReads.Count;
        var original = model.Report;
        var cells = table.Children.OfType<ContentControl>().ToArray();
        Check(cells.Length == 39 && cells.All(c => c.IsTabStop), "収支3行の全月と年計をキーボードで開ける");
        var expense = cells.Single(c => AutomationProperties.GetName(c) == "12月 支出 0");
        await FocusTransferControl(expense);
        await PressReceiptKey(0x0D);
        await Wait(() => model.Breakdown is { IsEmpty: true } && ReferenceEquals(FocusManager.GetFocusedElement(root.XamlRoot), back));
        var q = queries.Single();
        Check(q.Count == 4 && q["year"] == "9997" && q["ownerPersonId"] == owner.ToString("D") &&
            q["month"] == "12" && q["kind"] == "expense", "0円の支出セルから確定年・月・支払者・支出だけを送る");
        await InvokeAsync(() => back);
        await Wait(() => ReferenceEquals(FocusManager.GetFocusedElement(root.XamlRoot), expense));
        Check(ReferenceEquals(original, model.Report) && summaryReads.Count == count && year.Text == "20",
            "収支内訳から親表のGETなしで元セルへ戻り、未確定年も保持する");

        var net = cells.Single(c => AutomationProperties.GetName(c) == "年計 差引 —");
        scroll.ChangeView(scroll.ScrollableWidth, null, null, true);
        await Wait(() => scroll.HorizontalOffset > 0);
        await FocusTransferControl(net);
        var x = scroll.HorizontalOffset;
        await PressReceiptKey(0x0D);
        await Wait(() => model.Breakdown is { IsEmpty: true } && details.IsLoaded);
        Check(queries.Count == 2 && queries[1]["kind"] == "net" && !queries[1].ContainsKey("month"),
            "算出不能の差引年計からも月を限定せずに内訳を表示する");
        expire = true;
        await FocusTransferControl(details);
        await PressReceiptKey(0x20);
        await Wait(() => Visible(root, "LoginPage") && Equals(TransferRuntime("busy"), false));
        var last = queries.Count;
        expire = fixture.RejectSession = fixture.RejectAuthentication = false;
        fixture.CompleteLogin = true;
        await InvokeAsync(() => Find<Button>(root, "LoginButton"));
        await Wait(() => page.ViewModel?.Breakdown is { IsEmpty: true, Details: true } &&
            ReferenceEquals(FocusManager.GetFocusedElement(root.XamlRoot), details));
        q = queries[^1];
        Check(queries.Count == last + 1 && q.Count == 4 && q["kind"] == "net" && q["details"] == "true" &&
            q["ownerPersonId"] == owner.ToString("D") && q["year"] == "9997" && year.Text == "20" &&
            ((TextBlock)page.FindName("BreakdownAmountLabel")).Text == "明細参考額",
            "同一本人での認証復帰は元の差引年計・支払者の明細内訳を先頭から再取得し、下書き年で検索しない");
        var restored = page.ViewModel!.Report;
        count = summaryReads.Count;
        await InvokeAsync(() => back);
        await Wait(() => ReferenceEquals(FocusManager.GetFocusedElement(root.XamlRoot), net) && Math.Abs(scroll.HorizontalOffset - x) <= 1);
        Check(summaryReads.Count == count && ReferenceEquals(restored, page.ViewModel.Report) && year.Text == "20",
            "認証復帰後も差引年計のセルと横スクロール位置へ戻り、親表を再取得しない");
        fixture.CashFlowHandler = summary;
    }
}
