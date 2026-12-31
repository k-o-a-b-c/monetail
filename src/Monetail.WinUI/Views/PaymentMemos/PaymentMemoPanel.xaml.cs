using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Monetail.Windows.Presentation.PaymentMemos;
using Monetail.WinUI.Input;
using Monetail.WinUI.Views.Workspace;
using Windows.UI.ViewManagement;

namespace Monetail.WinUI.Views.PaymentMemos;

public sealed partial class PaymentMemoPanel : UserControl
{
    public PaymentMemoPanelViewModel? ViewModel { get; private set; }
    internal event Action<bool>? ExpandedChanged;
    private readonly FormKeyboard keyboard;
    private HomeLayoutSettings? settings;
    private ContentDialog? confirmation;
    private bool suspended;
    private int generation;
    private bool expanded = true;
    private double preferred = HomeLayoutSettings.DefaultMemoWidth;
    private XamlRoot? layoutRoot;
    private UISettings? uiSettings;
    private double extent, textScale = 1;

    public PaymentMemoPanel()
    {
        InitializeComponent();
        keyboard = FormKeyboard.ForInputRows(this, () => ViewModel?.CanSave == true && confirmation is null && !suspended, SaveAsync);
        MemoBoundary.SetDirection(false);
        MemoBoundary.ValueChanged += (_, args) =>
        {
            if (expanded && extent > 0) Width = extent * (1 - args.NewValue);
        };
        MemoBoundary.Committed += value =>
        {
            if (expanded && extent > 0)
            {
                preferred = extent * (1 - value);
                SaveLayout();
            }
        };
        Loaded += (_, _) =>
        {
            if (XamlRoot is not { } root || layoutRoot is not null) return;
            layoutRoot = root;
            root.Changed += RootChanged;
            uiSettings = new UISettings();
            uiSettings.TextScaleFactorChanged += TextScaleChanged;
            textScale = Math.Max(1, uiSettings.TextScaleFactor);
            AdjustWidth();
        };
        Unloaded += (_, _) =>
        {
            if (layoutRoot is not null) layoutRoot.Changed -= RootChanged;
            if (uiSettings is not null) uiSettings.TextScaleFactorChanged -= TextScaleChanged;
            layoutRoot = null;
            uiSettings = null;
        };
    }

    internal void Bind(PaymentMemoPanelViewModel? vm, HomeLayoutSettings layout)
    {
        if (!ReferenceEquals(settings, layout))
        {
            if (settings is not null) settings.Changed -= ReadLayout;
            settings = layout;
            settings.Changed += ReadLayout;
            ReadLayout();
        }
        if (!ReferenceEquals(vm, ViewModel))
        {
            ++generation;
            confirmation?.Hide();
            position = null;
            cancelCaretScroll?.Invoke();
            suspended = false;
            ViewModel = vm;
            Bindings.Update();
        }
        Visibility = Show(vm is not null);
    }

    private void RootChanged(XamlRoot sender, XamlRootChangedEventArgs args) => AdjustWidth();
    private void TextScaleChanged(UISettings sender, object args) =>
        DispatcherQueue.TryEnqueue(() =>
        {
            if (!ReferenceEquals(uiSettings, sender)) return;
            textScale = Math.Max(1, sender.TextScaleFactor);
            AdjustWidth();
        });
    private void AdjustWidth()
    {
        if (!expanded || layoutRoot is not { } root || root.Size.Width <= 0) return;
        extent = root.Size.Width;
        MemoBoundary.MeasureRange(extent, 496 * textScale, 204 * textScale, 1 - preferred / extent);
        Width = extent * (1 - MemoBoundary.Value);
    }
    private void ReadLayout()
    {
        if (settings is null) return;
        preferred = settings.MemoWidth;
        expanded = settings.MemoExpanded;
        DisplayLayout();
    }
    private void DisplayLayout()
    {
        ExpandedPanel.Visibility = Show(expanded);
        MemoExpand.Visibility = Show(!expanded);
        Width = expanded ? preferred : double.NaN;
        AdjustWidth();
    }
    private void SaveLayout()
    {
        try { settings?.SetMemoLayout(preferred, expanded); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            MemoLayoutError.IsOpen = true;
        }
    }
    private void TogglePanel(object sender, RoutedEventArgs args)
    {
        expanded = !expanded;
        DisplayLayout();
        SaveLayout();
        (expanded ? MemoCollapse : MemoExpand).Focus(FocusState.Programmatic);
        ExpandedChanged?.Invoke(expanded);
    }

    public static bool HasText(string? text) => !string.IsNullOrEmpty(text);
    public static Visibility Show(bool visible) => visible ? Visibility.Visible : Visibility.Collapsed;
    public static Visibility VisibleText(string? text) => Show(HasText(text));
    public static bool Not(bool value) => !value;
    public static string Field(string name, string field) => $"{name}：{field}";

    private void InputLoaded(object sender, RoutedEventArgs args)
    {
        var input = (TextBox)sender;
        input.Loaded -= InputLoaded;
        keyboard.ObserveInput(input);
        if (input.Tag is null) SingleLineTextPaste.Attach(input);
    }
    private void DateBlurred(object sender, RoutedEventArgs args)
    {
        if (suspended || keyboard.IsComposing || confirmation is not null || ViewModel?.AwaitingLogin != false) return;
        if (sender is TextBox { DataContext: PaymentMemoPanelRow row }) row.CommitDate();
    }
    private void SetToday(object sender, RoutedEventArgs args)
    {
        if (sender is Button { DataContext: PaymentMemoPanelRow row }) row.SetToday();
    }
    private void DiscardRow(object sender, RoutedEventArgs args)
    {
        if (sender is Button { DataContext: PaymentMemoPanelRow row }) row.Discard();
    }
    private async void Save(object sender, RoutedEventArgs args) => await SaveAsync();
    private async Task SaveAsync()
    {
        if (keyboard.IsComposing || suspended || confirmation is not null || ViewModel is not { CanSave: true } vm)
            return;
        var before = position;
        position ??= CaptureInput();
        var version = generation;
        try { await vm.SaveAsync(); }
        finally { if (version == generation) position = before; }
    }
    private async void Reload(object sender, RoutedEventArgs args)
    {
        if (ViewModel is { CanReload: true } vm) await vm.ReloadAsync();
    }
    private async void Replay(object sender, RoutedEventArgs args)
    {
        if (ViewModel is { CanRetryWrite: true } vm) await vm.RetryWriteAsync();
    }
    private async void RetryMemos(object sender, RoutedEventArgs args)
    {
        if (ViewModel is { CanRetryMemos: true } vm) await vm.RetryMemosAsync();
    }
    private async void RetryEstimates(object sender, RoutedEventArgs args)
    {
        if (ViewModel is { CanRetryEstimate: true } vm) await vm.RetryEstimateAsync();
    }
    private async void RetryMasters(object sender, RoutedEventArgs args)
    {
        if (ViewModel is { CanRetryMasters: true } vm) await vm.RetryMastersAsync();
    }

    internal async Task<bool> ConfirmLeaveAsync()
    {
        if (ViewModel is not { } vm) return true;
        if (suspended || vm.IsBusy || confirmation is not null || XamlRoot is null) return false;
        var unknown = vm.HasUnknownWrite;
        if (!unknown && !vm.IsDirty) return true;
        var canSave = !unknown && vm.CanSave;
        var version = generation;
        var dialog = new ContentDialog
        {
            Name = "MemoLeaveDialog", XamlRoot = XamlRoot, DefaultButton = ContentDialogButton.Close,
            Title = unknown ? "結果未確認の操作があります" : "未保存の支払メモがあります",
            Content = unknown ? "支払メモの保存結果を確認できていません。離れてもサーバー側の処理は取り消されません。" :
                canSave ? "支払メモを保存して移動しますか？" : "支払メモの未保存の変更を破棄して閉じますか？",
            PrimaryButtonText = unknown ? "結果未確認のまま離れる" : canSave ? "保存して移動" : "破棄して閉じる",
            SecondaryButtonText = canSave ? "破棄して移動" : "", CloseButtonText = unknown ? "結果の確認に戻る" : "編集に戻る"
        };
        confirmation = dialog;
        ContentDialogResult result;
        try { result = await dialog.ShowAsync(); }
        finally { if (ReferenceEquals(dialog, confirmation)) confirmation = null; }
        if (version != generation || vm != ViewModel || suspended || result == ContentDialogResult.None) return false;
        if (!canSave || result == ContentDialogResult.Secondary) return true;
        if (!vm.CanSave) return false;
        await SaveAsync();
        return version == generation && vm == ViewModel && !vm.IsDirty && !vm.HasUnknownWrite && !vm.AwaitingLogin;
    }

    private sealed record InputPosition(Control? Button, Guid? Id, string Field, int Start, int Length, double X, double Y);
    private InputPosition? position;
    private Action? cancelCaretScroll;

    private static T? Descendant<T>(DependencyObject parent, Func<T, bool>? match = null) where T : DependencyObject
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(parent); ++index)
        {
            var child = VisualTreeHelper.GetChild(parent, index);
            if (child is T result && (match?.Invoke(result) ?? true)) return result;
            if (Descendant(child, match) is { } found) return found;
        }
        return null;
    }

    internal void SuspendInput()
    {
        if (suspended) return;
        suspended = true;
        ++generation;
        cancelCaretScroll?.Invoke();
        position ??= CaptureInput();
        confirmation?.Hide();
    }
    private InputPosition? CaptureInput()
    {
        if (!expanded || XamlRoot is not { } root) return null;
        var focus = FocusManager.GetFocusedElement(root) as Control;
        if (focus is not null && Descendant<Control>(this, c => ReferenceEquals(c, focus)) is null) focus = null;
        var scroll = Descendant<ScrollViewer>(MemoRows);
        return new(focus, (focus?.DataContext as PaymentMemoPanelRow)?.PaymentMethodId,
            focus is null ? "" : AutomationProperties.GetAutomationId(focus),
            (focus as TextBox)?.SelectionStart ?? 0, (focus as TextBox)?.SelectionLength ?? 0,
            scroll?.HorizontalOffset ?? 0, scroll?.VerticalOffset ?? 0);
    }
    internal void RestoreInput()
    {
        if (!suspended) return;
        suspended = false;
        var version = ++generation;
        var saved = position;
        position = null;
        if (saved is null || !expanded) return;
        DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
        {
            if (version != generation || ViewModel is not { AwaitingLogin: false } vm || !expanded || !IsLoaded) return;
            var scroll = Descendant<ScrollViewer>(MemoRows);
            scroll?.ChangeView(saved.X, saved.Y, null, true);
            MemoRows.UpdateLayout();
            var control = saved.Id is { } id && vm.Rows.FirstOrDefault(r => r.PaymentMethodId == id) is { } row &&
                MemoRows.ContainerFromItem(row) is { } item
                ? Descendant<Control>(item, c => AutomationProperties.GetAutomationId(c) == saved.Field)
                : saved.Id.HasValue ? null : saved.Button;
            if (control is { IsEnabled: true, IsLoaded: true, IsTabStop: true, Visibility: Visibility.Visible })
            {
                control.Focus(FocusState.Programmatic);
                if (control is TextBox text)
                {
                    var start = Math.Min(saved.Start, text.Text.Length);
                    text.Select(start, Math.Min(saved.Length, text.Text.Length - start));
                    cancelCaretScroll = RecoveryCaretScroll.SuppressNext(text);
                }
            }
            scroll?.ChangeView(saved.X, saved.Y, null, true);
        });
    }
}
