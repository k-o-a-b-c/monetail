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
        public Task<T>? Pending;
        public long Version;
    }

    private sealed class Entry(long order)
    {
        public readonly Slot<PeopleInfo> People = new();
        public readonly Slot<PaymentMethodsInfo> Payments = new();
        public readonly Slot<CategoriesInfo> Categories = new();
        public PeoplePermissions? Permissions;
        public long PermissionOrder;
        public long AdminAccessVersion = order;
    }

    internal readonly record struct Generation(long Authentication, long Ledger, long Order);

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

    private sealed class PendingLoad(CancellationToken token)
    {
        public readonly CancellationTokenSource Source = CancellationTokenSource.CreateLinkedTokenSource(token);
        public Task Cancellation = Task.CompletedTask;
    }

    private readonly HashSet<PendingLoad> loads = [];

    private void Clear(bool all, bool end = false)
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
                load.Cancellation = load.Source.CancelAsync();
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
                Clear(all: false);
            var entry = For(ledger.LedgerId);
            if (entry.PermissionOrder > generation.Order)
                throw new OperationCanceledException();
            activeLedger = ledger.LedgerId;
            SetPermissions(entry, generation, new(ledger.Role, ledger.MyPersonId));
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
                Clear(all: false);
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
    }

    public bool InvalidateOnMismatch(Generation generation, Guid ledger, CancellationToken token,
        (PeoplePermissions Permissions, bool RoleOnly)? observation = null)
    {
        lock (gate)
        {
            Check(generation, token);
            if (activeLedger != ledger)
                return false;
            var entry = For(ledger);
            if (entry.PermissionOrder > generation.Order || entry.Permissions is { CurrentRole: null })
                return false;
            if (entry.Permissions is not { } permissions)
            {
                // 未確認中の新しい拒否・不一致も、それより前の確認応答を無効にする。
                entry.PermissionOrder = generation.Order;
                return false;
            }
            if (observation is { } hint && hint.Permissions.CurrentRole == permissions.CurrentRole &&
                (hint.RoleOnly || hint.Permissions.MyPersonId == permissions.MyPersonId))
                return false;
            entry.Permissions = null;
            entry.PermissionOrder = generation.Order;
        }
        Notify(generation, ledger);
        return true;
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
            Check(generation, token);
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
            Check(generation, token);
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

    private Task<T> Get<T>(Guid? ledger, Func<Entry?, Slot<T>> select, Func<Generation, CancellationToken, Task<T>> load,
        CancellationToken token, bool refresh = false) where T : class
    {
        token.ThrowIfCancellationRequested();
        Slot<T> slot;
        Entry? entry;
        Generation generation;
        TaskCompletionSource<T> completion;
        PendingLoad pending;
        lock (gate)
        {
            generation = CaptureLocked();
            entry = ledger is Guid id ? For(id) : null;
            slot = select(entry);
            if (!refresh && slot.Value is not null)
                return Task.FromResult(slot.Value);
            if (slot.Pending is not null)
                return ReadCurrentAsync(slot.Pending);

            completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
            pending = new(token);
            loads.Add(pending);
            slot.Pending = completion.Task;
        }

        _ = LoadAsync();
        return ReadCurrentAsync(completion.Task);

        async Task<T> ReadCurrentAsync(Task<T> task)
        {
            var value = await task.WaitAsync(token);
            lock (gate)
            {
                Check(generation, token);
                return slot.Value ?? value;
            }
        }

        async Task LoadAsync()
        {
            try
            {
                var value = await load(generation, pending.Source.Token);
                var changed = false;
                lock (gate)
                {
                    Check(generation, pending.Source.Token);
                    if (Set(slot, value, generation.Order))
                        changed = ledger.HasValue;

                    if (ReferenceEquals(slot.Pending, completion.Task))
                        slot.Pending = null;
                }

                if (changed)
                    Notify(generation, ledger!.Value);

                completion.TrySetResult(value);
            }
            catch (Exception error)
            {
                lock (gate)
                {
                    if (ReferenceEquals(slot.Pending, completion.Task))
                        slot.Pending = null;

                    if (error is AuthenticationRejectedException)
                        completion.TrySetException(error);
                    else if (ended || generation.Authentication != authenticationGeneration)
                        completion.TrySetException(new AuthenticationContextChangedException());
                    else if (generation.Ledger != ledgerGeneration || error is OperationCanceledException)
                        completion.TrySetCanceled(pending.Source.Token);
                    else
                        completion.TrySetException(error);
                }
            }
            finally
            {
                Task cancellation;
                lock (gate)
                {
                    loads.Remove(pending);
                    cancellation = pending.Cancellation;
                }
                try { await cancellation; }
                finally { pending.Source.Dispose(); }
            }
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
