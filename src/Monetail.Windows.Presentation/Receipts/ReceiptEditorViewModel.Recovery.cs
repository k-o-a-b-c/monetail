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
        if (recovery.State == RecordEditorRecovery.Phase.Ready && permissions is { CurrentRole: not null })
        {
            permissionLost |= !LedgerWriteRules.CanStartPaymentRecord(permissions.CurrentRole, permissions.MyPersonId) ||
                (permissions.CurrentRole == LedgerRole.Editor && Editor.ReceiptId is not null &&
                    payments is not null && !payments.PaymentMethods.Any(p => p.PaymentMethodId == Editor.SavedPaymentMethodId &&
                        p.OwnerPersonId == permissions.MyPersonId));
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
        TaxHistory = null;
        Refresh();
        try
        {
            var (taxes, payments) = await api.RefreshReceiptMastersAsync(context.LedgerId, loading.Token);
            if (!Current())
                return false;
            TaxHistory = taxes;
            recovery.State = RecordEditorRecovery.Phase.Ready;
            RefreshPermissions(payments);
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
