using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using Monetail.Windows.Client.Transport;
using Monetail.Windows.Presentation.Management;
using Windows.ApplicationModel.DataTransfer;

namespace Monetail.WinUI.Views.Management;
public sealed partial class ParticipantsPage : Page, IManagementFeature
{
    public ParticipantsManagementViewModel ViewModel { get; private set; } = null!;

    private CancellationTokenSource? reads;
    private ContentDialog? dialog;
    private Task dialogTask = Task.CompletedTask;
    public ParticipantsPage() => InitializeComponent();
    protected override void OnNavigatedTo(NavigationEventArgs args)
    {
        base.OnNavigatedTo(args);
        ViewModel = (ParticipantsManagementViewModel)args.Parameter;
        ViewModel.EditorRequested += OpenEditorAsync;
        reads = CancellationTokenSource.CreateLinkedTokenSource(ViewModel.Context.Token);
        Bindings.Update();
    }

    public Task LoadAsync() => ViewModel.LoadAsync(reads!.Token);
    public event EventHandler? ReturnRequested;
    public bool CanStay => ViewModel.CanManage || ViewModel.ShowMembersRetry && ViewModel.Context.Permissions is null;
    public bool HasDialog => dialog is not null;
    public bool CanRestoreAuthentication => ViewModel.CanRestoreAuthentication;
    public bool RequiresLeaveConfirmation => ViewModel.RequiresInvitationLeaveConfirmation;

    public async Task<bool> ConfirmLeaveAsync()
    {
        if (!RequiresLeaveConfirmation)
            return true;
        if (HasDialog || ViewModel.Context is { IsBusy: true } or { IsSuspended: true } or { IsDisposed: true })
            return false;

        var confirmation = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Name = "InvitationLeaveDialog",
            Title = "結果未確認の操作があります",
            Content = "招待の発行結果を確認できていません。離れてもサーバー側の処理は取り消されません。",
            PrimaryButtonText = "結果未確認のまま離れる",
            CloseButtonText = "結果の確認に戻る",
            DefaultButton = ContentDialogButton.Close
        };
        dialog = confirmation;
        try
        {
            using var cancellation = ViewModel.Context.Token.Register(confirmation.Hide);
            return await confirmation.ShowAsync() == ContentDialogResult.Primary && ReferenceEquals(dialog, confirmation);
        }
        finally
        {
            if (ReferenceEquals(dialog, confirmation))
                dialog = null;
        }
    }

    private async void BackFromInvitations(object sender, RoutedEventArgs args)
    {
        if (await ConfirmLeaveAsync())
            ViewModel.BackCommand.Execute(null);
    }

    private Task OpenEditorAsync()
    {
        dialog ??= ViewModel.Cancelling is null ? new ParticipantEditorDialog(ViewModel) : new InvitationCancellationDialog(ViewModel);
        dialog.XamlRoot = XamlRoot;
        return dialogTask = ShowDialogAsync(dialog);
    }

    private async Task ShowDialogAsync(ContentDialog current)
    {
        try
        {
            await current.ShowAsync();
        }
        finally
        {
            if (!ViewModel.Context.IsSuspended && ReferenceEquals(dialog, current))
            {
                ReleaseDialog();
                ViewModel.CloseEditor();
                ViewModel.CloseCancellation();
                if (!CanStay)
                    ReturnRequested?.Invoke(this, EventArgs.Empty);
            }
        }
    }

    private void ReleaseDialog()
    {
        var closing = dialog;
        dialog = null;
        if (closing is ParticipantEditorDialog participant)
            participant.Release();
        else if (closing is InvitationCancellationDialog invitation)
            invitation.Release();
        else
            closing?.Hide();
    }

    public void SuspendForAuthentication()
    {
        reads?.Cancel();
        if (dialog is ParticipantEditorDialog participant)
            participant.Suspend();
        else if (dialog is InvitationCancellationDialog)
        {
            ReleaseDialog();
            ViewModel.CloseCancellation();
        }
    }

    public async Task ResumeAsync(CancellationToken token, Action reveal)
    {
        await dialogTask.WaitAsync(token);
        token.ThrowIfCancellationRequested();
        await ViewModel.ResumeAsync(token);
        token.ThrowIfCancellationRequested();
        reveal();
        reads?.Dispose();
        reads = CancellationTokenSource.CreateLinkedTokenSource(ViewModel.Context.Token);
        ViewModel.ActivateReads(reads.Token);
        if (dialog is ParticipantEditorDialog && !ViewModel.HasEditor)
            ReleaseDialog();
        else if (dialog is ParticipantEditorDialog participant)
        {
            participant.Resuming();
            dialogTask = ShowDialogAsync(participant);
        }
    }

    private async void EditParticipant(object sender, RoutedEventArgs args)
    {
        if (sender is Button { Tag: MemberInfo member } && ViewModel.EditCommand.CanExecute(member))
            await ViewModel.EditCommand.ExecuteAsync(member);
    }

    private async void ExcludeParticipant(object sender, RoutedEventArgs args)
    {
        if (sender is Button { Tag: MemberInfo member } && ViewModel.ExcludeCommand.CanExecute(member))
            await ViewModel.ExcludeCommand.ExecuteAsync(member);
    }

    private void CopyInvitation(object sender, RoutedEventArgs args)
    {
        if (sender is not Button { Tag: LedgerInvitationInfo invitation } || !ViewModel.CanCopy(invitation))
            return;
        try
        {
            var data = new DataPackage();
            data.SetText(invitation.Url);
            Clipboard.SetContent(data);
            ViewModel.Copied(true);
        }
        catch (Exception error) when (error is System.Runtime.InteropServices.COMException or InvalidOperationException)
        {
            ViewModel.Copied(false);
        }
    }

    private void CloseNotice(InfoBar sender, InfoBarClosedEventArgs args) => ViewModel.ClearListError();
    private Visibility Show(bool value) => value ? Visibility.Visible : Visibility.Collapsed;
    private Visibility Hide(bool value) => Show(!value);
    private Visibility Error(string? value) => Show(HasError(value));
    private bool HasError(string? value) => !string.IsNullOrEmpty(value);
    public void Release()
    {
        reads?.Cancel();
        reads?.Dispose();
        reads = null;
        ReleaseDialog();
        ViewModel.EditorRequested -= OpenEditorAsync;
        ViewModel.Leave();
        ReturnRequested = null;
        Bindings.StopTracking();
    }
}
