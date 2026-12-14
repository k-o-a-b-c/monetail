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
    private bool ended;

    public event Action<Guid>? Changed;

    private sealed class Slot<T> where T : class
    {
        public T? Value;
        public Task<T>? Pending;
        public long Version;
    }

    private sealed class Entry
    {
        public readonly Slot<PeopleInfo> People = new();
        public readonly Slot<PaymentMethodsInfo> Payments = new();
        public readonly Slot<CategoriesInfo> Categories = new();
        public Guid? MyPersonId;
        public long IdentityVersion;
    }

    internal readonly record struct Generation(long Authentication, long Ledger);

    private Entry For(Guid ledger)
    {
        if (!entries.TryGetValue(ledger, out var entry))
            entries[ledger] = entry = new();
        return entry;
    }

    public Generation Capture()
    {
        lock (gate)
        {
            if (ended)
                throw new AuthenticationContextChangedException();
            return new(authenticationGeneration, ledgerGeneration);
        }
    }

    private void Check(Generation generation)
    {
        if (ended || generation.Authentication != authenticationGeneration)
            throw new AuthenticationContextChangedException();
        if (generation.Ledger != ledgerGeneration)
            throw new OperationCanceledException();
    }

    public void Accept(Generation generation, CancellationToken token)
    {
        lock (gate)
        {
            Check(generation);
            token.ThrowIfCancellationRequested();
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
    public Guid? MyPersonId(Guid ledger) { lock (gate) return entries.GetValueOrDefault(ledger)?.MyPersonId; }
    public TaxRatesInfo? CurrentTaxRates { get { lock (gate) return taxRates.Value; } }

    public void UpdatePeople(Guid ledger, PeopleInfo value) => UpdatePeople(Capture(), ledger, value);
    public void UpdatePayments(Guid ledger, PaymentMethodsInfo value) => UpdatePayments(Capture(), ledger, value);
    public void UpdateCategories(Guid ledger, CategoriesInfo value) => UpdateCategories(Capture(), ledger, value);
    public void UpdateIdentity(Guid ledger, Guid? person) => UpdateIdentity(Capture(), ledger, person);

    public void UpdatePeople(Generation generation, Guid ledger, PeopleInfo value) =>
        Put(generation, ledger, e => e.People, value, value.MyPersonId, updatesIdentity: true);
    public void UpdatePayments(Generation generation, Guid ledger, PaymentMethodsInfo value) =>
        Put(generation, ledger, e => e.Payments, value, value.MyPersonId, updatesIdentity: true);
    public void UpdateCategories(Generation generation, Guid ledger, CategoriesInfo value) =>
        Put(generation, ledger, e => e.Categories, value);

    public void UpdateIdentity(Generation generation, Guid ledger, Guid? person)
    {
        lock (gate)
        {
            Check(generation);
            SetIdentity(For(ledger), person);
        }
        Notify(generation, ledger);
    }

    public void UpdateRecovery(Generation generation, Guid ledger, PeopleInfo people, PaymentMethodsInfo payments,
        CategoriesInfo? categories, CancellationToken token)
    {
        lock (gate)
        {
            Check(generation);
            token.ThrowIfCancellationRequested();
            var entry = For(ledger);
            Set(entry.People, people);
            Set(entry.Payments, payments);
            if (categories is not null)
                Set(entry.Categories, categories);
            SetIdentity(entry, payments.MyPersonId);
        }
        Notify(generation, ledger);
    }

    private static void Set<T>(Slot<T> slot, T value) where T : class
    {
        slot.Version++;
        slot.Value = value;
        slot.Pending = null;
    }

    private static void SetIdentity(Entry entry, Guid? person)
    {
        entry.MyPersonId = person;
        entry.IdentityVersion++;
    }

    private void Put<T>(Generation generation, Guid ledger, Func<Entry, Slot<T>> select, T value,
        Guid? person = null, bool updatesIdentity = false) where T : class
    {
        lock (gate)
        {
            Check(generation);
            var entry = For(ledger);
            Set(select(entry), value);
            if (updatesIdentity)
                SetIdentity(entry, person);
        }
        Notify(generation, ledger);
    }

    private void Notify(Generation generation, Guid ledger)
    {
        lock (gate)
        {
            Check(generation);
        }
        Changed?.Invoke(ledger);
    }

    public Task<PeopleInfo> GetPeopleAsync(Guid ledger, Func<CancellationToken, Task<PeopleInfo>> load, CancellationToken token = default) =>
        Get(ledger, e => e!.People, load, value => value.MyPersonId, token);
    public Task<PaymentMethodsInfo> GetPaymentsAsync(Guid ledger, Func<CancellationToken, Task<PaymentMethodsInfo>> load, CancellationToken token = default) =>
        Get(ledger, e => e!.Payments, load, value => value.MyPersonId, token);
    public Task<CategoriesInfo> GetCategoriesAsync(Guid ledger, Func<CancellationToken, Task<CategoriesInfo>> load, CancellationToken token = default) =>
        Get(ledger, e => e!.Categories, load, null, token);
    public Task<TaxRatesInfo> GetTaxRatesAsync(Func<CancellationToken, Task<TaxRatesInfo>> load, CancellationToken token = default, bool refresh = false) =>
        Get(null, _ => taxRates, load, null, token, refresh);

    private Task<T> Get<T>(Guid? ledger, Func<Entry?, Slot<T>> select, Func<CancellationToken, Task<T>> load,
        Func<T, Guid?>? identity, CancellationToken token, bool refresh = false) where T : class
    {
        token.ThrowIfCancellationRequested();
        Slot<T> slot;
        Entry? entry;
        Generation generation;
        long version;
        long identityVersion;
        TaskCompletionSource<T> completion;
        PendingLoad pending;
        lock (gate)
        {
            generation = Capture();
            entry = ledger is Guid id ? For(id) : null;
            slot = select(entry);
            if (!refresh && slot.Value is not null)
                return Task.FromResult(slot.Value);
            if (slot.Pending is not null)
                return slot.Pending.WaitAsync(token);

            version = slot.Version;
            identityVersion = entry?.IdentityVersion ?? 0;
            completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
            pending = new(token);
            loads.Add(pending);
            slot.Pending = completion.Task;
        }

        _ = LoadAsync();
        return completion.Task;

        async Task LoadAsync()
        {
            try
            {
                var value = await load(pending.Source.Token);
                var changed = false;
                lock (gate)
                {
                    Check(generation);
                    pending.Source.Token.ThrowIfCancellationRequested();
                    if (slot.Version == version)
                    {
                        slot.Value = value;
                        if (identity is not null && entry!.IdentityVersion == identityVersion)
                            SetIdentity(entry, identity(value));
                        changed = ledger.HasValue;
                    }
                    else
                        value = slot.Value!;

                    if (ReferenceEquals(slot.Pending, completion.Task))
                        slot.Pending = null;
                }

                if (changed)
                    Notify(generation, ledger!.Value);

                lock (gate)
                {
                    Check(generation);
                    pending.Source.Token.ThrowIfCancellationRequested();
                    completion.TrySetResult(slot.Value ?? value);
                }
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
            if (row.OwnerPersonId == entry.MyPersonId)
                return row.Name;
            var person = entry.People.Value?.People.FirstOrDefault(p => p.PersonId == row.OwnerPersonId)?.Name ?? "人物名未取得";
            return $"（{person}）{row.Name}";
        }
    }
}
