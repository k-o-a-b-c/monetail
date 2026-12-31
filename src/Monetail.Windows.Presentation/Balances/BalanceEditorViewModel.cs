using CommunityToolkit.Mvvm.ComponentModel;
using Monetail.Domain.Ledgers;
using Monetail.Domain.Masters;
using Monetail.Windows.Authentication;
using Monetail.Windows.Client.Input;
using Monetail.Windows.Client.Transport;
using Monetail.Windows.Presentation.Records;

namespace Monetail.Windows.Presentation.Balances;

// 一つの登録日の編集寿命。共通マスタ・権限はClient、下書きと元の版はこの画面だけが持つ。
public sealed partial class BalanceEditorViewModel : ObservableObject
{
    public RecordEditorContext Context { get; }
    public DateOnly? OriginalDate { get; private set; }
    public DateOnly? Date { get; private set; }
    private DateOnly initialDate;
    private string dateText = "";
    public string DateText
    {
        get => dateText;
        set { if (CanChangeDate && SetProperty(ref dateText, value ?? "")) Refresh(); }
    }
    public string? DateError { get; private set; }
    internal bool DateIsConfirmed => Date.HasValue && dateText == DateTimeInput.FormatDate(Date);
    public IReadOnlyList<BalanceEditorRow> Rows { get; private set; } = [];
    private BalanceInfo[] saved = [];
    public int ExistingCount => saved.Length;
    public int DeleteCount => Rows.Count(r => r.Saved is not null && !r.ContainsAmount && r.Owned);
    private PeoplePermissions? Permissions => Context.Api.LedgerPermissions(Context.LedgerId);
    private static bool Writable(PeoplePermissions? p) => LedgerWriteRules.CanStartPaymentRecord(p?.CurrentRole, p?.MyPersonId);
    private bool stopped, conflict, suspended, released, busy, completed;
    private bool needsMasters;
    private string? notice;
    private bool Active => !released && !suspended && !completed;
    public bool AwaitingLogin => suspended;
    public bool IsBusy => busy;
    public bool IsReadOnly => stopped || !Writable(Permissions);
    internal bool CanEditInputs => Active && !IsBusy && !IsReadOnly && !conflict && !MasterBlocked && pending is null && denial is null;
    public bool CanChangeDate => CanEditInputs && Rows.Where(r => r.Saved is not null).All(r => r.Owned);
    public bool CanDelete => CanEditInputs && OriginalDate.HasValue && saved.Length != 0 && CanChangeDate && CapacityAllows(true);
    public bool IsDirty => dateText != DateTimeInput.FormatDate(initialDate) && (!DateIsConfirmed || Date != initialDate)
        || Rows.Any(r => r.Changed(Date ?? initialDate));
    public bool CanSave => CanEditInputs && DateIsConfirmed && dayState == ReadState.Ready &&
        Rows.Any(r => r.ContainsAmount) && Rows.Any(r => r.Changed(Date!.Value)) &&
        Rows.Where(r => r.Changed(Date!.Value)).All(r => r.Owned && r.Valid) && CapacityAllows(false);
    public string? Message => notice ?? (!IsReadOnly && !Rows.Any(r => r.ContainsAmount)
        ? "残高または評価額を1件以上入力してください。" : null);
    public bool MissingOnReload { get; private set; }

    public event Func<DateOnly, bool, Task>? Completed;
    public event Action? AuthenticationRequired;
    public event Action? ParticipationEnded;

    private BalanceEditorViewModel(RecordEditorContext context) => Context = context;

    public static async Task<BalanceEditorViewModel?> OpenAsync(RecordEditorContext context, DateOnly? date, CancellationToken token = default)
    {
        BalanceInfo[] stored = date.HasValue ? await context.Api.GetBalancesByDateAsync(context.LedgerId, date.Value, token) : [];
        if (date.HasValue && stored.Length == 0) return null;
        var masters = await LoadReferencedAsync(context, stored, token);
        token.ThrowIfCancellationRequested();
        if (!date.HasValue && !Writable(context.Api.LedgerPermissions(context.LedgerId))) return null;
        var model = new BalanceEditorViewModel(context);
        model.Initialize(date, stored, masters.People, masters.Payments);
        return model;
    }

    private static async Task<(PeopleInfo People, PaymentMethodsInfo Payments)> LoadReferencedAsync(RecordEditorContext context,
        BalanceInfo[] stored, CancellationToken token)
    {
        var current = await context.Api.LoadTransferMastersAsync(context.LedgerId, token);
        if (!HasReferences(stored, current))
        {
            current = await context.Api.RefreshTransferMastersAsync(context.LedgerId, token);
            if (!HasReferences(stored, current)) throw new ApiConnectionException();
        }
        return current;
    }
    private static bool HasReferences(BalanceInfo[] stored, (PeopleInfo People, PaymentMethodsInfo Payments) masters)
    {
        if (stored.Length == 0) return true;
        var owners = masters.People.People.Select(p => p.PersonId).ToHashSet();
        var known = masters.Payments.PaymentMethods.Where(m => owners.Contains(m.OwnerPersonId)).Select(m => m.PaymentMethodId).ToHashSet();
        return stored.All(r => known.Contains(r.PaymentMethodId));
    }

    private void Initialize(DateOnly? date, BalanceInfo[] stored, PeopleInfo people, PaymentMethodsInfo methods)
    {
        InvalidateReads();
        saved = stored;
        OriginalDate = date;
        Date = initialDate = date ?? DateOnly.FromDateTime(DateTime.Today);
        dateText = DateTimeInput.FormatDate(Date);
        DateError = null;
        notice = null;
        conflict = needsMasters = false;
        stopped = !Writable(Permissions);
        dayState = date.HasValue ? ReadState.Ready : ReadState.Idle;
        Rows = [];
        Rebuild(people, methods, assessLoss: false);
    }

    public void MastersChanged()
    {
        if (!Active || refreshingMasters) return;
        if (Permissions is { CurrentRole: null })
        {
            EndMembership();
            return;
        }
        if (Permissions is not null && !Writable(Permissions)) StopForLostAccess();
        if (Permissions is not null && Context.Api.CachedPeople(Context.LedgerId) is { } people &&
            Context.Api.CachedPayments(Context.LedgerId) is { } methods)
            Rebuild(people, methods, assessLoss: true);
        else Refresh();
    }
    private void Rebuild(PeopleInfo people, PaymentMethodsInfo methods, bool assessLoss)
    {
        var old = Rows.ToDictionary(r => r.PaymentMethodId);
        var stored = saved.ToDictionary(s => s.PaymentMethodId);
        var persons = people.People.Select((p, i) => (p, i)).ToDictionary(v => v.p.PersonId);
        var permissions = Permissions;
        var next = new List<BalanceEditorRow>();
        var lost = false;
        foreach (var method in methods.PaymentMethods.OrderByDescending(m => m.OwnerPersonId == permissions?.MyPersonId)
                     .ThenBy(m => persons.TryGetValue(m.OwnerPersonId, out var p) ? p.i : int.MaxValue))
        {
            var id = method.PaymentMethodId;
            var person = persons.GetValueOrDefault(method.OwnerPersonId).p;
            bool active = Date is { } day && person is not null && PaymentMethodAvailability.IsActiveOn(day,
                (method.ValidFrom, method.ValidTo), (person.ValidFrom, person.ValidTo));
            old.Remove(id, out var row);
            var previouslyOwned = row?.Owned == true;
            if (!active && row?.HasInput != true && !stored.ContainsKey(id) && !(Date is null && row is not null)) continue;
            row ??= new(this, id, stored.GetValueOrDefault(id));
            row.OwnerName = person?.Name ?? "人物名未取得";
            row.PaymentName = Context.Api.PaymentName(Context.LedgerId, id);
            row.HasValuation = method.HasValuation;
            row.Owned = LedgerWriteRules.CanWriteForPaymentOwner(permissions?.CurrentRole, permissions?.MyPersonId, method.OwnerPersonId);
            lost |= previouslyOwned && !row.Owned;
            row.InPeriod = active;
            next.Add(row);
        }
        foreach (var row in old.Values.Where(r => r.HasInput || r.Saved is not null))
        {
            lost |= row.Owned;
            row.Owned = row.InPeriod = false;
            next.Add(row); // 入力を黙って落とさない。
        }
        if (!Rows.SequenceEqual(next)) Rows = next;
        if (assessLoss) ApplyPermissions(permissions, lost);
        Refresh();
    }

    private void ApplyPermissions(PeoplePermissions? permissions, bool lost)
    {
        if (permissions?.CurrentRole is null) return;
        if (!Writable(permissions)) StopForLostAccess();
        else if (lost && !stopped && !conflict)
        {
            conflict = true;
            notice = "一部の行の編集権限が変更されました。入力を破棄して再読込してください。";
            if (!busy && !HasUnknownWrite) pending = null;
        }
    }

    private void StopForLostAccess()
    {
        if (stopped && pending is null) return;
        stopped = true;
        if (pending is not null && (!busy || unknown) && (!HasUnknownWrite || !ReplayRole))
        {
            notice = HasUnknownWrite ? "保存結果を確認できませんでした。現在の権限では再試行できません。" : "編集権限がなくなりました。";
            ClearPending();
        }
        else notice = HasUnknownWrite ? "保存結果は未確認です。同じ要求で再試行してください。" : "編集権限がなくなりました。";
    }

    internal void RowChanged(BalanceEditorRow row)
    {
        row.Refresh();
        OnPropertyChanged(string.Empty);
    }
    private void Refresh()
    {
        OnPropertyChanged(string.Empty);
        foreach (var row in Rows) row.Refresh();
    }

    private void EndMembership()
    {
        if (!Active) return;
        completed = true;
        ClearPending();
        InvalidateReads();
        Rows = [];
        saved = [];
        Date = OriginalDate = null;
        dateText = "";
        Refresh();
        ParticipationEnded?.Invoke();
    }
    public void Release()
    {
        if (released) return;
        released = true;
        InvalidateReads();
        reads.Dispose();
        ClearPending();
        Completed = null;
        AuthenticationRequired = null;
        ParticipationEnded = null;
    }
}
