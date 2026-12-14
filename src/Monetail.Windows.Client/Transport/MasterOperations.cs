using Monetail.Windows.Authentication;
using Monetail.Windows.Client.Ledgers;

namespace Monetail.Windows.Client.Transport;

public sealed partial class MonetailApiClient
{
    public event Action<MonetailApiClient, Guid>? MastersChanged;

    private void NotifyMastersChanged(Guid ledger) => MastersChanged?.Invoke(this, ledger);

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
        var taxes = await RefreshTaxRatesAsync(generation, ledger, token);
        var payments = await FetchMasterAsync(generation, (access, ct) => FetchPaymentsAsync(access, ledger, ct), token);
        Masters.UpdateRecovery(generation, ledger, people, payments, categories, token);
        return (taxes, payments);
    }

    public async Task<(PeopleInfo People, PaymentMethodsInfo Payments)> RefreshTransferMastersAsync(
        Guid ledger, CancellationToken token)
    {
        var generation = Masters.Capture();
        var people = await FetchMasterAsync(generation, (access, ct) => FetchPeopleAsync(access, ledger, ct), token);
        var payments = await FetchMasterAsync(generation, (access, ct) => FetchPaymentsAsync(access, ledger, ct), token);
        Masters.UpdateRecovery(generation, ledger, people, payments, null, token);
        return (people, payments);
    }

    private async Task<T> FetchMasterAsync<T>(MasterCache.Generation generation,
        Func<string, CancellationToken, Task<T>> operation, CancellationToken token)
    {
        var result = await Session.ExecuteAuthenticatedAsync((access, ct) =>
        {
            Masters.Accept(generation, ct);
            return operation(access, ct);
        }, token);
        Masters.Accept(generation, token);
        return result;
    }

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
            throw;
        }

        update?.Invoke(generation, ledger, result);
        Masters.Accept(generation, token);
        return result;
    }
}
