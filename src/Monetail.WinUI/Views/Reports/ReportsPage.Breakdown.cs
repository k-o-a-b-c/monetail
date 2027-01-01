using System.Globalization;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Data;
using Monetail.Windows.Presentation.Reports;
using VirtualKey = Windows.System.VirtualKey;

namespace Monetail.WinUI.Views.Reports;

public sealed partial class ReportsPage
{
    private sealed record CellOrigin(ReportTableRow Row, int Column, double X, double Y);
    private CellOrigin? origin;
    // 認証退避には集計額・行・カーソルを含めない。画面の条件が補正された場合は元表に戻す。
    private sealed record BreakdownPosition(Guid? CategoryId, int Column, bool Details, int Year, Guid? Owner,
        bool FocusMode, double X, double Y);
    private BreakdownPosition? CaptureBreakdown(ReportsViewModel model, Control? focus) =>
        origin is { } cell && model.Breakdown is { } detail
            ? new(cell.Row.CategoryId, cell.Column, detail.Details, model.AppliedYear, model.OwnerPersonId,
                ReferenceEquals(focus, BreakdownDetails), cell.X, cell.Y) : null;

    private async Task RestoreBreakdownAsync(ReportsViewModel model, ReportFilters filters, BreakdownPosition saved)
    {
        if (model.AppliedYear != saved.Year || model.OwnerPersonId != saved.Owner ||
            model.Filters.Kind != ReportKind.Categories || model.Filters.OnePerson != filters.OnePerson ||
            model.Filters.ExactMatch != filters.ExactMatch || !model.Filters.People.SetEquals(filters.People) ||
            model.Table?.Rows.SingleOrDefault(item => item.CategoryId == saved.CategoryId) is not { } row)
            return;
        origin = new(row, saved.Column, saved.X, saved.Y);
        var load = model.OpenBreakdownAsync(row, saved.Column, saved.Details);
        BreakdownAmountLabel.Text = saved.Details ? "明細参考額" : "科目参考額";
        if (saved.FocusMode)
            BreakdownDetails.Focus(FocusState.Programmatic);
        await load;
    }

    private ContentControl BreakdownCell(TextBlock text, ReportTableRow row, int column, string name)
    {
        var cell = new ContentControl
        {
            Content = text, Width = text.Width, Height = text.Height,
            IsTabStop = true, UseSystemFocusVisuals = true, HorizontalContentAlignment = HorizontalAlignment.Stretch
        };
        AutomationProperties.SetName(cell, name);
        AutomationProperties.SetHelpText(cell, "ダブルクリックまたはEnterで内訳を表示します。");
        cell.DoubleTapped += async (_, args) =>
        {
            args.Handled = true;
            await ShowBreakdownAsync(row, column);
        };
        cell.KeyDown += async (_, args) =>
        {
            if (args.Key != VirtualKey.Enter || Down(VirtualKey.Control) || Down(VirtualKey.Menu) || Down(VirtualKey.Shift))
                return;
            args.Handled = true;
            await ShowBreakdownAsync(row, column);
        };
        return cell;
    }

    private async Task ShowBreakdownAsync(ReportTableRow row, int column)
    {
        if (ViewModel is not { Breakdown: null } model)
            return;
        origin = new(row, column, AmountScroll.HorizontalOffset, AmountScroll.VerticalOffset);
        await model.OpenBreakdownAsync(row, column);
    }

    private void BindBreakdownColumnWidths(object sender, RoutedEventArgs args)
    {
        // 仮想化で後から生成される行も、表示中の行も、同じ見出しの実幅を使う。
        var cells = ((StackPanel)sender).Children;
        for (var i = 0; i < cells.Count; i++)
            ((TextBlock)cells[i]).SetBinding(WidthProperty, new Binding
            {
                Source = BreakdownColumns.Children[i], Path = new PropertyPath(nameof(Width)), Mode = BindingMode.OneWay
            });
    }

    private void SizeBreakdownColumns(TextBlock sample, double scale)
    {
        foreach (TextBlock header in BreakdownColumns.Children)
            header.Width = Math.Ceiling(header.MinWidth * scale);
        // 任意長の名称・メモは省略表示可。日時・数量・円額は最大桁でも欠けないようにする。
        Fit(BreakdownDateLabel, "8888/88/88 88:88:88");
        Fit(BreakdownQuantityLabel, int.MaxValue.ToString(CultureInfo.CurrentCulture));
        Fit(BreakdownAmountLabel, long.MinValue.ToString("N0", CultureInfo.CurrentCulture));

        void Fit(TextBlock header, string text)
        {
            sample.Text = text;
            sample.Measure(new global::Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
            header.Width = Math.Max(header.Width, Math.Ceiling(sample.DesiredSize.Width) + 4);
        }
    }

    private void RenderBreakdown(ReportsViewModel model)
    {
        if (model.Breakdown is null)
        {
            HideBreakdown();
            return;
        }
        ReportPane.Visibility = Visibility.Collapsed;
        BreakdownPane.Visibility = Visibility.Visible;
        BreakdownAmountLabel.Text = model.Breakdown.Details ? "明細参考額" : "科目参考額";
        BreakdownBack.Focus(FocusState.Programmatic);
    }

    private void HideBreakdown()
    {
        BreakdownPane.Visibility = Visibility.Collapsed;
        ReportPane.Visibility = Visibility.Visible;
        origin = null;
    }

    private async void BreakdownModeChanged(object sender, RoutedEventArgs args)
    {
        if (ViewModel?.Breakdown is not { } detail)
            return;
        var details = BreakdownDetails.IsChecked == true;
        BreakdownAmountLabel.Text = details ? "明細参考額" : "科目参考額";
        await detail.SetModeAsync(details);
    }

    private async void BackFromBreakdown(object sender, RoutedEventArgs args)
    {
        var saved = origin;
        if (ViewModel is not { Breakdown: not null } model)
            return;
        model.CloseBreakdown();
        if (model.Table is not { } table)
        {
            // 確認中に元表を破棄した場合だけ、権限を確認して確定条件から取り直す。
            await model.LoadAsync();
            return;
        }
        if (saved is null)
            return;
        var index = Array.IndexOf(table.Rows, saved.Row);
        if (index < 0)
            return;
        // 親表のVMと表示内容を保ったまま、クリックまたはEnterで開いたセルに戻す。
        DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
        {
            if (!IsLoaded || ViewModel != model || !ReferenceEquals(model.Table, table) || model.Breakdown is not null)
                return;
            AmountScroll.UpdateLayout();
            AmountScroll.ChangeView(saved.X, saved.Y, null, true);
            AmountScroll.UpdateLayout();
            if (AmountTable.GetOrCreateElement(index) is StackPanel line && line.Children[saved.Column] is Control cell)
            {
                cell.Focus(FocusState.Programmatic);
                AmountScroll.ChangeView(saved.X, saved.Y, null, true);
            }
        });
    }
}
