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

namespace Monetail.WinUI.Views.Reports;

public sealed partial class CashFlowPage : Page
{
    private readonly FormKeyboard keyboard;
    private static readonly string[] Labels = ["収入", "支出", "差引"];
    private readonly TextBlock[,] amounts = new TextBlock[3, 13];
    private bool rendering;
    public CashFlowViewModel? ViewModel { get; private set; }
    internal event Action<Exception>? ReadFailed;

    public CashFlowPage()
    {
        InitializeComponent();
        ReportSelector.SelectedItem = ReportSelector.Items[1];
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
    private sealed record Position(string Year, Control? Focus, int Start, int Length, double X, double Y);
    private Position? position;
    private Action? cancelCaretScroll;

    internal void SuspendForAuthentication()
    {
        if (position is null && ViewModel is { } model)
        {
            var focus = XamlRoot is { } root ? FocusManager.GetFocusedElement(root) as Control : null;
            DependencyObject? ancestor = focus;
            while (ancestor is not null && ancestor != this) ancestor = VisualTreeHelper.GetParent(ancestor);
            position = new(model.YearText, ancestor is null ? null : focus, ReportYear.SelectionStart,
                ReportYear.SelectionLength, ReportScroll.HorizontalOffset, ReportScroll.VerticalOffset);
        }
        DetachModel();
    }

    internal async Task OpenAsync(CashFlowViewModel model)
    {
        DetachModel();
        var saved = position;
        if (saved is not null) model.YearText = saved.Year;
        ViewModel = model;
        model.PropertyChanged += ModelChanged;
        Bindings.Update();
        Render();
        await model.LoadAsync();
        if (saved is not null && ViewModel == model)
            DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
            {
                if (!IsLoaded || ViewModel != model || position != saved) return;
                position = null;
                ReportScroll.UpdateLayout();
                if (saved.Focus is { IsEnabled: true, IsLoaded: true, IsTabStop: true, Visibility: Visibility.Visible } control)
                    control.Focus(FocusState.Programmatic);
                var start = Math.Min(saved.Start, ReportYear.Text.Length);
                ReportYear.Select(start, Math.Min(saved.Length, ReportYear.Text.Length - start));
                if (ReferenceEquals(saved.Focus, ReportYear))
                    cancelCaretScroll = RecoveryCaretScroll.SuppressNext(ReportYear);
                ReportScroll.ChangeView(saved.X, saved.Y, null, true);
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
        ReportOwner.ItemsSource = null;
        AnnualTable.Visibility = Visibility.Collapsed;
        foreach (var cell in amounts)
        {
            cell.Text = "";
            AutomationProperties.SetName(cell, "");
        }
    }

    private void ModelChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (sender is not CashFlowViewModel model || !ReferenceEquals(model, ViewModel)) return;
        Render(args.PropertyName);
        if (args.PropertyName == nameof(model.Failure) && model.Failure is { } error)
            ReadFailed?.Invoke(error);
    }

    private void Render(string? property = null)
    {
        if (ViewModel is not { } model) return;
        if (property is null or nameof(model.Owners) or nameof(model.OwnerPersonId))
        {
            rendering = true;
            try
            {
                ReportOwner.ItemsSource = model.Owners;
                ReportOwner.SelectedItem = model.Owners.FirstOrDefault(person => person.Id == model.OwnerPersonId);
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

    private static bool Down(VirtualKey key) => InputKeyboardSource.GetKeyStateForCurrentThread(key).HasFlag(CoreVirtualKeyStates.Down);
    private async void YearKeyDown(object sender, KeyRoutedEventArgs args)
    {
        if (args.Key != VirtualKey.Enter || keyboard.IsComposing || Down(VirtualKey.Control) ||
            Down(VirtualKey.Shift) || Down(VirtualKey.Menu) || ViewModel is not { } model) return;
        args.Handled = true;
        await model.ApplyYearAsync();
    }

    private async void MoveYear(object sender, RoutedEventArgs args)
    {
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
            await model.SelectOwnerAsync(choice.Id);
    }
}
