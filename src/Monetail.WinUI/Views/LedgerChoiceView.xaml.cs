using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Monetail.Windows.Client.Transport;

namespace Monetail.WinUI.Views;

/// <summary>一覧表示と選択だけを担当する。取得・認証・家計簿を開く処理は所有しない。</summary>
public sealed partial class LedgerChoiceView : Page
{
    public LedgerChoiceView() => InitializeComponent();

    public IReadOnlyList<LedgerInfo> Ledgers
    {
        get => LedgerChoices.ItemsSource as IReadOnlyList<LedgerInfo> ?? [];
        set
        {
            LedgerChoices.ItemsSource = value;
            LedgerChoices.SelectedItem = null;
            OpenLedgerButton.IsEnabled = false;
        }
    }

    public event EventHandler<Guid>? OpenRequested;
    public event EventHandler? AddRequested;
    public event EventHandler? RefreshRequested;
    public event EventHandler? LogoutRequested;
    public event EventHandler? ReturnRequested;

    public bool HasOpenLedger
    {
        set
        {
            LogoutLedgerListButton.Visibility = value ? Visibility.Collapsed : Visibility.Visible;
            ReturnToLedgerButton.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    private void AddLedger(object sender, RoutedEventArgs args) => AddRequested?.Invoke(this, EventArgs.Empty);
    private void RefreshList(object sender, RoutedEventArgs args) => RefreshRequested?.Invoke(this, EventArgs.Empty);
    private void Logout(object sender, RoutedEventArgs args) => LogoutRequested?.Invoke(this, EventArgs.Empty);
    private void ReturnToLedger(object sender, RoutedEventArgs args) => ReturnRequested?.Invoke(this, EventArgs.Empty);

    private void ChooseLedger(object sender, SelectionChangedEventArgs args) =>
        OpenLedgerButton.IsEnabled = LedgerChoices.SelectedItem is LedgerInfo;

    private void OpenSelectedLedger(object sender, RoutedEventArgs args)
    {
        if (LedgerChoices.SelectedItem is LedgerInfo selected) OpenRequested?.Invoke(this, selected.LedgerId);
    }
}
