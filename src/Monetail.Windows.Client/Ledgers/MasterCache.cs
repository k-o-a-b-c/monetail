using Monetail.Windows.Authentication;
using Monetail.Windows.Client.Transport;

namespace Monetail.Windows.Client.Ledgers;

internal sealed class MasterCache
{
    private readonly object gate = new();
    private readonly Dictionary<Guid, Entry> entries = [];
    private readonly Slot<TaxRatesInfo> taxRates = new();
    private long authenticationGeneration;
    private long ledgerGeneration;
    private long operationOrder;
    private bool ended;
    private Guid? activeLedger;

    public event Action<Guid, long>? Changed;

    private sealed class Slot<T> where T : class
    {
        public T? Value;
        public Task<ReadResult<T>>? Pending;
        public long Version;
    }

    private sealed class Entry(long order)
    {
        public readonly Slot<PeopleInfo> People = new();
        public readonly Slot<PaymentMethodsInfo> Payments = new();
        public readonly Slot<CategoriesInfo> Categories = new();
        public PeoplePermissions? Permissions;
        public long PermissionOrder;
        public PermissionConfirmation? Confirmation;
        public long AdminAccessVersion = order;
    }

    internal readonly record struct Generation(long Authentication, long Ledger, long Order);

    internal sealed class PermissionConfirmation(Generation observation)
    {
        public Generation Observation { get; } = observation;
        public (Generation Generation, Task<Generation> Task)? Request { get; set; }
    }

    internal readonly record struct ReadResult<T>(Generation Generation, T? Value, PermissionConfirmation? Confirmation,
        DefiniteApiResponseException? Denial = null)
        where T : class;

    private Entry For(Guid ledger)
    {
        if (!entries.TryGetValue(ledger, out var entry))
            entries[ledger] = entry = new(operationOrder);
        return entry;
    }

    public Generation Capture()
    {
        lock (gate)
            return CaptureLocked();
    }

    public Generation Capture(Generation expected, CancellationToken token)
    {
        lock (gate)
        {
            Check(expected, token);
            return CaptureLocked();
        }
    }

    private Generation CaptureLocked()
    {
        if (ended)
            throw new AuthenticationContextChangedException();
        return new(authenticationGeneration, ledgerGeneration, ++operationOrder);
    }

    public bool IsCurrent(long ledgerVersion)
    {
        lock (gate)
            return !ended && ledgerGeneration == ledgerVersion;
    }

    private void Check(Generation generation, CancellationToken token = default)
    {
        if (ended || generation.Authentication != authenticationGeneration)
            throw new AuthenticationContextChangedException();
        if (generation.Ledger != ledgerGeneration)
            throw new OperationCanceledException();
        token.ThrowIfCancellationRequested();
    }

    public void Accept(Generation generation, CancellationToken token)
    {
        lock (gate)
        {
            Check(generation, token);
        }
    }

    public void ClearLedger() => Clear(all: false);
    public void Clear() => Clear(all: true);
    public void End() => Clear(all: true, end: true);

    private sealed class PendingLoad
    {
        public readonly CancellationTokenSource Source = new();
        public Task Cancellation = Task.CompletedTask;
    }

    private readonly HashSet<PendingLoad> loads = [];

    private void Clear(bool all, bool end = false, CancellationToken confirmedRemoval = default)
    {
        lock (gate)
        {
            ended |= end;
            ledgerGeneration++;
            entries.Clear();
            activeLedger = null;
            taxRates.Pending = null;
            if (all)
            {
                authenticationGeneration++;
                taxRates.Value = null;
            }
            // 認証の通知は排他内で届く。取消コールバックはその場で実行しない。
            foreach (var load in loads)
            {
                // 参加解除を確定した個別GETは、他の取得を取り消してから自身の404を返す。
                if (load.Source.Token != confirmedRemoval)
                    load.Cancellation = load.Source.CancelAsync();
            }
            loads.Clear();
        }
    }

    public PeopleInfo? People(Guid ledger) { lock (gate) return entries.GetValueOrDefault(ledger)?.People.Value; }
    public PaymentMethodsInfo? Payments(Guid ledger) { lock (gate) return entries.GetValueOrDefault(ledger)?.Payments.Value; }
    public CategoriesInfo? Categories(Guid ledger) { lock (gate) return entries.GetValueOrDefault(ledger)?.Categories.Value; }
    public PeoplePermissions? Permissions(Guid ledger)
    {
        lock (gate)
            return entries.GetValueOrDefault(ledger)?.Permissions;
    }

    public long? AdminAccessVersion(Guid ledger)
    {
        lock (gate)
            return activeLedger == ledger && entries.GetValueOrDefault(ledger) is { Permissions.CurrentRole: "Admin" } entry
                ? entry.AdminAccessVersion : null;
    }

    public TaxRatesInfo? CurrentTaxRates { get { lock (gate) return taxRates.Value; } }

    public void Activate(Generation generation, LedgerInfo ledger, CancellationToken token)
    {
        lock (gate)
        {
            Check(generation, token);
            if (activeLedger is { } previous && previous != ledger.LedgerId)
                Clear(all: false, confirmedRemoval: CancellationToken.None);
            var entry = For(ledger.LedgerId);
            if (entry.PermissionOrder > generation.Order)
                throw new OperationCanceledException();
            activeLedger = ledger.LedgerId;
            SetPermissions(entry, generation, new(ledger.Role, ledger.MyPersonId));
        }
    }

    public void AcceptPermissionRead(Generation generation, Guid ledger, CancellationToken token)
    {
        lock (gate)
        {
            Check(generation, token);
            if (entries.GetValueOrDefault(ledger)?.PermissionOrder > generation.Order)
                throw new OperationCanceledException();
        }
    }

    public void ConfirmPermissions(Generation generation, Guid ledger, PeoplePermissions permissions, CancellationToken token)
    {
        bool changed;
        lock (gate)
        {
            Check(generation, token);
            if (activeLedger is { } active && active != ledger)
                throw new OperationCanceledException();
            var entry = For(ledger);
            if (entry.PermissionOrder > generation.Order)
                throw new OperationCanceledException();
            if (permissions.CurrentRole is null)
            {
                Clear(all: false, confirmedRemoval: token);
                generation = CaptureLocked();
                entry = For(ledger);
            }
            changed = entry.Permissions != permissions;
            activeLedger = ledger;
            SetPermissions(entry, generation, permissions);
        }
        if (changed)
            Notify(generation, ledger);
        Accept(generation, token);
    }

    private static void SetPermissions(Entry entry, Generation generation, PeoplePermissions permissions)
    {
        if (permissions.CurrentRole != "Admin")
            entry.AdminAccessVersion = generation.Order;
        entry.Permissions = permissions;
        entry.PermissionOrder = generation.Order;
        if (entry.Confirmation?.Request?.Generation != generation)
            entry.Confirmation = null;
    }

    public bool InvalidateOnMismatch(Generation generation, Guid ledger, CancellationToken token,
        (PeoplePermissions Permissions, bool RoleOnly)? observation = null) =>
        InvalidateOnMismatch(generation, ledger, token, observation, share: false, out _);

    public PermissionConfirmation? ObserveRead(Generation generation, Guid ledger, CancellationToken token,
        (PeoplePermissions Permissions, bool RoleOnly)? observation)
    {
        InvalidateOnMismatch(generation, ledger, token, observation, share: true, out var confirmation);
        if (confirmation is null)
            RequirePermissions(generation, ledger, token);
        return confirmation;
    }

    private bool InvalidateOnMismatch(Generation generation, Guid ledger, CancellationToken token,
        (PeoplePermissions Permissions, bool RoleOnly)? observation, bool share, out PermissionConfirmation? confirmation)
    {
        confirmation = null;
        lock (gate)
        {
            Check(generation, token);
            if (activeLedger != ledger)
                return false;
            var entry = For(ledger);
            if (share && entry.Confirmation is { } existing && existing.Observation == generation)
            {
                confirmation = existing;
                return false;
            }
            if (entry.PermissionOrder > generation.Order || entry.Permissions is { CurrentRole: null })
                return false;
            if (entry.Permissions is not { } permissions)
            {
                // 未確認中の新しい拒否・不一致も、それより前の確認応答を無効にする。
                entry.PermissionOrder = entry.Confirmation?.Request is { } pending && pending.Generation.Order >= generation.Order
                    ? CaptureLocked().Order
                    : generation.Order;
                entry.Confirmation = null;
                return false;
            }
            if (observation is { } hint && hint.Permissions.CurrentRole == permissions.CurrentRole &&
                (hint.RoleOnly || hint.Permissions.MyPersonId == permissions.MyPersonId))
                return false;
            entry.Permissions = null;
            entry.PermissionOrder = generation.Order;
            entry.Confirmation = confirmation = share ? new(generation) : null;
        }
        Notify(generation, ledger);
        return true;
    }

    public async Task<Generation> ConfirmReadAsync(Guid ledger, PermissionConfirmation confirmation,
        Func<Generation, CancellationToken, Task> confirm, CancellationToken token)
    {
        Task<Generation> request;
        TaskCompletionSource<Generation>? completion = null;
        PendingLoad? pending = null;
        Generation generation = default;
        lock (gate)
        {
            Check(confirmation.Observation, token);
            var entry = For(ledger);
            if (!ReferenceEquals(entry.Confirmation, confirmation))
                throw new ApiConnectionException();

            if (confirmation.Request is { } existing)
                request = existing.Task;
            else
            {
                if (entry.PermissionOrder != confirmation.Observation.Order)
                    throw new ApiConnectionException();
                generation = CaptureLocked();
                completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
                request = completion.Task;
                confirmation.Request = (generation, request);
                pending = new();
                loads.Add(pending);
            }
        }

        if (completion is not null)
            _ = RunConfirmationAsync(completion, pending!, generation);
        var confirmed = await request.WaitAsync(token);
        RequireConfirmedPermissions(ledger, confirmed, token);
        return confirmed;

        async Task RunConfirmationAsync(TaskCompletionSource<Generation> result, PendingLoad owner, Generation read)
        {
            try
            {
                lock (gate)
                {
                    Check(read, owner.Source.Token);
                    if (!ReferenceEquals(For(ledger).Confirmation, confirmation))
                        throw new ApiConnectionException();
                }
                await confirm(read, owner.Source.Token);
                RequireConfirmedPermissions(ledger, read, owner.Source.Token);
                result.SetResult(read);
            }
            catch (OperationCanceledException error)
            {
                result.SetCanceled(error.CancellationToken);
            }
            catch (Exception error)
            {
                SetObservedException(result, error);
            }
            finally
            {
                await ReleaseAsync(owner);
            }
        }
    }

    private void RequireConfirmedPermissions(Guid ledger, Generation confirmed, CancellationToken token)
    {
        lock (gate)
        {
            Check(confirmed, token);
            if (For(ledger).PermissionOrder != confirmed.Order)
                throw new ApiConnectionException();
            RequirePermissions(confirmed, ledger, token);
        }
    }

    public void RequirePermissions(Generation generation, Guid ledger, CancellationToken token)
    {
        lock (gate)
        {
            Check(generation, token);
            if (activeLedger != ledger)
                return;
            if (entries[ledger].Permissions is null)
                throw new ApiConnectionException();
            if (entries[ledger].Permissions is { CurrentRole: null })
                throw new LedgerRequestException(System.Net.HttpStatusCode.NotFound);
        }
    }

    public void UpdatePeople(Generation generation, Guid ledger, PeopleInfo value) =>
        Put(generation, ledger, e => e.People, value);
    public void UpdatePayments(Generation generation, Guid ledger, PaymentMethodsInfo value) =>
        Put(generation, ledger, e => e.Payments, value);
    public void UpdateCategories(Generation generation, Guid ledger, CategoriesInfo value) =>
        Put(generation, ledger, e => e.Categories, value);

    public (PeopleInfo People, PaymentMethodsInfo Payments, TaxRatesInfo? Taxes) UpdateRecovery(
        Generation generation, Guid ledger, PeopleInfo people, PaymentMethodsInfo payments,
        CategoriesInfo? categories, CancellationToken token)
    {
        bool changed;
        lock (gate)
        {
            RequirePermissions(generation, ledger, token);
            var entry = For(ledger);
            changed = Set(entry.People, people, generation.Order);
            changed |= Set(entry.Payments, payments, generation.Order);
            if (categories is not null)
                changed |= Set(entry.Categories, categories, generation.Order);
        }

        if (changed)
            Notify(generation, ledger);

        lock (gate)
        {
            RequirePermissions(generation, ledger, token);
            var entry = entries[ledger];
            return (entry.People.Value!, entry.Payments.Value!, taxRates.Value);
        }
    }

    private static bool Set<T>(Slot<T> slot, T value, long order) where T : class
    {
        if (slot.Version > order)
            return false;

        slot.Version = order;
        slot.Value = value;
        return true;
    }

    private void Put<T>(Generation generation, Guid ledger, Func<Entry, Slot<T>> select, T value) where T : class
    {
        lock (gate)
        {
            Check(generation);
            var entry = For(ledger);
            if (!Set(select(entry), value, generation.Order))
                return;
        }
        Notify(generation, ledger);
    }

    private void Notify(Generation generation, Guid ledger)
    {
        // 認証無効化と逆順の排他を避ける。画面側でも通知を消費する時点で世代を照合する。
        if (IsCurrent(generation.Ledger))
            Changed?.Invoke(ledger, generation.Ledger);
    }

    public Task<PeopleInfo> GetPeopleAsync(Guid ledger, Func<Generation, CancellationToken, Task<PeopleInfo>> load, CancellationToken token = default) =>
        Get(ledger, e => e!.People, load, token);
    public Task<PaymentMethodsInfo> GetPaymentsAsync(Guid ledger, Func<Generation, CancellationToken, Task<PaymentMethodsInfo>> load, CancellationToken token = default) =>
        Get(ledger, e => e!.Payments, load, token);
    public Task<CategoriesInfo> GetCategoriesAsync(Guid ledger, Func<Generation, CancellationToken, Task<CategoriesInfo>> load, CancellationToken token = default) =>
        Get(ledger, e => e!.Categories, load, token);
    public Task<TaxRatesInfo> GetTaxRatesAsync(Func<CancellationToken, Task<TaxRatesInfo>> load, CancellationToken token = default, bool refresh = false) =>
        Get(null, _ => taxRates, (_, ct) => load(ct), token, refresh);

    public Task<PeopleInfo> GetPeopleAsync(Guid ledger, Generation? expected,
        Func<Generation, CancellationToken, Task<ReadResult<PeopleInfo>>> load, Func<PermissionConfirmation, Task<Generation>> confirm,
        Func<Generation, Task>? onDenial, CancellationToken token) =>
        Get(ledger, e => e!.People, load, confirm, token, expected, onDenial: onDenial);
    public Task<PaymentMethodsInfo> GetPaymentsAsync(Guid ledger, Generation? expected,
        Func<Generation, CancellationToken, Task<ReadResult<PaymentMethodsInfo>>> load, Func<PermissionConfirmation, Task<Generation>> confirm,
        Func<Generation, Task>? onDenial, CancellationToken token) =>
        Get(ledger, e => e!.Payments, load, confirm, token, expected, onDenial: onDenial);
    public Task<CategoriesInfo> GetCategoriesAsync(Guid ledger, Generation? expected,
        Func<Generation, CancellationToken, Task<ReadResult<CategoriesInfo>>> load, Func<PermissionConfirmation, Task<Generation>> confirm,
        Func<Generation, Task>? onDenial, CancellationToken token) =>
        Get(ledger, e => e!.Categories, load, confirm, token, expected, onDenial: onDenial);

    public Task<TaxRatesInfo> GetTaxRatesAsync(Generation? expected,
        Func<Generation, CancellationToken, Task<ReadResult<TaxRatesInfo>>> load,
        Func<Generation, Task>? onDenial, CancellationToken token, bool refresh) =>
        Get(null, _ => taxRates, load, confirm: null, token, expected, refresh, onDenial);

    private Task<T> Get<T>(Guid? ledger, Func<Entry?, Slot<T>> select, Func<Generation, CancellationToken, Task<T>> load,
        CancellationToken token, bool refresh = false, Generation? expected = null) where T : class =>
        Get(ledger, select, async (read, ct) => new ReadResult<T>(read, await load(read, ct), null),
            confirm: null, token, expected, refresh);

    private Task<T> Get<T>(Guid? ledger, Func<Entry?, Slot<T>> select,
        Func<Generation, CancellationToken, Task<ReadResult<T>>> load,
        Func<PermissionConfirmation, Task<Generation>>? confirm, CancellationToken token,
        Generation? expected, bool refresh = false, Func<Generation, Task>? onDenial = null) where T : class
    {
        token.ThrowIfCancellationRequested();
        Slot<T> slot;
        Generation generation;
        Task<ReadResult<T>> task;
        TaskCompletionSource<ReadResult<T>>? completion = null;
        PendingLoad? pending = null;
        lock (gate)
        {
            if (expected is { } parent)
                Check(parent, token);
            generation = CaptureLocked();
            var entry = ledger is Guid id ? For(id) : null;
            slot = select(entry);
            if (slot.Pending is { IsCompletedSuccessfully: true } completed &&
                !ReferenceEquals(completed.Result.Confirmation, entry?.Confirmation))
                slot.Pending = null;

            if (!refresh && slot.Value is { } cached && (confirm is null || entry!.Permissions is not null || slot.Pending is null))
            {
                if (confirm is not null)
                    RequirePermissions(generation, ledger!.Value, token);
                return Task.FromResult(cached);
            }
            if (slot.Pending is { } existing)
                task = existing;
            else
            {
                completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
                pending = new();
                loads.Add(pending);
                slot.Pending = task = completion.Task;
            }
        }

        if (completion is not null)
            _ = LoadAsync(completion, pending!, ledger, slot, generation, load, checkPermissions: confirm is not null);
        return ReadCurrentAsync(task, ledger, slot, generation, confirm, onDenial, token);
    }

    private async Task<T> ReadCurrentAsync<T>(Task<ReadResult<T>> task, Guid? ledger, Slot<T> slot,
        Generation generation, Func<PermissionConfirmation, Task<Generation>>? confirm,
        Func<Generation, Task>? onDenial, CancellationToken token) where T : class
    {
        var result = await task.WaitAsync(token);
        Generation? confirmed = null;
        if (result.Confirmation is { } mismatch)
        {
            confirmed = await confirm!(mismatch);
            CompleteConfirmedRead(ledger!.Value, slot, task, result, confirmed.Value, token);
        }

        if (result.Denial is { } error)
        {
            Accept(generation, token);
            if (onDenial is not null)
                await onDenial(result.Generation);
            if (confirmed is { } confirmation)
                RequireConfirmedPermissions(ledger!.Value, confirmation, token);
            Accept(generation, token);
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(error);
        }
        lock (gate)
        {
            Check(generation, token);
            if (confirmed is { } confirmation)
                RequireConfirmedPermissions(ledger!.Value, confirmation, token);
            else if (confirm is not null)
                RequirePermissions(generation, ledger!.Value, token);
            return slot.Value ?? result.Value!;
        }
    }

    private void CompleteConfirmedRead<T>(Guid ledger, Slot<T> slot, Task<ReadResult<T>> task, ReadResult<T> result,
        Generation confirmed, CancellationToken token) where T : class
    {
        lock (gate)
        {
            RequireConfirmedPermissions(ledger, confirmed, token);
            if (ReferenceEquals(slot.Pending, task))
                slot.Pending = null;
            if (result.Value is not { } value || slot.Version >= result.Generation.Order)
                return;
            Set(slot, value, result.Generation.Order);
        }
        Notify(result.Generation, ledger);
    }

    private async Task LoadAsync<T>(TaskCompletionSource<ReadResult<T>> result, PendingLoad owner,
        Guid? ledger, Slot<T> slot, Generation generation,
        Func<Generation, CancellationToken, Task<ReadResult<T>>> load, bool checkPermissions) where T : class
    {
        try
        {
            var ownerToken = owner.Source.Token;
            Accept(generation, ownerToken);
            var value = await load(generation, ownerToken);
            var changed = false;
            lock (gate)
            {
                Check(generation, ownerToken);
                if (value.Confirmation is null && value.Denial is null)
                {
                    if (checkPermissions)
                        RequirePermissions(generation, ledger!.Value, ownerToken);
                    changed = Set(slot, value.Value!, generation.Order) && ledger.HasValue;
                }
            }
            if (changed)
                Notify(generation, ledger!.Value);
            lock (gate)
            {
                Check(generation, ownerToken);
                // 不一致が有効な間は後から来た待機者も同じ応答・確認結果に参加する。
                if (value.Confirmation is null && ReferenceEquals(slot.Pending, result.Task))
                    slot.Pending = null;
                result.SetResult(value);
            }
        }
        catch (Exception error)
        {
            lock (gate)
            {
                if (ReferenceEquals(slot.Pending, result.Task))
                    slot.Pending = null;
                if (error is AuthenticationRejectedException)
                    SetObservedException(result, error);
                else if (ended || generation.Authentication != authenticationGeneration)
                    SetObservedException(result, new AuthenticationContextChangedException());
                else if (generation.Ledger != ledgerGeneration || error is OperationCanceledException)
                    result.SetCanceled(owner.Source.Token);
                else
                    SetObservedException(result, error);
            }
        }
        finally
        {
            await ReleaseAsync(owner);
        }
    }

    private static void SetObservedException<T>(TaskCompletionSource<T> completion, Exception error)
    {
        completion.SetException(error);
        // 待機者が全員離脱しても失敗を観測する。待機者には通常どおり同じ例外を返す。
        _ = completion.Task.Exception;
    }

    private async Task ReleaseAsync(PendingLoad load)
    {
        Task cancellation;
        lock (gate)
        {
            loads.Remove(load);
            cancellation = load.Cancellation;
        }
        try
        {
            await cancellation;
        }
        catch (AggregateException error)
        {
            System.Diagnostics.Trace.TraceError("Master request cancellation callback failed: {0}", error.GetType().Name);
        }
        finally
        {
            load.Source.Dispose();
        }
    }

    public string PaymentName(Guid ledger, Guid payment)
    {
        lock (gate)
        {
            if (!entries.TryGetValue(ledger, out var entry) || entry.Payments.Value?.PaymentMethods.FirstOrDefault(p => p.PaymentMethodId == payment) is not { } row)
                return "支払方法名未取得";
            if (row.OwnerPersonId == entry.Permissions?.MyPersonId)
                return row.Name;
            var person = entry.People.Value?.People.FirstOrDefault(p => p.PersonId == row.OwnerPersonId)?.Name ?? "人物名未取得";
            return $"（{person}）{row.Name}";
        }
    }
}
