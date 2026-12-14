using System.Net;
using Monetail.Windows.Authentication;
using Monetail.Windows.Client.Ledgers;

namespace Monetail.Windows.Client.Transport;

public sealed partial class MonetailApiClient
{
    public event Action<MonetailApiClient, Guid, long>? MastersChanged;

    private void NotifyMastersChanged(Guid ledger, long version)
    {
        if (Masters.IsCurrent(version))
            MastersChanged?.Invoke(this, ledger, version);
    }

    public bool IsMasterChangeCurrent(long version) => Masters.IsCurrent(version);

    public void ClearLedgerMasters() => Masters.ClearLedger();

    public PeopleInfo? CachedPeople(Guid ledger) => Masters.People(ledger);
    public PaymentMethodsInfo? CachedPayments(Guid ledger) => Masters.Payments(ledger);
    public CategoriesInfo? CachedCategories(Guid ledger) => Masters.Categories(ledger);
    public Guid? MyPersonId(Guid ledger) => Masters.MyPersonId(ledger);
    public string PaymentName(Guid ledger, Guid payment) => Masters.PaymentName(ledger, payment);

    public async Task<(TaxRatesInfo TaxRates, PaymentMethodsInfo Payments)> RefreshReceiptMastersAsync(
        Guid ledger, CancellationToken token)
    {
        var generation = Masters.Capture();
        var people = await FetchMasterAsync(generation, (access, ct) => FetchPeopleAsync(access, ledger, ct), token);
        var categories = await FetchMasterAsync(generation, (access, ct) => FetchCategoriesAsync(access, ledger, ct), token);
        await RefreshTaxRatesAsync(generation, ledger, token);
        var payments = await FetchMasterAsync(generation, (access, ct) => FetchPaymentsAsync(access, ledger, ct), token);
        var current = Masters.UpdateRecovery(generation, ledger, people, payments, categories, token);
        return (current.Taxes!, current.Payments);
    }

    public async Task<(PeopleInfo People, PaymentMethodsInfo Payments)> RefreshTransferMastersAsync(
        Guid ledger, CancellationToken token)
    {
        var generation = Masters.Capture();
        var people = await FetchMasterAsync(generation, (access, ct) => FetchPeopleAsync(access, ledger, ct), token);
        var payments = await FetchMasterAsync(generation, (access, ct) => FetchPaymentsAsync(access, ledger, ct), token);
        var current = Masters.UpdateRecovery(generation, ledger, people, payments, null, token);
        return (current.People, current.Payments);
    }

    public static bool IsRecoveryPermissionFailure(Exception error) => (error switch
    {
        PeopleRequestException people => people.StatusCode,
        CategoryRequestException category => category.StatusCode,
        PaymentMethodRequestException payment => payment.StatusCode,
        ParticipantRequestException participant => participant.StatusCode,
        TaxRateRequestException tax => tax.StatusCode,
        _ => (HttpStatusCode?)null
    }) is HttpStatusCode.Forbidden or HttpStatusCode.NotFound;

    private Task<T> FetchMasterAsync<T>(MasterCache.Generation generation,
        Func<string, CancellationToken, Task<T>> operation, CancellationToken token) =>
        Session.ExecuteAuthenticatedAsync((access, ct) =>
        {
            Masters.Accept(generation, ct);
            return operation(access, ct);
        }, token);

    private async Task<T> ExecuteMasterAsync<T>(Guid ledger, Func<string, CancellationToken, Task<T>> operation,
        Action<MasterCache.Generation, Guid, T>? update, CancellationToken token,
        Action<MasterCache.Generation, Guid, DefiniteApiResponseException>? conflict = null)
    {
        var generation = Masters.Capture();
        T result;
        try
        {
            result = await FetchMasterAsync(generation, operation, token);
        }
        catch (DefiniteApiResponseException error) when (error is not AuthenticationRejectedException)
        {
            Masters.Accept(generation, token);
            conflict?.Invoke(generation, ledger, error);
            Masters.Accept(generation, token);
            throw;
        }

        token.ThrowIfCancellationRequested();
        update?.Invoke(generation, ledger, result);
        Masters.Accept(generation, token);
        return result;
    }
}
