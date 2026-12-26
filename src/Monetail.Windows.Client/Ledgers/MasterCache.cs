using Monetail.Domain.Ledgers;
using System.Runtime.ExceptionServices;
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
    private long membershipListOrder;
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

    internal sealed class PermissionConfirmation(Guid ledger, Generation observation)
    {
        public Guid Ledger { get; } = ledger;
        public Generation Observation { get; } = observation;
        public (Generation Generation, Task<PermissionRead> Task)? Request { get; set; }
    }

    internal readonly record struct PermissionRead(Generation Generation, LedgerInfo? Ledger,
        LedgerRequestException? Removal = null);

    internal readonly record struct ReadResult<T>(Generation Generation, T? Value, PermissionConfirmation? Confirmation,
        (Guid Ledger, DefiniteApiResponseException Error)? Denial = null)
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

    public Generation CaptureMembershipList(out Guid? openedLedger)
    {
        lock (gate)
        {
            openedLedger = activeLedger;
            return CaptureLocked();
        }
    }

    public void CheckMembershipRead(Generation read, Guid? opened, CancellationToken token)
    {
        lock (gate)
        {
            Check(read, token);
            if (membershipListOrder > read.Order || activeLedger is { } active && active != opened ||
                opened is Guid id && entries.GetValueOrDefault(id)?.PermissionOrder > read.Order)
                throw new OperationCanceledException();
        }
    }

    public void ApplyMembershipList(Generation read, Guid? opened, LedgerList list, CancellationToken token)
    {
        var row = opened is Guid id ? list.Ledgers.FirstOrDefault(item => item.LedgerId == id) : null;
        bool changed = false;
        lock (gate)
        {
            CheckMembershipRead(read, opened, token);
            // 完全な参加一覧にない場合だけ不在確定。権限未確認（null）とは区別する。
            if (opened.HasValue)
                read = ConfirmLocked(read, opened.Value, new(row?.Role, row?.MyPersonId), token, out changed);
            membershipListOrder = read.Order;
        }
        if (opened.HasValue)
        {
            if (changed)
                Notify(read, opened.Value);
            AcceptPermissionResult(read, opened.Value, token);
        }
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
            return activeLedger == ledger && entries.GetValueOrDefault(ledger) is { Permissions.CurrentRole: LedgerRole.Admin } entry
                ? entry.AdminAccessVersion : null;
    }

    public TaxRatesInfo? CurrentTaxRates { get { lock (gate) return taxRates.Value; } }

    public void Activate(Generation generation, LedgerInfo ledger, CancellationToken token)
    {
        lock (gate)
        {
            Check(generation, token);
            if (membershipListOrder > generation.Order)
                throw new OperationCanceledException();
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
            if (membershipListOrder > generation.Order || entries.GetValueOrDefault(ledger)?.PermissionOrder > generation.Order)
                throw new OperationCanceledException();
        }
    }

    public Generation ConfirmPermissions(Generation generation, Guid ledger, PeoplePermissions permissions, CancellationToken token)
    {
        bool changed;
        lock (gate)
            generation = ConfirmLocked(generation, ledger, permissions, token, out changed);
        if (changed)
            Notify(generation, ledger);
        return generation;
    }

    private Generation ConfirmLocked(Generation generation, Guid ledger, PeoplePermissions permissions,
        CancellationToken token, out bool changed)
    {
        Check(generation, token);
        if (membershipListOrder > generation.Order || activeLedger is { } active && active != ledger)
            throw new OperationCanceledException();
        var entry = For(ledger);
        if (entry.PermissionOrder > generation.Order)
            throw new OperationCanceledException();
        if (permissions.CurrentRole is null && entry.Permissions is not { CurrentRole: null })
        {
            Clear(all: false, confirmedRemoval: token);
            generation = CaptureLocked();
            entry = For(ledger);
        }
        changed = entry.Permissions != permissions;
        activeLedger = ledger;
        SetPermissions(entry, generation, permissions);
        return generation;
    }

    public void AcceptPermissionResult(Generation generation, Guid ledger, CancellationToken token)
    {
        lock (gate)
        {
            Check(generation, token);
            if (entries.GetValueOrDefault(ledger)?.PermissionOrder != generation.Order)
                throw new OperationCanceledException();
        }
    }

    private static void SetPermissions(Entry entry, Generation generation, PeoplePermissions permissions)
    {
        if (permissions.CurrentRole != LedgerRole.Admin)
            entry.AdminAccessVersion = generation.Order;
        entry.Permissions = permissions;
        entry.PermissionOrder = generation.Order;
        if (entry.Confirmation?.Request?.Generation != generation)
            entry.Confirmation = null;
    }

    public bool InvalidateOnMismatch(Generation generation, Guid ledger, CancellationToken token,
        (PeoplePermissions Permissions, bool RoleOnly)? observation = null, bool invalidateAdminAccess = false) =>
        InvalidateOnMismatch(generation, ledger, token, observation, share: false, invalidateAdminAccess, out _);

    public PermissionConfirmation? ObserveRead(Generation generation, Guid ledger, CancellationToken token,
        (PeoplePermissions Permissions, bool RoleOnly)? observation)
    {
        InvalidateOnMismatch(generation, ledger, token, observation, share: true, invalidateAdminAccess: false, out var confirmation);
        return confirmation;
    }

    private bool InvalidateOnMismatch(Generation generation, Guid ledger, CancellationToken token,
        (PeoplePermissions Permissions, bool RoleOnly)? observation, bool share, bool invalidateAdminAccess, out PermissionConfirmation? confirmation)
    {
        confirmation = null;
        lock (gate)
        {
            Check(generation, token);
            if (activeLedger != ledger)
                return false;
            var entry = For(ledger);
            if (entry.PermissionOrder > generation.Order || entry.Permissions is { CurrentRole: null })
                return false;
            if (invalidateAdminAccess)
                entry.AdminAccessVersion = generation.Order;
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
            entry.Confirmation = confirmation = share ? new(ledger, generation) : null;
        }
        Notify(generation, ledger);
        return true;
    }

    public async Task<Generation> ConfirmReadAsync(PermissionConfirmation confirmation,
        Func<Generation, CancellationToken, Task<PermissionRead>> confirm, CancellationToken token)
    {
        var ledger = confirmation.Ledger;
        (Generation Generation, Task<PermissionRead> Task) request;
        TaskCompletionSource<PermissionRead>? completion = null;
        PendingLoad? pending = null;
        lock (gate)
        {
            Check(confirmation.Observation, token);
            var entry = entries[ledger];
            if (!ReferenceEquals(entry.Confirmation, confirmation))
                throw new ApiConnectionException();

            if (confirmation.Request is { } existing)
                request = existing;
            else
            {
                request = StartLoad(out completion, out pending);
                confirmation.Request = request;
            }
        }

        if (completion is not null)
            _ = RunConfirmationAsync(completion, pending!, request.Generation);

        PermissionRead result;
        try
        {
            result = await request.Task.WaitAsync(token);
        }
        catch (Exception error) when (error is not AuthenticationRejectedException)
        {
            AcceptPermissionRead(request.Generation, ledger, token);
            throw;
        }
        AcceptPermissionResult(result.Generation, ledger, token);
        if (result.Removal is { } removal)
            ExceptionDispatchInfo.Throw(removal);
        return result.Generation;

        async Task RunConfirmationAsync(TaskCompletionSource<PermissionRead> result, PendingLoad owner, Generation read)
        {
            try
            {
                var value = await confirm(read, owner.Source.Token);
                AcceptPermissionResult(value.Generation, ledger, owner.Source.Token);
                result.SetResult(value);
            }
            catch (Exception error)
            {
                lock (gate)
                    Reject(result, read, error, owner.Source.Token);
            }
            finally
            {
                await ReleaseAsync(owner);
            }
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

    public void UpdatePeopleOrder(Generation generation, Guid ledger, PeopleOrderInfo latest) =>
        PatchOrder(generation, ledger, e => e.People, latest.ApplyTo);
    public void UpdateCategoriesOrder(Generation generation, Guid ledger, CategoriesOrderInfo latest) =>
        PatchOrder(generation, ledger, e => e.Categories, latest.ApplyTo);
    public void UpdatePaymentsOrder(Generation generation, Guid ledger, PaymentMethodOrderInfo latest) =>
        PatchOrder(generation, ledger, e => e.Payments, current => current.OwnerOrderRevisions.Any(row => row.OwnerPersonId == latest.OwnerPersonId)
            ? latest.ApplyTo(current) : null);

    // 順序競合は操作者情報を含まない。既存の一覧だけを更新し、他世代や未取得の権限を合成しない。
    private void PatchOrder<T>(Generation generation, Guid ledger, Func<Entry, Slot<T>> select, Func<T, T?> apply) where T : class
    {
        lock (gate)
        {
            Check(generation);
            if (!entries.TryGetValue(ledger, out var entry)) return;
            var slot = select(entry);
            if (slot.Version > generation.Order || slot.Value is not { } current || apply(current) is not { } updated) return;
            Set(slot, updated, generation.Order);
        }
        Notify(generation, ledger);
    }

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

    public Task<PeopleInfo> GetPeopleAsync(Guid ledger, Func<Generation, CancellationToken, Task<ReadResult<PeopleInfo>>> load,
        CancellationToken token, Generation? expected = null, Func<PermissionConfirmation, Task<Generation>>? confirm = null,
        bool confirmDenial = false) =>
        Get(ledger, e => e!.People, load, token, expected, confirm, confirmDenial);
    public Task<PaymentMethodsInfo> GetPaymentsAsync(Guid ledger, Func<Generation, CancellationToken, Task<ReadResult<PaymentMethodsInfo>>> load,
        CancellationToken token, Generation? expected = null, Func<PermissionConfirmation, Task<Generation>>? confirm = null,
        bool confirmDenial = false) =>
        Get(ledger, e => e!.Payments, load, token, expected, confirm, confirmDenial);
    public Task<CategoriesInfo> GetCategoriesAsync(Guid ledger, Func<Generation, CancellationToken, Task<ReadResult<CategoriesInfo>>> load,
        CancellationToken token, Generation? expected = null, Func<PermissionConfirmation, Task<Generation>>? confirm = null,
        bool confirmDenial = false) =>
        Get(ledger, e => e!.Categories, load, token, expected, confirm, confirmDenial);

    public Task<TaxRatesInfo> GetTaxRatesAsync(Func<Generation, CancellationToken, Task<TaxRatesInfo>> load,
        CancellationToken token, Generation? expected = null, bool refresh = false) =>
        Get<TaxRatesInfo>(null, _ => taxRates, async (read, ct) => new(read, await load(read, ct), null),
            token, expected, confirm: null, confirmDenial: false, refresh);

    private Task<T> Get<T>(Guid? ledger, Func<Entry?, Slot<T>> select,
        Func<Generation, CancellationToken, Task<ReadResult<T>>> load,
        CancellationToken token, Generation? expected, Func<PermissionConfirmation, Task<Generation>>? confirm,
        bool confirmDenial, bool refresh = false) where T : class
    {
        token.ThrowIfCancellationRequested();
        Slot<T> slot;
        Generation generation;
        Task<ReadResult<T>> task;
        TaskCompletionSource<ReadResult<T>>? completion = null;
        PendingLoad? pending = null;
        lock (gate)
        {
            generation = expected ?? new(authenticationGeneration, ledgerGeneration, operationOrder);
            Check(generation, token);
            var entry = ledger is Guid ledgerId ? For(ledgerId) : null;
            slot = select(entry);
            if (slot.Pending is { IsCompletedSuccessfully: true } completed &&
                completed.Result.Confirmation is { } observed &&
                !ReferenceEquals(observed, entries.GetValueOrDefault(observed.Ledger)?.Confirmation))
                slot.Pending = null;

            if (!refresh && slot.Value is { } cached && (entry?.Permissions is not null || slot.Pending is null || ledger is null))
            {
                if (ledger is Guid id && confirm is not null)
                    RequirePermissions(generation, id, token);
                return Task.FromResult(cached);
            }
            if (slot.Pending is { } existing)
                task = existing;
            else
            {
                (generation, task) = StartLoad(out completion, out pending);
                slot.Pending = task;
            }
        }

        if (completion is not null)
            _ = LoadAsync(completion, pending!, ledger, slot, generation, load, checkPermissions: ledger.HasValue && confirm is not null);
        return ReadCurrentAsync(task, ledger, slot, generation, confirm, confirmDenial, token);
    }

    private async Task<T> ReadCurrentAsync<T>(Task<ReadResult<T>> task, Guid? ledger, Slot<T> slot,
        Generation generation, Func<PermissionConfirmation, Task<Generation>>? confirm,
        bool confirmDenial, CancellationToken token) where T : class
    {
        var result = await task.WaitAsync(token);
        Generation? confirmed = null;
        if (result.Confirmation is { } mismatch && confirm is not null && (result.Denial is null || confirmDenial))
        {
            confirmed = await confirm(mismatch);
            CompleteConfirmedRead(mismatch.Ledger, slot, task, result, confirmed.Value, token);
        }

        lock (gate)
        {
            Check(generation, token);
            if (confirmed is { } confirmation)
                AcceptPermissionResult(confirmation, result.Confirmation!.Ledger, token);
            if (result.Denial is { } denial)
            {
                // 一連の取得では権限を確認できた場合に限り業務上の拒否を返す。
                if (confirmDenial)
                    RequirePermissions(result.Generation, denial.Ledger, token);
                ExceptionDispatchInfo.Throw(denial.Error);
            }
            if (ledger is Guid id && confirm is not null)
                RequirePermissions(generation, id, token);
            return slot.Value ?? result.Value!;
        }
    }

    private void CompleteConfirmedRead<T>(Guid ledger, Slot<T> slot, Task<ReadResult<T>> task, ReadResult<T> result,
        Generation confirmed, CancellationToken token) where T : class
    {
        lock (gate)
        {
            AcceptPermissionResult(confirmed, ledger, token);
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
                Reject(result, generation, error, owner.Source.Token);
            }
        }
        finally
        {
            await ReleaseAsync(owner);
        }
    }

    private (Generation, Task<T>) StartLoad<T>(out TaskCompletionSource<T> completion, out PendingLoad owner)
    {
        var generation = CaptureLocked();
        completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        owner = new();
        loads.Add(owner);
        return (generation, completion.Task);
    }

    private void Reject<T>(TaskCompletionSource<T> completion, Generation generation, Exception error, CancellationToken token)
    {
        if (error is not AuthenticationRejectedException)
        {
            if (ended || generation.Authentication != authenticationGeneration)
                error = new AuthenticationContextChangedException();
            else if (generation.Ledger != ledgerGeneration || error is OperationCanceledException)
            {
                completion.SetCanceled(token);
                return;
            }
        }
        completion.SetException(error);
        // 待機者が全員離脱しても失敗を観測する。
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
