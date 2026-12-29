using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Monetail.Windows.Client.Ledgers;
using Monetail.WinUI.Input;

namespace Monetail.WinUI.Views.Ledgers;

public sealed partial class LedgerCreateDialog : ContentDialog
{
    private readonly FormKeyboard keyboard;
    private readonly Func<LedgerCreateDialog, bool, Task> submit;
    private readonly Action<LedgerCreateDialog, string> changeName;
    private bool working;
    private bool released;
    private (int Start, int Length, double Offset)? submittedPosition;

    internal LedgerCreateDialog(string name, Action<LedgerCreateDialog, string> changeName, Func<LedgerCreateDialog, bool, Task> submit)
    {
        this.changeName = changeName;
        this.submit = submit;
        InitializeComponent();
        NewLedgerName.Text = name;
        SingleLineTextPaste.Attach(NewLedgerName);
        keyboard = FormKeyboard.ForDialog(this, SubmitShortcutAsync, NewLedgerName);
    }

    internal (int Start, int Length, double Offset) Position
    {
        get => submittedPosition ?? (NewLedgerName.SelectionStart, NewLedgerName.SelectionLength, EditorScroll.VerticalOffset);
        set
        {
            NewLedgerName.Select(value.Start, value.Length);
            if (value.Offset != 0)
                EditorScroll.ChangeView(null, value.Offset, null, disableAnimation: true);
        }
    }

    internal bool StartNew { get; private set; }

    internal void Render(string primary, string close, bool readOnly, bool canSubmit, bool retryList, string? notice)
    {
        NewLedgerName.IsReadOnly = readOnly;
        PrimaryButtonText = primary;
        CloseButtonText = close;
        IsPrimaryButtonEnabled = canSubmit;
        RetryMembership.Visibility = retryList ? Visibility.Visible : Visibility.Collapsed;
        CreationNotice.Message = notice ?? "";
        CreationNotice.IsOpen = notice is not null;
    }

    internal void ShowNameError(string message)
    {
        LedgerNameError.Text = message;
        LedgerNameError.Visibility = Visibility.Visible;
        AutomationProperties.SetHelpText(NewLedgerName, message);
        NewLedgerName.Focus(FocusState.Programmatic);
    }

    private void NameChanged(object sender, TextChangedEventArgs args)
    {
        if (released)
            return;
        changeName(this, NewLedgerName.Text);
        if (LedgerNameError?.Visibility == Visibility.Visible &&
            Monetail.Domain.Text.SavedText.TryNormalize(NewLedgerName.Text, required: true, out _))
        {
            LedgerNameError.Text = "";
            LedgerNameError.Visibility = Visibility.Collapsed;
            AutomationProperties.SetHelpText(NewLedgerName, "");
        }
    }

    private void DialogOpened(ContentDialog sender, ContentDialogOpenedEventArgs args) => FocusEditor();

    private void FocusEditor()
    {
        if (RetryMembership.Visibility == Visibility.Visible)
            RetryMembership.Focus(FocusState.Programmatic);
        else
            NewLedgerName.Focus(FocusState.Programmatic);
    }

    private void DialogClosing(ContentDialog sender, ContentDialogClosingEventArgs args) =>
        args.Cancel = !released && (working || CloseButtonText.Length == 0 && !StartNew);

    private async void PrimaryClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        args.Cancel = true;
        var deferral = args.GetDeferral();
        try
        {
            await SubmitAsync(retryList: false);
            args.Cancel = !released;
        }
        finally
        {
            deferral.Complete();
        }
    }

    private async Task SubmitShortcutAsync()
    {
        await SubmitAsync(retryList: false);
        if (released)
            Hide();
    }

    private async void RetryList(object sender, RoutedEventArgs args)
    {
        await SubmitAsync(retryList: true);
        if (released)
            Hide();
    }

    private async Task SubmitAsync(bool retryList)
    {
        if (working || released || keyboard.IsComposing ||
            !(retryList ? RetryMembership.Visibility == Visibility.Visible : IsPrimaryButtonEnabled))
            return;
        if (!retryList && CloseButtonText.Length == 0)
        {
            StartNew = true;
            released = true;
            return;
        }
        // 貼り付け直後も、送信時点のコントロールから現在の入力を取得する。
        changeName(this, NewLedgerName.Text);
        submittedPosition = Position;
        working = true;
        IsEnabled = false;
        Progress.Visibility = Visibility.Visible;
        Progress.IsActive = true;
        try
        {
            await submit(this, retryList);
        }
        finally
        {
            working = false;
            submittedPosition = null;
            if (!released)
            {
                Progress.IsActive = false;
                Progress.Visibility = Visibility.Collapsed;
                IsEnabled = true;
                // 無効化で失ったフォーカスをモーダル内へ戻し、Escと標準Tab順を維持する。
                FocusEditor();
            }
        }
    }

    internal void Release()
    {
        released = true;
        if (!working)
            DispatcherQueue.TryEnqueue(Hide);
    }
}
