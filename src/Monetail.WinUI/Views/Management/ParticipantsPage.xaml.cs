using Monetail.Domain.Ledgers;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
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
        ViewModel.IssuedUrlRequested += ShowIssuedUrlAsync;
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
        return await ConfirmInvitationAsync(confirmation);
    }

    private async Task<bool> ConfirmInvitationAsync(ContentDialog confirmation)
    {
        dialog = confirmation;
        ViewModel.Context.PropertyChanged += CheckPermission;
        try
        {
            using var cancellation = ViewModel.Context.Token.Register(confirmation.Hide);
            return await confirmation.ShowAsync() == ContentDialogResult.Primary && ReferenceEquals(dialog, confirmation);
        }
        finally
        {
            ViewModel.Context.PropertyChanged -= CheckPermission;
            FinishInvitationDialog(confirmation);
        }

        void CheckPermission(object? sender, System.ComponentModel.PropertyChangedEventArgs args)
        {
            if (args.PropertyName == nameof(ManagementContext.Permissions) && ViewModel.Context.Permissions is { CurrentRole: not LedgerRole.Admin })
                confirmation.Hide();
        }
    }

    private void FinishInvitationDialog(ContentDialog current)
    {
        if (!ReferenceEquals(dialog, current))
            return;
        dialog = null;
        if (ViewModel.Context.Permissions is { CurrentRole: LedgerRole.Editor or LedgerRole.Viewer })
            ReturnRequested?.Invoke(this, EventArgs.Empty);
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
        else if (closing is not null)
        {
            closing.Content = null;
            closing.Hide();
        }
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
        else
            ReleaseDialog();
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

    private async void ConfirmReissue(object sender, RoutedEventArgs args)
    {
        if (HasDialog || !ViewModel.CanReissueSelected || ViewModel.SelectedInvitation is not { } row)
            return;
        var api = ViewModel.Context.Api;
        var version = api.AdminAccessVersion(ViewModel.Context.LedgerId);
        var confirmation = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Name = "InvitationReissueDialog",
            Title = "招待の再発行",
            Content = $"有効期限が{row.Expires}の招待を再発行しますか。元のリンクは無効になります。",
            PrimaryButtonText = "再発行する",
            CloseButtonText = "キャンセル",
            DefaultButton = ContentDialogButton.Close
        };
        if (!await ConfirmInvitationAsync(confirmation))
            return;
        if (ReferenceEquals(ViewModel.Context.Api, api) && version is not null &&
            api.AdminAccessVersion(ViewModel.Context.LedgerId) == version)
            await ViewModel.ReissueAsync(row.Invitation);
    }

    private async Task ShowIssuedUrlAsync(string url, Func<bool> current)
    {
        if (HasDialog || !current())
            return;
        var result = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Name = "InvitationUrlDialog",
            Title = "招待リンク",
            Content = url,
            PrimaryButtonText = "コピー",
            CloseButtonText = "閉じる",
            DefaultButton = ContentDialogButton.Close
        };
        dialog = result;
        result.PrimaryButtonClick += Copy;
        ViewModel.Context.PropertyChanged += CheckAccess;
        try
        {
            using var cancellation = ViewModel.Context.Token.Register(Dismiss);
            await result.ShowAsync();
        }
        finally
        {
            ViewModel.Context.PropertyChanged -= CheckAccess;
            result.PrimaryButtonClick -= Copy;
            result.Content = null;
            FinishInvitationDialog(result);
        }

        void CheckAccess(object? sender, System.ComponentModel.PropertyChangedEventArgs args)
        {
            if (!current())
                Dismiss();
        }

        void Dismiss()
        {
            result.Content = null;
            result.Hide();
        }

        void Copy(ContentDialog sender, ContentDialogButtonClickEventArgs args)
        {
            args.Cancel = true;
            if (!ReferenceEquals(dialog, result) || !current() || result.Content is not string link)
            {
                Dismiss();
                return;
            }
            try
            {
                var data = new DataPackage();
                data.SetText(link);
                Clipboard.SetContent(data);
                ViewModel.Copied(true);
            }
            catch (Exception error) when (error is System.Runtime.InteropServices.COMException or InvalidOperationException)
            {
                ViewModel.Copied(false);
            }
        }
    }

    private void CloseNotice(InfoBar sender, InfoBarClosedEventArgs args) => ViewModel.ClearListError();
    private Visibility Show(bool value) => value ? Visibility.Visible : Visibility.Collapsed;
    private Visibility Hide(bool value) => Show(!value);
    private Visibility Error(string? value) => Show(HasError(value));
    private InfoBarSeverity Severity(bool information) => information ? InfoBarSeverity.Informational : InfoBarSeverity.Error;
    private bool HasError(string? value) => !string.IsNullOrEmpty(value);
    public void Release()
    {
        reads?.Cancel();
        reads?.Dispose();
        reads = null;
        ReleaseDialog();
        ViewModel.EditorRequested -= OpenEditorAsync;
        ViewModel.IssuedUrlRequested -= ShowIssuedUrlAsync;
        ViewModel.Leave();
        ReturnRequested = null;
        Bindings.StopTracking();
    }
}
