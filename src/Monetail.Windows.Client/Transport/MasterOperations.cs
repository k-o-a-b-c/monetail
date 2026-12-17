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
        var confirmed = false;
        var people = refresh
            ? await RefreshAsync((access, ct) => FetchPeopleAsync(access, ledger, ct))
            : await Masters.GetPeopleAsync(ledger, generation,
                (read, ct) => ReadMasterAsync(read, ledger, (access, ct) => FetchPeopleAsync(access, ledger, ct), ct),
                ConfirmAsync, ConfirmDenialAsync, token);

        Task<PaymentMethodsInfo> ReadPaymentsAsync() => refresh
            ? RefreshAsync((access, ct) => FetchPaymentsAsync(access, ledger, ct))
            : Masters.GetPaymentsAsync(ledger, generation,
                (read, ct) => ReadMasterAsync(read, ledger, (access, ct) => FetchPaymentsAsync(access, ledger, ct), ct),
                ConfirmAsync, ConfirmDenialAsync, token);

        PaymentMethodsInfo? payments = refresh ? null : await ReadPaymentsAsync();
        CategoriesInfo? categories = null;
        TaxRatesInfo? taxes = null;
        if (includeReceiptMasters)
        {
            categories = refresh
                ? await RefreshAsync((access, ct) => FetchCategoriesAsync(access, ledger, ct))
                : await Masters.GetCategoriesAsync(ledger, generation,
                    (read, ct) => ReadMasterAsync(read, ledger, (access, ct) => FetchCategoriesAsync(access, ledger, ct), ct),
                    ConfirmAsync, ConfirmDenialAsync, token);
            taxes = await LoadTaxRatesAsync(generation, ledger, token, refresh, ConfirmDenialAsync);
        }

        payments ??= await ReadPaymentsAsync();
        var current = refresh
            ? Masters.UpdateRecovery(generation, ledger, people, payments, categories, token)
            : (people, payments, taxes);
        Masters.RequirePermissions(generation, ledger, token);
        return current;

        Task<MasterCache.Generation> ConfirmAsync(MasterCache.PermissionConfirmation mismatch)
        {
            if (confirmed)
                throw new ApiConnectionException();
            confirmed = true;
            return ConfirmMasterReadAsync(ledger, mismatch, token);
        }

        async Task ConfirmDenialAsync(MasterCache.Generation read)
        {
            if (Masters.ObserveRead(read, ledger, token, observation: null) is { } mismatch)
                await ConfirmAsync(mismatch);
        }

        async Task<T> RefreshAsync<T>(Func<string, CancellationToken, Task<T>> operation) where T : class
        {
            var result = await ReadMasterAsync(Masters.Capture(generation, token), ledger, operation, token);
            if (result.Confirmation is { } mismatch)
                await ConfirmAsync(mismatch);
            if (result.Denial is { } error)
            {
                await ConfirmDenialAsync(result.Generation);
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(error);
            }
            Masters.RequirePermissions(generation, ledger, token);
            return result.Value!;
        }
    }

    private Task<MasterCache.Generation> ConfirmMasterReadAsync(Guid ledger, MasterCache.PermissionConfirmation mismatch,
        CancellationToken token) =>
        Masters.ConfirmReadAsync(ledger, mismatch, (read, ct) => ConfirmLedgerAsync(read, ledger, ct), token);

    private async Task<MasterCache.ReadResult<T>> ReadMasterAsync<T>(MasterCache.Generation read, Guid ledger,
        Func<string, CancellationToken, Task<T>> operation, CancellationToken token) where T : class
    {
        T result;
        try
        {
            result = await FetchMasterAsync(read, operation, token);
        }
        catch (DefiniteApiResponseException error) when (IsPermissionDenial(error))
        {
            return new(read, null, null, error);
        }
        return new(read, result, Masters.ObserveRead(read, ledger, token, Observe(result)));
    }

    private static bool IsPermissionDenial(DefiniteApiResponseException error) => (error switch
    {
        PeopleRequestException people => people.StatusCode,
        CategoryRequestException category => category.StatusCode,
        PaymentMethodRequestException payment => payment.StatusCode,
        ParticipantRequestException participant => participant.StatusCode,
        TaxRateRequestException tax => tax.StatusCode,
        TransferRequestException transfer => transfer.StatusCode,
        _ => (HttpStatusCode?)null
    }) is HttpStatusCode.Forbidden or HttpStatusCode.NotFound;

    private static (PeoplePermissions Permissions, bool RoleOnly)? Observe(object? result) => result switch
    {
        PeopleInfo people => (new(people.CurrentRole, people.MyPersonId), false),
        PaymentMethodsInfo payments => (new(payments.CurrentRole, payments.MyPersonId), false),
        CategoriesInfo categories => (new(categories.CurrentRole, null), true),
        CategoryCreationInfo created => Observe(created.State),
        PaymentMethodCreationInfo created => Observe(created.State),
        MembersInfo members => (new(members.CurrentRole,
            members.Members.Single(row => row.AccountId == members.CurrentAccountId).PersonId), false),
        _ => null
    };

    private async Task VerifyPermissionsAsync(MasterCache.Generation generation, Guid ledger, CancellationToken token,
        bool write, (PeoplePermissions Permissions, bool RoleOnly)? observation = null)
    {
        var mismatched = Masters.InvalidateOnMismatch(generation, ledger, token, observation);
        if (mismatched)
            await ConfirmMasterPermissionsAsync(generation, ledger, token, write);
        if (!write)
            Masters.RequirePermissions(generation, ledger, token);
    }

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
        Action<MasterCache.Generation, Guid, DefiniteApiResponseException>? conflict = null,
        bool write = false, bool confirmPermissions = false, Action<DefiniteApiResponseException>? onPermissionDenial = null)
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
            var observed = Observe(error switch
            {
                PeopleRequestException people => people.LatestPeople,
                CategoryRequestException category => category.LatestCategories,
                PaymentMethodRequestException payment => payment.LatestPaymentMethods,
                _ => null
            });
            var denied = IsPermissionDenial(error);
            if (denied)
                onPermissionDenial?.Invoke(error);
            if (denied || observed is not null)
                await VerifyPermissionsAsync(generation, ledger, token, write, observation: observed);
            conflict?.Invoke(generation, ledger, error);
            Masters.Accept(generation, token);
            throw;
        }

        Masters.Accept(generation, token);
        var observedResult = Observe(result);
        var needsConfirmation = (confirmPermissions || observedResult is not null) &&
            Masters.InvalidateOnMismatch(generation, ledger, token, confirmPermissions ? null : observedResult);
        update?.Invoke(generation, ledger, result);
        Masters.Accept(generation, token);
        if (needsConfirmation)
            await ConfirmMasterPermissionsAsync(generation, ledger, token, write);
        if (!write)
            Masters.RequirePermissions(generation, ledger, token);
        return result;
    }
}
