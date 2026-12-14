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
    private bool permissionLost;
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
    public void RefreshPermissions(PaymentMethodsInfo? payments)
    {
        if (Context is not { } context)
            return;
        var permissions = context.Api.LedgerPermissions(context.LedgerId);
        if (recovery == RecoveryPhase.None && permissions is { CurrentRole: not null })
        {
            permissionLost |= permissions.CurrentRole != "Admin" &&
                (permissions is not { CurrentRole: "Editor", MyPersonId: Guid person } ||
                    Editor.ReceiptId is not null && payments?.PaymentMethods.Any(p =>
                        p.PaymentMethodId == Editor.SavedPaymentMethodId && p.OwnerPersonId == person) != true);
            if (permissionLost)
                recovery = RecoveryPhase.Forbidden;
        }
        Refresh();
    }

    public async Task<bool> LoadRecoveryMastersAsync(CancellationToken token)
    {
        if (Context is not { } context || recoveryLoading is not null)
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
            recovery = RecoveryPhase.None;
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
