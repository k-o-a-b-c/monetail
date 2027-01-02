using Monetail.Windows.Authentication;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml;
using Monetail.Windows.Client.Ledgers;
using Monetail.Windows.Client.Receipts;
using Monetail.Windows.Client.Transfers;
using Monetail.Windows.Client.Transport;
using Monetail.Windows.Presentation.Receipts;
using Monetail.Windows.Presentation.Inspections;
using Monetail.Windows.Presentation.Records;
using Monetail.Windows.Presentation.Transfers;
using System.Net;

namespace Monetail.WinUI;

public sealed partial class MainWindow
{
    private bool closeApproved;
    private void ResetRecordEditorsForDeparture()
    {
        ResetBalanceEditor();
        ResetTransferEditor();
        ResetReceiptEditor();
    }

    private bool WindowCloseBlocked => paymentMemos?.IsBusy == true || selectingLedger || orderLeaveDialog is not null || OrderEditing && OrderDepartureBusy(closingWindow: true);
    private bool NeedsWindowLeaveConfirmation => NeedsOrderLeaveConfirmation ||
        !EditorAwaitingLogin && listRecoveryOwner is null &&
        (RecordEditorActive || paymentMemos is { IsDirty: true } or { HasUnknownWrite: true } || ManagementPage?.RequiresInvitationLeaveConfirmation == true);

    private async void ConfirmWindowClosing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        if (closeApproved || !WindowCloseBlocked && !NeedsWindowLeaveConfirmation)
            return;
        args.Cancel = true;
        await RequestWindowCloseAsync();
    }

    private async Task RequestWindowCloseAsync()
    {
        if (closed || WindowCloseBlocked)
            return;
        if (NeedsWindowLeaveConfirmation &&
            (!await ConfirmOrderLeaveAsync(closingWindow: true) ||
             !EditorAwaitingLogin && listRecoveryOwner is null &&
             (!await ConfirmRecordDepartureAsync() || ManagementPage is { } page && !await page.ConfirmInvitationLeaveAsync())))
            return;
        if (closed || WindowCloseBlocked)
            return;
        closeApproved = true;
        Close();
    }

    private bool IsEditorLeaveTarget(DependencyObject? element) => ReferenceEquals(element, SettingsButton) ||
        ReferenceEquals(element, RecordButton) || ReferenceEquals(element, AnalyticsButton) || ReferenceEquals(element, LedgerSelector);
    private RecordEditorContext CreateRecordEditorContext() => new(connection.Api,
        currentLedger!.Value.LedgerId, account!.AuthUserId, connection.Endpoint!.Value, lifetime.Token);
    private bool EditorContextMatches(RecordEditorContext context) =>
        MatchesWorkspace(context.AccountId, context.Origin, context.LedgerId, account);
    private void NavigateReceiptEditor(ReceiptEditorViewModel model)
    {
        RecordPage?.RememberPositions();
        if (recordHome is not null)
            recordHome.ReceiptOpening = null;
        NavigateWorkspace(WorkspaceScreen.ReceiptEditor, model);
    }
    private void ReturnFromReleasedEditor()
    {
        if (!RecordEditorActive && (ReceiptPage is not null || TransferPage is not null || BalancePage is not null))
            NavigateWorkspace(WorkspaceScreen.HomePage);
    }
    private void ShowRetainedEditor()
    {
        ReleaseAuthentication();
        EndLedgerCreation();
        WorkspaceHost.Visibility = WorkspaceHeader.Visibility = Visibility.Visible;
    }
    private Guid? receiptOpenRetryId;
    private CancellationTokenSource? receiptOpening;


    // 一要求だけを受理。取消後に通信が完了しても同一要求・本人・家計簿・画面を照合して適用しない。
    internal async Task OpenReceiptEditorAsync(Guid? receiptId)
    {
        if (busy || closed || ManagementDialogOpen || balanceOpening is not null || receiptOpening is not null || transferOpening is not null || RecordEditorActive || account is null || currentLedger is null || !IsRecordListPageVisible)
            return;
        var inspection = InspectionPage;
        var source = WorkspaceHost.Content;
        var ledger = currentLedger.Value.LedgerId;
        var person = account.AuthUserId;
        var api = connection.Api;
        HttpStatusCode? deniedDetail = null;
        using var pending = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        receiptOpening = pending;
        receiptOpenRetryId = receiptId;

        UpdateReceiptActions();
        if (inspection is not null)
            inspection.SetOpening(true);
        else if (recordHome is not null)
            recordHome.ReceiptOpening = new("レシートを読み込み中…", true, false);
        bool Current() => !closed && ReferenceEquals(receiptOpening, pending) && !pending.IsCancellationRequested &&
            ReferenceEquals(api, connection.Api) && currentLedger?.LedgerId == ledger && account?.AuthUserId == person && IsRecordListPageVisible && ReferenceEquals(source, WorkspaceHost.Content);
        try
        {
            if (api.LedgerPermissions(ledger) is null)
                await api.GetLedgerAsync(ledger, pending.Token);
            if (!Current())
                return;
            var model = await ReceiptEditorViewModel.OpenAsync(CreateRecordEditorContext(), receiptId, pending.Token,
                inspection is null ? null : status => deniedDetail = status);
            if (!Current())
            {
                model.Discard();
                return;
            }
            inspectionReturnKind = inspection?.ViewModel?.Kind;
            NavigateReceiptEditor(model);
        }
        catch (OperationCanceledException) when (pending.IsCancellationRequested) { }
        catch (Exception error) when (error is AuthenticationRejectedException or AuthenticationContextChangedException)
        {
            if (Current())
                NavigateToLogin("ログインを継続できません。もう一度ログインしてください。");
        }
        catch (Exception error) when (error is LedgerRequestException or OperationCanceledException &&
            api.LedgerPermissions(ledger) is { CurrentRole: null })
        {
            if (Current())
                await ShowMembershipAfterRemovalAsync(api, lifetime.Token);
        }
        catch (Exception error) when (error is LedgerRequestException or TaxRateRequestException or ReceiptRequestException or CategoryRequestException or PeopleRequestException or PaymentMethodRequestException or ApiConnectionException or HttpRequestException or OperationCanceledException)
        {
            if (Current())
            {
                var missing = error is ReceiptRequestException { StatusCode: HttpStatusCode.NotFound };
                var message = missing ? "このレシートは開けません。参加状態と対象を確認してください。"
                    : "レシートまたは税率履歴を取得できませんでした。再試行してください。";
                if (inspection is not null)
                {
                    var confirmedMissing = missing && deniedDetail == HttpStatusCode.NotFound && api.LedgerPermissions(ledger)?.CurrentRole is not null;
                    if (confirmedMissing && inspection.ViewModel is { } inspectionModel)
                    {
                        recordHome?.InvalidateAfterInspection(InspectionKind.Receipts);
                        await inspectionModel.RefreshAsync(pending.Token);
                    }
                    if (Current())
                        inspection.SetOpening(false, message, !confirmedMissing);
                }
                else if (recordHome is not null)
                    recordHome.ReceiptOpening = new(message, false, true);
            }
        }
        finally
        {
            if (ReferenceEquals(receiptOpening, pending))
            {
                receiptOpening = null;
                inspection?.FinishOpening();
                if (recordHome is not null && ReceiptPage?.ViewModel is not null)
                    recordHome.ReceiptOpening = null;
                UpdateReceiptActions();
            }
        }
    }
    private void CancelReceiptOpening()
    {
        var pending = receiptOpening;
        receiptOpening = null;
        pending?.Cancel();
        if (recordHome is not null)
            recordHome.ReceiptOpening = null;
        UpdateReceiptActions();
    }
    private void ResetReceiptEditor()
    {
        CancelReceiptOpening();
        ReceiptPage?.Release();
    }
    private Task RetryReceiptMastersAsync()
    {
        if (ReceiptPage is not { ViewModel: { Context: { } context } model } page || !EditorContextMatches(context))
            return Task.CompletedTask;
        if (context.Api.LedgerPermissions(context.LedgerId) is { CurrentRole: null })
            return ShowMembershipAfterRemovalAsync(context.Api, lifetime.Token);
        if (!model.NeedsWriteRecovery)
            return RetryWorkspaceRecoveryAsync();
        return RunAsync(async () =>
        {
            try { await page.ResumeAsync(lifetime.Token); }
            catch (LedgerRequestException error) when (error.StatusCode == HttpStatusCode.NotFound &&
                ReferenceEquals(ReceiptPage?.ViewModel, model) && EditorContextMatches(context))
            {
                await ShowMembershipAfterRemovalAsync(context.Api, lifetime.Token);
            }
        });
    }

    private async Task<bool> ReceiptSavedAsync(ReceiptWriteCompletion completion)
    {
        if (closed || ReceiptPage?.ViewModel?.Context is not { } context || !EditorContextMatches(context))
            return false;
        var methods = context.Api.CachedPayments(context.LedgerId);
        var affected = completion.AffectedEstimates(ReceiptPage.ViewModel!.Editor, DateOnly.FromDateTime(DateTime.Today)).ToArray();
        ResetReceiptEditor();
        if (inspectionReturnKind is { } kind)
        {
            recordHome?.InvalidateAfterInspection(kind);
            var refresh = ShowInspectionAsync(kind);
            var inspectionPage = InspectionPage;
            var memoRefresh = InvalidateMemoEstimateAsync(affected);
            await Task.WhenAll(refresh, memoRefresh);
            return !closed && inspectionPage is not null && ReferenceEquals(inspectionPage, InspectionPage) && IsInspectionVisible && EditorContextMatches(context);
        }
        ReturnFromReleasedEditor();
        var page = RecordPage;
        var estimates = InvalidateMemoEstimateAsync(affected);
        if (recordHome is { } home)
        {
            if (completion.Request.Operation == ReceiptWriteOperation.Delete)
                await home.ShowDeletedReceiptAsync(lifetime.Token);
            else if (completion.SavedId is Guid id && completion.Snapshot is { } saved && methods is not null)
                await home.ShowSavedReceiptAsync(id, saved, methods, lifetime.Token);
        }
        await estimates;
        return !closed && page is not null && IsRecordPageVisible && ReferenceEquals(page, RecordPage) && EditorContextMatches(context);
    }

    private Task ReportReceiptCategoryErrorAsync()
    {
        ShowError("科目情報を確認できないため切り替えできません。入力は保持しています。");
        return Task.CompletedTask;
    }
    private void StopEditorAuthentication() => NavigateToLogin("ログインを継続できません。入力を保持しています。もう一度ログインしてください。");
    private async Task BackFromReceiptEditorAsync(bool discardedOnReload)
    {
        var missing = ReceiptPage?.ViewModel?.IsMissing == true;
        if (!await LeaveReceiptEditorAsync(discardedOnReload && missing) || IsRecordListPageVisible)
            return;
        if (inspectionReturnKind is { } kind)
        {
            if (missing)
                recordHome?.InvalidateAfterInspection(kind);
            await ShowInspectionAsync(kind);
            return;
        }
        NavigateWorkspace(WorkspaceScreen.HomePage);
        if (missing && recordHome is { } home)
        {
            home.ReceiptOpening = new("レシートが削除されたか、アクセスできなくなりました。", false, false);
            await home.Receipts.StartAsync(home.Search.Receipts.Query(), lifetime.Token);
        }
    }
    private async Task<bool> LeaveReceiptEditorAsync(bool discardConfirmed = false)
    {
        if (ReceiptPage is { } page)
        {
            if (!discardConfirmed && !await page.TryLeaveAsync())
                return false;
            page.Release();
            return true;
        }
        CancelReceiptOpening();
        return true;
    }

    private CancellationTokenSource? transferOpening;
    private Guid? transferOpenRetry;
    private bool RecordEditorActive => ReceiptPage?.ViewModel is not null || TransferPage?.ViewModel is not null || BalancePage?.ViewModel is not null;
    private PaymentMethodsInfo? TransferMethods => currentLedger is { } ledger ? connection.Api.CachedPayments(ledger.LedgerId) : null;
    private async Task<bool> LeaveRecordEditorAsync() => await LeaveTransferEditorAsync() && await LeaveReceiptEditorAsync() && await LeaveBalanceEditorAsync();
    internal async Task OpenTransferEditorAsync(Guid? id)
    {
        if (busy || closed || ManagementDialogOpen || balanceOpening is not null || transferOpening is not null || receiptOpening is not null ||
            RecordEditorActive || account is null || currentLedger is null || !IsRecordPageVisible)
            return;
        var ledger = currentLedger.Value.LedgerId;
        var person = account.AuthUserId;
        var api = connection.Api;
        using var pending = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        transferOpening = pending;
        transferOpenRetry = id;
        if (recordHome is not null)
            recordHome.TransferOpening = new("振替を読み込み中…", true, false);
        UpdateTransferActions();
        bool Current() => !closed && ReferenceEquals(transferOpening, pending) && !pending.IsCancellationRequested &&
            ReferenceEquals(api, connection.Api) && currentLedger?.LedgerId == ledger && account?.AuthUserId == person &&
            IsRecordPageVisible && !RecordEditorActive;
        try
        {
            if (api.LedgerPermissions(ledger) is null)
                await api.GetLedgerAsync(ledger, pending.Token);
            if (!Current())
                return;
            var model = await TransferEditorViewModel.OpenAsync(CreateRecordEditorContext(), id, pending.Token);
            if (!Current())
            {
                model?.Release();
                return;
            }
            if (model is null)
            {
                if (recordHome is not null)
                    recordHome.TransferOpening = new("振替を登録する権限がありません。", false, false);
                return;
            }
            model.AuthenticationRequired += StopEditorAuthentication;
            RecordPage?.RememberPositions();
            if (recordHome is not null)
                recordHome.TransferOpening = null;
            NavigateWorkspace(WorkspaceScreen.TransferEditor, model);
        }
        catch (OperationCanceledException) when (pending.IsCancellationRequested)
        {
        }
        catch (Exception error) when (error is AuthenticationRejectedException or AuthenticationContextChangedException)
        {
            if (Current())
                NavigateToLogin("ログインを継続できません。もう一度ログインしてください。");
        }
        catch (Exception error) when (error is LedgerRequestException or OperationCanceledException &&
            api.LedgerPermissions(ledger) is { CurrentRole: null })
        {
            if (Current())
                await ShowMembershipAfterRemovalAsync(api, lifetime.Token);
        }
        catch (Exception error) when (error is LedgerRequestException or TransferRequestException or PeopleRequestException or
            PaymentMethodRequestException or ApiConnectionException or HttpRequestException or OperationCanceledException)
        {
            if (Current())
            {
                if (recordHome is not null)
                    recordHome.TransferOpening = new(error switch
                    {
                        ApiConnectionException { SizeFailure: ResponseSizeFailure.FixedResponse } => "取得データ量が上限を超えています。",
                        TransferRequestException { StatusCode: HttpStatusCode.NotFound } => "振替が削除されたか、アクセスできなくなりました。",
                        _ => "振替またはマスタ情報を取得できませんでした。"
                    }, false, true);
            }
        }
        finally
        {
            if (ReferenceEquals(transferOpening, pending))
            {
                transferOpening = null;
                if (recordHome is not null && TransferPage?.ViewModel is not null)
                    recordHome.TransferOpening = null;
                UpdateTransferActions();
            }
        }
    }
    private void CancelTransferOpening()
    {
        var pending = transferOpening;
        transferOpening = null;
        pending?.Cancel();
        if (recordHome is not null)
            recordHome.TransferOpening = null;
        UpdateTransferActions();
    }
    private void ResetTransferEditor()
    {
        CancelTransferOpening();
        TransferPage?.Release();
    }
    private async Task BackTransferAsync()
    {
        var missing = TransferPage?.ViewModel?.ConflictTargetMissing == true;
        if (!await LeaveTransferEditorAsync())
            return;
        NavigateWorkspace(WorkspaceScreen.HomePage);
        if (missing && recordHome is not null && recordSearch is not null && TransferListModel is { } list)
        {
            recordHome.TransferOpening = new("振替が削除されたか、アクセスできなくなりました。", false, false);
            await list.StartAsync(recordSearch.TransferQuery(), lifetime.Token);
        }
    }
    private async Task<bool> LeaveTransferEditorAsync()
    {
        if (TransferPage is { } page)
        {
            if (!await page.TryLeaveAsync())
                return false;
            page.Release();
            return true;
        }
        CancelTransferOpening();
        return true;
    }
    private Task RetryTransferMastersAsync()
    {
        if (TransferPage?.ViewModel is not { Context: { } context } model || !EditorContextMatches(context))
            return Task.CompletedTask;

        var permissions = context.Api.LedgerPermissions(context.LedgerId);
        if (permissions is { CurrentRole: null })
            return ShowMembershipAfterRemovalAsync(context.Api, lifetime.Token);
        if (model.NeedsAutofillPermissionRecovery || model.NeedsChangedMasterRecovery)
            return RunAsync(async () =>
            {
                try
                {
                    if (TransferPage is { } page && ReferenceEquals(page.ViewModel, model))
                        await page.ResumeAsync(lifetime.Token);
                }
                catch (LedgerRequestException error) when (error.StatusCode == HttpStatusCode.NotFound &&
                    ReferenceEquals(TransferPage?.ViewModel, model) && EditorContextMatches(context))
                {
                    await ShowMembershipAfterRemovalAsync(context.Api, lifetime.Token);
                }
            });
        if (permissions is null && !model.RecoveryBlocked)
            return RunAsync(async () => { await context.Api.GetLedgerAsync(context.LedgerId, lifetime.Token); });
        return RetryWorkspaceRecoveryAsync();
    }

    private async Task<bool> TransferSavedAsync(TransferWriteCompletion completion)
    {
        var request = completion.Request;
        var snapshot = completion.Snapshot;
        var deleted = request.Operation == TransferWriteOperation.Delete;
        if (closed || TransferPage?.ViewModel?.Context is not { } context || !EditorContextMatches(context))
            return false;
        var methods = TransferMethods;
        var affected = completion.AffectedEstimates(TransferPage.ViewModel!.Editor, DateOnly.FromDateTime(DateTime.Today)).ToArray();
        ResetTransferEditor();
        ReturnFromReleasedEditor();
        var savedPage = RecordPage;
        var estimates = InvalidateMemoEstimateAsync(affected);
        if (recordHome is { } home)
        {
            if (deleted)
                await home.ShowDeletedTransferAsync(lifetime.Token);
            else if (completion.SavedId is Guid id && snapshot is not null && methods is not null)
                await home.ShowSavedTransferAsync(id, snapshot, methods, lifetime.Token);
        }
        await estimates;
        // 一覧再取得中の認証喪失・終了後は、保存して移動の後続遷移を許可しない。
        return !closed && savedPage is not null && IsRecordPageVisible && ReferenceEquals(savedPage, RecordPage) && EditorContextMatches(context);
    }
}
