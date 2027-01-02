using System.Net;
using Microsoft.UI.Xaml;
using Monetail.Windows.Authentication;
using Monetail.Windows.Client.Transport;
using Monetail.Windows.Presentation.Reports;
using Monetail.WinUI.Views.Reports;

namespace Monetail.WinUI;

public sealed partial class MainWindow
{
    private ReportsPage? ReportsPage => WorkspaceHost.Content as ReportsPage;
    private (Guid AccountId, string Origin, Guid LedgerId)? retainedReport;

    private async void ShowAnalytics(object sender, RoutedEventArgs args)
    {
        if (LedgerNavigationBlocked || ReportsPage is not null || currentLedger is not { } ledger || account is not { } owner)
            return;
        var source = WorkspaceHost.Content;
        var fromEditor = RecordEditorActive;
        if (!await ConfirmOrderLeaveAsync() || ManagementPage is { } settings && !await settings.ConfirmInvitationLeaveAsync() ||
            !await ConfirmRecordDepartureAsync() || closed || authentication is not null ||
            !ReferenceEquals(source, WorkspaceHost.Content) && !(fromEditor && IsRecordListPageVisible) ||
            !ReferenceEquals(owner, account) || ledger.LedgerId != currentLedger?.LedgerId)
            return;
        ResetRecordEditorsForDeparture();
        NavigateWorkspace(WorkspaceScreen.AnalyticsPage);
    }

    private Task LoadReportAsync() => ReportsPage is { } page && currentLedger is { } ledger && receiptSearch is { } search
        ? page.OpenAsync(new ReportsViewModel(ledger.LedgerId, connection.Api, search) { Filters = page.SavedFilters }, layoutSettings)
        : Task.CompletedTask;

    private async void ReportReadFailed(Exception error)
    {
        // VMのプロパティ通知中にページを破棄しない。直後の画面離脱・再取得を先に確認する。
        var model = ReportsPage?.ViewModel;
        await Task.Yield();
        if (closed || authentication is not null || model is null || !ReferenceEquals(model, ReportsPage?.ViewModel) ||
            !ReferenceEquals(error, model.Failure)) return;
        if (error is AuthenticationRejectedException or AuthenticationContextChangedException)
            NavigateToLogin("集計の取得には、もう一度ログインしてください。");
        else if (error is LedgerRequestException { StatusCode: HttpStatusCode.NotFound } ||
            currentLedger is { } ledger && connection.Api.LedgerPermissions(ledger.LedgerId) is { CurrentRole: null })
            await ShowMembershipAfterRemovalAsync(connection.Api, lifetime.Token);
    }
}
