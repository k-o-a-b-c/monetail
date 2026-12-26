using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Monetail.Windows.Presentation.Management;

namespace Monetail.WinUI.Views.Ledgers;

public sealed partial class LedgerOrderView : UserControl
{
    public LedgerOrderViewModel Model { get; }
    public event EventHandler? SaveRequested;
    public event EventHandler? RefreshRequested;
    public event EventHandler? CancelRequested;
    public event EventHandler? LogoutRequested;

    internal LedgerOrderView(LedgerOrderViewModel model, bool allowLogout)
    {
        InitializeComponent();
        DataContext = Model = model;
        LogoutFromOrder.Visibility = allowLogout ? Visibility.Visible : Visibility.Collapsed;
    }

    internal void RefreshAvailability(bool showRetry)
    {
        Model.RefreshAvailability();
        RetryLedgerOrderMembership.Visibility = showRetry ? Visibility.Visible : Visibility.Collapsed;
    }

    private void Refresh(object sender, RoutedEventArgs args) => RefreshRequested?.Invoke(this, EventArgs.Empty);
    private void Save(object sender, RoutedEventArgs args) => SaveRequested?.Invoke(this, EventArgs.Empty);
    private void Cancel(object sender, RoutedEventArgs args) => CancelRequested?.Invoke(this, EventArgs.Empty);
    private void Logout(object sender, RoutedEventArgs args) => LogoutRequested?.Invoke(this, EventArgs.Empty);
}
