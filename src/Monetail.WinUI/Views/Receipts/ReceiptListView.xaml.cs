using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Monetail.WinUI.Views;
using Monetail.Windows.Presentation.Receipts;

namespace Monetail.WinUI.Views.Receipts;

public sealed partial class ReceiptListView : UserControl
{
    public static readonly DependencyProperty ViewModelProperty = DependencyProperty.Register(
        nameof(ViewModel), typeof(ReceiptListViewModel), typeof(ReceiptListView),
        new PropertyMetadata(null, (owner, args) => ((ReceiptListView)owner).ChangeModel(
            args.OldValue as ReceiptListViewModel, args.NewValue as ReceiptListViewModel)));
    public ReceiptListViewModel? ViewModel
    {
        get => (ReceiptListViewModel?)GetValue(ViewModelProperty);
        set => SetValue(ViewModelProperty, value);
    }
    public static readonly DependencyProperty OpeningContentProperty = DependencyProperty.Register(
        nameof(OpeningContent), typeof(UIElement), typeof(ReceiptListView), new PropertyMetadata(null));
    public UIElement? OpeningContent
    {
        get => (UIElement?)GetValue(OpeningContentProperty);
        set => SetValue(OpeningContentProperty, value);
    }

    private readonly ListViewportController<ReceiptListItem, Guid> viewport;

    public ReceiptListView()
    {
        InitializeComponent();
        ReceiptList.AddHandler(UIElement.DoubleTappedEvent, new DoubleTappedEventHandler(ReceiptDoubleTapped), true);
        viewport = new(this, ReceiptList, () => ViewModel);
    }

    private void ChangeModel(ReceiptListViewModel? previous, ReceiptListViewModel? current)
    {
        viewport.ChangeModel(previous, current);
        Bindings.Update();
    }

    public void RememberPosition() => viewport.RememberPosition();
    public void RestorePosition() => viewport.RestorePosition();
    public void ObserveViewport() => viewport.Observe();

    private void ReceiptDoubleTapped(object sender, DoubleTappedRoutedEventArgs args)
    {
        for (var element = args.OriginalSource as DependencyObject; element is not null && !ReferenceEquals(element, ReceiptList); element = VisualTreeHelper.GetParent(element))
            if (element is ListViewItem item && ReceiptList.ItemFromContainer(item) is ReceiptListItem row)
            {
                args.Handled = true;
                ViewModel?.EditCommand.Execute(row.ReceiptId);
                return;
            }
    }

}
