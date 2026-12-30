using System.Collections.Specialized;
using System.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Monetail.WinUI.Views;
using Monetail.Windows.Presentation.Transfers;

namespace Monetail.WinUI.Views.Transfers;

public sealed partial class TransferListView : UserControl
{
    public static readonly DependencyProperty ViewModelProperty = DependencyProperty.Register(
        nameof(ViewModel), typeof(TransferListViewModel), typeof(TransferListView),
        new PropertyMetadata(null, (owner, args) => ((TransferListView)owner).ChangeModel(
            args.OldValue as TransferListViewModel, args.NewValue as TransferListViewModel)));
    public TransferListViewModel? ViewModel
    {
        get => (TransferListViewModel?)GetValue(ViewModelProperty);
        set => SetValue(ViewModelProperty, value);
    }
    public static readonly DependencyProperty OpeningContentProperty = DependencyProperty.Register(
        nameof(OpeningContent), typeof(UIElement), typeof(TransferListView), new PropertyMetadata(null));
    public UIElement? OpeningContent
    {
        get => (UIElement?)GetValue(OpeningContentProperty);
        set => SetValue(OpeningContentProperty, value);
    }

    private readonly ListViewportController viewport;

    public TransferListView()
    {
        InitializeComponent();
        TransferList.AddHandler(UIElement.DoubleTappedEvent, new DoubleTappedEventHandler(TransferDoubleTapped), true);
        viewport = new(this, TransferList, () => ViewModel,
            (last, filled, user) => ViewModel?.ObserveViewportAsync(last, filled, user) ?? Task.CompletedTask);
    }

    private void ChangeModel(TransferListViewModel? previous, TransferListViewModel? current)
    {
        if (previous is not null)
        {
            previous.PropertyChanged -= ModelChanged;
            ((INotifyCollectionChanged)previous.Rows).CollectionChanged -= RowsChanged;
        }
        viewport.ResetForModel();
        if (current is not null)
        {
            current.PropertyChanged += ModelChanged;
            ((INotifyCollectionChanged)current.Rows).CollectionChanged += RowsChanged;
        }
        Bindings.Update();
        viewport.Observe();
    }

    private void ModelChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName == nameof(TransferListViewModel.SelectedItem))
            viewport.ShowSavedSelection(ViewModel, () => ViewModel);
        // 全行重複だとRowsChangedは来ない。残っている既定の補充を実際の表示領域で判定する。
        if (args.PropertyName == nameof(TransferListViewModel.IsLoading) &&
            ViewModel is { IsLoading: false, HasLoaded: true, Failure: null, NextCursor: not null, AutomaticFillCount: < 2 })
            viewport.Observe();
    }

    private void RowsChanged(object? sender, NotifyCollectionChangedEventArgs args) => viewport.RowsChanged(args);

    public void RememberPosition() => viewport.RememberPosition();
    public void RestorePosition() => viewport.RestorePosition();
    public void ObserveViewport() => viewport.Observe();

    private void TransferDoubleTapped(object sender, DoubleTappedRoutedEventArgs args)
    {
        for (var element = args.OriginalSource as DependencyObject; element is not null && !ReferenceEquals(element, TransferList); element = VisualTreeHelper.GetParent(element))
            if (element is ListViewItem item && TransferList.ItemFromContainer(item) is TransferListItem row)
            {
                args.Handled = true;
                ViewModel?.EditCommand.Execute(row.TransferId);
                return;
            }
    }

}
