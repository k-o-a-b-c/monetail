using CommunityToolkit.Mvvm.ComponentModel;
using Monetail.Domain.Ledgers;
using Monetail.Domain.Masters;
using Monetail.Windows.Client.Transport;
using Monetail.Windows.Presentation.Records;

namespace Monetail.Windows.Presentation.PaymentMemos;

// 個々の記録Pageではなく、同じ本人・家計簿で記録機能を開いている間だけ共有する。
public sealed partial class PaymentMemoPanelViewModel(RecordEditorContext context, DateOnly today) : ObservableObject
{
    public RecordEditorContext Context { get; } = context;
    public DateOnly Today { get; private set; } = today;
    public IReadOnlyList<PaymentMemoPanelRow> Rows { get; private set; } = [];
    public bool IsBusy => sending is not null;
    public bool IsDirty => Rows.Any(r => r.IsDirty);
    public bool AwaitingLogin { get; private set; }
    public string? Message { get; private set; }
    public string? MasterError { get; private set; }
    public string? MemoError { get; private set; }
    public string? EstimateError { get; private set; }
    public event Action? AuthenticationRequired;
    public event Action? ParticipationEnded;
    private bool expanded, released, conflict, ended;
    private MonetailApiClient Api => Context.Api;
    private Guid Ledger => Context.LedgerId;
    private PeoplePermissions? Permissions => Api.LedgerPermissions(Ledger);
    private PeopleInfo? People => Api.CachedPeople(Ledger);
    private PaymentMethodsInfo? Methods => Api.CachedPayments(Ledger);
    private bool Active => !released && !AwaitingLogin;
    internal bool Editable => Active && !IsBusy && !conflict && !ended && !MemosLoading && memoState == State.Ready
        && People is not null && Methods is not null && MasterError is null && !LoadingMasters && pending is null && denial is null && Permissions?.CurrentRole is not null;
    internal bool AllowDiscard => Active && !IsBusy && !MemosLoading && !conflict && pending is null && MasterError is null && denial is null;
    public bool CanSave => Editable && IsDirty && Rows.Where(r => r.IsDirty).All(r => r.CanWrite)
        && (!capacity.HasRejection || capacity.Allows(Prepare().BodyByteCount));
    private PaymentMemoInfo[] saved = [];
    private IReadOnlyDictionary<Guid, BalanceEstimateInfo> estimates = new Dictionary<Guid, BalanceEstimateInfo>();
    private HashSet<Guid> activeMethods = [];

    internal void InputChanged(PaymentMemoPanelRow row)
    {
        row.Refresh();
        OnPropertyChanged(string.Empty);
    }
    internal void RowDiscarded() => Rebuild();

    private void Notify()
    {
        OnPropertyChanged(string.Empty);
        foreach (var row in Rows) row.Refresh();
    }

    private HashSet<Guid> CurrentActiveMethods(PeopleInfo people, PaymentMethodsInfo methods)
    {
        var owners = people.People.ToDictionary(p => p.PersonId);
        return methods.PaymentMethods.Where(m => owners.TryGetValue(m.OwnerPersonId, out var p) &&
            PaymentMethodAvailability.IsActiveOn(Today, (m.ValidFrom, m.ValidTo), (p.ValidFrom, p.ValidTo)))
            .Select(m => m.PaymentMethodId).ToHashSet();
    }
    private void Rebuild(bool replace = false)
    {
        if (People is not { } people || Methods is not { } methods)
        {
            if (replace) Rows = [];
            Notify();
            return;
        }
        var stored = saved.ToDictionary(s => s.PaymentMethodId);
        var old = replace ? [] : Rows.ToDictionary(r => r.PaymentMethodId);
        var ownerOrder = people.People.Select((p, i) => (p.PersonId, i)).ToDictionary(x => x.PersonId, x => x.i);
        var permissions = Permissions;
        activeMethods = CurrentActiveMethods(people, methods);
        var next = new List<PaymentMemoPanelRow>();
        foreach (var method in methods.PaymentMethods.OrderByDescending(m => m.OwnerPersonId == permissions?.MyPersonId)
                     .ThenBy(m => ownerOrder.GetValueOrDefault(m.OwnerPersonId, int.MaxValue)))
        {
            var id = method.PaymentMethodId;
            old.Remove(id, out var row);
            var active = activeMethods.Contains(id);
            if (!active && !stored.ContainsKey(id) && row?.IsDirty != true) continue;
            row ??= new(this, id, stored.GetValueOrDefault(id));
            bool owned = LedgerWriteRules.CanWriteForPaymentOwner(permissions?.CurrentRole, permissions?.MyPersonId, method.OwnerPersonId);
            if (permissions is not null && !owned && row.Owned && row.IsDirty) row.Ended = true;
            if (permissions is not null) row.Owned = owned;
            row.Missing = false;
            row.InPeriod = active;
            row.Name = Api.PaymentName(Ledger, id);
            row.Estimate = estimates.GetValueOrDefault(id);
            next.Add(row);
        }
        foreach (var row in old.Values.Where(r => r.IsDirty))
        {
            row.Ended = row.Missing = true;
            row.Owned = row.InPeriod = false;
            next.Add(row);
        }
        if (!Rows.SequenceEqual(next)) Rows = next;
        // 認証拒否で待機した書込は、復帰時に権限のなくなった行を自動除外して再開しない。
        if (!IsBusy && pending is not null && !unknown && denial is null && permissions is not null &&
            Rows.Any(r => r.IsDirty && !r.CanWrite))
        {
            ClearPending();
            Message = "保存できない変更を保持しています。対象と権限を確認してください。";
        }
        if (HasUnknownWrite && permissions is not null && !ReplayRole && !IsBusy)
        {
            ClearPending();
            ended = true;
            Message = "保存結果を確認できませんでした。現在の権限では再試行できません。";
        }
        Notify();
    }

    public async Task MastersChangedAsync()
    {
        if (!Active || LoadingMasters) return;
        if (Permissions is { CurrentRole: null })
        {
            EndMembership();
            return;
        }
        if (Permissions is null)
        {
            Notify(); // 通信中の権限再確認を二重に実行しない。
            return;
        }
        if (People is not { } people || Methods is not { } methods)
        {
            Notify();
            return;
        }
        bool changedMethods = !activeMethods.SetEquals(CurrentActiveMethods(people, methods));
        Rebuild();
        if (changedMethods && estimateState != State.Idle) await InvalidateEstimateAsync();
    }

    public async Task SetExpandedAsync(bool value)
    {
        if (released || expanded == value) return;
        expanded = value;
        CancelReads();
        if (!value || !Active) return;
        if (MasterError is not null)
        {
            Notify();
            return;
        }
        if (!await LoadMastersAsync(denial.HasValue || stagedMemos is not null || stagedEstimates is not null, entering: true) || !Active || !expanded) return;
        ResolveDenial();
        await Task.WhenAll(!IsDirty && pending is null && !IsBusy && !conflict && !ended ? ReadMemosAsync() : Task.CompletedTask,
            ReadEstimatesAsync());
    }
    public Task CheckDateAsync(DateOnly date)
    {
        if (released || Today == date) return Task.CompletedTask;
        Today = date;
        Rebuild();
        return InvalidateEstimateAsync();
    }
    public Task InvalidateEstimateAsync(IEnumerable<Guid> paymentMethodIds) =>
        LoadingMasters || People is null || Methods is null || activeMethods.Overlaps(paymentMethodIds) ? InvalidateEstimateAsync() : Task.CompletedTask;

    private Task InvalidateEstimateAsync()
    {
        CancelRead(ref estimateRead);
        stagedEstimates = null;
        estimateState = State.Idle;
        estimates = new Dictionary<Guid, BalanceEstimateInfo>();
        EstimateError = null;
        foreach (var row in Rows) row.Estimate = null;
        Notify();
        return expanded && Active && MasterError is null ? ReadEstimatesAsync() : Task.CompletedTask;
    }
    public void SuspendForAuthentication()
    {
        if (!Active) return;
        AwaitingLogin = true;
        CancelReads();
        Notify();
    }
    public async Task ResumeAsync(MonetailApiClient api)
    {
        if (released || !AwaitingLogin) return;
        if (IsBusy && pending is not null && denial is null && !ReferenceEquals(api, Api))
        {
            unknown = true;
            Message = "保存結果を確認できませんでした。元の要求を保持しています。";
        }
        Context.Rebind(api);
        AwaitingLogin = false;
        if (!expanded)
        {
            if (Permissions is { CurrentRole: null }) EndMembership();
            else Rebuild();
            return;
        }
        // 復帰時は新しいClientに必要なマスタだけを読み込む。完了済みの一覧を復帰だけで再取得しない。
        if (await LoadMastersAsync(denial.HasValue || stagedMemos is not null || stagedEstimates is not null))
        {
            ResolveDenial();
            if (pending is not null && !unknown && denial is null)
                Message = "元の保存要求を保持しています。保存は再開していません。";
            Notify();
            await ContinueReadsAsync();
        }
    }
    private void Login()
    {
        if (!Active) return;
        SuspendForAuthentication();
        AuthenticationRequired?.Invoke();
    }
    private void EndMembership()
    {
        if (released) return;
        var handler = ParticipationEnded;
        Release();
        handler?.Invoke();
    }
    public void Release()
    {
        if (released) return;
        released = true;
        CancelReads();
        ClearPending();
        stagedMemos = null;
        stagedEstimates = null;
        saved = [];
        Rows = [];
        AuthenticationRequired = ParticipationEnded = null;
        Notify();
    }
}
