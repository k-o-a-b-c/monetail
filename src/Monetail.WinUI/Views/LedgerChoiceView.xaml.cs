using Monetail.Domain.Ledgers;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Monetail.Windows.Client.Transport;
using Monetail.Windows.Presentation.Management;
using Monetail.WinUI.Views.Ledgers;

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
            UpdateSelection();
        }
    }

    public LedgerOrderViewModel? Order => (OrderHost.Content as LedgerOrderView)?.Model;
    public Guid? SelectedId => (LedgerChoices.SelectedItem as LedgerInfo)?.LedgerId;
    private bool listVerified;
    public bool CanStartOrder
    {
        get => listVerified;
        set
        {
            listVerified = value;
            LedgerOrderButton.IsEnabled = value;
            UpdateSelection();
        }
    }
    private readonly HashSet<Guid> unverifiedRenameTargets = [];

    public bool CanRename(LedgerInfo row) => CanStartOrder && row.Role == LedgerRole.Admin && !unverifiedRenameTargets.Contains(row.LedgerId);

    public void SetRenamePermissionChecked(Guid target, bool verified)
    {
        if (verified)
            unverifiedRenameTargets.Remove(target);
        else
            unverifiedRenameTargets.Add(target);
        UpdateSelection();
    }

    public void AcceptMembershipList()
    {
        unverifiedRenameTargets.Clear();
        CanStartOrder = true;
        ShowRefreshRetry(false);
    }

    public event EventHandler<LedgerInfo>? EditRequested;
    private void EditLedger(object sender, RoutedEventArgs args)
    {
        if (LedgerChoices.SelectedItem is LedgerInfo row && CanRename(row))
            EditRequested?.Invoke(this, row);
    }

    public void SelectLedger(Guid id) =>
        LedgerChoices.SelectedItem = Ledgers.FirstOrDefault(row => row.LedgerId == id);
    public void ShowRefreshRetry(bool failed) => RefreshLedgerListButton.Content = failed ? "再試行" : "一覧を更新";
    public event EventHandler? OrderRequested;
    public event EventHandler? SaveOrderRequested;
    public event EventHandler? CancelOrderRequested;
    public event EventHandler<Guid>? OpenRequested;

    private void BeginOrder(object sender, RoutedEventArgs args) => OrderRequested?.Invoke(this, EventArgs.Empty);

    public void ShowOrder(LedgerOrderViewModel model, bool allowLogout)
    {
        var view = new LedgerOrderView(model, allowLogout);
        view.SaveRequested += (_, _) => SaveOrderRequested?.Invoke(this, EventArgs.Empty);
        view.CancelRequested += (_, _) => CancelOrderRequested?.Invoke(this, EventArgs.Empty);
        view.LogoutRequested += (_, _) => LogoutRequested?.Invoke(this, EventArgs.Empty);
        OrderHost.Content = view;
        ListPanel.Visibility = Visibility.Collapsed;
        OrderHost.Visibility = Visibility.Visible;
    }

    public void ReleaseOrder()
    {
        OrderHost.Content = null;
        OrderHost.Visibility = Visibility.Collapsed;
        ListPanel.Visibility = Visibility.Visible;
    }

    public void EndOrder(LedgerList list, Guid? selectedId = null)
    {
        ReleaseOrder();
        Ledgers = list.Ledgers;
        LedgerChoices.SelectedItem = list.Ledgers.FirstOrDefault(row => row.LedgerId == selectedId);
    }
    public event EventHandler? AddRequested;
    public event EventHandler? RefreshRequested;
    public event EventHandler? LogoutRequested;
    public event EventHandler? ReturnRequested;

    public bool IsManagementList
    {
        set
        {
            OpenLedgerButton.Visibility = value ? Visibility.Collapsed : Visibility.Visible;
            if (value)
                ReturnToLedgerButton.Visibility = Visibility.Collapsed;
        }
    }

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

    private void ChooseLedger(object sender, SelectionChangedEventArgs args) => UpdateSelection();
    private void UpdateSelection()
    {
        OpenLedgerButton.IsEnabled = LedgerChoices.SelectedItem is LedgerInfo;
        EditLedgerButton.IsEnabled = LedgerChoices.SelectedItem is LedgerInfo row && CanRename(row);
    }

    private void OpenSelectedLedger(object sender, RoutedEventArgs args)
    {
        if (LedgerChoices.SelectedItem is LedgerInfo selected) OpenRequested?.Invoke(this, selected.LedgerId);
    }
}
