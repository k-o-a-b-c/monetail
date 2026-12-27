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
    public PeoplePermissions? LedgerPermissions(Guid ledger) => Masters.Permissions(ledger);
    public long? AdminAccessVersion(Guid ledger) => Masters.AdminAccessVersion(ledger);
    public string PaymentName(Guid ledger, Guid payment) => Masters.PaymentName(ledger, payment);

    public async Task<TaxRatesInfo> LoadReceiptMastersAsync(Guid ledger, CancellationToken token)
    {
        var current = await LoadLedgerMastersAsync(ledger, includeReceiptMasters: true, refresh: false, token);
        return current.Taxes!;
    }

    public async Task<(TaxRatesInfo TaxRates, PaymentMethodsInfo Payments)> RefreshReceiptMastersAsync(
        Guid ledger, CancellationToken token)
    {
        var current = await LoadLedgerMastersAsync(ledger, includeReceiptMasters: true, refresh: true, token);
        return (current.Taxes!, current.Payments);
    }

    public async Task<(PeopleInfo People, PaymentMethodsInfo Payments)> LoadTransferMastersAsync(
        Guid ledger, CancellationToken token)
    {
        var current = await LoadLedgerMastersAsync(ledger, includeReceiptMasters: false, refresh: false, token);
        return (current.People, current.Payments);
    }

    public async Task<(PeopleInfo People, PaymentMethodsInfo Payments)> RefreshTransferMastersAsync(
        Guid ledger, CancellationToken token)
    {
        var current = await LoadLedgerMastersAsync(ledger, includeReceiptMasters: false, refresh: true, token);
        return (current.People, current.Payments);
    }

    private async Task<(PeopleInfo People, PaymentMethodsInfo Payments, TaxRatesInfo? Taxes)> LoadLedgerMastersAsync(
        Guid ledger, bool includeReceiptMasters, bool refresh, CancellationToken token)
    {
        var generation = Masters.Capture();
        var people = refresh
            ? await RefreshAsync((access, ct) => FetchPeopleAsync(access, ledger, ct))
            : await Masters.GetPeopleAsync(ledger,
                (read, ct) => ReadMasterAsync(read, ledger, (access, ct) => FetchPeopleAsync(access, ledger, ct), ct),
                token, generation, ConfirmAsync);

        Task<PaymentMethodsInfo> ReadPaymentsAsync() => refresh
            ? RefreshAsync((access, ct) => FetchPaymentsAsync(access, ledger, ct))
            : Masters.GetPaymentsAsync(ledger,
                (read, ct) => ReadMasterAsync(read, ledger, (access, ct) => FetchPaymentsAsync(access, ledger, ct), ct),
                token, generation, ConfirmAsync);

        PaymentMethodsInfo? payments = refresh ? null : await ReadPaymentsAsync();
        CategoriesInfo? categories = null;
        TaxRatesInfo? taxes = null;
        if (includeReceiptMasters)
        {
            categories = refresh
                ? await RefreshAsync((access, ct) => FetchCategoriesAsync(access, ledger, ct))
                : await Masters.GetCategoriesAsync(ledger,
                    (read, ct) => ReadMasterAsync(read, ledger, (access, ct) => FetchCategoriesAsync(access, ledger, ct), ct),
                    token, generation, ConfirmAsync);
            taxes = await LoadTaxRatesAsync(generation, token, refresh);
        }

        payments ??= await ReadPaymentsAsync();
        var current = refresh
            ? Masters.UpdateRecovery(generation, ledger, people, payments, categories, token)
            : (people, payments, taxes);
        Masters.RequirePermissions(generation, ledger, token);
        return current;

        Task<MasterCache.Generation> ConfirmAsync(MasterCache.PermissionConfirmation denial) =>
            Masters.ConfirmReadAsync(denial, (read, ct) => ReadLedgerPermissionAsync(read, ledger, ct), token);

        async Task<T> RefreshAsync<T>(Func<string, CancellationToken, Task<T>> operation) where T : class
        {
            var result = await ReadMasterAsync(Masters.Capture(generation, token), ledger, operation, token);
            if (result.Confirmation is { } confirmation)
                await ConfirmAsync(confirmation);
            Masters.RequirePermissions(generation, ledger, token);
            if (result.Denial is { } denial)
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(denial.Error);
            return result.Value!;
        }
    }

    private async Task<MasterCache.ReadResult<T>> ReadMasterAsync<T>(MasterCache.Generation read, Guid ledger,
        Func<string, CancellationToken, Task<T>> operation, CancellationToken token) where T : class
    {
        T result;
        try
        {
            result = await FetchMasterAsync(read, operation, token);
        }
        catch (DefiniteApiResponseException error) when (MasterStatus(error) is HttpStatusCode.Forbidden or HttpStatusCode.NotFound)
        {
            return new(read, null, Masters.ObserveReadDenial(read, ledger, token), (ledger, error));
        }
        return new(read, result, null);
    }

    private static HttpStatusCode? MasterStatus(DefiniteApiResponseException error) => error switch
    {
        PeopleRequestException people => people.StatusCode,
        CategoryRequestException category => category.StatusCode,
        PaymentMethodRequestException payment => payment.StatusCode,
        ParticipantRequestException participant => participant.StatusCode,
        TransferRequestException transfer => transfer.StatusCode,
        _ => (HttpStatusCode?)null
    };

    private async Task ConfirmMasterPermissionsAsync(MasterCache.Generation generation, Guid ledger, CancellationToken token, bool write)
    {
        try
        {
            await ConfirmLedgerAsync(Masters.Capture(generation, token), ledger, token);
        }
        catch (Exception error) when (write && error is ApiConnectionException or DefiniteApiResponseException or
            AuthenticationContextChangedException or OperationCanceledException or IOException or UnauthorizedAccessException or
            System.Security.Cryptography.CryptographicException)
        {
            // 書込は確定済み。権限確認の失敗で書込の結果を変更しない。
        }
    }

    private Task<T> FetchMasterAsync<T>(MasterCache.Generation generation,
        Func<string, CancellationToken, Task<T>> operation, CancellationToken token) =>
        Session.ExecuteAuthenticatedAsync((access, ct) =>
        {
            Masters.Accept(generation, ct);
            return operation(access, ct);
        }, token);

    private async Task<T> ExecuteMasterAsync<T>(Guid ledger, Func<string, CancellationToken, Task<T>> operation,
        Action<MasterCache.Generation, Guid, T>? update, CancellationToken token,
        bool write = false, bool confirmPermissions = false, Action? onNotFound = null)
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
            var status = MasterStatus(error);
            if (status is HttpStatusCode.Forbidden or HttpStatusCode.NotFound)
            {
                if (status == HttpStatusCode.NotFound)
                    onNotFound?.Invoke();
                if (Masters.InvalidatePermissions(generation, ledger, token))
                    await ConfirmMasterPermissionsAsync(generation, ledger, token, write);
                if (!write)
                    Masters.RequirePermissions(generation, ledger, token);
            }
            Masters.Accept(generation, token);
            throw;
        }

        Masters.Accept(generation, token);
        var needsConfirmation = confirmPermissions && Masters.InvalidatePermissions(generation, ledger, token);
        update?.Invoke(generation, ledger, result);
        Masters.Accept(generation, token);
        if (needsConfirmation)
            await ConfirmMasterPermissionsAsync(generation, ledger, token, write);
        if (!write)
            Masters.RequirePermissions(generation, ledger, token);
        return result;
    }
}
