using System.Net;
using Microsoft.UI.Xaml;
using Monetail.Windows.Authentication;
using Monetail.Windows.Client.Transport;
using Monetail.Windows.Presentation.Inspections;
using Monetail.WinUI.Views.Inspections;

namespace Monetail.WinUI;

public sealed partial class MainWindow
{
    private InspectionPage? InspectionPage => WorkspaceHost.Content as InspectionPage;
    private bool IsInspectionVisible => WorkspaceHost.Visibility == Visibility.Visible && InspectionPage is not null;
    private bool IsRecordListPageVisible => IsInspectionVisible || IsRecordPageVisible;
    // 編集画面からの復帰先だけを保持する。点検の行・金額・カーソルは再取得する。
    private InspectionKind? inspectionReturnKind;
    private (Guid AccountId, string Origin, Guid LedgerId)? retainedInspection;
    private InspectionKind retainedInspectionKind;

    private async void OpenInspectionFromHome()
    {
        if (LedgerNavigationBlocked || !IsRecordPageVisible || currentLedger is null)
            return;
        await ShowInspectionAsync(InspectionKind.Receipts);
    }

    private async Task ShowInspectionAsync(InspectionKind kind)
    {
        if (closed || account is null || currentLedger is not { } ledger)
            return;
        NavigateWorkspace(WorkspaceScreen.InspectionPage);
        if (InspectionPage is { } page)
            await page.OpenAsync(new(ledger.LedgerId, connection.Api, kind));
    }

    private void BackFromInspection()
    {
        if (!closed && IsInspectionVisible)
            NavigateWorkspace(WorkspaceScreen.HomePage);
    }

    private Task OpenInspectionRowAsync(InspectionItem row) => row switch
    {
        ReceiptInspectionItem receipt => OpenReceiptEditorAsync(receipt.ReceiptId),
        BalanceInspectionItem balance => OpenBalanceEditorAsync(balance.Date),
        _ => Task.CompletedTask
    };

    private async void InspectionReadFailed(Exception error)
    {
        var model = InspectionPage?.ViewModel;
        await Task.Yield();
        if (closed || authentication is not null || model is null ||
            !ReferenceEquals(model, InspectionPage?.ViewModel) || !ReferenceEquals(error, model.Failure))
            return;
        if (error is AuthenticationRejectedException or AuthenticationContextChangedException)
            NavigateToLogin("点検一覧の取得には、もう一度ログインしてください。");
        else if (error is LedgerRequestException { StatusCode: HttpStatusCode.NotFound } ||
            currentLedger is { } ledger && connection.Api.LedgerPermissions(ledger.LedgerId) is { CurrentRole: null })
            await ShowMembershipAfterRemovalAsync(connection.Api, lifetime.Token);
    }
}
