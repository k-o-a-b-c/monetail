using Monetail.Windows.Authentication;
using System.Net;
using Monetail.Windows.Client.Transport;
using Monetail.Windows.Presentation.Records;

namespace Monetail.Windows.Presentation.Receipts;

public sealed partial class ReceiptEditorViewModel
{
    private enum RecoveryPhase
    {
        None, Login, Loading, Failed, Forbidden, Unavailable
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
    public async Task<LedgerInfo?> LoadRecoveryMastersAsync(CancellationToken token)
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
            var ledger = await api.OpenLedgerAsync(context.LedgerId, loading.Token);
            if (!Current())
                return null;
            var (taxes, payments) = await api.RefreshReceiptMastersAsync(context.LedgerId, loading.Token);
            if (!Current())
                return null;
            TaxHistory = taxes;
            var canEdit = payments.CurrentRole == "Admin" || payments.CurrentRole == "Editor" && payments.MyPersonId is Guid person &&
                (Editor.ReceiptId is null || payments.PaymentMethods.Any(p => p.PaymentMethodId == Editor.SavedPaymentMethodId && p.OwnerPersonId == person));
            recovery = canEdit ? RecoveryPhase.None : RecoveryPhase.Forbidden;
            return ledger with
            {
                Role = payments.CurrentRole
            };
        }
        catch (Exception error) when (error is AuthenticationRejectedException or AuthenticationContextChangedException)
        {
            if (Current())
                AuthenticationRequired?.Invoke();
        }
        catch (Exception error) when (error is LedgerRequestException { StatusCode: HttpStatusCode.Forbidden or HttpStatusCode.NotFound } or
            PeopleRequestException { StatusCode: HttpStatusCode.Forbidden or HttpStatusCode.NotFound } or
            PaymentMethodRequestException { StatusCode: HttpStatusCode.Forbidden or HttpStatusCode.NotFound } or
            CategoryRequestException { StatusCode: HttpStatusCode.Forbidden or HttpStatusCode.NotFound } or
            TaxRateRequestException { StatusCode: HttpStatusCode.Forbidden or HttpStatusCode.NotFound })
        {
            if (Current())
                recovery = RecoveryPhase.Unavailable;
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
