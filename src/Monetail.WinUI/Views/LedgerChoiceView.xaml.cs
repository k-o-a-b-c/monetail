using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Monetail.Windows.Client.Transport;
using Monetail.Windows.Presentation.Management;
using Monetail.WinUI.Views.Ledgers;

namespace Monetail.WinUI.Views;

/// <summary>起動時と管理画面で共有する所属一覧。選択と行操作ダイアログの寿命を所有する。</summary>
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

    public void SelectLedger(Guid id) =>
        LedgerChoices.SelectedItem = Ledgers.FirstOrDefault(row => row.LedgerId == id);
    internal Func<bool>? MayStart { get; set; }
    internal Func<LedgerOrderViewModel, Task>? SaveOrder { get; set; }
    internal Func<LedgerOrderViewModel, Task>? ReloadOrder { get; set; }
    public event EventHandler<Guid>? OpenRequested;

    private void BeginOrder(object sender, RoutedEventArgs args)
    {
        if (MayStart?.Invoke() == true && Order is null && state is { CanStartOrder: true } choices)
            ShowOrder(new LedgerOrderViewModel(choices), allowLogout: !hasOpenLedger);
    }

    internal void ShowOrder(LedgerOrderViewModel model, bool allowLogout)
    {
        var view = new LedgerOrderView(model, allowLogout);
        bool Current() => ReferenceEquals(view, OrderHost.Content) && MayStart?.Invoke() == true;
        view.SaveRequested += async (_, _) =>
        {
            if (Current() && model.CanSave && SaveOrder is { } save)
                await save(model);
        };
        view.ReloadRequested += async (_, _) =>
        {
            if (Current() && model.IsConflicted && ReloadOrder is { } reload)
                await reload(model);
        };
        view.RefreshRequested += (_, _) =>
        {
            if (Current())
                RefreshRequested?.Invoke(this, EventArgs.Empty);
        };
        view.CancelRequested += (_, _) =>
        {
            if (Current() && state is { } choices)
            {
                ReleaseOrder();
                Render(choices);
            }
        };
        view.LogoutRequested += (_, _) =>
        {
            if (Current())
                LogoutRequested?.Invoke(this, EventArgs.Empty);
        };
        OrderHost.Content = view;
        ListPanel.Visibility = Visibility.Collapsed;
        OrderHost.Visibility = Visibility.Visible;
    }

    public void ReleaseOrder()
    {
        (OrderHost.Content as LedgerOrderView)?.Release();
        OrderHost.Content = null;
        OrderHost.Visibility = Visibility.Collapsed;
        ListPanel.Visibility = Visibility.Visible;
    }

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

    private bool hasOpenLedger;
    public bool HasOpenLedger
    {
        set
        {
            hasOpenLedger = value;
            LogoutLedgerListButton.Visibility = value ? Visibility.Collapsed : Visibility.Visible;
            ReturnToLedgerButton.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
        }
    }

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
