using Monetail.Windows.Authentication;
using Monetail.Windows.Client.Transport;
using Monetail.Windows.Client.Transfers;
using Monetail.Windows.Presentation.Records;

namespace Monetail.Windows.Presentation.Transfers;

public sealed partial class TransferEditorViewModel
{
    private readonly RecordEditorRecovery recovery = new();
    public long RecoveryVersion => recovery.Version;
    private bool dialogOpen;
    public bool NeedsChangedMasterRecovery { get; private set; }
    public bool NeedsAutofillPermissionRecovery { get; private set; }
    public void RequireAutofillPermissionRecovery() => NeedsAutofillPermissionRecovery = true;
    public RecordEditorContext? Context
    {
        get; set;
    }
    public PaymentMethodsInfo? CurrentMethods => methods;
    public bool AwaitingLogin => recovery.State == RecordEditorRecovery.Phase.Login;
    public bool RecoveryBlocked => recovery.State != RecordEditorRecovery.Phase.Ready;
    public bool MastersLoading => recovery.State == RecordEditorRecovery.Phase.Loading;
    public bool MastersFailed => recovery.State == RecordEditorRecovery.Phase.Failed;
    private TransferEditorAvailability Availability
    {
        get
        {
            var external = availability();
            return new(RecoveryBlocked || external.RecoveryBlocked || Context is not null && Permissions?.CurrentRole is null, MastersFailed || external.MastersFailed,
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
        CancelAutofill();
        CancelConflictReload();
        recovery.Cancel(RecordEditorRecovery.Phase.Login);
        dialogOpen = false;
        IsPreparingSave = false;
        RememberAuthentication();
        UpdateMasters(null, null);
    }
    public async Task<bool> LoadRecoveryMastersAsync(CancellationToken token)
    {
        if (Context is not { } context)
            return false;
        using var loading = recovery.Begin(token);
        if (loading is null)
            return false;
        var api = context.Api;
        bool Current() => recovery.IsCurrent(loading) && ReferenceEquals(Context, context) && ReferenceEquals(context.Api, api);
        Refresh();
        try
        {
            StopIfPermissionLost(null);
            if (NeedsAutofillPermissionRecovery)
            {
                await api.GetLedgerAsync(context.LedgerId, loading.Token);
                if (!Current())
                    return false;
                if (!TransferEditorRules.CanCreate(Permissions))
                {
                    Editor.EnterReadOnly(TransferReadOnlyReason.Forbidden);
                    ShowNotice("編集権限がなくなったため、保存できません");
                    NeedsAutofillPermissionRecovery = false;
                    recovery.State = RecordEditorRecovery.Phase.Ready;
                    return true;
                }
            }

            var (currentPeople, currentMethods) = await api.RefreshTransferMastersAsync(context.LedgerId, loading.Token);
            if (!Current())
                return false;
            if (!StopIfPermissionLost(currentMethods) && !IsStopped)
            {
                if (Editor.ReadOnlyReason == TransferReadOnlyReason.Conflict)
                    ShowConflictNotice(false);
                else if (NeedsAutofillPermissionRecovery)
                    ShowNotice("振替の補完は拒否されました。入力を確認してください。", TransferNoticeLevel.Warning);
                else if (NeedsChangedMasterRecovery && !Editor.IsReadOnly)
                    ShowNotice(HasUnknownWrite ? "保存結果は未確認です。元の要求を保持しています。" : "マスタを再取得しました。入力内容を確認してください。", TransferNoticeLevel.Warning);
                else if (!Editor.IsReadOnly)
                    ShowNotice(PendingRequest is not null ? IsUnknown ? "保存結果を確認できていません。同じ要求で再試行してください。" : "再ログインしました。保存処理は再開していません。同じ要求で再試行してください。" : "再ログインしました。入力内容を確認してください。", TransferNoticeLevel.Information);
            }
            UpdateMasters(currentPeople, currentMethods);
            if (!Current())
                return false;
            NeedsAutofillPermissionRecovery = false;
            NeedsChangedMasterRecovery = false;
            recovery.State = RecordEditorRecovery.Phase.Ready;
            return true;
        }
        catch (Exception error) when (error is AuthenticationRejectedException or AuthenticationContextChangedException)
        {
            if (Current())
                throw;
        }
        catch (LedgerRequestException error) when (error.StatusCode == System.Net.HttpStatusCode.NotFound && Current())
        {
            throw;
        }
        catch (Exception error) when (error is ApiConnectionException or LedgerRequestException or PeopleRequestException or PaymentMethodRequestException or HttpRequestException or IOException or OperationCanceledException)
        {
            if (Current())
            {
                recovery.State = RecordEditorRecovery.Phase.Failed;
                if (Editor.ReadOnlyReason != TransferReadOnlyReason.NotFound || PendingRequest is not null)
                    ShowNotice("マスタ情報を取得できませんでした");
            }
        }
        finally
        {
            if (recovery.Finish(loading) && ReferenceEquals(Context, context) && ReferenceEquals(context.Api, api))
                Refresh();
        }
        return false;
    }
    private bool StopIfPermissionLost(PaymentMethodsInfo? currentMethods)
    {
        var permissions = Permissions;
        if (permissions?.CurrentRole is null)
            return false;
        if (Editor.ReadOnlyReason == TransferReadOnlyReason.NotFound)
        {
            FinishMissingTransfer();
            return true;
        }
        // 競合後の元行は既に否定された版。支払方法の対象権限は最新の詳細で判定する。
        if (Editor.ReadOnlyReason == TransferReadOnlyReason.Conflict)
            return !TransferEditorRules.CanCreate(permissions) && StopForPermissionLoss();
        if (currentMethods is null)
            return false;
        if (TransferEditorRules.CanCreate(permissions) && (!Editor.IsExisting ||
            Editor.SavedFromPaymentMethodId is Guid from && Editor.SavedToPaymentMethodId is Guid to &&
            TransferEditorRules.CanEdit(permissions, currentMethods, from, to)))
            return false;

        return StopForPermissionLoss();
    }

    private bool StopForPermissionLoss()
    {
        var lostReplay = HasUnknownWrite && !CanReplayUnknown;
        var stopPending = PendingRequest is not null && (!IsUnknown || lostReplay);
        if (Editor.ReadOnlyReason == TransferReadOnlyReason.Forbidden && !stopPending)
            return true;

        Editor.EnterReadOnly(TransferReadOnlyReason.Forbidden);
        if (stopPending)
            ClearPendingWrite();
        ShowNotice(lostReplay ? "保存結果を確認できませんでした。現在の権限では再試行できません" :
            HasUnknownWrite ? "保存結果を確認できていません。同じ要求で再試行してください。" :
            "編集権限がなくなったため、保存できません");
        return true;
    }

    public void Release()
    {
        CancelAutofill();
        CancelConflictReload();
        recovery.Cancel(RecordEditorRecovery.Phase.Ready);
        Context = null;
        ActionRequested = null;
        AuthenticationRequired = null;
        DiscardWrite();
    }
}
