using System.ComponentModel;
using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Input;
using Windows.UI.Core;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Data;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;
using Monetail.Windows.Presentation.Inspections;
using Windows.System;
using Windows.UI.ViewManagement;

namespace Monetail.WinUI.Views.Inspections;

public sealed partial class InspectionPage : Page
{
    public InspectionViewModel? ViewModel { get; private set; }
    public event Action? ReturnRequested;
    public event Func<Guid?, DateOnly?, Task>? OpenRequested;
    public event Action<Exception>? ReadFailed;
    private UISettings? uiSettings;
    private (Guid? ReceiptId, DateOnly? Date)? retryTarget;
    private bool opening;

    public InspectionPage()
    {
        InitializeComponent();
        foreach (var list in new[] { InspectionList, BalanceInspectionList })
        {
            list.AddHandler(UIElement.KeyDownEvent, new KeyEventHandler(ListKeyDown), true);
            list.AddHandler(UIElement.DoubleTappedEvent, new DoubleTappedEventHandler(DoubleTappedRow), true);
        }
    }

    public async Task OpenAsync(InspectionViewModel model)
    {
        ViewModel = model;
        model.PropertyChanged += ModelChanged;
        InspectionSelector.SelectedItem = InspectionSelector.Items[model.Kind == InspectionKind.Receipts ? 0 : 1];
        ShowKind(model.Kind);
        Bindings.Update();
        uiSettings = new UISettings();
        uiSettings.TextScaleFactorChanged += TextScaleChanged;
        SizeColumns(uiSettings.TextScaleFactor);
        await model.RefreshAsync();
    }

    protected override void OnNavigatedFrom(NavigationEventArgs args)
    {
        Release();
        base.OnNavigatedFrom(args);
    }

    public void Release()
    {
        if (uiSettings is { } settings)
            settings.TextScaleFactorChanged -= TextScaleChanged;
        uiSettings = null;
        if (ViewModel is { } model)
        {
            model.PropertyChanged -= ModelChanged;
            model.Dispose();
        }
        Bindings.StopTracking();
        InspectionList.ItemsSource = BalanceInspectionList.ItemsSource = null;
        ViewModel = null;
        retryTarget = null;
        ReturnRequested = null;
        OpenRequested = null;
        ReadFailed = null;
    }

    private void ModelChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (ReferenceEquals(sender, ViewModel) && args.PropertyName == nameof(InspectionViewModel.Failure) &&
            ViewModel?.Failure is { } error)
            ReadFailed?.Invoke(error);
    }

    private StackPanel Columns(InspectionKind kind) =>
        kind == InspectionKind.Receipts ? ReceiptColumns : BalanceColumns;

    private void ShowKind(InspectionKind kind)
    {
        var receipts = kind == InspectionKind.Receipts;
        InspectionList.ItemsSource = BalanceInspectionList.ItemsSource = null;
        InspectionList.Visibility = receipts ? Visibility.Visible : Visibility.Collapsed;
        BalanceInspectionList.Visibility = receipts ? Visibility.Collapsed : Visibility.Visible;
        (receipts ? InspectionList : BalanceInspectionList).ItemsSource = ViewModel?.Rows;
        InspectionDescription.Text = receipts
            ? "仮登録、または対象人物が0人の明細を含むレシートを確認します。"
            : "登録残高と推算残高が一致しない行を表示します。差異は確認のための参考情報です。";
        InspectionEmpty.Text = receipts ? "該当するレシートはありません。" : "算出できた残高に差異はありません。";
        SetOpening(false);
    }

    private async void KindChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
    {
        if (ViewModel is not { } model || sender.SelectedItem is null || opening)
            return;
        var kind = ReferenceEquals(sender.SelectedItem, sender.Items[0]) ? InspectionKind.Receipts : InspectionKind.Balances;
        if (kind == model.Kind)
            return;
        // 古い型の行に新しいテンプレートが適用されないよう、先に一覧との接続を切る。
        InspectionList.ItemsSource = BalanceInspectionList.ItemsSource = null;
        var load = model.SelectKindAsync(kind);
        if (ReferenceEquals(ViewModel, model))
            ShowKind(kind);
        await load;
    }

    private void BindColumnWidths(object sender, RoutedEventArgs args)
    {
        var cells = ((StackPanel)sender).Children;
        // 仮想化された行も見出しと同じ幅を参照する。旧行の遅いLoadedでも型に対応した幅を使う。
        var columns = Columns(cells.Count == 7 ? InspectionKind.Receipts : InspectionKind.Balances).Children;
        for (var i = 0; i < cells.Count; i++)
            ((TextBlock)cells[i]).SetBinding(WidthProperty, new Binding
            {
                Source = columns[i], Path = new PropertyPath(nameof(Width)), Mode = BindingMode.OneWay
            });
    }

    private void TextScaleChanged(UISettings sender, object args) => DispatcherQueue.TryEnqueue(() =>
    {
        if (ReferenceEquals(uiSettings, sender))
            SizeColumns(sender.TextScaleFactor);
    });

    private void SizeColumns(double scale)
    {
        var sample = new TextBlock { IsTextScaleFactorEnabled = false };
        sample.FontSize *= scale;
        var receipts = Columns(InspectionKind.Receipts).Children.Cast<TextBlock>().ToArray();
        var balances = Columns(InspectionKind.Balances).Children.Cast<TextBlock>().ToArray();
        foreach (var header in receipts.Concat(balances))
            header.Width = Math.Ceiling(header.MinWidth * scale);
        Fit(receipts[0], "8888/88/88 88:88:88");
        Fit(receipts[4], int.MinValue.ToString("N0", CultureInfo.CurrentCulture));
        Fit(balances[0], "8888/88/88");
        Fit(balances[2], long.MinValue.ToString("N0", CultureInfo.CurrentCulture));
        Fit(balances[3], long.MinValue.ToString("N0", CultureInfo.CurrentCulture));
        Fit(balances[4], ((Int128)long.MinValue - long.MaxValue).ToString("N0", CultureInfo.CurrentCulture));

        void Fit(TextBlock header, string text)
        {
            sample.Text = text;
            sample.Measure(new global::Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
            header.Width = Math.Max(header.Width, Math.Ceiling(sample.DesiredSize.Width) + 4);
        }
    }

    private void Back(object sender, RoutedEventArgs args) => ReturnRequested?.Invoke();

    private async void ListKeyDown(object sender, KeyRoutedEventArgs args)
    {
        if (args.Key != VirtualKey.Enter || IsDown(VirtualKey.Control) || IsDown(VirtualKey.Menu) || IsDown(VirtualKey.Shift) ||
            sender is not ListView { SelectedItem: InspectionItem item })
            return;
        args.Handled = true;
        await OpenRowAsync(item);
    }

    private static bool IsDown(VirtualKey key) =>
        InputKeyboardSource.GetKeyStateForCurrentThread(key).HasFlag(CoreVirtualKeyStates.Down);

    private async void DoubleTappedRow(object sender, DoubleTappedRoutedEventArgs args)
    {
        if (sender is not ListView list)
            return;
        for (var element = args.OriginalSource as DependencyObject; element is not null && !ReferenceEquals(element, list);
             element = VisualTreeHelper.GetParent(element))
        {
            if (element is not ListViewItem container || list.ItemFromContainer(container) is not InspectionItem item)
                continue;
            args.Handled = true;
            await OpenRowAsync(item);
            return;
        }
    }

    private async Task OpenRowAsync(InspectionItem item)
    {
        if (opening || ViewModel?.Rows.Contains(item) != true || OpenRequested is not { } request)
            return;
        retryTarget = item switch
        {
            ReceiptInspectionItem receipt => (receipt.ReceiptId, null),
            BalanceInspectionItem balance => (null, balance.Date),
            _ => null
        };
        if (retryTarget is { } target)
            await request(target.ReceiptId, target.Date);
    }

    private async void RetryOpen(object sender, RoutedEventArgs args)
    {
        // 参加確認の失敗で一覧が消去されても、明示再試行は対象の識別子だけで行う。
        // 既存の編集取得経路が本人・家計簿・画面寿命を照合し、参加確認と詳細取得を行い直す。
        if (!opening && ViewModel is not null && retryTarget is { } target && OpenRequested is { } request)
            await request(target.ReceiptId, target.Date);
    }

    public void FinishOpening()
    {
        if (opening)
            SetOpening(false);
    }

    public void SetOpening(bool active, string? error = null, bool retry = false)
    {
        opening = active;
        InspectionSelector.IsEnabled = InspectionList.IsEnabled = BalanceInspectionList.IsEnabled = !active;
        InspectionOpenProgress.IsActive = active;
        InspectionOpenProgress.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
        InspectionOpenError.IsOpen = error is not null;
        InspectionOpenError.Message = error ?? "";
        InspectionOpenRetry.Visibility = retry ? Visibility.Visible : Visibility.Collapsed;
        if (!active && !retry)
            retryTarget = null;
    }
}
