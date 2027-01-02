using System.Globalization;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Data;
using Monetail.Windows.Client.Transport;
using Monetail.Windows.Presentation.Reports;
using VirtualKey = Windows.System.VirtualKey;

namespace Monetail.WinUI.Views.Reports;

public sealed partial class ReportsPage
{
    private sealed record CellOrigin(ReportTableRow? Row, CashFlowBreakdownKind? CashFlow, int Column, double X, double Y);
    private CellOrigin? origin;
    // 認証退避には集計額・行・カーソルを含めない。画面の条件が補正された場合は元表に戻す。
    private sealed record BreakdownPosition(Guid? CategoryId, CashFlowBreakdownKind? CashFlow, int Column, bool Details, int Year, Guid? Owner,
        bool FocusMode, double X, double Y);
    private BreakdownPosition? CaptureBreakdown(ReportsViewModel model, Control? focus) =>
        origin is { } cell && model.Breakdown is { } detail
            ? new(cell.Row?.CategoryId, cell.CashFlow, cell.Column, detail.Details, model.AppliedYear, model.OwnerPersonId,
                ReferenceEquals(focus, BreakdownDetails), cell.X, cell.Y) : null;

    private async Task RestoreBreakdownAsync(ReportsViewModel model, ReportFilters filters, BreakdownPosition saved)
    {
        if (model.AppliedYear != saved.Year || model.OwnerPersonId != saved.Owner || model.Filters.Kind != filters.Kind)
            return;
        ReportTableRow? row = null;
        if (saved.CashFlow is not null)
        {
            if (filters.Kind != ReportKind.CashFlow || model.Report is null)
                return;
        }
        else
        {
            if (filters.Kind != ReportKind.Categories || model.Filters.OnePerson != filters.OnePerson ||
                model.Filters.ExactMatch != filters.ExactMatch || !model.Filters.People.SetEquals(filters.People))
                return;
            row = model.Table?.Rows.SingleOrDefault(item => item.CategoryId == saved.CategoryId);
            if (row is null)
                return;
        }
        var load = OpenBreakdownAsync(model, new(row, saved.CashFlow, saved.Column, saved.X, saved.Y), saved.Details);
        BreakdownAmountLabel.Text = saved.Details ? "明細参考額" : "科目参考額";
        if (saved.FocusMode)
            BreakdownDetails.Focus(FocusState.Programmatic);
        await load;
    }

    private static ContentControl BreakdownCell(TextBlock text, Func<Task> open)
    {
        var cell = new ContentControl
        {
            Content = text, Width = text.Width, Height = text.Height,
            IsTabStop = true, UseSystemFocusVisuals = true, HorizontalContentAlignment = HorizontalAlignment.Stretch
        };
        AutomationProperties.SetHelpText(cell, "ダブルクリックまたはEnterで内訳を表示します。");
        cell.DoubleTapped += async (_, args) =>
        {
            args.Handled = true;
            await open();
        };
        cell.KeyDown += async (_, args) =>
        {
            if (args.Key != VirtualKey.Enter || Down(VirtualKey.Control) || Down(VirtualKey.Menu) || Down(VirtualKey.Shift))
                return;
            args.Handled = true;
            await open();
        };
        return cell;
    }

    private Task ShowBreakdownAsync(ReportTableRow? row, CashFlowBreakdownKind? kind, int column) =>
        ViewModel is { Breakdown: null } model
            ? OpenBreakdownAsync(model, new(row, kind, column, TableScroll.HorizontalOffset, TableScroll.VerticalOffset), false)
            : Task.CompletedTask;

    private Task OpenBreakdownAsync(ReportsViewModel model, CellOrigin cell, bool details)
    {
        origin = cell;
        return cell.CashFlow is { } kind
            ? model.OpenCashFlowBreakdownAsync(kind, cell.Column, details)
            : model.OpenBreakdownAsync(cell.Row!, cell.Column, details);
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
        if (IsLoaded)
            AttachTableScale();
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
        if (ViewModel?.Filters.Kind == ReportKind.CashFlow)
            DetachTableScale();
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
        var table = model.Table;
        var report = model.Report;
        if (table is null && report is null)
        {
            // 確認中に元表を破棄した場合だけ、権限を確認して確定条件から取り直す。
            await model.LoadAsync();
            return;
        }
        if (saved is null)
            return;
        var scroll = TableScroll;
        // 親表のVMと表示内容を保ったまま、クリックまたはEnterで開いたセルに戻す。
        DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
        {
            if (!IsLoaded || ViewModel != model || !ReferenceEquals(model.Table, table) ||
                !ReferenceEquals(model.Report, report) || model.Breakdown is not null)
                return;
            scroll.UpdateLayout();
            scroll.ChangeView(saved.X, saved.Y, null, true);
            scroll.UpdateLayout();
            Control? cell = null;
            if (saved.CashFlow is { } kind && report is not null)
                cell = amounts[(int)kind, saved.Column];
            else if (saved.Row is { } row && table is not null)
            {
                var index = Array.IndexOf(table.Rows, row);
                if (index >= 0 && AmountTable.GetOrCreateElement(index) is StackPanel line)
                    cell = line.Children[saved.Column] as Control;
            }
            if (cell is not null)
            {
                cell.Focus(FocusState.Programmatic);
                scroll.ChangeView(saved.X, saved.Y, null, true);
            }
        });
    }
}
