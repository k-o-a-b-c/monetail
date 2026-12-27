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

    private LedgerChoiceState? state;
    public IReadOnlyList<LedgerInfo> Ledgers => LedgerChoices.ItemsSource as IReadOnlyList<LedgerInfo> ?? [];
    public LedgerOrderViewModel? Order => (OrderHost.Content as LedgerOrderView)?.Model;
    public Guid? SelectedId => (LedgerChoices.SelectedItem as LedgerInfo)?.LedgerId;
    public bool CanManageRow(LedgerInfo row) => state?.CanManageRow(row) == true;

    // 表示の再生成を所属一覧や権限の再取得と混同しない。選択はこのViewの寿命に限る。
    internal void Render(LedgerChoiceState choices, bool clearSelection = false)
    {
        state = choices;
        var rows = choices.List?.Ledgers ?? Array.Empty<LedgerInfo>();
        if (!ReferenceEquals(LedgerChoices.ItemsSource, rows))
        {
            var selected = clearSelection ? null : SelectedId;
            LedgerChoices.ItemsSource = rows;
            LedgerChoices.SelectedItem = selected is Guid id ? rows.FirstOrDefault(row => row.LedgerId == id) : null;
        }
        else if (clearSelection)
            LedgerChoices.SelectedItem = null;
        if (OrderHost.Content is LedgerOrderView editor)
            editor.RefreshAvailability(showRetry: choices.NeedsListRetry);
        LedgerOrderButton.IsEnabled = choices.CanStartOrder;
        RefreshLedgerListButton.Content = choices.ShowRetry ? "再試行" : "一覧を更新";
        UpdateSelection();
    }

    public event EventHandler<LedgerInfo>? EditRequested;
    private void EditLedger(object sender, RoutedEventArgs args)
    {
        if (LedgerChoices.SelectedItem is LedgerInfo row && CanManageRow(row))
            EditRequested?.Invoke(this, row);
    }

    public event EventHandler<LedgerInfo>? DeleteRequested;
    private void DeleteLedger(object sender, RoutedEventArgs args)
    {
        if (LedgerChoices.SelectedItem is LedgerInfo row && CanManageRow(row))
            DeleteRequested?.Invoke(this, row);
    }

    public void SelectLedger(Guid id) =>
        LedgerChoices.SelectedItem = Ledgers.FirstOrDefault(row => row.LedgerId == id);
    public event EventHandler? OrderRequested;
    public event EventHandler? SaveOrderRequested;
    public event EventHandler? ReloadOrderRequested;
    public event EventHandler? CancelOrderRequested;
    public event EventHandler<Guid>? OpenRequested;

    private void BeginOrder(object sender, RoutedEventArgs args) => OrderRequested?.Invoke(this, EventArgs.Empty);

    public void ShowOrder(LedgerOrderViewModel model, bool allowLogout)
    {
        var view = new LedgerOrderView(model, allowLogout);
        view.ReloadRequested += (_, _) => ReloadOrderRequested?.Invoke(this, EventArgs.Empty);
        view.SaveRequested += (_, _) => SaveOrderRequested?.Invoke(this, EventArgs.Empty);
        view.RefreshRequested += (_, _) => RefreshRequested?.Invoke(this, EventArgs.Empty);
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
        DeleteLedgerButton.IsEnabled = EditLedgerButton.IsEnabled = LedgerChoices.SelectedItem is LedgerInfo row && CanManageRow(row);
    }

    private void OpenSelectedLedger(object sender, RoutedEventArgs args)
    {
        if (LedgerChoices.SelectedItem is LedgerInfo selected) OpenRequested?.Invoke(this, selected.LedgerId);
    }
}
