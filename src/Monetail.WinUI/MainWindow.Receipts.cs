using Monetail.Windows.Client.Transport;
using Monetail.Windows.Authentication;
using System.ComponentModel;
using Monetail.Windows.Client.Ledgers;
using Monetail.Windows.Client.Receipts;
using Monetail.Windows.Presentation.Balances;
using Monetail.Windows.Presentation.Receipts;
using Monetail.Windows.Presentation.Transfers;
using Monetail.Windows.Presentation.Workspace;

namespace Monetail.WinUI;

public sealed partial class MainWindow
{
    private RecordHomeViewModel? recordHome;
    private ReceiptListViewModel? ReceiptListModel => recordHome?.Receipts;
    private TransferListViewModel? TransferListModel => recordHome?.Transfers;
    private BalanceListViewModel? BalanceListModel => recordHome?.Balances;
    private RecordSearchState? recordSearch => recordHome?.Search;
    private ReceiptSearchState? receiptSearch => recordSearch?.Receipts;

    internal bool ReceiptHomeReady => account is null || (ReceiptListModel is { HasLoaded: true } or { Failure: not null }) && TransferHomeReady &&
        (BalanceListModel is { HasLoaded: true } or { Failure: not null });
    internal bool TransferHomeReady => account is null || TransferListModel is { HasLoaded: true } or { Failure: not null };

    private void InitializeReceipts() => connection.MastersChanged += ReceiptMasterChanged;
    private void EnsureRecordHome()
    {
        if (recordHome is not null || account is null || currentLedger is null)
            return;
        recordHome = new(currentLedger.Value.LedgerId, DateOnly.FromDateTime(DateTime.Now),
            connection.Api, lifetime.Token);
        recordHome.Receipts.OpenRequested += OpenReceiptEditorAsync;
        recordHome.Transfers.OpenRequested += OpenTransferEditorAsync;
        recordHome.Balances.OpenRequested += OpenBalanceEditorAsync;
        recordHome.Receipts.PropertyChanged += ReceiptListChanged;
        recordHome.Transfers.PropertyChanged += ReceiptListChanged;
        recordHome.Balances.PropertyChanged += ReceiptListChanged;
        recordHome.RetryReceiptRequested += RetryReceiptOpeningAsync;
        recordHome.RetryTransferRequested += RetryTransferOpeningAsync;
        recordHome.RetryBalanceRequested += RetryBalanceOpeningAsync;
        UpdateReceiptActions();
        UpdateTransferActions();
        UpdateBalanceActions();
    }

    private Task RetryReceiptOpeningAsync() => OpenReceiptEditorAsync(receiptOpenRetryId);
    private Task RetryTransferOpeningAsync() => OpenTransferEditorAsync(transferOpenRetry);
    private Task RetryBalanceOpeningAsync() => OpenBalanceEditorAsync(balanceOpenRetry);
    private void ResetRecordHome()
    {
        RecordPage?.Suspend();
        if (recordHome is { } model)
        {
            model.Receipts.OpenRequested -= OpenReceiptEditorAsync;
            model.Transfers.OpenRequested -= OpenTransferEditorAsync;
            model.Balances.OpenRequested -= OpenBalanceEditorAsync;
            model.Receipts.PropertyChanged -= ReceiptListChanged;
            model.Transfers.PropertyChanged -= ReceiptListChanged;
            model.Balances.PropertyChanged -= ReceiptListChanged;
            model.RetryReceiptRequested -= RetryReceiptOpeningAsync;
            model.RetryTransferRequested -= RetryTransferOpeningAsync;
            model.RetryBalanceRequested -= RetryBalanceOpeningAsync;
            model.Dispose();
            recordHome = null;
        }

        if (RecordPage is not null && !RecordEditorActive)
            ReleaseWorkspace();
        else
            RecordPage?.SetViewModel(null);
    }

    private async void ReceiptMasterChanged(MonetailApiClient api, Guid ledger, long version)
    {
        if (!DispatcherQueue.HasThreadAccess)
        {
            DispatcherQueue.TryEnqueue(() => ReceiptMasterChanged(api, ledger, version));
            return;
        }

        if (!ReferenceEquals(api, connection.Api) || currentLedger?.LedgerId != ledger || closed || !api.IsMasterChangeCurrent(version))
            return;
        management?.Context.RefreshPermissions();
        ReceiptPage?.MastersChanged();
        TransferPage?.MastersChanged();
        BalancePage?.MastersChanged();
        var home = recordHome;
        var filtersChanged = home?.MastersChanged(ledger) == true;
        ReturnFromLostAdministration();
        UpdateReceiptActions();
        UpdateTransferActions();
        UpdateBalanceActions();
        InspectionPage?.ViewModel?.MastersChanged();
        if (ReportsPage?.ViewModel is { } report) await report.MastersChangedAsync();
        if (paymentMemos is { AwaitingLogin: false } panel)
            await panel.MastersChangedAsync();
        if (filtersChanged && ReferenceEquals(home, recordHome) && IsRecordPageVisible && !RecordEditorActive && RecordPage is { } page)
            await page.RefreshMasterFiltersAsync();
    }

    private async void ReceiptListChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (closed || (sender != ReceiptListModel && sender != TransferListModel && sender != BalanceListModel) || args.PropertyName != "Failure")
            return;
        var failure = sender switch
        {
            ReceiptListViewModel receipts => receipts.Failure,
            TransferListViewModel transfers => transfers.Failure,
            BalanceListViewModel balances => balances.Failure,
            _ => null
        };
        if (failure is not null && !RecordEditorActive && IsRecordPageVisible)
            await HandleRecordReadFailureAsync(failure);
        UpdateTransferActions();
        UpdateBalanceActions();
    }

    private async Task<bool> HandleRecordReadFailureAsync(Exception failure)
    {
        if (failure is AuthenticationRejectedException or AuthenticationContextChangedException)
        {
            NavigateToLogin("ログインを継続できません。もう一度ログインしてください。");
            return true;
        }
        if (currentLedger is not { } ledger || account is null)
            return false;
        var api = connection.Api;
        var permissions = api.LedgerPermissions(ledger.LedgerId);
        if (permissions is { CurrentRole: null })
            await RunAsync(() => ShowMembershipAfterRemovalAsync(api, lifetime.Token));
        else if (permissions is null && !busy)
            ShowPermissionCheckError(ledger.LedgerId, api);
        else
            return false;
        return true;
    }

    private void UpdateReceiptActions()
    {
        if (ReceiptListModel is { } model)
            model.CanRegister = account is not null && receiptOpening is null && currentLedger is { } ledger &&
                Monetail.Windows.Client.Transfers.TransferEditorRules.CanCreate(connection.Api.LedgerPermissions(ledger.LedgerId));
    }

    private void UpdateTransferActions()
    {
        if (TransferListModel is { } model)
            model.CanRegister = account is not null && transferOpening is null && currentLedger is { } ledger && TransferMethods is not null &&
                Monetail.Windows.Client.Transfers.TransferEditorRules.CanCreate(connection.Api.LedgerPermissions(ledger.LedgerId));
    }
}
