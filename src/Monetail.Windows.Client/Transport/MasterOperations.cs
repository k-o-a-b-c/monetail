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
            ? await ReadAsync(Masters.Capture(generation, token), (access, ct) => FetchPeopleAsync(access, ledger, ct), token)
            : await Masters.GetPeopleAsync(ledger, (read, ct) => ReadAsync(read, (access, ct) => FetchPeopleAsync(access, ledger, ct), ct), token);

        Task<PaymentMethodsInfo> ReadPaymentsAsync() => refresh
            ? ReadAsync(Masters.Capture(generation, token), (access, ct) => FetchPaymentsAsync(access, ledger, ct), token)
            : Masters.GetPaymentsAsync(ledger, (read, ct) => ReadAsync(read, (access, ct) => FetchPaymentsAsync(access, ledger, ct), ct), token);

        PaymentMethodsInfo? payments = refresh ? null : await ReadPaymentsAsync();
        CategoriesInfo? categories = null;
        TaxRatesInfo? taxes = null;
        if (includeReceiptMasters)
        {
            categories = refresh
                ? await ReadAsync(Masters.Capture(generation, token), (access, ct) => FetchCategoriesAsync(access, ledger, ct), token)
                : await Masters.GetCategoriesAsync(ledger, (read, ct) => ReadAsync(read, (access, ct) => FetchCategoriesAsync(access, ledger, ct), ct), token);
            var taxRead = Masters.Capture(generation, token);
            try
            {
                taxes = refresh ? await RefreshTaxRatesAsync(taxRead, ledger, token) : await ListTaxRatesAsync(ledger, token);
            }
            catch (TaxRateRequestException error) when (IsPermissionDenial(error))
            {
                await VerifyPermissionsAsync(taxRead, ledger, token, write: false, allowConfirmation: !confirmed);
                throw;
            }
        }

        payments ??= await ReadPaymentsAsync();
        var current = refresh
            ? Masters.UpdateRecovery(generation, ledger, people, payments, categories, token)
            : (people, payments, taxes);
        Masters.RequirePermissions(generation, ledger, token);
        return current;

        async Task<T> ReadAsync<T>(MasterCache.Generation read, Func<string, CancellationToken, Task<T>> operation,
            CancellationToken readToken) where T : class
        {
            T result;
            try
            {
                result = await FetchMasterAsync(read, operation, readToken);
            }
            catch (DefiniteApiResponseException error) when (IsPermissionDenial(error))
            {
                await VerifyPermissionsAsync(read, ledger, readToken, write: false, allowConfirmation: !confirmed);
                throw;
            }

            confirmed |= await VerifyPermissionsAsync(read, ledger, readToken, write: false,
                allowConfirmation: !confirmed, Observe(result));
            return result;
        }
    }

    private static bool IsPermissionDenial(DefiniteApiResponseException error) => (error switch
    {
        PeopleRequestException people => people.StatusCode,
        CategoryRequestException category => category.StatusCode,
        PaymentMethodRequestException payment => payment.StatusCode,
        ParticipantRequestException participant => participant.StatusCode,
        TaxRateRequestException tax => tax.StatusCode,
        _ => (HttpStatusCode?)null
    }) is HttpStatusCode.Forbidden or HttpStatusCode.NotFound;

    private static (PeoplePermissions Permissions, bool RoleOnly) Observe(object result) => result switch
    {
        PeopleInfo people => (new(people.CurrentRole, people.MyPersonId), false),
        PaymentMethodsInfo payments => (new(payments.CurrentRole, payments.MyPersonId), false),
        CategoriesInfo categories => (new(categories.CurrentRole, null), true),
        CategoryCreationInfo created => Observe(created.State),
        PaymentMethodCreationInfo created => Observe(created.State),
        MembersInfo members => (new(members.CurrentRole,
            members.Members.Single(row => row.AccountId == members.CurrentAccountId).PersonId), false),
        _ => throw new ArgumentException("操作者情報を含まない応答です。", nameof(result))
    };

    private async Task<bool> VerifyPermissionsAsync(MasterCache.Generation generation, Guid ledger, CancellationToken token,
        bool write, bool allowConfirmation = true, params (PeoplePermissions Permissions, bool RoleOnly)[] observations)
    {
        var mismatched = Masters.InvalidateOnMismatch(generation, ledger, token, observations);
        if (mismatched && allowConfirmation)
            await ConfirmMasterPermissionsAsync(generation, ledger, token, write);
        if (!write)
            Masters.RequirePermissions(generation, ledger, token);
        return mismatched;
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

    private async Task<T> FetchCheckedMasterAsync<T>(MasterCache.Generation generation, Guid ledger,
        Func<string, CancellationToken, Task<T>> operation, CancellationToken token) where T : class
    {
        var result = await FetchMasterAsync(generation, operation, token);
        await VerifyPermissionsAsync(generation, ledger, token, write: false, observations: Observe(result));
        return result;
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
        bool write = false, bool confirmPermissions = false)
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
            (PeoplePermissions Permissions, bool RoleOnly)? observed = error switch
            {
                PeopleRequestException { LatestPeople: { } latest } => Observe(latest),
                PeopleRequestException { Permissions: { } permissions } => (permissions, false),
                CategoryRequestException { LatestCategories: { } latest } => Observe(latest),
                CategoryRequestException { Permissions: { } permissions } => (permissions, false),
                PaymentMethodRequestException { Permissions: { } permissions } => (permissions, false),
                ParticipantRequestException { Permissions: { } permissions } => (permissions, false),
                _ => null
            };
            if (IsPermissionDenial(error))
                await VerifyPermissionsAsync(generation, ledger, token, write);
            else if (observed is { } hint)
                await VerifyPermissionsAsync(generation, ledger, token, write, observations: hint);
            conflict?.Invoke(generation, ledger, error);
            Masters.Accept(generation, token);
            throw;
        }

        Masters.Accept(generation, token);
        var needsConfirmation = confirmPermissions
            ? Masters.InvalidateOnMismatch(generation, ledger, token)
            : result is PeopleInfo or PaymentMethodsInfo or CategoriesInfo or MembersInfo or CategoryCreationInfo or PaymentMethodCreationInfo &&
                Masters.InvalidateOnMismatch(generation, ledger, token, Observe(result));
        update?.Invoke(generation, ledger, result);
        Masters.Accept(generation, token);
        if (needsConfirmation)
            await ConfirmMasterPermissionsAsync(generation, ledger, token, write);
        if (!write)
            Masters.RequirePermissions(generation, ledger, token);
        return result;
    }
}
