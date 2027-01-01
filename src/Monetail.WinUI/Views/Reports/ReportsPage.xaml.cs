using System.ComponentModel;
using System.Globalization;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Monetail.Windows.Presentation.Reports;
using Monetail.Windows.Presentation.Workspace;
using Monetail.WinUI.Input;
using VirtualKey = Windows.System.VirtualKey;
using Windows.UI.Core;
using Windows.UI.ViewManagement;

namespace Monetail.WinUI.Views.Reports;

public sealed partial class ReportsPage : Page
{
    private readonly FormKeyboard keyboard;
    private static readonly string[] Labels = ["収入", "支出", "差引"];
    private readonly TextBlock[,] amounts = new TextBlock[3, 13];
    private UISettings? uiSettings;
    private bool rendering;
    public ReportsViewModel? ViewModel { get; private set; }
    internal event Action<Exception>? ReadFailed;

    public ReportsPage()
    {
        InitializeComponent();
        Loaded += (_, _) =>
        {
            if (CategoryTable.ItemsSource is not null)
                AttachCategoryScale();
        };
        Unloaded += (_, _) => DetachCategoryScale();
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
                if (col == 0) text.Text = row == 0 ? "単位：円" : Labels[row - 1];
                else if (row == 0) text.Text = ColumnLabel(col);
                else amounts[row - 1, col - 1] = text;
                Grid.SetColumn(text, col);
                Grid.SetRow(text, row);
                AnnualTable.Children.Add(text);
            }
        }
    }

    private static string ColumnLabel(int column) => column == 13 ? "年計" : $"{column}月";

    // 同一のPageを認証中だけ保持する。古い通信・表ではなく未確定入力と表示位置だけを退避する。
    private sealed record Position(ReportFilters Filters, string Year, Control? Focus, Guid? Person, int Start, int Length, double X, double Y);
    internal ReportFilters SavedFilters => position?.Filters ?? ReportFilters.Initial;
    private ScrollViewer TableScroll => ViewModel?.Filters.Categories == true ? CategoryScroll : ReportScroll;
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
            if (model.CategoryRows is not null || model.Report is not null)
                lastOffset = (TableScroll.HorizontalOffset, TableScroll.VerticalOffset);
            position = new(model.Filters, model.YearText, ancestor is null || person.HasValue ? null : focus, person,
                ReportYear.SelectionStart, ReportYear.SelectionLength, lastOffset.X, lastOffset.Y);
        }
        DetachModel();
    }

    internal async Task OpenAsync(ReportsViewModel model)
    {
        DetachModel();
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
        if (position is not { } saved || model.IsLoading || model.Report is null && model.CategoryRows is null)
            return;
        var rows = model.CategoryRows;
        var report = model.Report;
        DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
        {
            if (!IsLoaded || ViewModel != model || !ReferenceEquals(position, saved) ||
                model.CategoryRows != rows || model.Report != report)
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
        RenderCategories(null);
        AnnualTable.Visibility = Visibility.Collapsed;
        foreach (var cell in amounts)
        {
            cell.Text = "";
            AutomationProperties.SetName(cell, "");
        }
    }

    private void ModelChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (sender is not ReportsViewModel model || !ReferenceEquals(model, ViewModel)) return;
        // 取得中は表を隠す。401の通知より先にスクロール範囲が消えるため、直前の位置を残す。
        if (args.PropertyName == nameof(model.CategoryRows) && model.CategoryRows is null && model.Filters.Categories ||
            args.PropertyName == nameof(model.Report) && model.Report is null && !model.Filters.Categories)
            lastOffset = (TableScroll.HorizontalOffset, TableScroll.VerticalOffset);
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
                ReportSelector.SelectedItem = ReportSelector.Items[filters.Categories ? 0 : 1];
                CategoryFilters.Visibility = filters.Categories ? Visibility.Visible : Visibility.Collapsed;
                ReportScroll.Visibility = filters.Categories ? Visibility.Collapsed : Visibility.Visible;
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
        if (property is null or nameof(model.CategoryRows))
            RenderCategories(model.CategoryRows);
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
                    var text = amounts[row, column];
                    text.Text = amount?.ToString("N0", CultureInfo.CurrentCulture) ?? "—";
                    AutomationProperties.SetName(text, $"{ColumnLabel(column + 1)} {Labels[row]} {text.Text}");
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
        await model.SelectReportAsync(sender.SelectedItem == sender.Items[0]);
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

    private void RenderCategories(CategoryAmountRow[]? rows)
    {
        DetachCategoryScale();
        CategoryTable.ItemsSource = null;
        CategoryLabels.Children.Clear();
        ColumnLabels.Children.Clear();
        CategoryScroll.Visibility = rows is null ? Visibility.Collapsed : Visibility.Visible;
        if (rows is null)
            return;

        foreach (var row in rows)
        {
            var label = new TextBlock { Text = row.Name, TextTrimming = TextTrimming.CharacterEllipsis };
            ToolTipService.SetToolTip(label, row.Name);
            CategoryLabels.Children.Add(label);
        }
        for (var column = 1; column <= 13; column++)
            ColumnLabels.Children.Add(new TextBlock { Text = ColumnLabel(column), TextAlignment = TextAlignment.Right });
        if (IsLoaded)
            AttachCategoryScale();
        else
            SizeCategoryTable(new UISettings().TextScaleFactor);
        CategoryTable.ItemsSource = rows;
    }

    private void AttachCategoryScale()
    {
        if (uiSettings is not null)
            return;
        uiSettings = new UISettings();
        uiSettings.TextScaleFactorChanged += TextScaleChanged;
        SizeCategoryTable(uiSettings.TextScaleFactor);
    }

    private void DetachCategoryScale()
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
            var x = CategoryScroll.HorizontalOffset;
            var y = CategoryScroll.VerticalOffset;
            SizeCategoryTable(readScale());
            CategoryScroll.UpdateLayout();
            if (CategoryScroll.HorizontalOffset != x || CategoryScroll.VerticalOffset != y)
                CategoryScroll.ChangeView(x, y, null, true);
        });
    }

    private void SizeCategoryTable(double scale)
    {
        // 計測用だけ倍率を明示する。表示中の文字はWinUIの自動拡大に任せる。
        var sample = new TextBlock { Text = long.MinValue.ToString("N0", CultureInfo.CurrentCulture), IsTextScaleFactorEnabled = false };
        sample.FontSize *= scale;
        sample.Measure(new global::Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
        var height = Math.Ceiling(sample.DesiredSize.Height) + 12;
        var width = Math.Ceiling(sample.DesiredSize.Width) + 16;
        ((TextBlock)CategoryScroll.TopLeftHeader).Width = CategoryLabels.Width = Math.Ceiling(160 * scale);
        foreach (TextBlock header in ColumnLabels.Children)
            header.Width = width;
        for (var i = 0; i < CategoryLabels.Children.Count; i++)
        {
            ((TextBlock)CategoryLabels.Children[i]).Height = height;
            // 未生成の行はPrepareAmountsで更新済みの見出し寸法を使う。
            if (CategoryTable.ItemsSource is not null && CategoryTable.TryGetElement(i) is StackPanel line)
            {
                foreach (TextBlock cell in line.Children)
                {
                    cell.Width = width;
                    cell.Height = height;
                }
            }
        }
    }

    private void PrepareAmounts(ItemsRepeater sender, ItemsRepeaterElementPreparedEventArgs args)
    {
        if (ViewModel?.CategoryRows is not { } rows)
            return;
        var row = rows[args.Index];
        var line = (StackPanel)args.Element;
        line.Children.Clear();
        var height = ((TextBlock)CategoryLabels.Children[args.Index]).Height;
        for (var column = 0; column < 13; column++)
        {
            var value = column == 12 ? row.Annual : row.Months[column];
            var text = new TextBlock
            {
                Text = value?.ToString("N0", CultureInfo.CurrentCulture) ?? "—",
                Height = height,
                Width = ((TextBlock)ColumnLabels.Children[column]).Width,
                TextAlignment = TextAlignment.Right
            };
            AutomationProperties.SetName(text, $"{row.Name} {ColumnLabel(column + 1)} {text.Text}");
            line.Children.Add(text);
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
