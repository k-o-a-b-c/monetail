using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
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
    private readonly ListViewportController<BalanceListItem, DateOnly> viewport;

    public BalanceListView()
    {
        InitializeComponent();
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
}
