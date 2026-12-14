using Monetail.Windows.Authentication;
using Monetail.Windows.Client.Transport;
using Monetail.Windows.Presentation.Records;

namespace Monetail.Windows.Presentation.Receipts;

public sealed partial class ReceiptEditorViewModel
{
    private enum RecoveryPhase
    {
        None, Login, Loading, Failed, Forbidden
    }
    private RecoveryPhase recovery;
    private CancellationTokenSource? recoveryLoading;
    private bool dialogOpen;
    public RecordEditorContext? Context
    {
        get; set;
    }
    public bool AwaitingLogin => recovery == RecoveryPhase.Login;
    public void SetDialogOpen(bool value)
    {
        dialogOpen = value;
        Refresh();
    }
    public void SuspendForAuthentication()
    {
        recovery = RecoveryPhase.Login;
        recoveryLoading?.Cancel();
        TaxHistory = null;
        Refresh();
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
        TaxHistory = null;
        Refresh();
        try
        {
            var (taxes, payments) = await api.RefreshReceiptMastersAsync(context.LedgerId, loading.Token);
            if (!Current())
                return null;
            TaxHistory = taxes;
            var canEdit = payments.CurrentRole == "Admin" || payments.CurrentRole == "Editor" && payments.MyPersonId is Guid person &&
                (Editor.ReceiptId is null || payments.PaymentMethods.Any(p => p.PaymentMethodId == Editor.SavedPaymentMethodId && p.OwnerPersonId == person));
            recovery = canEdit ? RecoveryPhase.None : RecoveryPhase.Forbidden;
            return new(payments.CurrentRole, payments.MyPersonId);
        }
        catch (Exception error) when (error is AuthenticationRejectedException or AuthenticationContextChangedException)
        {
            if (Current())
                throw;
        }
        catch (Exception error) when (MonetailApiClient.IsRecoveryPermissionFailure(error) && Current())
        {
            recovery = RecoveryPhase.Failed;
            throw;
        }
        catch (Exception error) when (error is LedgerRequestException or PeopleRequestException or PaymentMethodRequestException or
            CategoryRequestException or TaxRateRequestException or ApiConnectionException or HttpRequestException or IOException or OperationCanceledException)
        {
            if (Current())
                recovery = RecoveryPhase.Failed;
        }
        finally
        {
            if (ReferenceEquals(recoveryLoading, loading))
                recoveryLoading = null;
            Refresh();
        }
        return null;
    }
}
