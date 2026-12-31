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

    private readonly ListViewportController<TransferListItem, Guid> viewport;

    public TransferListView()
    {
        InitializeComponent();
        TransferList.AddHandler(UIElement.DoubleTappedEvent, new DoubleTappedEventHandler(TransferDoubleTapped), true);
        viewport = new(this, TransferList, () => ViewModel);
    }

    private void ChangeModel(TransferListViewModel? previous, TransferListViewModel? current)
    {
        viewport.ChangeModel(previous, current);
        Bindings.Update();
    }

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
