using System.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using Monetail.Windows.Presentation.Workspace;
using Monetail.WinUI.Views.Management;

namespace Monetail.WinUI.Views.Workspace;
public sealed partial class ManagementPage : Page
{
    public ManagementViewModel ViewModel { get; private set; } = null!;
    private ContentDialog? layoutResetDialog;
    internal HomeLayoutSettings? LayoutSettings { get; set; }
    internal Action<string>? LayoutError { get; set; }
    public bool HasDialog => layoutResetDialog is not null || Feature?.HasDialog == true;
    public bool CanRestoreAuthentication => Feature?.CanRestoreAuthentication == true;
    public LedgerChoiceView? LedgerChoices => DetailsHost.Content as LedgerChoiceView;
    public Func<LedgerChoiceView, Task>? LoadLedgerChoices { get; set; }
    public Func<Task<bool>>? ConfirmOrderLeave { get; set; }
    internal Page? MasterOrderPage => Feature switch
    {
        PeoplePage { ViewModel.IsOrdering: true } people => people,
        CategoriesPage { ViewModel.IsOrdering: true } categories => categories,
        PaymentMethodsPage { ViewModel.IsOrdering: true } payments => payments,
        _ => null
    };
    public bool RequiresInvitationLeaveConfirmation => Feature is ParticipantsPage { RequiresLeaveConfirmation: true };

    public Task<bool> ConfirmInvitationLeaveAsync() =>
        Feature is ParticipantsPage participants ? participants.ConfirmLeaveAsync() : Task.FromResult(true);

    public event EventHandler? ReturnRequested;
    public bool MustLeaveParticipants => Feature is ParticipantsPage { CanStay: false, HasDialog: false };
    private IManagementFeature? Feature => DetailsHost.Content as IManagementFeature;

    public ManagementPage() => InitializeComponent();
    protected override void OnNavigatedTo(NavigationEventArgs args)
    {
        base.OnNavigatedTo(args);
        ViewModel = (ManagementViewModel)args.Parameter;
        ViewModel.PropertyChanged += ModelChanged;
        ViewModel.NavigationRequested += OpenSectionAsync;
        Bindings.Update();
        RenderSelection();
    }

    public async Task OpenSectionAsync(ManagementSection section)
    {
        if (HasDialog || ConfirmOrderLeave is not { } confirm || ViewModel.Context.IsBusy || ViewModel.Context.IsSuspended)
            return;
        if (section == ManagementSection.Logout)
        {
            RenderSelection();
            await ViewModel.LogoutAsync();
            return;
        }
        var details = DetailsHost.Content;
        if (details is not null && section == ViewModel.SelectedSection)
            return;
        if (!await confirm() || !await ConfirmInvitationLeaveAsync() ||
            ConfirmOrderLeave is null || !ReferenceEquals(details, DetailsHost.Content) || ViewModel.Context.IsSuspended)
        {
            if (ConfirmOrderLeave is not null)
                RenderSelection();
            return;
        }

        ReleaseDetails();
        ViewModel.SelectedSection = section;
        RenderSelection();
        switch (section)
        {
            case ManagementSection.Ledgers:
                DetailsHost.Navigate(typeof(LedgerChoiceView));
                if (LedgerChoices is { } choices && LoadLedgerChoices is not null)
                    await LoadLedgerChoices(choices);
                break;
            case ManagementSection.People:
                DetailsHost.Navigate(typeof(PeoplePage), ViewModel.People);
                break;
            case ManagementSection.Categories:
                DetailsHost.Navigate(typeof(CategoriesPage), ViewModel.Categories);
                break;
            case ManagementSection.Payments:
                DetailsHost.Navigate(typeof(PaymentMethodsPage), ViewModel.Payments);
                break;
            case ManagementSection.Participants:
                if (!ViewModel.ParticipantsVisible)
                    return;
                DetailsHost.Navigate(typeof(ParticipantsPage), ViewModel.Participants);
                break;
            case ManagementSection.Connection:
                DetailsHost.Navigate(typeof(ConnectionSettingsPage), ViewModel.CreateConnectionSettings());
                break;
            case ManagementSection.Account:
                DetailsHost.Navigate(typeof(AccountPage), ViewModel);
                break;
        }

        if (Feature is { } feature)
        {
            feature.ReturnRequested += ReturnFromFeature;
            await feature.LoadAsync();
        }
    }

    public LedgerChoiceView ShowLedgerChoices()
    {
        ReleaseDetails();
        ViewModel.SelectedSection = ManagementSection.Ledgers;
        RenderSelection();
        DetailsHost.Navigate(typeof(LedgerChoiceView));
        return LedgerChoices!;
    }

    private void ModelChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName == nameof(ManagementViewModel.SelectedSection))
            RenderSelection();
    }

    private void RenderSelection() => ManagementNavigation.SelectedItem = ManagementNavigation.MenuItems.OfType<NavigationViewItem>().Single(item => Equals(item.Tag, ViewModel.SelectedSection.ToString()));
    private async void SelectManagement(object sender, NavigationViewSelectionChangedEventArgs args)
    {
        if (ViewModel is null || args.SelectedItem is not NavigationViewItem { Tag: string value } || !Enum.TryParse<ManagementSection>(value, out var section) || section == ViewModel.SelectedSection)
            return;
        if (!ViewModel.SelectCommand.CanExecute(section))
        {
            RenderSelection();
            return;
        }

        await ViewModel.SelectCommand.ExecuteAsync(section);
    }

    private async void InvokeManagement(NavigationView sender, NavigationViewItemInvokedEventArgs args)
    {
        if (args.InvokedItemContainer != ResetLayoutNavigation || LayoutSettings is not { } settings ||
            ViewModel.Context is { IsBusy: true } or { IsSuspended: true } or { IsDisposed: true } ||
            !ViewModel.SelectCommand.CanExecute(ViewModel.SelectedSection) || HasDialog)
            return;

        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Name = "LayoutResetDialog",
            Title = "表示レイアウトをリセット",
            Content = "表示レイアウトを初期状態に戻しますか？",
            PrimaryButtonText = "リセット",
            CloseButtonText = "キャンセル",
            DefaultButton = ContentDialogButton.Close
        };
        layoutResetDialog = dialog;
        try
        {
            if (await dialog.ShowAsync() == ContentDialogResult.Primary &&
                ReferenceEquals(layoutResetDialog, dialog) && !ViewModel.Context.IsDisposed && !ViewModel.Context.IsSuspended)
                settings.Reset();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            LayoutError?.Invoke("表示レイアウトをリセットできませんでした。");
        }
        finally
        {
            if (ReferenceEquals(layoutResetDialog, dialog))
                layoutResetDialog = null;
        }
    }

    private void CloseLayoutReset()
    {
        var dialog = layoutResetDialog;
        layoutResetDialog = null;
        dialog?.Hide();
    }

    public bool SuspendForAuthentication()
    {
        CloseLayoutReset();
        if (ViewModel.Context.IsSuspended)
        {
            CancelRecoveryRead();
            return true;
        }
        if (!CanRestoreAuthentication)
            return false;
        ViewModel.Context.IsSuspended = true;
        Feature?.SuspendForAuthentication();
        return true;
    }

    private CancellationTokenSource? recoveryRead;

    public async Task<bool> ResumeAsync(CancellationToken token, Action reveal)
    {
        if (Feature is not { } feature || recoveryRead is not null)
            return false;
        var context = ViewModel.Context;
        using var read = CancellationTokenSource.CreateLinkedTokenSource(token, context.Token);
        recoveryRead = read;
        try
        {
            await feature.ResumeAsync(read.Token, () =>
            {
                read.Token.ThrowIfCancellationRequested();
                if (!ReferenceEquals(Feature, feature) || !context.IsSuspended)
                    throw new OperationCanceledException(read.Token);
                reveal();
                context.IsSuspended = false;
            });
            return ReferenceEquals(Feature, feature) && !context.IsSuspended;
        }
        catch (Exception error) when (read.IsCancellationRequested &&
            error is OperationCanceledException or Monetail.Windows.Authentication.AuthenticationRejectedException or
                Monetail.Windows.Authentication.AuthenticationContextChangedException or
                Monetail.Windows.Authentication.DefiniteApiResponseException or Monetail.Windows.Authentication.ApiConnectionException)
        {
            return false;
        }
        finally
        {
            if (ReferenceEquals(recoveryRead, read))
                recoveryRead = null;
        }
    }

    private void ReturnFromFeature(object? sender, EventArgs args) => ReturnRequested?.Invoke(this, EventArgs.Empty);

    private void CancelRecoveryRead()
    {
        var read = recoveryRead;
        recoveryRead = null;
        read?.Cancel();
    }

    private void ReleaseDetails()
    {
        CancelRecoveryRead();
        if (Feature is { } feature)
        {
            feature.ReturnRequested -= ReturnFromFeature;
            feature.Release();
        }
        LedgerChoices?.Release();
        (DetailsHost.Content as AccountPage)?.Release();
        (DetailsHost.Content as ConnectionSettingsPage)?.Release();
        DetailsHost.Content = null;
    }

    private Visibility Show(bool value) => value ? Visibility.Visible : Visibility.Collapsed;
    public void Release()
    {
        CloseLayoutReset();
        LayoutSettings = null;
        LayoutError = null;
        if (ViewModel is not null)
        {
            ViewModel.PropertyChanged -= ModelChanged;
            ViewModel.NavigationRequested -= OpenSectionAsync;
        }

        ReleaseDetails();
        ReturnRequested = null;
        LoadLedgerChoices = null;
        ConfirmOrderLeave = null;
        Bindings.StopTracking();
    }

    protected override void OnNavigatedFrom(NavigationEventArgs args)
    {
        Release();
        base.OnNavigatedFrom(args);
    }
}
