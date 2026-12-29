using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Monetail.Windows.Presentation.Management;
using Monetail.WinUI.Input;

namespace Monetail.WinUI.Views.Management;
public sealed partial class PaymentEditorDialog : ContentDialog
{
    public PaymentMethodsManagementViewModel ViewModel { get; }

    private readonly FormKeyboard keyboard;
    private bool suspended;
    private readonly MasterPeriodPosition periodPosition;
    public PaymentEditorDialog(PaymentMethodsManagementViewModel model)
    {
        ViewModel = model;
        InitializeComponent();
        SingleLineTextPaste.Attach(PaymentName);
        PaymentFrom.IsCancellationTarget = PaymentTo.IsCancellationTarget = focused => focused is Button button && Equals(button.Content, CloseButtonText);
        keyboard = FormKeyboard.ForDialog(this, SaveShortcutAsync, PaymentName, PaymentFrom, PaymentTo);
        periodPosition = new(this, PaymentFrom, PaymentTo, PaymentEditorContent);
    }

    private void PaymentDialogOpened(ContentDialog sender, ContentDialogOpenedEventArgs args)
    {
        suspended = false;
        PaymentFrom.SuppressCompletion = PaymentTo.SuppressCompletion = false;
        if (!periodPosition.Open() && !ViewModel.IsDeleting)
            (ViewModel.ChooseOwner ? (Control)PaymentOwnerChoice : PaymentName).Focus(FocusState.Programmatic);
    }

    private void PaymentDialogClosing(ContentDialog sender, ContentDialogClosingEventArgs args)
    {
        args.Cancel = ViewModel.Context.IsBusy && !suspended;
        if (!args.Cancel)
            PaymentFrom.SuppressCompletion = PaymentTo.SuppressCompletion = true;
    }

    private async void SavePayment(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        args.Cancel = true;
        var deferral = args.GetDeferral();
        try
        {
            args.Cancel = !await SaveAsync();
        }
        finally
        {
            deferral.Complete();
        }
    }

    private async Task SaveShortcutAsync()
    {
        if (!ViewModel.IsDeleting && await SaveAsync())
            Hide();
    }

    private async Task<bool> SaveAsync()
    {
        if (keyboard.IsComposing)
            return false;
        if (ViewModel.CanRetryEditorRead)
        {
            await ViewModel.RetryEditorReadAsync();
            return false;
        }
        if (ViewModel.Context.CanRetryPermissionCheck)
        {
            if (ViewModel.InputError is { Field: null, Message: ManagementContext.PermissionCheckFailure })
                ViewModel.ClearErrors(); // 操作の理由だけを次の確認結果で置き換える。元の要求は変更しない。
            await ViewModel.Context.RetryPermissionCheckAsync(message => ViewModel.ShowError(null, message));
            return false;
        }
        if (!ViewModel.CanSave)
            return false;
        DateOnly? from = null, to = null;
        if (!ViewModel.IsDeleting && !ViewModel.RecoveryReadOnly &&
            !MasterPeriodBox.TryCompletePeriod(PaymentFrom, PaymentTo, out from, out to))
            return false;
        var saved = await ViewModel.SaveEditorAsync(from, to);
        if (!saved && !suspended && ViewModel.InputError?.Field is { } field)
        {
            Control target = field switch
            {
                "name" => PaymentName,
                "hasValuation" => PaymentHasValuation,
                "validFrom" => PaymentFrom,
                _ => PaymentTo
            };
            target.Focus(FocusState.Programmatic);
        }
        return saved;
    }

    private async void UseLatestPayment(object sender, RoutedEventArgs args)
    {
        await ViewModel.ReloadConflictCommand.ExecuteAsync(null);
        if (suspended || ViewModel.Context.IsDisposed) return;
        if (!ViewModel.HasEditor) Hide();
        else if (!ViewModel.HasRowConflict && !ViewModel.IsDeleting) PaymentName.Focus(FocusState.Programmatic);
    }

    // 401のPrimaryButton deferral中にShowAsyncの完了を待たない。
    public void Suspend()
    {
        periodPosition.Suspend();
        suspended = true;
        PaymentFrom.SuppressCompletion = PaymentTo.SuppressCompletion = true;
        Hide();
    }

    public void Release()
    {
        Suspend();
        Bindings.StopTracking();
    }

    private bool Not(bool value) => !value;
    private Visibility Show(bool value) => value ? Visibility.Visible : Visibility.Collapsed;
    private Visibility Hide(bool value) => Show(!value);
    private bool HasError(string? value) => !string.IsNullOrEmpty(value);
    private Visibility Error(string? value) => Show(HasError(value));
    private ContentDialogButton Default(bool deletion) => deletion ? ContentDialogButton.Close : ContentDialogButton.None;
}
