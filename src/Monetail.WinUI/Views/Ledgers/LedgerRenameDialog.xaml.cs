using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Monetail.Windows.Presentation.Management;
using Monetail.WinUI.Input;

namespace Monetail.WinUI.Views.Ledgers;

public sealed partial class LedgerRenameDialog : ContentDialog
{
    public LedgerRenameViewModel Model { get; }
    private readonly Func<Task> submit;
    private readonly FormKeyboard keyboard;
    private bool working;
    private bool released;

    internal LedgerRenameDialog(LedgerRenameViewModel model, Func<Task> submit)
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
    private void DialogClosing(ContentDialog sender, ContentDialogClosingEventArgs args) => args.Cancel = working && !released;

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

    private async Task SubmitAsync()
    {
        if (working || released || keyboard.IsComposing || !MaySubmit(Model.CanSave, Model.NeedsPermissionCheck))
            return;
        working = true;
        IsEnabled = false;
        try
        {
            await submit();
        }
        finally
        {
            working = false;
            IsEnabled = true;
            if (!released && Model.HasNameError)
                RenameText.Focus(FocusState.Programmatic);
        }
    }

    private void Adopt(object sender, RoutedEventArgs args)
    {
        if (!working)
            Model.AdoptLatest();
        RenameText.Focus(FocusState.Programmatic);
    }

    public void Release()
    {
        released = true;
        Hide();
        Bindings.StopTracking();
    }
}
