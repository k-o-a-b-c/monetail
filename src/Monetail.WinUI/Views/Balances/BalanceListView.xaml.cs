using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Monetail.WinUI.Views;
using Monetail.Windows.Presentation.Balances;

namespace Monetail.WinUI.Views.Balances;

public sealed partial class BalanceListView : UserControl
{
    public static readonly DependencyProperty ViewModelProperty = DependencyProperty.Register(
        nameof(ViewModel), typeof(BalanceListViewModel), typeof(BalanceListView),
        new PropertyMetadata(null, (owner, args) => ((BalanceListView)owner).ChangeModel(
            args.OldValue as BalanceListViewModel, args.NewValue as BalanceListViewModel)));
    public BalanceListViewModel? ViewModel
    {
        get => (BalanceListViewModel?)GetValue(ViewModelProperty);
        set => SetValue(ViewModelProperty, value);
    }
    public static readonly DependencyProperty OpeningContentProperty = DependencyProperty.Register(
        nameof(OpeningContent), typeof(UIElement), typeof(BalanceListView), new PropertyMetadata(null));
    public UIElement? OpeningContent
    {
        get => (UIElement?)GetValue(OpeningContentProperty);
        set => SetValue(OpeningContentProperty, value);
    }

    private readonly ListViewportController<BalanceListItem, DateOnly> viewport;

    public BalanceListView()
    {
        InitializeComponent();
        BalanceList.AddHandler(UIElement.DoubleTappedEvent, new DoubleTappedEventHandler(BalanceDoubleTapped), true);
        viewport = new(this, BalanceList, () => ViewModel);
    }

    private void ChangeModel(BalanceListViewModel? previous, BalanceListViewModel? current)
    {
        viewport.ChangeModel(previous, current);
        Bindings.Update();
    }

    public void RememberPosition() => viewport.RememberPosition();
    public void RestorePosition() => viewport.RestorePosition();
    public void ObserveViewport() => viewport.Observe();

    private void BalanceDoubleTapped(object sender, DoubleTappedRoutedEventArgs args)
    {
        for (var element = args.OriginalSource as DependencyObject; element is not null && !ReferenceEquals(element, BalanceList); element = VisualTreeHelper.GetParent(element))
            if (element is ListViewItem item && BalanceList.ItemFromContainer(item) is BalanceListItem row)
            {
                args.Handled = true;
                ViewModel?.EditCommand.Execute(row.Date);
                return;
            }
    }

}
