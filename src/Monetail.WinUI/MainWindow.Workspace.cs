using Microsoft.UI.Xaml;
using Monetail.Windows.Presentation.Workspace;
using Monetail.WinUI.Views;
using Monetail.WinUI.Views.Workspace;
using Monetail.WinUI.Views.Inspections;

namespace Monetail.WinUI;

public sealed partial class MainWindow
{
    private enum WorkspaceScreen
    {
        HomePage,
        ReceiptEditor,
        TransferEditor,
        BalanceEditor,
        InspectionPage,
        AnalyticsPage,
        ManagementPage,
        LedgerChoicePage
    }

    private RecordHomePage? RecordPage => WorkspaceHost.Content as RecordHomePage;

    private Monetail.WinUI.Views.Receipts.ReceiptEditorPage? ReceiptPage => WorkspaceHost.Content as Monetail.WinUI.Views.Receipts.ReceiptEditorPage;
    private Monetail.WinUI.Views.Transfers.TransferEditorPage? TransferPage => WorkspaceHost.Content as Monetail.WinUI.Views.Transfers.TransferEditorPage;
    private Monetail.WinUI.Views.Balances.BalanceEditorPage? BalancePage => WorkspaceHost.Content as Monetail.WinUI.Views.Balances.BalanceEditorPage;

    private ManagementViewModel? management;
    private bool IsRecordPageVisible => WorkspaceHost.Visibility == Visibility.Visible && RecordPage is not null;

    private void NavigateWorkspace(WorkspaceScreen screen, object? parameter = null)
    {
        if (closed || RecordEditorActive || authentication is not null && EditorAwaitingLogin && screen == WorkspaceScreen.HomePage)
            return;
        ReleaseAuthentication();
        EndLedgerCreation();
        WorkspaceHost.Visibility = Visibility.Visible;
        WorkspaceHeader.Visibility = screen == WorkspaceScreen.LedgerChoicePage || currentLedger is null ? Visibility.Collapsed : Visibility.Visible;
        RecordSelectionIndicator.Visibility = screen is WorkspaceScreen.HomePage or WorkspaceScreen.InspectionPage or WorkspaceScreen.ReceiptEditor or WorkspaceScreen.TransferEditor or WorkspaceScreen.BalanceEditor ? Visibility.Visible : Visibility.Collapsed;
        RecordButton.SetValue(Microsoft.UI.Xaml.Automation.AutomationProperties.ItemStatusProperty,
            screen is WorkspaceScreen.HomePage or WorkspaceScreen.InspectionPage or WorkspaceScreen.ReceiptEditor or WorkspaceScreen.TransferEditor or WorkspaceScreen.BalanceEditor ? "選択中" : "");
        AnalyticsIndicator.Visibility = screen == WorkspaceScreen.AnalyticsPage ? Visibility.Visible : Visibility.Collapsed;
        AnalyticsButton.SetValue(Microsoft.UI.Xaml.Automation.AutomationProperties.ItemStatusProperty,
            screen == WorkspaceScreen.AnalyticsPage ? "選択中" : "");
        SettingsButton.SetValue(Microsoft.UI.Xaml.Automation.AutomationProperties.ItemStatusProperty,
            screen == WorkspaceScreen.ManagementPage ? "選択中" : "");
        if (screen is not (WorkspaceScreen.ReceiptEditor or WorkspaceScreen.BalanceEditor))
            inspectionReturnKind = null;
        ErrorNotice.IsOpen = false;
        ErrorNotice.Visibility = Visibility.Collapsed;
        if (screen is WorkspaceScreen.AnalyticsPage or WorkspaceScreen.ManagementPage or WorkspaceScreen.LedgerChoicePage)
            ResetMemoPanel();
        if (screen == WorkspaceScreen.HomePage)
            recordHome?.SetReportActive(false);
        if (screen == WorkspaceScreen.InspectionPage)
        {
            MemoPanel.Visibility = Visibility.Collapsed;
            recordHome?.SetReportActive(true);
        }
        if (screen == WorkspaceScreen.HomePage && RecordPage is { } current)
        {
            if (!RecordEditorActive)
                EnsureRecordHome();
            current.SetViewModel(recordHome);
            current.Resume();
            ShowMemoPanel();
            return;
        }

        if (screen == WorkspaceScreen.ManagementPage && ManagementPage is not null)
            return;

        SuspendRecordReads();
        ReleaseWorkspace();
        WorkspaceHost.Visibility = Visibility.Visible;
        switch (screen)
        {
            case WorkspaceScreen.HomePage:
                EnsureRecordHome();
                WorkspaceHost.Navigate(typeof(RecordHomePage), recordHome);
                var home = (RecordHomePage)WorkspaceHost.Content;
                home.Failed += WorkspaceFailed;
                home.InspectionRequested += OpenInspectionFromHome;
                home.ConfigureLayout(layoutSettings);
                break;
            case WorkspaceScreen.ReceiptEditor:
                WorkspaceHost.Navigate(typeof(Monetail.WinUI.Views.Receipts.ReceiptEditorPage), parameter);
                ReceiptPage!.IsCancellationTarget = IsEditorLeaveTarget;
                ReceiptPage.ReturnRequested += BackFromReceiptEditorAsync;
                ReceiptPage.RetryMastersRequested += RetryReceiptMastersAsync;
                ReceiptPage.CategoryUnavailable += ReportReceiptCategoryErrorAsync;
                ReceiptPage.AuthenticationRequired += StopEditorAuthentication;
                ReceiptPage.Saved += ReceiptSavedAsync;
                break;
            case WorkspaceScreen.TransferEditor:
                WorkspaceHost.Navigate(typeof(Monetail.WinUI.Views.Transfers.TransferEditorPage), parameter);
                TransferPage!.IsCancellationTarget = IsEditorLeaveTarget;
                TransferPage.ReturnRequested += BackTransferAsync;
                TransferPage.RetryMastersRequested += RetryTransferMastersAsync;
                TransferPage.Saved += TransferSavedAsync;
                break;
            case WorkspaceScreen.BalanceEditor:
                WorkspaceHost.Navigate(typeof(Monetail.WinUI.Views.Balances.BalanceEditorPage), parameter);
                BalancePage!.IsCancellationTarget = IsEditorLeaveTarget;
                BalancePage.ReturnRequested += BackBalanceAsync;
                BalancePage.Saved += FinishBalanceAsync;
                BalancePage.AuthenticationRequired += StopEditorAuthentication;
                BalancePage.ParticipationEnded += () => ShowMembershipAfterRemovalAsync(connection.Api, lifetime.Token);
                break;
            case WorkspaceScreen.InspectionPage:
                WorkspaceHost.Navigate(typeof(InspectionPage));
                InspectionPage!.ReturnRequested += BackFromInspection;
                InspectionPage.OpenRequested += OpenInspectionRowAsync;
                InspectionPage.ReadFailed += InspectionReadFailed;
                break;
            case WorkspaceScreen.AnalyticsPage:
                EnsureRecordHome();
                recordHome!.SetReportActive(true);
                WorkspaceHost.Navigate(typeof(Views.Reports.ReportsPage));
                ReportsPage!.ReadFailed += ReportReadFailed;
                _ = LoadReportAsync();
                break;
            case WorkspaceScreen.ManagementPage:
                EnsureManagement();
                WorkspaceHost.Navigate(typeof(ManagementPage), management);
                var settings = (ManagementPage)WorkspaceHost.Content;
                settings.LayoutSettings = layoutSettings;
                settings.LayoutError = ShowError;
                settings.ReturnRequested += ReturnFromManagement;
                settings.LoadLedgerChoices = LoadManagementLedgerListAsync;
                settings.ConfirmOrderLeave = () => ConfirmOrderLeaveAsync();
                break;
            case WorkspaceScreen.LedgerChoicePage:
                WorkspaceHost.Navigate(typeof(LedgerChoiceView));
                var choices = (LedgerChoiceView)WorkspaceHost.Content;
                BindLedgerChoices(choices, managementList: false);
                break;
        }
        if (screen is WorkspaceScreen.HomePage or WorkspaceScreen.ReceiptEditor or WorkspaceScreen.TransferEditor or WorkspaceScreen.BalanceEditor)
            ShowMemoPanel();
    }

    private async void WorkspaceFailed(RecordHomePage sender, string message, Exception? error)
    {
        if (closed || !ReferenceEquals(sender, RecordPage) || !IsRecordPageVisible)
            return;
        if (error is null || !await HandleRecordReadFailureAsync(error))
            ShowError(message);
    }

    private void ReleaseWorkspace()
    {
        if (WorkspaceHost.Content is RecordHomePage records)
            records.Release();
        if (WorkspaceHost.Content is ManagementPage settings)
        {
            settings.ReturnRequested -= ReturnFromManagement;
            settings.Release();
        }
        if (ReportsPage is { } report)
        {
            report.ReadFailed -= ReportReadFailed;
            report.Release();
            retainedReport = null;
        }
        InspectionPage?.Release();
        (WorkspaceHost.Content as LedgerChoiceView)?.Release();
        ReceiptPage?.Release();
        TransferPage?.Release();
        BalancePage?.Release();
        WorkspaceHost.Content = null;
    }

    private void HideWorkspace()
    {
        SuspendRecordReads();
        if (retainedReport is null && paymentMemos?.AwaitingLogin != true && (!RecordEditorActive || !EditorAwaitingLogin) && management?.Context.IsSuspended != true && listRecoveryOwner is null && renameRecovery is null && creationOwner is null)
            ReleaseWorkspace();
        WorkspaceHost.Visibility = WorkspaceHeader.Visibility = MemoPanel.Visibility = Visibility.Collapsed;
    }
}
