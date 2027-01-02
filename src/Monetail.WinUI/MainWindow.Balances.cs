using Monetail.Domain.Ledgers;
using Monetail.Windows.Authentication;
using Monetail.Windows.Client.Transport;
using Monetail.Windows.Presentation.Balances;
using Monetail.Windows.Presentation.Inspections;

namespace Monetail.WinUI;

public sealed partial class MainWindow
{
    private CancellationTokenSource? balanceOpening;
    private DateOnly? balanceOpenRetry;

    private void UpdateBalanceActions()
    {
        if (BalanceListModel is not { } list)
            return;
        var permissions = currentLedger is { } ledger ? connection.Api.LedgerPermissions(ledger.LedgerId) : null;
        list.CanRegister = account is not null && balanceOpening is null &&
            LedgerWriteRules.CanStartPaymentRecord(permissions?.CurrentRole, permissions?.MyPersonId);
    }

    internal async Task OpenBalanceEditorAsync(DateOnly? date)
    {
        if (busy || closed || ManagementDialogOpen || balanceOpening is not null || transferOpening is not null ||
            receiptOpening is not null || RecordEditorActive || !IsRecordListPageVisible || account is null ||
            currentLedger is null || recordHome is not { } home)
            return;
        var inspection = InspectionPage;
        var source = WorkspaceHost.Content;
        var context = CreateRecordEditorContext();
        using var pending = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        balanceOpening = pending;
        balanceOpenRetry = date;
        if (inspection is not null)
            inspection.SetOpening(true);
        else
            home.BalanceOpening = new("残高を読み込み中…", true, false);
        UpdateBalanceActions();
        bool Current() => ReferenceEquals(balanceOpening, pending) && !pending.IsCancellationRequested && !closed &&
            ReferenceEquals(home, recordHome) && ReferenceEquals(context.Api, connection.Api) && EditorContextMatches(context) && IsRecordListPageVisible && ReferenceEquals(source, WorkspaceHost.Content);
        try
        {
            if (context.Api.LedgerPermissions(context.LedgerId) is null)
                await context.Api.GetLedgerAsync(context.LedgerId, pending.Token);
            if (!Current())
                return;
            var model = await BalanceEditorViewModel.OpenAsync(context, date, pending.Token);
            if (!Current())
            {
                model?.Release();
                return;
            }
            if (model is null)
            {
                var message = date.HasValue ? "この登録日の残高は削除されました。" : "残高を登録する権限がありません。";
                if (inspection is { ViewModel: { } inspectionModel })
                {
                    if (date.HasValue)
                    {
                        recordHome?.InvalidateAfterInspection(InspectionKind.Balances);
                        await inspectionModel.RefreshAsync(pending.Token);
                    }
                    if (Current())
                        inspection.SetOpening(false, message);
                }
                else
                {
                    home.BalanceOpening = new(message, false, false);
                    if (date.HasValue)
                        await home.Balances.StartAsync(home.Search.BalanceQuery(), pending.Token);
                }
                return;
            }
            RecordPage?.RememberPositions();
            home.BalanceOpening = null;
            inspectionReturnKind = inspection?.ViewModel?.Kind;
            NavigateWorkspace(WorkspaceScreen.BalanceEditor, model);
        }
        catch (OperationCanceledException) when (pending.IsCancellationRequested) { }
        catch (Exception error) when (error is AuthenticationRejectedException or AuthenticationContextChangedException)
        {
            if (Current())
                NavigateToLogin("ログインを継続できません。もう一度ログインしてください。");
        }
        catch (Exception error) when (error is LedgerRequestException or OperationCanceledException &&
            context.Api.LedgerPermissions(context.LedgerId) is { CurrentRole: null })
        {
            if (Current())
                await ShowMembershipAfterRemovalAsync(context.Api, lifetime.Token);
        }
        catch (Exception error) when (error is DefiniteApiResponseException or ApiConnectionException or HttpRequestException or OperationCanceledException)
        {
            if (Current())
            {
                var message = error is ApiConnectionException { SizeFailure: ResponseSizeFailure.FixedResponse }
                    ? "取得データ量が上限を超えています。" : "残高またはマスタ情報を取得できませんでした。";
                if (inspection is not null)
                    inspection.SetOpening(false, message, true);
                else
                    home.BalanceOpening = new(message, false, true);
            }
        }
        finally
        {
            if (ReferenceEquals(balanceOpening, pending))
            {
                balanceOpening = null;
                inspection?.FinishOpening();
                UpdateBalanceActions();
            }
        }
    }

    private void CancelBalanceOpening()
    {
        var pending = balanceOpening;
        balanceOpening = null;
        pending?.Cancel();
        if (recordHome is not null)
            recordHome.BalanceOpening = null;
        UpdateBalanceActions();
    }

    private void ResetBalanceEditor()
    {
        CancelBalanceOpening();
        BalancePage?.Release();
    }

    private async Task<bool> LeaveBalanceEditorAsync()
    {
        if (BalancePage is { } page)
        {
            if (!await page.TryLeaveAsync())
                return false;
            page.Release();
        }
        else
            CancelBalanceOpening();
        return true;
    }

    private async Task BackBalanceAsync()
    {
        if (!await LeaveBalanceEditorAsync() || IsRecordListPageVisible)
            return;
        if (inspectionReturnKind is { } kind)
            await ShowInspectionAsync(kind);
        else
            NavigateWorkspace(WorkspaceScreen.HomePage);
    }

    private async Task<bool> FinishBalanceAsync(DateOnly date, bool deleted)
    {
        if (closed || BalancePage?.ViewModel is not { Context: { } context } || !EditorContextMatches(context))
            return false;
        var missing = BalancePage.ViewModel.MissingOnReload;
        var affected = BalancePage.ViewModel.SavedEstimateChanges;
        ResetBalanceEditor();
        if (inspectionReturnKind is { } kind)
        {
            recordHome?.InvalidateAfterInspection(kind);
            var refresh = ShowInspectionAsync(kind);
            var inspectionPage = InspectionPage;
            var memoRefresh = missing ? Task.CompletedTask : InvalidateMemoEstimateAsync(affected);
            await Task.WhenAll(refresh, memoRefresh);
            return !closed && inspectionPage is not null && ReferenceEquals(inspectionPage, InspectionPage) && IsInspectionVisible && EditorContextMatches(context);
        }
        ReturnFromReleasedEditor();
        var page = RecordPage;
        var estimates = missing ? Task.CompletedTask : InvalidateMemoEstimateAsync(affected);
        if (recordHome is { } home)
        {
            if (missing)
            {
                home.BalanceOpening = new("この登録日の残高は削除されました。", false, false);
                await home.Balances.StartAsync(home.Search.BalanceQuery(), lifetime.Token);
            }
            else if (deleted)
                await home.ShowDeletedBalanceAsync(lifetime.Token);
            else
                await home.ShowSavedBalanceAsync(date, lifetime.Token);
        }
        await estimates;
        return !closed && page is not null && ReferenceEquals(page, RecordPage) && IsRecordPageVisible && EditorContextMatches(context);
    }
}
