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
    public event Action? AuthenticationRequired;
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
    public async Task<bool> LoadRecoveryMastersAsync(LedgerInfo ledger, CancellationToken token)
    {
        if (Context is not { } context || ledger.LedgerId != context.LedgerId || recoveryLoading is not null)
            return false;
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
                return false;
            TaxHistory = taxes;
            var canEdit = ledger.Role == "Admin" || ledger.Role == "Editor" && ledger.MyPersonId is Guid person &&
                (Editor.ReceiptId is null || payments.PaymentMethods.Any(p => p.PaymentMethodId == Editor.SavedPaymentMethodId && p.OwnerPersonId == person));
            recovery = canEdit ? RecoveryPhase.None : RecoveryPhase.Forbidden;
            return true;
        }
        catch (Exception error) when (error is AuthenticationRejectedException or AuthenticationContextChangedException)
        {
            if (Current())
                AuthenticationRequired?.Invoke();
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
        return false;
    }
}
