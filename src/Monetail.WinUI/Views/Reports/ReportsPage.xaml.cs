using System.ComponentModel;
using System.Globalization;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Monetail.Windows.Client.Transport;
using Monetail.Windows.Presentation.Reports;
using Monetail.Windows.Presentation.Workspace;
using Monetail.WinUI.Input;
using Monetail.WinUI.Views.Workspace;
using VirtualKey = Windows.System.VirtualKey;
using Windows.UI.Core;
using Windows.UI.ViewManagement;

namespace Monetail.WinUI.Views.Reports;

public sealed partial class ReportsPage : Page
{
    private readonly FormKeyboard keyboard;
    private static readonly string[] Labels = ["収入", "支出", "差引"];
    private readonly ContentControl[,] amounts = new ContentControl[3, 13];
    private UISettings? uiSettings;
    private HomeLayoutSettings? layout;
    private double preferredNameWidth = HomeLayoutSettings.DefaultReportNameWidth;
    private double tableScale = 1;
    private double minNameWidth, amountColumnWidth;
    private bool rendering;
    public ReportsViewModel? ViewModel { get; private set; }
    internal event Action<Exception>? ReadFailed;

    public ReportsPage()
    {
        InitializeComponent();
        ReportNameBoundary.SetDirection(false);
        ReportNameBoundary.ValueChanged += (_, args) => SetNameWidth(AmountScroll.ActualWidth * args.NewValue);
        ReportNameBoundary.Committed += SaveNameWidth;
        Loaded += (_, _) =>
        {
            if (AmountTable.ItemsSource is not null || ViewModel?.Breakdown is not null)
                AttachTableScale();
        };
        Unloaded += (_, _) => DetachTableScale();
        ReportSelector.SelectedItem = ReportSelector.Items[0];
        ReportSelector.SelectionChanged += SwitchReport;
        keyboard = new FormKeyboard(Filters, null, null, ReportYear);
        // 3行×13列の固定表。標準TextBlockが文字倍率に合わせて伸び、狭い場合は外側でスクロールする。
        for (var row = 0; row <= Labels.Length; row++)
            AnnualTable.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        for (var col = 0; col <= 13; col++)
        {
            AnnualTable.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            for (var row = 0; row <= Labels.Length; row++)
            {
                var text = new TextBlock { TextAlignment = col == 0 ? TextAlignment.Left : TextAlignment.Right };
                FrameworkElement element = text;
                if (col == 0) text.Text = row == 0 ? "単位：円" : Labels[row - 1];
                else if (row == 0) text.Text = ColumnLabel(col);
                else
                {
                    var kind = (CashFlowBreakdownKind)(row - 1);
                    var column = col - 1;
                    element = amounts[row - 1, column] = BreakdownCell(text, () => ShowBreakdownAsync(null, kind, column));
                }
                Grid.SetColumn(element, col);
                Grid.SetRow(element, row);
                AnnualTable.Children.Add(element);
            }
        }
    }

    private static string ColumnLabel(int column) => column == 13 ? "年計" : $"{column}月";

    // 同一のPageを認証中だけ保持する。古い通信・表ではなく未確定入力と表示位置だけを退避する。
    private sealed record Position(ReportFilters Filters, string Year, Control? Focus, Guid? Person, int Start, int Length, double X, double Y, BreakdownPosition? Breakdown);
    internal ReportFilters SavedFilters => position?.Filters ?? ReportFilters.Initial;
    private ScrollViewer TableScroll => ViewModel?.Filters.Kind == ReportKind.CashFlow ? ReportScroll : AmountScroll;
    private Position? position;
    private (double X, double Y) lastOffset;
    private Action? cancelCaretScroll;

    internal void SuspendForAuthentication()
    {
        if (position is null && ViewModel is { } model)
        {
            var focus = XamlRoot is { } root ? FocusManager.GetFocusedElement(root) as Control : null;
            DependencyObject? ancestor = focus;
            while (ancestor is not null && ancestor != this) ancestor = VisualTreeHelper.GetParent(ancestor);
            var person = (focus?.DataContext as RecordFilterChoice)?.Id;
            if (model.Table is not null || model.Report is not null)
                lastOffset = (TableScroll.HorizontalOffset, TableScroll.VerticalOffset);
            var breakdown = CaptureBreakdown(model, focus);
            position = new(model.Filters, model.YearText, ancestor is null || person.HasValue || breakdown is not null ? null : focus, person,
                ReportYear.SelectionStart, ReportYear.SelectionLength, breakdown?.X ?? lastOffset.X, breakdown?.Y ?? lastOffset.Y, breakdown);
        }
        DetachModel();
    }

    internal async Task OpenAsync(ReportsViewModel model, HomeLayoutSettings settings)
    {
        DetachModel();
        layout = settings;
        preferredNameWidth = settings.ReportNameWidth;
        settings.Changed += ReadNameWidth;
        var saved = position;
        if (saved is not null) model.YearText = saved.Year;
        ViewModel = model;
        model.PropertyChanged += ModelChanged;
        Bindings.Update();
        Render();
        await model.LoadAsync();
    }

    private void RestorePosition(ReportsViewModel model)
    {
        if (position is not { } saved || model.IsLoading || model.Report is null && model.Table is null)
            return;
        var rows = model.Table;
        var report = model.Report;
        DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, async () =>
        {
            if (!IsLoaded || ViewModel != model || !ReferenceEquals(position, saved) ||
                model.Table != rows || model.Report != report)
                return;
            var scroll = TableScroll;
            scroll.UpdateLayout();
            var target = saved.Focus;
            if (saved.Person is Guid id && model.Owners.FirstOrDefault(c => c.Id == id) is { } person)
            {
                DetailPeople.ScrollIntoView(person);
                DetailPeople.UpdateLayout();
                target = DetailPeople.ContainerFromItem(person) as Control;
            }
            if (target is { IsEnabled: true, IsLoaded: true, IsTabStop: true, Visibility: Visibility.Visible })
                target.Focus(FocusState.Programmatic);
            var start = Math.Min(saved.Start, ReportYear.Text.Length);
            ReportYear.Select(start, Math.Min(saved.Length, ReportYear.Text.Length - start));
            if (ReferenceEquals(saved.Focus, ReportYear))
                cancelCaretScroll = RecoveryCaretScroll.SuppressNext(ReportYear);
            scroll.ChangeView(saved.X, saved.Y, null, true);
            position = null;
            if (saved.Breakdown is { } detail)
                await RestoreBreakdownAsync(model, saved.Filters, detail);
        });
    }

    internal void Release()
    {
        position = null;
        DetachModel();
    }

    private void DetachModel()
    {
        cancelCaretScroll?.Invoke();
        cancelCaretScroll = null;
        HideBreakdown();
        var old = ViewModel;
        ViewModel = null;
        if (old is not null)
        {
            old.PropertyChanged -= ModelChanged;
            old.Dispose();
        }
        Bindings.StopTracking();
        DetailPeople.ItemsSource = null;
        ReportOwner.ItemsSource = null;
        RenderAmountTable(null);
        if (layout is not null)
            layout.Changed -= ReadNameWidth;
        layout = null;
        ReportLayoutError.IsOpen = false;
        AnnualTable.Visibility = Visibility.Collapsed;
        foreach (var cell in amounts)
        {
            ((TextBlock)cell.Content).Text = "";
            AutomationProperties.SetName(cell, "");
        }
    }

    private void ModelChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (sender is not ReportsViewModel model || !ReferenceEquals(model, ViewModel)) return;
        // 取得中は表を隠す。401の通知より先にスクロール範囲が消えるため、直前の位置を残す。
        if (args.PropertyName == nameof(model.Table) && model.Table is null && model.Filters.Kind != ReportKind.CashFlow ||
            args.PropertyName == nameof(model.Report) && model.Report is null && model.Filters.Kind == ReportKind.CashFlow)
            lastOffset = (TableScroll.HorizontalOffset, TableScroll.VerticalOffset);
        if (args.PropertyName == nameof(model.Breakdown))
            RenderBreakdown(model);
        Render(args.PropertyName);
        if (args.PropertyName == nameof(model.IsLoading) && !model.IsLoading)
            RestorePosition(model);
        if (args.PropertyName == nameof(model.Failure) && model.Failure is { } error)
            ReadFailed?.Invoke(error);
    }

    private void Render(string? property = null)
    {
        if (ViewModel is not { } model) return;
        if (property is null or nameof(model.Filters) or nameof(model.Owners) or nameof(model.OwnerPersonId))
        {
            rendering = true;
            try
            {
                var filters = model.Filters;
                ReportSelector.SelectedItem = ReportSelector.Items[(int)filters.Kind];
                CategoryFilters.Visibility = filters.Kind == ReportKind.Categories ? Visibility.Visible : Visibility.Collapsed;
                ReportScroll.Visibility = filters.Kind == ReportKind.CashFlow ? Visibility.Visible : Visibility.Collapsed;
                BalanceFilters.Visibility = filters.Kind == ReportKind.Balances ? Visibility.Visible : Visibility.Collapsed;
                Valuation.IsChecked = filters.Valuation;
                if (property is null or nameof(model.Owners))
                {
                    ReportOwner.ItemsSource = model.Owners;
                    DetailPeople.ItemsSource = model.Owners.Skip(1).ToArray();
                    foreach (var person in model.Owners)
                        if (person.Id is Guid id && filters.People.Contains(id))
                            DetailPeople.SelectedItems.Add(person);
                }
                ReportOwner.SelectedItem = model.Owners.FirstOrDefault(person => person.Id == model.OwnerPersonId);
                Partial.IsChecked = !filters.ExactMatch;
                Exact.IsChecked = filters.ExactMatch;
                Share.IsEnabled = filters.CanShare;
                Share.IsChecked = filters.OnePerson;
            }
            finally { rendering = false; }
        }
        if (property is null or nameof(model.AppliedYear))
            AppliedReportYear.Text = $"適用中：{model.AppliedYear:D4}年";
        if (property is null or nameof(model.YearError))
            YearValidation.Visibility = string.IsNullOrEmpty(model.YearError) ? Visibility.Collapsed : Visibility.Visible;
        if (property is null or nameof(model.ErrorText))
        {
            ReadError.Message = model.ErrorText;
            ReadError.IsOpen = !string.IsNullOrEmpty(model.ErrorText);
        }
        if (property is null or nameof(model.Table))
            RenderAmountTable(model.Table);
        if (property is null or nameof(model.Report))
        {
            var report = model.Report;
            AnnualTable.Visibility = report is null ? Visibility.Collapsed : Visibility.Visible;
            if (report is null) return;
            for (var column = 0; column < 13; column++)
            {
                var cell = column == 12 ? report.Annual : report.Months[column];
                for (var row = 0; row < Labels.Length; row++)
                {
                    long? amount = row switch { 0 => cell.Income, 1 => cell.Expense, _ => cell.Net };
                    var target = amounts[row, column];
                    var text = (TextBlock)target.Content;
                    text.Text = amount?.ToString("N0", CultureInfo.CurrentCulture) ?? "—";
                    AutomationProperties.SetName(target, $"{ColumnLabel(column + 1)} {Labels[row]} {text.Text}");
                }
            }
        }
    }

    private async void SwitchReport(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
    {
        if (rendering || ViewModel is not { } model || sender.SelectedItem is null)
            return;
        position = null;
        lastOffset = default;
        await model.SelectReportAsync((ReportKind)sender.Items.IndexOf(sender.SelectedItem));
    }

    private async void ValuationChanged(object sender, RoutedEventArgs args)
    {
        if (!rendering && ViewModel is { } model)
        {
            position = null;
            await model.SetValuationAsync(Valuation.IsChecked == true);
        }
    }

    private Task ApplyDetailsAsync(bool selectionChanged = false)
    {
        if (rendering || ViewModel is not { } model)
            return Task.CompletedTask;
        position = null;
        var selected = selectionChanged
            ? DetailPeople.SelectedItems.Cast<RecordFilterChoice>().Select(p => p.Id!.Value)
            : model.Filters.People;
        return model.FilterDetailsAsync(selected, Exact.IsChecked == true, Share.IsChecked == true);
    }

    private async void PeopleChanged(object sender, SelectionChangedEventArgs args) => await ApplyDetailsAsync(true);
    private async void MatchChanged(object sender, RoutedEventArgs args) => await ApplyDetailsAsync();
    private async void ShareChanged(object sender, RoutedEventArgs args) => await ApplyDetailsAsync();

    private void RenderAmountTable(AnnualReportTable? table)
    {
        if (ViewModel?.Breakdown is null)
            DetachTableScale();
        AmountTable.ItemsSource = null;
        RowLabels.Children.Clear();
        ColumnLabels.Children.Clear();
        AmountScroll.Visibility = table is null ? Visibility.Collapsed : Visibility.Visible;
        ComparisonMonth.Text = "";
        if (table is null)
            return;

        var balance = ViewModel?.Filters.Kind == ReportKind.Balances;
        if (balance)
            ComparisonMonth.Text = table.ComparisonMonth is int month ? $"前年比の比較月：{month}月" : "前年比の比較月：—";
        NameHeading.Text = balance ? "支払方法（円）" : "科目（円）";
        AutomationProperties.SetName(AmountScroll, balance ? "残高集計の年次表" : "科目別集計の年次表");
        foreach (var row in table.Rows)
        {
            var label = RowHeader(row);
            ToolTipService.SetToolTip(label, row.DisplayName);
            RowLabels.Children.Add(label);
        }
        for (var column = 1; column <= 13; column++)
            ColumnLabels.Children.Add(new TextBlock { Text = balance && column == 13 ? "前年比" : ColumnLabel(column), TextAlignment = TextAlignment.Right });
        if (IsLoaded)
            AttachTableScale();
        else
            SizeAmountTable(new UISettings().TextScaleFactor);
        AmountTable.ItemsSource = table.Rows;
    }

    private static FrameworkElement RowHeader(ReportTableRow row)
    {
        static TextBlock Text(string value) => new() { Text = value, TextTrimming = TextTrimming.CharacterEllipsis };
        if (row.OtherOwnerName is not { } owner)
            return Text(row.Name);

        // 1つの見出し内で所有者の接頭辞だけ先に省略し、支払方法名の表示幅を残す。
        var label = new Grid();
        label.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        label.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        label.Children.Add(Text($"（{owner}"));
        var method = Text($"）{row.Name}");
        Grid.SetColumn(method, 1);
        label.Children.Add(method);
        AutomationProperties.SetName(label, row.DisplayName);
        return label;
    }

    private void AttachTableScale()
    {
        if (uiSettings is not null)
            return;
        uiSettings = new UISettings();
        uiSettings.TextScaleFactorChanged += TextScaleChanged;
        SizeAmountTable(uiSettings.TextScaleFactor);
    }

    private void DetachTableScale()
    {
        if (uiSettings is not null)
            uiSettings.TextScaleFactorChanged -= TextScaleChanged;
        uiSettings = null;
    }

    private void TextScaleChanged(UISettings sender, object args) =>
        QueueTextScaleChange(sender, () => sender.TextScaleFactor);

    private void QueueTextScaleChange(UISettings source, Func<double> readScale)
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            if (!ReferenceEquals(uiSettings, source))
                return;
            var x = AmountScroll.HorizontalOffset;
            var y = AmountScroll.VerticalOffset;
            SizeAmountTable(readScale());
            AmountScroll.UpdateLayout();
            if (AmountScroll.HorizontalOffset != x || AmountScroll.VerticalOffset != y)
                AmountScroll.ChangeView(x, y, null, true);
        });
    }

    private void SizeAmountTable(double scale)
    {
        // 計測用だけ倍率を明示する。表示中の文字はWinUIの自動拡大に任せる。
        var widest = long.MinValue.ToString("N0", CultureInfo.CurrentCulture);
        if (ViewModel?.Filters.Kind == ReportKind.Balances)
            widest += "（推算・繰越含む）";
        var sample = new TextBlock { Text = widest, IsTextScaleFactorEnabled = false };
        sample.FontSize *= scale;
        sample.Measure(new global::Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
        var height = Math.Ceiling(sample.DesiredSize.Height) + 12;
        var width = Math.Ceiling(sample.DesiredSize.Width) + 16;
        // 仮想化中の未生成行にも、固定見出しと同じ行高・金額13列の実幅を知らせる。
        AmountRowsLayout.MinItemHeight = height;
        AmountRowsLayout.MinItemWidth = width * ColumnLabels.Children.Count;
        tableScale = scale;
        amountColumnWidth = width;
        sample.Text = NameHeading.Text;
        sample.Measure(new global::Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
        minNameWidth = Math.Ceiling(sample.DesiredSize.Width) + ReportNameBoundary.Width;
        SizeBreakdownColumns(sample, scale);
        MeasureNameWidth();
        foreach (TextBlock header in ColumnLabels.Children)
            header.Width = width;
        for (var i = 0; i < RowLabels.Children.Count; i++)
        {
            var label = (FrameworkElement)RowLabels.Children[i];
            label.Height = height;
            // 未生成の行はPrepareAmountsで更新済みの見出し寸法を使う。
            if (AmountTable.ItemsSource is not null && AmountTable.TryGetElement(i) is StackPanel line)
            {
                foreach (FrameworkElement cell in line.Children)
                {
                    cell.Width = width;
                    cell.Height = height;
                    if (cell is ContentControl { Content: TextBlock content })
                    {
                        content.Width = width;
                        content.Height = height;
                    }
                }
            }
        }
    }

    private void AmountScrollSizeChanged(object sender, SizeChangedEventArgs args)
    {
        if (args.PreviousSize.Width != args.NewSize.Width)
            MeasureNameWidth();
    }

    private void MeasureNameWidth()
    {
        var available = AmountScroll.ActualWidth;
        if (available <= 0 || amountColumnWidth <= 0 || AmountScroll.Visibility != Visibility.Visible)
            return;
        // 窓や文字倍率が変わっただけでは希望幅を保存し直さない。金額1列分は表示できるようにする。
        ReportNameBoundary.MeasureRange(available, minNameWidth, amountColumnWidth, preferredNameWidth * tableScale / available);
        SetNameWidth(available * ReportNameBoundary.Value);
    }

    private void SetNameWidth(double width)
    {
        NameHeader.Width = RowLabels.Width = width;
        // Auto列の測定は無限幅のため、列だけでなく接頭辞のTextBlock自体を有限幅で測る。
        foreach (var names in RowLabels.Children.OfType<Grid>())
            ((TextBlock)names.Children[0]).MaxWidth = width / 2;
    }

    private void ReadNameWidth()
    {
        if (layout is null)
            return;
        preferredNameWidth = layout.ReportNameWidth;
        MeasureNameWidth();
    }

    private void SaveNameWidth(double ratio)
    {
        if (layout is null || AmountScroll.ActualWidth <= 0 || AmountScroll.Visibility != Visibility.Visible)
            return;
        preferredNameWidth = AmountScroll.ActualWidth * ratio / tableScale;
        try
        {
            layout.SetReportNameWidth(preferredNameWidth);
            ReportLayoutError.IsOpen = false;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            ReportLayoutError.IsOpen = true;
        }
    }

    private void PrepareAmounts(ItemsRepeater sender, ItemsRepeaterElementPreparedEventArgs args)
    {
        if (ViewModel?.Table is not { } table)
            return;
        var row = table.Rows[args.Index];
        var line = (StackPanel)args.Element;
        line.Children.Clear();
        var height = ((FrameworkElement)RowLabels.Children[args.Index]).Height;
        for (var column = 0; column < 13; column++)
        {
            var header = (TextBlock)ColumnLabels.Children[column];
            var text = new TextBlock
            {
                Text = row.Cells[column],
                Height = height,
                Width = header.Width,
                TextAlignment = TextAlignment.Right
            };
            var name = $"{row.DisplayName} {header.Text} {text.Text}";
            var index = column;
            FrameworkElement cell = ViewModel.Filters.Kind == ReportKind.Categories
                ? BreakdownCell(text, () => ShowBreakdownAsync(row, null, index)) : text;
            AutomationProperties.SetName(cell, name);
            line.Children.Add(cell);
        }
    }

    private static bool Down(VirtualKey key) => InputKeyboardSource.GetKeyStateForCurrentThread(key).HasFlag(CoreVirtualKeyStates.Down);
    private async void YearKeyDown(object sender, KeyRoutedEventArgs args)
    {
        if (args.Key != VirtualKey.Enter || keyboard.IsComposing || Down(VirtualKey.Control) ||
            Down(VirtualKey.Shift) || Down(VirtualKey.Menu) || ViewModel is not { } model) return;
        args.Handled = true;
        position = null;
        await model.ApplyYearAsync();
    }

    private async void MoveYear(object sender, RoutedEventArgs args)
    {
        position = null;
        if (ViewModel is { } model)
            await model.MoveYearAsync(ReferenceEquals(sender, PreviousYear) ? -1 : 1);
    }

    private async void RetryRead(object sender, RoutedEventArgs args)
    {
        if (ViewModel is { } model) await model.LoadAsync();
    }

    private async void OwnerChanged(object sender, SelectionChangedEventArgs args)
    {
        if (!rendering && ReportOwner.SelectedItem is RecordFilterChoice choice && ViewModel is { } model &&
            model.OwnerPersonId != choice.Id)
        {
            position = null;
            await model.SelectOwnerAsync(choice.Id);
        }
    }
}
