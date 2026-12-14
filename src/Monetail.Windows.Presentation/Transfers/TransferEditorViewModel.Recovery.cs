using Monetail.Windows.Authentication;
using Monetail.Windows.Client.Transport;
using Monetail.Windows.Client.Transfers;
using Monetail.Windows.Presentation.Records;

namespace Monetail.Windows.Presentation.Transfers;

public sealed partial class TransferEditorViewModel
{
    private enum RecoveryPhase
    {
        None, Login, Loading, Failed
    }
    private RecoveryPhase recovery;
    private CancellationTokenSource? recoveryLoading;
    private bool dialogOpen;
    public RecordEditorContext? Context
    {
        get; set;
    }
    public PaymentMethodsInfo? CurrentMethods => methods;
    public bool AwaitingLogin => recovery == RecoveryPhase.Login;
    public bool RecoveryBlocked => recovery != RecoveryPhase.None;
    public bool MastersLoading => recovery == RecoveryPhase.Loading;
    public bool MastersFailed => recovery == RecoveryPhase.Failed;
    private TransferEditorAvailability Availability
    {
        get
        {
            var external = availability();
            return new(RecoveryBlocked || external.RecoveryBlocked, MastersFailed || external.MastersFailed,
                MastersLoading || external.MastersLoading, dialogOpen || external.DialogOpen, Context is not null || external.HasAccount);
        }
    }
    public void SetDialogOpen(bool open)
    {
        dialogOpen = open;
        Refresh();
    }
    public void SuspendForAuthentication()
    {
        recovery = RecoveryPhase.Login;
        recoveryLoading?.Cancel();
        RememberAuthentication();
        UpdateMasters(null, null);
    }
    public async Task<PeoplePermissions?> LoadRecoveryMastersAsync(CancellationToken token)
    {
        if (Context is not { } context || recoveryLoading is not null)
            return null;
        using var loading = CancellationTokenSource.CreateLinkedTokenSource(token);
        recoveryLoading = loading;
        recovery = RecoveryPhase.Loading;
        var api = context.Api;
        bool Current() => !loading.IsCancellationRequested && ReferenceEquals(Context, context) &&
            ReferenceEquals(context.Api, api) && recovery == RecoveryPhase.Loading;
        Refresh();
        try
        {
            var (currentPeople, currentMethods) = await api.RefreshTransferMastersAsync(context.LedgerId, loading.Token);
            if (!Current())
                return null;
            var canEdit = TransferEditorRules.CanCreate(currentMethods) && (!Editor.IsExisting ||
                Editor.SavedFromPaymentMethodId is Guid from && Editor.SavedToPaymentMethodId is Guid to &&
                TransferEditorRules.CanUse(currentMethods, from) && TransferEditorRules.CanUse(currentMethods, to));
            if (!canEdit)
            {
                Editor.EnterReadOnly(Monetail.Windows.Client.Transfers.TransferReadOnlyReason.Forbidden);
                var lostReplay = HasUnknownWrite && !CanReplayUnknown(currentMethods);
                if (PendingRequest is not null && (!IsUnknown || lostReplay))
                {
                    IsUnknown = RetryAfterLogin = false;
                    ClearPendingWrite();
                }
                ShowNotice(lostReplay ? "保存結果を確認できませんでした。現在の権限では再試行できません" :
                    HasUnknownWrite ? "保存結果を確認できていません。同じ要求で再試行してください。" :
                    "編集権限がなくなったため、保存できません");
            }
            else if (Editor.ReadOnlyReason == Monetail.Windows.Client.Transfers.TransferReadOnlyReason.Conflict && !IsStopped)
                ShowNotice("他の端末で更新されています。入力を保持して読み取り専用にしました。編集を再開するには最新情報を読み込んでください。", TransferNoticeLevel.Warning);
            else if (!Editor.IsReadOnly && !IsStopped)
                ShowNotice(PendingRequest is not null ? IsUnknown ? "保存結果を確認できていません。同じ要求で再試行してください。" : "再ログインしました。保存処理は再開していません。同じ要求で再試行してください。" : "再ログインしました。入力内容を確認してください。", TransferNoticeLevel.Information);
            UpdateMasters(currentPeople, currentMethods);
            recovery = RecoveryPhase.None;
            return new(currentMethods.CurrentRole, currentMethods.MyPersonId);
        }
        catch (Exception error) when (error is AuthenticationRejectedException or AuthenticationContextChangedException)
        {
            if (Current())
                throw;
        }
        catch (Exception error) when (MonetailApiClient.IsRecoveryPermissionFailure(error) && Current())
        {
            recovery = RecoveryPhase.Failed;
            ShowNotice("マスタ情報を取得できませんでした");
            throw;
        }
        catch (Exception error) when (error is ApiConnectionException or LedgerRequestException or PeopleRequestException or PaymentMethodRequestException or HttpRequestException or IOException or OperationCanceledException)
        {
            if (Current())
            {
                recovery = RecoveryPhase.Failed;
                ShowNotice("マスタ情報を取得できませんでした");
            }
        }
        finally
        {
            if (ReferenceEquals(recoveryLoading, loading))
                recoveryLoading = null;
            Refresh();
        }
        return null;
    }
    public void Release()
    {
        recoveryLoading?.Cancel();
        Context = null;
        ActionRequested = null;
        AuthenticationRequired = null;
        DiscardWrite();
    }
}
