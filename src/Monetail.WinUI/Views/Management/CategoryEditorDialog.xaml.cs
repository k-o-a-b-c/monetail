using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Monetail.Windows.Presentation.Management;
using Monetail.WinUI.Input;

namespace Monetail.WinUI.Views.Management;
public sealed partial class CategoryEditorDialog : ContentDialog
{
    public CategoriesManagementViewModel ViewModel { get; }

    private readonly FormKeyboard keyboard;
    private bool suspended;
    private Action? restorePeriod;
    public CategoryEditorDialog(CategoriesManagementViewModel model)
    {
        ViewModel = model;
        InitializeComponent();
        SingleLineTextPaste.Attach(CategoryName);
        CategoryFrom.IsCancellationTarget = CategoryTo.IsCancellationTarget = focused => focused is Button button && Equals(button.Content, CloseButtonText);
        keyboard = FormKeyboard.ForDialog(this, SaveShortcutAsync, CategoryName, CategoryFrom, CategoryTo);
        ViewModel.Context.PropertyChanging += BeforeBusyChanges;
    }

    private void BeforeBusyChanges(object? sender, System.ComponentModel.PropertyChangingEventArgs args)
    {
        // ダイアログが無効化されるとフォーカスが移る。401が判明する前の位置を一時保持する。
        if (!suspended && args.PropertyName == nameof(ViewModel.Context.IsBusy))
            restorePeriod = ViewModel.Context.IsBusy ? null : MasterPeriodBox.RememberPosition(CategoryFrom, CategoryTo, CategoryEditorContent);
    }

    private void CategoryDialogOpened(ContentDialog sender, ContentDialogOpenedEventArgs args)
    {
        suspended = false;
        CategoryFrom.SuppressCompletion = CategoryTo.SuppressCompletion = false;
        if (restorePeriod is { } restore)
        {
            restorePeriod = null;
            restore();
        }
        else if (!ViewModel.IsDeleting)
            CategoryName.Focus(FocusState.Programmatic);
    }

    private void CategoryDialogClosing(ContentDialog sender, ContentDialogClosingEventArgs args)
    {
        args.Cancel = ViewModel.Context.IsBusy && !suspended;
        if (!args.Cancel)
            CategoryFrom.SuppressCompletion = CategoryTo.SuppressCompletion = true;
    }

    private async void SaveCategory(ContentDialog sender, ContentDialogButtonClickEventArgs args)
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
            await ViewModel.Context.RetryPermissionCheckAsync(message => ViewModel.ShowError(null, message));
            return false;
        }
        if (!ViewModel.CanSave)
            return false;
        DateOnly? from = null, to = null;
        if (!ViewModel.IsDeleting && !ViewModel.RecoveryReadOnly &&
            !MasterPeriodBox.TryCompletePeriod(CategoryFrom, CategoryTo, out from, out to))
            return false;
        var saved = await ViewModel.SaveEditorAsync(from, to);
        if (!saved && !suspended && ViewModel.InputError?.Field is { } field)
        {
            Control target = field switch
            {
                "name" => CategoryName,
                "incomeExpense" => CategoryIncome,
                "taxCategoryCode" => CategoryTax,
                "validFrom" => CategoryFrom,
                _ => CategoryTo
            };
            target.Focus(FocusState.Programmatic);
        }
        return saved;
    }

    private async void UseLatestCategory(object sender, RoutedEventArgs args)
    {
        await ViewModel.ReloadConflictCommand.ExecuteAsync(null);
        if (suspended || ViewModel.Context.IsDisposed) return;
        if (!ViewModel.HasEditor) Hide();
        else if (!ViewModel.HasRowConflict && !ViewModel.IsDeleting) CategoryName.Focus(FocusState.Programmatic);
    }

    // 401のPrimaryButton deferral中にShowAsyncの完了を待たない。
    public void Suspend()
    {
        if (!suspended) restorePeriod ??= MasterPeriodBox.RememberPosition(CategoryFrom, CategoryTo, CategoryEditorContent);
        suspended = true;
        CategoryFrom.SuppressCompletion = CategoryTo.SuppressCompletion = true;
        Hide();
    }

    public void Release()
    {
        ViewModel.Context.PropertyChanging -= BeforeBusyChanges;
        Suspend();
        Bindings.StopTracking();
    }

    private bool Not(bool value) => !value;
    private Visibility Show(bool value) => value ? Visibility.Visible : Visibility.Collapsed;
    private Visibility Hide(bool value) => Show(!value);
    private Visibility Error(string? value) => Show(!string.IsNullOrEmpty(value));
    private ContentDialogButton Default(bool deletion) => deletion ? ContentDialogButton.Close : ContentDialogButton.None;
}
