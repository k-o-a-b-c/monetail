using Monetail.Domain.Ledgers;
using Monetail.Windows.Authentication;
using Monetail.Windows.Client.Transport;
using Monetail.Windows.Presentation.Records;

namespace Monetail.Windows.Presentation.Receipts;

public sealed partial class ReceiptEditorViewModel
{
    private readonly RecordEditorRecovery recovery = new();
    public long RecoveryVersion => recovery.Version;
    private bool dialogOpen;
    private bool permissionLost;
    public RecordEditorContext? Context
    {
        get; set;
    }
    public bool AwaitingLogin => recovery.State == RecordEditorRecovery.Phase.Login;
    public void SetDialogOpen(bool value)
    {
        dialogOpen = value;
        Refresh();
    }
    public void SuspendForAuthentication()
    {
        ResetHistoryReads();
        CancelConflictReload();
        recovery.Cancel(RecordEditorRecovery.Phase.Login);
        dialogOpen = false;
        TaxHistory = null;
        Refresh();
    }
    public void RefreshPermissions(PaymentMethodsInfo? payments)
    {
        if (Context is not { } context)
            return;
        var permissions = context.Api.LedgerPermissions(context.LedgerId);
        if (permissions?.CurrentRole is not null && historyPermissions != permissions)
        {
            ResetHistoryReads();
            historyPermissions = permissions;
        }
        if (recovery.State == RecordEditorRecovery.Phase.Ready && permissions is { CurrentRole: not null })
        {
            permissionLost |= !LedgerWriteRules.CanStartPaymentRecord(permissions.CurrentRole, permissions.MyPersonId) ||
                (!conflict && permissions.CurrentRole == LedgerRole.Editor && Editor.ReceiptId is not null &&
                    payments is not null && !payments.PaymentMethods.Any(p => p.PaymentMethodId == Editor.SavedPaymentMethodId &&
                        p.OwnerPersonId == permissions.MyPersonId));
            if (permissionLost && PendingRequest is not null && !IsSending && deniedStatus is null &&
                (!HasUnknownWrite || !CanReplay))
            {
                var unknown = HasUnknownWrite;
                ClearPending();
                ShowNotice(unknown ? "保存結果を確認できませんでした。現在の権限では再試行できません" :
                    "編集権限がなくなったため、保存できません");
            }
        }
        Refresh();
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
        var fullRecovery = TaxHistory is null || !NeedsWriteRecovery;
        Refresh();
        try
        {
            if ((deniedStatus is not null || historyPermissionFailed) && Permissions is null)
                await api.GetLedgerAsync(context.LedgerId, loading.Token);
            if (!Current())
                return false;
            // 詳細404には明示再読込の同意がある。参加・操作権限を確認できたら、消えた対象のマスタは不要。
            if (conflict && deniedStatus == System.Net.HttpStatusCode.NotFound && !permissionLost &&
                Permissions is { } permissions && LedgerWriteRules.CanStartPaymentRecord(permissions.CurrentRole, permissions.MyPersonId))
            {
                recovery.State = RecordEditorRecovery.Phase.Ready;
                ResolveDenial(fromConflictReload: true);
                return true;
            }
            var taxes = TaxHistory;
            if (fullRecovery)
            {
                var all = await api.RefreshReceiptMastersAsync(context.LedgerId, loading.Token);
                taxes = all.TaxRates;
            }
            else if (changedMasterField is { } field)
            {
                // Clientで元の送信JSONと照合したfieldだけがここに届く。
                if (field == "paymentMethodId")
                {
                    await api.ListPeopleAsync(context.LedgerId, loading.Token);
                    if (!Current())
                        return false;
                    await api.ListPaymentMethodsAsync(context.LedgerId, loading.Token);
                }
                else if (field.EndsWith(".taxRate", StringComparison.Ordinal))
                    taxes = await api.RefreshTaxRatesAsync(loading.Token);
                else if (field.Contains(".personIds[", StringComparison.Ordinal))
                    await api.ListPeopleAsync(context.LedgerId, loading.Token);
                else
                    await api.ListCategoriesAsync(context.LedgerId, loading.Token);
            }
            if (!Current())
                return false;
            historyPermissionFailed = false;
            TaxHistory = taxes;
            recovery.State = RecordEditorRecovery.Phase.Ready;
            var changed = changedMasterField is not null;
            changedMasterField = null;
            RefreshPermissions(api.CachedPayments(context.LedgerId));
            if (deniedStatus is not null)
                ResolveDenial();
            else if (HasUnknownWrite)
                ShowNotice("保存結果を確認できていません。元の要求を保持しています。");
            else if (PendingRequest is not null)
                ShowNotice("再ログインしました。保存処理は再開していません。同じ要求で再試行してください。");
            else if (changed && !permissionLost)
                ShowNotice("マスタを再取得しました。入力内容を確認してください。");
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
        catch (Exception error) when ((error is PeopleRequestException { StatusCode: System.Net.HttpStatusCode.NotFound } or
            PaymentMethodRequestException { StatusCode: System.Net.HttpStatusCode.NotFound } or
            CategoryRequestException { StatusCode: System.Net.HttpStatusCode.NotFound }) && Current() && Permissions?.CurrentRole is not null)
        {
            deniedStatus = System.Net.HttpStatusCode.NotFound;
            ResolveDenial();
            recovery.State = RecordEditorRecovery.Phase.Ready;
            return true;
        }
        catch (Exception error) when (error is LedgerRequestException or PeopleRequestException or PaymentMethodRequestException or
            CategoryRequestException or TaxRateRequestException or ApiConnectionException or HttpRequestException or IOException or OperationCanceledException)
        {
            if (Current())
                recovery.State = RecordEditorRecovery.Phase.Failed;
        }
        finally
        {
            if (recovery.Finish(loading) && ReferenceEquals(Context, context) && ReferenceEquals(context.Api, api))
                Refresh();
        }
        return false;
    }
}
