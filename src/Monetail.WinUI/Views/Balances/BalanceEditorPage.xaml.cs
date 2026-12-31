using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;
using Monetail.Windows.Client.Transport;
using Monetail.Windows.Presentation.Balances;
using Monetail.WinUI.Input;

namespace Monetail.WinUI.Views.Balances;

public sealed partial class BalanceEditorPage : Page
{
    public BalanceEditorViewModel? ViewModel { get; private set; }
    public Func<DependencyObject?, bool>? IsCancellationTarget { get; set; }
    public event Func<Task>? ReturnRequested;
    public event Func<DateOnly, bool, Task<bool>>? Saved;
    public event Action? AuthenticationRequired;
    public event Func<Task>? ParticipationEnded;
    private readonly FormKeyboard keyboard;
    private ContentDialog? confirmation;
    private bool leaving, navigatingAway, savedAndReturned;
    private int recoveryGeneration;
    private bool suspended;
    public bool HasDialog => confirmation is not null;

    public BalanceEditorPage()
    {
        InitializeComponent();
        keyboard = FormKeyboard.ForInputRows(this, () => ViewModel is { IsReadOnly: false, IsBusy: false } && !HasDialog, () => SaveAsync(false), BalanceDate);
        BalanceDate.IsCancellationTarget = target => ReferenceEquals(target, BalanceBack) || IsCancellationTarget?.Invoke(target) == true;
        BalanceDate.LosingFocus += (_, args) =>
            navigatingAway = BalanceDate.IsCancellationTarget(args.NewFocusedElement);
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        ViewModel = (BalanceEditorViewModel)e.Parameter;
        ViewModel.Completed += Completed;
        ViewModel.AuthenticationRequired += NeedAuthentication;
        ViewModel.ParticipationEnded += LostParticipation;
        Loaded += FirstLoad;
        Bindings.Update();
    }
    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        Release();
        base.OnNavigatedFrom(e);
    }
    private async void FirstLoad(object sender, RoutedEventArgs args)
    {
        Loaded -= FirstLoad;
        if (ViewModel is not { } model) return;
        FocusDate();
        // Frame.Navigate の直後にShellが接続する通知先が揃ってから読取を開始する。
        await Task.Yield();
        if (ReferenceEquals(ViewModel, model)) await model.StartAsync(model.Context.WindowToken);
    }
    private void FocusDate()
    {
        if (ViewModel?.CanChangeDate == true)
            BalanceDate.Focus(FocusState.Programmatic);
        else
            BalanceBack.Focus(FocusState.Programmatic);
    }
    public static bool HasText(string? s) => !string.IsNullOrEmpty(s);
    public static Visibility VisibleText(string? s) => Show(HasText(s));
    public static Visibility Show(bool v) => v ? Visibility.Visible : Visibility.Collapsed;
    public static Visibility Hide(bool v) => Show(!v);
    public static bool Not(bool v) => !v;
    public static string TitleFor(int existing) => existing > 0 ? "残高の編集" : "残高の登録";
    public static string SaveLabel(int existing) => existing > 0 ? "更新" : "登録";
    public static string FieldName(string name, string field) => $"{name}：{field}";
    public static string EstimateHelp(string text) => text switch
    {
        "—" => "推算できるデータがありません。",
        "範囲超過" => "推算結果が金額の範囲を超えています。",
        "取得失敗" => "推算残高を取得できませんでした。",
        _ => $"推算残高：{text}"
    };
    private void RowInputLoaded(object sender, RoutedEventArgs args)
    {
        var input = (TextBox)sender;
        input.Loaded -= RowInputLoaded;
        keyboard.ObserveInput(input);
        if (input.Tag is null)
            SingleLineTextPaste.Attach(input);
    }
    private void AmountFocused(object sender, RoutedEventArgs args)
    {
        if (sender is TextBox { DataContext: BalanceEditorRow row } input)
            row.BeginAmountEdit(Equals(input.Tag, "valuation"));
    }
    private void AmountBlurred(object sender, RoutedEventArgs args)
    {
        if (ViewModel?.AwaitingLogin == false && sender is TextBox { DataContext: BalanceEditorRow row })
            row.FormatAmounts();
    }
    private void ApplyEstimate(object sender, RoutedEventArgs args)
    {
        if (sender is Button { DataContext: BalanceEditorRow row }) row.ApplyEstimate();
    }
    private async void DateLostFocus(object sender, RoutedEventArgs args)
    {
        if (!navigatingAway && ViewModel is { CanChangeDate: true, AwaitingLogin: false } model && !HasDialog)
            await model.CommitDateAsync(model.Context.WindowToken);
    }
    private async void GoBack(object sender, RoutedEventArgs args)
    {
        if (ReturnRequested is { } back) await back();
    }
    private void NeedAuthentication() => AuthenticationRequired?.Invoke();
    private async void LostParticipation()
    {
        if (ParticipationEnded is { } lost) await lost();
    }
    private async Task Completed(DateOnly date, bool deleted)
    {
        if (Saved is { } finish)
            savedAndReturned = await finish(date, deleted);
    }
    public void MastersChanged() => ViewModel?.MastersChanged();
    private async void RetryMasters(object sender, RoutedEventArgs args)
    {
        if (ViewModel is { } model) await model.RetryMastersAsync(model.Context.WindowToken);
    }
    private async void RetryDay(object sender, RoutedEventArgs args)
    {
        if (ViewModel is { } model) await model.RetryDayAsync(model.Context.WindowToken);
    }
    private async void RetryEstimates(object sender, RoutedEventArgs args)
    {
        if (ViewModel is { } model) await model.RetryEstimateAsync(model.Context.WindowToken);
    }
    private async void Reload(object sender, RoutedEventArgs args)
    {
        if (ViewModel is not { CanReload: true } model) return;
        await model.ReloadAsync(model.Context.WindowToken);
        if (ReferenceEquals(model, ViewModel) && !model.CanReload && !model.AwaitingLogin)
            ResetView();
    }
    private async void OpenExisting(object sender, RoutedEventArgs args)
    {
        if (ViewModel is not { CanOpenExisting: true } model || HasDialog) return;
        if (model.IsDirty && await Confirm("既存データを編集", "入力内容を破棄して、登録済みの残高を開きますか？", "破棄して開く") != ContentDialogResult.Primary)
            return;
        if (!ReferenceEquals(model, ViewModel) || !model.CanOpenExisting) return;
        await model.OpenExistingAsync(model.Context.WindowToken);
        if (ReferenceEquals(model, ViewModel) && model.OriginalDate.HasValue && !model.AwaitingLogin)
            ResetView();
    }
    private void ResetView()
    {
        FindChild<ScrollViewer>(BalanceRows)?.ChangeView(0, 0, null, true);
        FocusDate();
    }
    private async Task<ContentDialogResult> Confirm(string title, string message, string primary, string secondary = "", string cancel = "キャンセル")
    {
        if (ViewModel is not { } model || confirmation is not null || XamlRoot is null) return ContentDialogResult.None;
        var version = recoveryGeneration;
        var current = new ContentDialog { XamlRoot = XamlRoot, Title = title, Content = message, PrimaryButtonText = primary,
            SecondaryButtonText = secondary, CloseButtonText = cancel, DefaultButton = ContentDialogButton.Close };
        confirmation = current;
        try
        {
            var result = await current.ShowAsync();
            return ReferenceEquals(model, ViewModel) && recoveryGeneration == version && !model.AwaitingLogin ? result : ContentDialogResult.None;
        }
        finally { if (ReferenceEquals(confirmation, current)) confirmation = null; }
    }
    private async void Save(object sender, RoutedEventArgs args) => await SaveAsync(false);
    private async void Delete(object sender, RoutedEventArgs args) => await SaveAsync(true);
    private async void RetryWrite(object sender, RoutedEventArgs args)
    {
        if (ViewModel is { CanRetryWrite: true } model && !HasDialog)
            await model.RetryWriteAsync(model.Context.WindowToken);
    }
    private async Task<bool> SaveAsync(bool delete)
    {
        if (ViewModel is not { IsBusy: false, AwaitingLogin: false } model || HasDialog || keyboard.IsComposing) return false;
        var generation = recoveryGeneration;
        if (!delete)
            await model.CommitDateForSaveAsync(model.Context.WindowToken);
        if (!ReferenceEquals(model, ViewModel) || generation != recoveryGeneration || (delete ? !model.CanDelete : !model.CanSave))
            return false;
        if (model.OriginalDate is { } original)
        {
            var confirmation = delete ? $"登録日 {original:yyyy/MM/dd} の残高 {model.ExistingCount} 件を削除しますか？" : "この残高を更新しますか？";
            if (!delete && model.Date != original) confirmation += "\n登録日が変更されます。";
            if (!delete && model.DeleteCount != 0) confirmation += $"\n{model.DeleteCount} 件の残高が削除されます。";
            if (await Confirm(delete ? "残高の削除" : "更新の確認", confirmation, delete ? "削除" : "更新") != ContentDialogResult.Primary)
                return false;
        }
        if (!ReferenceEquals(model, ViewModel) || (delete ? !model.CanDelete : !model.CanSave)) return false;
        var forget = RememberProvisionalPosition();
        try
        {
            savedAndReturned = false;
            await model.SaveAsync(delete, model.Context.WindowToken);
            return savedAndReturned;
        }
        finally { forget?.Invoke(); }
    }
    public async Task<bool> TryLeaveAsync()
    {
        if (HasDialog || leaving || ViewModel?.IsBusy == true) return false;
        if (ViewModel is not { } model) return true;
        leaving = true;
        try
        {
            if (model.HasUnknownWrite)
                return await Confirm("結果未確認の操作があります", "保存結果を確認できていません。離れてもサーバー側の処理は取り消されません。",
                    "結果未確認のまま離れる", cancel: "結果の確認に戻る") == ContentDialogResult.Primary;
            if (!model.IsDirty) return true;
            var writable = model.CanSave;
            var result = await Confirm("未保存の内容があります", writable ? "入力内容を保存して移動しますか？" : "入力内容を破棄して閉じますか？",
                writable ? "保存して移動" : "破棄して閉じる", writable ? "破棄して移動" : "", "編集に戻る");
            if (result == ContentDialogResult.None) return false;
            return !writable || result == ContentDialogResult.Secondary || await SaveAsync(false);
        }
        finally { leaving = false; }
    }

    private sealed record Position(Control? Focus, Guid? Payment, string Id, int Start, int Length, double X, double Y);
    private Position? position;
    private Action? cancelCaretScroll;
    private static T? FindChild<T>(DependencyObject parent, Func<T, bool>? predicate = null) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T t && (predicate?.Invoke(t) ?? true)) return t;
            if (FindChild(child, predicate) is { } found) return found;
        }
        return null;
    }
    internal Action? RememberProvisionalPosition()
    {
        if (position is not null || XamlRoot is null) return null;
        var focus = FocusManager.GetFocusedElement(XamlRoot) as Control;
        var scroll = FindChild<ScrollViewer>(BalanceRows);
        var saved = position = new(focus, (focus?.DataContext as BalanceEditorRow)?.PaymentMethodId,
            focus is null ? "" : AutomationProperties.GetAutomationId(focus), (focus as TextBox)?.SelectionStart ?? 0,
            (focus as TextBox)?.SelectionLength ?? 0, scroll?.HorizontalOffset ?? 0, scroll?.VerticalOffset ?? 0);
        var version = recoveryGeneration;
        return () => { if (version == recoveryGeneration && ReferenceEquals(saved, position)) position = null; };
    }
    public void SuspendForAuthentication()
    {
        if (suspended) return;
        suspended = true;
        RememberProvisionalPosition();
        recoveryGeneration++;
        cancelCaretScroll?.Invoke();
        BalanceDate.SuppressCompletion = true;
        ViewModel?.SuspendForAuthentication();
        confirmation?.Hide();
    }
    public async Task ResumeAsync(MonetailApiClient api, CancellationToken token)
    {
        if (ViewModel is not { } model) return;
        suspended = false;
        var version = ++recoveryGeneration;
        await model.ResumeAsync(api, token);
        if (ReferenceEquals(ViewModel, model) && !model.AwaitingLogin && recoveryGeneration == version)
        {
            BalanceDate.SuppressCompletion = false;
            DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, Restore);
        }
        void Restore()
        {
            if (token.IsCancellationRequested || ViewModel != model || model.AwaitingLogin || recoveryGeneration != version ||
                !IsLoaded || position is not { } saved) return;
            var scroll = FindChild<ScrollViewer>(BalanceRows);
            scroll?.ChangeView(saved.X, saved.Y, null, true);
            BalanceRows.UpdateLayout();
            var control = saved.Payment is { } id && model.Rows.FirstOrDefault(r => r.PaymentMethodId == id) is { } row &&
                BalanceRows.ContainerFromItem(row) is { } container
                ? FindChild<Control>(container, c => AutomationProperties.GetAutomationId(c) == saved.Id)
                : saved.Payment.HasValue ? null : saved.Focus;
            if (control is { IsEnabled: true, IsLoaded: true, IsTabStop: true, Visibility: Visibility.Visible })
            {
                control.Focus(FocusState.Programmatic);
                if (control is TextBox text)
                {
                    text.Select(Math.Min(saved.Start, text.Text.Length), Math.Min(saved.Length, Math.Max(0, text.Text.Length - saved.Start)));
                    cancelCaretScroll = RecoveryCaretScroll.SuppressNext(text);
                }
            }
            scroll?.ChangeView(saved.X, saved.Y, null, true);
            position = null;
        }
    }
    public void Release()
    {
        if (ViewModel is not { } model) return;
        ViewModel = null;
        Loaded -= FirstLoad;
        ++recoveryGeneration;
        cancelCaretScroll?.Invoke();
        confirmation?.Hide();
        Bindings.StopTracking();
        model.Release();
        position = null;
        ReturnRequested = null;
        Saved = null;
        AuthenticationRequired = null;
        ParticipationEnded = null;
        IsCancellationTarget = null;
    }
}
