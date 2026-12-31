using System.ComponentModel;
using System.Globalization;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Monetail.Windows.Presentation.Reports;
using Monetail.Windows.Presentation.Workspace;
using Monetail.WinUI.Input;
using Windows.System;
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

    internal async Task OpenAsync(CashFlowViewModel model)
    {
        Release();
        ViewModel = model;
        model.PropertyChanged += ModelChanged;
        Bindings.Update();
        Render();
        await model.LoadAsync();
    }

    internal void Release()
    {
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
