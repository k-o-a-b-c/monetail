using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Monetail.Windows.Presentation.Management;
using Monetail.WinUI.Input;

namespace Monetail.WinUI.Views.Ledgers;

public sealed partial class LedgerRenameDialog : ContentDialog
{
    public LedgerRenameViewModel Model { get; }
    private readonly Func<bool, Task> submit;
    private readonly FormKeyboard keyboard;
    private bool working;
    internal bool IsReleased { get; private set; }

    internal LedgerRenameDialog(LedgerRenameViewModel model, Func<bool, Task> submit)
    {
        Model = model;
        this.submit = submit;
        InitializeComponent();
        SingleLineTextPaste.Attach(RenameText);
        keyboard = FormKeyboard.ForDialog(this, SubmitAsync, RenameText);
    }

    private bool MaySubmit(bool save, bool retry) => save || retry;
    private Visibility Show(bool value) => value ? Visibility.Visible : Visibility.Collapsed;
    private void DialogOpened(ContentDialog sender, ContentDialogOpenedEventArgs args) => RenameText.Focus(FocusState.Programmatic);
    private void DialogClosing(ContentDialog sender, ContentDialogClosingEventArgs args) => args.Cancel = working && !IsReleased;

    private async void PrimaryClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        args.Cancel = true;
        var deferral = args.GetDeferral();
        try
        {
            await SubmitAsync();
        }
        finally
        {
            deferral.Complete();
        }
    }

    private Task SubmitAsync() => SubmitAsync(reload: false);
    private async void Reload(object sender, RoutedEventArgs args) => await SubmitAsync(reload: true);

    private async Task SubmitAsync(bool reload)
    {
        if (working || IsReleased || keyboard.IsComposing || !(reload ? Model.CanReload : MaySubmit(Model.CanSave, Model.NeedsPermissionCheck)))
            return;
        working = true;
        IsEnabled = false;
        try
        {
            await submit(reload);
        }
        finally
        {
            working = false;
            IsEnabled = true;
            if (!IsReleased && (Model.HasNameError || reload && !Model.IsReadOnly))
                RenameText.Focus(FocusState.Programmatic);
        }
    }

    public void Release()
    {
        if (IsReleased)
            return;
        IsReleased = true;
        Hide();
        Bindings.StopTracking();
    }
}
