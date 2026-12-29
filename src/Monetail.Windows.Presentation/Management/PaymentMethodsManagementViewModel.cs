using Monetail.Domain.Masters;
using Monetail.Domain.Ledgers;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Net;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Monetail.Windows.Client.Input;
using Monetail.Windows.Client.Ledgers;
using Monetail.Windows.Client.Transport;

namespace Monetail.Windows.Presentation.Management;
/// <summary>支払方法の表示・編集・順序の唯一の画面状態。保存値と要求IDは既存Clientの型をそのまま使う。</summary>
public sealed partial class PaymentMethodsManagementViewModel : ObservableObject, IDisposable
{
    public ManagementContext Context { get; }
    public PaymentMethodsInfo? Info { get; private set; }
    public ObservableCollection<PaymentRow> OrderRows { get; } = [];

    private readonly HashSet<Guid> missing = [];
    public PaymentMethodInfo? Editing { get; private set; }
    private readonly MasterListRecovery recovery = new();
    public PaymentMethodCreationDraft? Creation { get; private set; }
    public Guid OrderRevision { get; private set; }
    private Guid[] originalOrder = [];

    private bool editorDenied, orderDenied, orderTooLarge;
    private readonly WriteCapacity capacity = new();
    [ObservableProperty]
    public partial bool IncludeInactive { get; set; }

    [ObservableProperty]
    public partial PaymentRow? Selected { get; set; }

    [ObservableProperty]
    public partial PaymentRow? SelectedOrder { get; set; }

    public bool IsOrdering => OrderRevision != Guid.Empty;
    public bool HasListRetry => recovery.HasListRetry;
    public bool CanCloseListNotice => !HasListRetry;
    private bool CanRetryList() => HasListRetry && !HasEditor && !IsOrdering &&
        (Context.CanRetryPermissionCheck || Context.CanOperate && (recovery.HasOrderCheck && IsAdmin || recovery.CanReadPendingList));

    [RelayCommand(CanExecute = nameof(CanRetryList))]
    private Task RetryListAsync() => !CanRetryList() ? Task.CompletedTask
        : recovery.HasOrderCheck && (IsAdmin || Context.Permissions is null)
        ? RetryOrderListsAsync()
        : recovery.RetryListAsync(Context, token => Context.Api.ListPaymentMethodsAsync(Context.LedgerId, token),
            Apply, message => ListError = message);

    public bool HasOrderChanges => IsOrdering && !OrderRows.Select(row => row.Payment.PaymentMethodId).SequenceEqual(originalOrder);

    [ObservableProperty]
    public partial ManagementEditorOperation Operation { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanSave), nameof(CanSubmit))]
    public partial string Name { get; set; } = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanSave), nameof(CanSubmit))]
    public partial string FromText { get; set; } = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanSave), nameof(CanSubmit))]
    public partial string ToText { get; set; } = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NameError), nameof(PeriodError), nameof(ValuationError), nameof(SaveError))]
    public partial ManagementInputError? InputError { get; private set; }
    public string? NameError => InputError?.Field == "name" ? InputError.Message : null;
    public string? PeriodError => InputError?.Field is "validFrom" or "validTo" ? InputError.Message : null;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanSave), nameof(CanSubmit))]
    public partial bool HasValuation { get; set; }
    public string? ValuationError => InputError?.Field == "hasValuation" ? InputError.Message : null;
    public string? SaveError => ManagementContext.MasterOperationNotice(creationUncertain,
        InputError is not null && NameError is null && PeriodError is null && ValuationError is null ? InputError.Message : null);

    [ObservableProperty]
    public partial string? ListError { get; private set; }

    [ObservableProperty]
    public partial string? OrderNotice { get; private set; }

    [ObservableProperty]
    public partial bool OrderNoticeInformational { get; private set; }

    [ObservableProperty]
    public partial bool Restored { get; private set; }

    public PaymentMethodsManagementViewModel(ManagementContext context)
    {
        Context = context;
        context.PropertyChanged += ContextChanged;
    }

    public event Func<Task>? EditorRequested;
    public bool IsAdmin => Context.Permissions?.CurrentRole == LedgerRole.Admin;
    public PeopleInfo? People { get; private set; }
    public ObservableCollection<PaymentGroup> Groups { get; } = [];
    public PersonRow[] Owners { get; private set; } = [];

    [ObservableProperty]
    public partial PersonRow? SelectedOwner { get; set; }
    public Guid? ChosenOwner => Editing?.OwnerPersonId ?? (creationUncertain ? Creation?.OwnerPersonId : SelectedOwner?.Person.PersonId);
    private PersonRow? InitialCreationOwner => Context.Permissions is { CurrentRole: LedgerRole.Editor, MyPersonId: { } id }
        ? Owners.FirstOrDefault(row => row.Person.PersonId == id) : null;
    public bool ChooseOwner => Editing is null && IsAdmin && !RecoveryReadOnly;
    public string OwnerName => OwnerLabel(ChosenOwner ?? Guid.Empty);
    public string OrderOwnerName { get; private set; } = "";
    public Guid OrderOwner { get; private set; }

    public string OwnerLabel(Guid owner) => People?.People.FirstOrDefault(p => p.PersonId == owner)?.Name ?? "人物情報を確認できません";
    public bool CanManageOwner(Guid owner) => Info?.OwnerOrderRevisions.Any(p => p.OwnerPersonId == owner) == true &&
        LedgerWriteRules.CanWriteForPaymentOwner(Context.Permissions?.CurrentRole, Context.Permissions?.MyPersonId, owner);
    partial void OnSelectedOwnerChanged(PersonRow? value) => NotifyState();
    public bool CanView => Context.Permissions?.CurrentRole is not null;

    public bool HasEditor => Operation != ManagementEditorOperation.None;
    public bool IsDeleting => Operation == ManagementEditorOperation.Delete;
    public bool HasRowConflict => Editing is not null && recovery.HasConflict;
    public bool HasOrderConflict => IsOrdering && recovery.HasConflict;
    public bool CanCloseOrderNotice => !HasOrderConflict && !CheckingOrder;
    private bool CanWriteTarget => LedgerWriteRules.CanWriteForPaymentOwner(
        Context.Permissions?.CurrentRole, Context.Permissions?.MyPersonId, Editing?.OwnerPersonId ?? OrderOwner);
    private bool HasActiveConflict => HasRowConflict && !editorDenied || HasOrderConflict && !orderDenied;
    public bool CanReloadConflict => HasActiveConflict && (Context.CanOperate && CanWriteTarget || Context.CanRetryPermissionCheck);
    public bool CanRestoreAuthentication => IsOrdering || HasEditor && !IsDeleting;
    public bool IsEmpty => Groups.Count == 0;

    public string Title => IsDeleting ? "支払方法の削除" : Editing is null ? "支払方法の追加" : "支払方法の編集";
    public string CloseText => editorDenied ? "閉じる" : creationUncertain ? "結果未確認のまま閉じる" : "キャンセル";
    public string PrimaryText => editorDenied ? "" : Context.Permissions is null || creationUncertain || recovery.CheckingTarget ? "再試行" : IsDeleting ? "削除" : Editing is null ? "登録" : "保存";
    public string DeleteNotice => $"「{OwnerLabel(Editing?.OwnerPersonId ?? Guid.Empty)}」の「{Editing?.Name}」を削除しますか。参照がある支払方法は削除できません。";

    private bool creationUncertain;
    internal bool HasUnconfirmedCreation => creationUncertain;
    private bool CanReplayCreation => Creation is not null && ManagementContext.CanReplayCreation(Context.Permissions, Creation.OwnerPersonId);
    public bool RecoveryReadOnly => Context.Permissions is null || creationUncertain || editorDenied || HasRowConflict || recovery.CheckingTarget;
    public bool CanRetryEditorRead => recovery.CheckingTarget && !editorDenied && HasEditor &&
        (Context.CanRetryPermissionCheck || Context.CanOperate && CanWriteTarget);
    public bool CanSubmit => CanSave || CanRetryEditorRead || Context.CanRetryPermissionCheck;
    public bool CanSave => Context.CanOperate && HasEditor &&
        (!capacity.HasRejection || !creationUncertain && capacity.AllowsMaster(FromText, ToText,
            (from, to) => Measure(EditorInput(from, to)))) &&
        !editorDenied && !HasRowConflict && !recovery.CheckingTarget &&
        (creationUncertain ? CanReplayCreation : ChosenOwner is { } owner && !recovery.CheckingOrder(owner) && CanWriteEditor);

    private bool CanWriteEditor => Editing is { } row
        ? IsDeleting ? CanDelete(row) : CanEdit(row)
        : ChosenOwner is { } owner && CanManageOwner(owner);
    private bool CanEdit(PaymentMethodInfo row) => CanManageOwner(row.OwnerPersonId) && !missing.Contains(row.PaymentMethodId);
    private bool CanDelete(PaymentMethodInfo row) => CanEdit(row);
    private bool CanAdd() => Context.CanOperate && !HasEditor && !IsOrdering &&
        Info?.OwnerOrderRevisions.Any(p => !recovery.CheckingOrder(p.OwnerPersonId) && CanManageOwner(p.OwnerPersonId)) == true;
    private bool RowReady(PaymentMethodInfo row) => !recovery.CheckingOrder(row.OwnerPersonId) && !recovery.BlocksRow(row.PaymentMethodId);
    private bool CanEditSelected() => Context.CanOperate && !HasEditor && !IsOrdering && Selected is { } row && RowReady(row.Payment) && CanEdit(row.Payment);
    private bool CanDeleteSelected() => Context.CanOperate && !HasEditor && !IsOrdering && Selected is { } row && RowReady(row.Payment) && CanDelete(row.Payment);
    private bool CanOrder(Guid owner) => Context.CanOperate && !HasEditor && !IsOrdering && CanManageOwner(owner) && !recovery.BlocksOrder(owner);
    private bool CanSaveOrder() => Context.CanOperate && IsOrdering && !orderDenied && !orderTooLarge && !HasOrderConflict && !CheckingOrder && CanManageOwner(OrderOwner);
    private bool CanMoveUp() => CanSaveOrder() && SelectedOrder is not null && OrderRows.IndexOf(SelectedOrder) > 0;
    private bool CanMoveDown() => CanSaveOrder() && SelectedOrder is not null && OrderRows.IndexOf(SelectedOrder) < OrderRows.Count - 1;
    partial void OnIncludeInactiveChanged(bool value) => RenderRows();
    partial void OnSelectedChanged(PaymentRow? value) => NotifyState();
    partial void OnSelectedOrderChanged(PaymentRow? value) => NotifyState();
    private void ContextChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName == nameof(ManagementContext.Permissions))
        {
            ReevaluatePermissions();
            RenderRows();
        }
        else
            NotifyState();
    }

    private void ReevaluatePermissions()
    {
        if (Context.Permissions is not { CurrentRole: not null } permissions)
            return;
        orderDenied |= IsOrdering && (!CanManageOwner(OrderOwner) || CheckingOrder && !IsAdmin);
        if (!HasEditor)
            return;
        if (!creationUncertain)
        {
            var canContinue = ChosenOwner is null
                ? LedgerWriteRules.CanStartPaymentRecord(permissions.CurrentRole, permissions.MyPersonId)
                : CanWriteEditor;
            if (!editorDenied && !canContinue)
            {
                editorDenied = true;
                ShowError(null, "現在の権限ではこの編集を保存できません。未保存の入力は残しています。");
            }
            return;
        }
        if (CanReplayCreation)
            return;
        editorDenied = true;
        Creation = null;
        creationUncertain = false;
        ShowError(null, ManagementContext.LostCreationReplayPermission);
    }

    public Task LoadAsync(CancellationToken token) => LoadListAsync(token, () => true);

    private Task LoadListAsync(CancellationToken token, Func<bool> current) =>
        ReadListAsync(token, current, null, message => ListError = message);

    private Task ReadListAsync(CancellationToken token, Func<bool> current, Action? loaded, Action<string> failed) => Context.ReadAsync(async () =>
    {
        bool HasAccess()
        {
            if (loaded is null || HasActiveConflict && CanWriteTarget)
                return true;
            ReevaluatePermissions();
            failed(Context.Permissions is null ? ManagementContext.PermissionCheckFailure : MasterListRecovery.AccessLost);
            return false;
        }
        if (!current() || !HasAccess()) return;
        try
        {
            var (people, result) = await Context.Api.RefreshTransferMastersAsync(Context.LedgerId, token);
            if (!token.IsCancellationRequested && !Context.IsDisposed && current() && HasAccess())
            {
                if (loaded is not null && Editing is { } edit &&
                    result.PaymentMethods.Any(row => row.PaymentMethodId == edit.PaymentMethodId && row.OwnerPersonId != edit.OwnerPersonId))
                {
                    failed("対象の支払方法を確認できませんでした。");
                    return;
                }
                ApplyLists(people, result);
                loaded?.Invoke();
            }
        }
        catch (PeopleRequestException error)
        {
            token.ThrowIfCancellationRequested();
            var failure = new PaymentMethodRequestException(error.StatusCode, error.Code, error.Field);
            if (current() && loaded is null)
                ApplyFailure(failure);
            throw failure;
        }
        catch (PaymentMethodRequestException error)
        {
            token.ThrowIfCancellationRequested();
            if (current() && loaded is null)
                ApplyFailure(error);
            throw;
        }
    }, token, message =>
    {
        if (current()) failed(message);
    });

    public void Apply(PaymentMethodsInfo info) => Apply(info, fromRead: true);

    private void Apply(PaymentMethodsInfo info, bool fromRead)
    {
        if (Context.IsDisposed)
            return;
        recovery.AcceptList(fromRead);
        Info = info;
        missing.Clear();
        if (!HasListRetry) ListError = null;
        RenderRows();
    }

    private void RenderRows()
    {
        // 再取得・期間外フィルターでは従来どおり選択を解除する。
        Selected = null;
        Groups.Clear();
        var today = DateOnly.FromDateTime(DateTime.Now);
        var personOrder = (People?.People ?? []).Select((person, index) => (person.PersonId, index)).ToDictionary(p => p.PersonId, p => p.index);
        var ownersInDisplayOrder = (Info?.OwnerOrderRevisions ?? [])
            .OrderByDescending(p => p.OwnerPersonId == Context.Permissions?.MyPersonId)
            .ThenBy(p => personOrder.GetValueOrDefault(p.OwnerPersonId, int.MaxValue))
            .ThenBy(p => p.OwnerPersonId.ToString("N"), StringComparer.Ordinal);
        foreach (var owner in ownersInDisplayOrder)
        {
            var rows = (Info?.PaymentMethods ?? []).Where(p => p.OwnerPersonId == owner.OwnerPersonId && (IncludeInactive || ValidityPeriod.Contains(today, p.ValidFrom, p.ValidTo))).Select(p => new PaymentRow(p)).ToArray();
            if (rows.Length != 0)
                Groups.Add(new(owner.OwnerPersonId, OwnerLabel(owner.OwnerPersonId), CanManageOwner(owner.OwnerPersonId), OrderCommand, rows));
        }

        OnPropertyChanged(nameof(IsEmpty));
        var previousOwner = SelectedOwner;
        Owners = (People?.People ?? []).Where(p => !recovery.CheckingOrder(p.PersonId) && Info?.OwnerOrderRevisions.Any(o => o.OwnerPersonId == p.PersonId) == true)
            .Select(p => new PersonRow(p, p.PersonId == Context.Permissions?.MyPersonId)).ToArray();
        OnPropertyChanged(nameof(Owners));
        SelectedOwner = previousOwner is null && Operation == ManagementEditorOperation.Create && !editorDenied && !creationUncertain
            ? InitialCreationOwner
            : Owners.FirstOrDefault(row => row.Person.PersonId == previousOwner?.Person.PersonId) ?? (HasEditor ? previousOwner : null);
        NotifyState();
    }

    [RelayCommand(CanExecute = nameof(CanAdd))]
    private Task AddAsync() => CanAdd() ? OpenAsync(null, false) : Task.CompletedTask;
    [RelayCommand(CanExecute = nameof(CanEditSelected))]
    private Task EditAsync() => CanEditSelected() ? OpenAsync(Selected!.Payment, false) : Task.CompletedTask;
    [RelayCommand(CanExecute = nameof(CanDeleteSelected))]
    private Task DeleteAsync() => CanDeleteSelected() ? OpenAsync(Selected!.Payment, true) : Task.CompletedTask;
    private async Task OpenAsync(PaymentMethodInfo? person, bool deletion)
    {
        if (person is not null && recovery.NeedsFreshRow(person.PaymentMethodId))
        {
            if (!await recovery.RefreshListAsync(Context, LoadListAsync) || !InitializeFromList(person, deletion))
                return;
        }
        else
            InitializeEditor(person, deletion);
        await (EditorRequested?.Invoke() ?? Task.CompletedTask);
    }

    private bool InitializeFromList(PaymentMethodInfo previous, bool deletion)
    {
        var row = Info!.PaymentMethods.SingleOrDefault(row => row.PaymentMethodId == previous.PaymentMethodId && row.OwnerPersonId == previous.OwnerPersonId);
        if (row is null)
        {
            CloseEditor();
            ListError = "対象の支払方法は一覧にありません。";
            return false;
        }
        if (!(deletion ? CanDelete(row) : CanEdit(row)))
        {
            ListError = "現在の権限ではこの操作を行えません。";
            return false;
        }
        InitializeEditor(row, deletion);
        return true;
    }

    private void InitializeEditor(PaymentMethodInfo? person, bool deletion)
    {
        Editing = person;
        recovery.ChangeTarget();
        Creation = null;
        creationUncertain = false;
        editorDenied = false;
        capacity.Reset();
        SelectedOwner = person is null ? InitialCreationOwner : null;
        Operation = deletion ? ManagementEditorOperation.Delete : person is null ? ManagementEditorOperation.Create : ManagementEditorOperation.Edit;
        Name = person?.Name ?? "";
        HasValuation = person?.HasValuation ?? false;
        FromText = DateTimeInput.FormatDate(person?.ValidFrom);
        ToText = DateTimeInput.FormatDate(person?.ValidTo);
        Restored = false;
        ClearErrors();
        NotifyState();
    }

    private PaymentMethodInput EditorInput(DateOnly? from, DateOnly? to) =>
        new(Name, from, to, HasValuation);

    private int Measure(PaymentMethodInput input) => Editing is { } row
        ? BusinessWriteSize.PaymentMethod(Changes(input), row) : BusinessWriteSize.PaymentMethod(input, ChosenOwner.GetValueOrDefault());

    private static PaymentMethodChanges Changes(PaymentMethodInput input) =>
        new(input.Name, new(input.ValidFrom), new(input.ValidTo), input.HasValuation);

    public async Task<bool> SaveEditorAsync(DateOnly? from, DateOnly? to)
    {
        if (!CanSave)
            return false;
        ClearErrors();
        PaymentMethodInput? input = null;
        if (!IsDeleting && !creationUncertain)
        {
            try
            {
                input = EditorInput(from, to);
                if (capacity.HasRejection && !capacity.Allows(Measure(input)))
                {
                    ShowError(null, WriteCapacity.Reduce);
                    return false;
                }
            }
            catch (PaymentMethodInputException error)
            {
                ShowError(error.Field, error.Message);
                return false;
            }

            if (Editing is null && (Creation?.Input != input || Creation.OwnerPersonId != ChosenOwner))
                Creation = new(ChosenOwner!.Value, input);
        }

        var replaying = creationUncertain;
        var saved = false;
        var current = recovery.CaptureTarget(Context);
        await Context.RunEditorSaveAsync(async () =>
        {
            try
            {
                var result = IsDeleting
                    ? await Context.Api.DeletePaymentMethodAsync(Context.LedgerId, Editing!, Context.Token, OnNotFound)
                    : Editing is null ? await Context.Api.CreatePaymentMethodAsync(Context.LedgerId, Creation!, Context.Token)
                    : await Context.Api.UpdatePaymentMethodAsync(Context.LedgerId, Editing, Changes(input!), Context.Token, OnNotFound);
                if (!current()) return;
                Apply(result, fromRead: false);
                saved = !Context.IsDisposed;
                creationUncertain = false;
            }
            catch (PaymentMethodRequestException error)
            {
                if (!current()) return;
                // 個別GETの権限通知が元の403/404より先に再送を終了している場合もある。
                if (replaying && error.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.NotFound)
                {
                    ReevaluatePermissions();
                    if (!creationUncertain) return;
                    if (Context.Permissions is { CurrentRole: null }) return; // 参加解除の遷移先で通知する。
                }
                if (error.StatusCode == HttpStatusCode.RequestEntityTooLarge && !IsDeleting)
                    capacity.Reject(Measure(input ?? Creation!.Input));
                if (!creationUncertain)
                    Creation = null;
                if (Context.Permissions is null)
                {
                    ShowError(null, ManagementContext.PermissionCheckFailure);
                    return;
                }
                if (creationUncertain && CanReplayCreation && error.StatusCode == HttpStatusCode.Forbidden)
                {
                    ShowError(null, "再試行は拒否されました。元の要求を保持しています。");
                    return;
                }
                if (Operation == ManagementEditorOperation.Create &&
                    (error.StatusCode == HttpStatusCode.UnprocessableEntity && error.Code == "request_conflict" ||
                        creationUncertain && error.StatusCode == HttpStatusCode.Conflict && error.Code == "created_result_deleted"))
                {
                    var message = error.Code == "created_result_deleted"
                        ? "作成済みのデータは削除されています。"
                        : creationUncertain
                            ? "保存結果を確認できませんでした。この要求の再試行を終了しました。"
                            : "保存要求の内容が一致しません。この登録操作を続けられません。閉じて追加し直してください。";
                    Creation = null;
                    creationUncertain = false;
                    editorDenied = true;
                    ShowError(null, message);
                    NotifyState();
                    return;
                }
                if (recovery.CheckingTarget && error.StatusCode == HttpStatusCode.NotFound)
                {
                    await ReadEditorTargetAsync(Context.Token);
                    return;
                }
                HandleFailure(error);
            }
        }, message =>
        {
            if (current()) ShowError(null, message);
        }, Creation is null ? null : () =>
        {
            creationUncertain = true;
            NotifyState();
        });
        return saved;

        void OnNotFound()
        {
            if (current() && Editing is { } edit)
            {
                var owner = edit.OwnerPersonId;
                recovery.RequireTargetCheck(edit.PaymentMethodId, owner, () => LedgerWriteRules.CanWriteForPaymentOwner(
                    Context.Permissions?.CurrentRole, Context.Permissions?.MyPersonId, owner));
                NotifyState();
            }
        }
    }

    public Task RetryEditorReadAsync() => CanRetryEditorRead
        ? recovery.RetryTargetAsync(Context, token => ReadEditorTargetAsync(token), message => ShowError(null, message))
        : Task.CompletedTask;

    private async Task ReadEditorTargetAsync(CancellationToken token, bool resuming = false)
    {
        if (Editing is not { } edit) return;
        await recovery.ReadTargetAsync(recovery.CaptureTarget(Context, resuming), CanRead,
            () => Context.Api.ListPaymentMethodsAsync(Context.LedgerId, token),
            list =>
            {
                var target = list.PaymentMethods.SingleOrDefault(row => row.PaymentMethodId == edit.PaymentMethodId);
                if (target is not null && target.OwnerPersonId != edit.OwnerPersonId)
                    throw new Monetail.Windows.Authentication.ApiConnectionException();
                Apply(list);
                if (target is null)
                {
                    Selected = null;
                    editorDenied = true;
                    ListError = "対象の支払方法は一覧にありません。";
                    ShowError(null, ListError);
                }
                else
                {
                    ClearErrors();
                }
            }, message => ShowError(null, message), token);
        NotifyState();

        bool CanRead()
        {
            if (Context.Permissions is null)
            {
                ShowError(null, ManagementContext.PermissionCheckFailure);
                return false;
            }
            ReevaluatePermissions();
            return !editorDenied && CanWriteTarget;
        }
    }

    public void ApplyFailure(PaymentMethodRequestException error)
    {
        if (error.StatusCode == HttpStatusCode.NotFound && CanView && Editing is not null)
            missing.Add(Editing.PaymentMethodId);
        RenderRows();
    }

    private void HandleFailure(PaymentMethodRequestException error)
    {
        if (error.Code == "revision_conflict" && Editing is not null)
            recovery.RejectRow(Editing.PaymentMethodId);
        else
        {
            ApplyFailure(error);
            if (error.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.NotFound)
                editorDenied = true;
            ShowError(error.Field, error.StatusCode switch
            {
                HttpStatusCode.RequestEntityTooLarge => creationUncertain ? "送信データ量が上限を超えているため再試行できません。" : WriteCapacity.Reduce,
                HttpStatusCode.UnsupportedMediaType => WriteCapacity.Format,
                HttpStatusCode.Forbidden => "この操作を行う権限がありません。入力内容は保存されていません。",
                HttpStatusCode.NotFound => "対象は削除されているか、この家計簿を操作できません。",
                HttpStatusCode.ServiceUnavailable => ManagementContext.StoreUnavailable,
                HttpStatusCode.TooManyRequests => "操作回数の上限に達しました。しばらく待って再試行してください。",
                _ => error.Code switch
                {
                    "referenced" when error.StatusCode == HttpStatusCode.Conflict => "参照が残っているため削除できません。使用を終了する場合は有効終了日を設定してください。",
                    "payment_method_valuation_conflict" when error.StatusCode == HttpStatusCode.Conflict => "評価額の記録があるため、［評価額あり］をオフにできません。",
                    "duplicate_name" when error.StatusCode == HttpStatusCode.Conflict => "この人物には同じ名前の支払方法が登録されています。",
                    "created_result_deleted" when error.StatusCode == HttpStatusCode.Conflict => "作成した支払方法は削除されています。",
                    "request_conflict" => "この登録操作を続けられません。キャンセルして追加し直してください。",
                    "period_conflict" when error.StatusCode == HttpStatusCode.Conflict => "既存の記録が期間外になるため変更できません。",
                    "revision_conflict" => "ほかの操作で変更されています。入力を確認して再試行してください。",
                    _ => "支払方法の操作を完了できませんでした。入力内容を確認してください。"
                }});
        }

        NotifyState();
    }

    [RelayCommand(CanExecute = nameof(CanReloadConflict))]
    private Task ReloadConflictAsync()
    {
        if (!CanReloadConflict) return Task.CompletedTask;
        var token = Context.Token;
        var current = recovery.CaptureTarget(Context);
        var rejected = Editing;
        var deletion = IsDeleting;
        void Failed(string message)
        {
            if (rejected is not null) ShowError(null, message);
            else
            {
                OrderNoticeInformational = false;
                OrderNotice = message;
            }
        }
        return ReadListAsync(token, current, () =>
        {
            if (rejected is not null)
                InitializeFromList(rejected, deletion);
            else
            {
                var group = Info!.OwnerOrderRevisions.SingleOrDefault(row => row.OwnerPersonId == OrderOwner);
                if (group is null)
                {
                    FinishOrder();
                    ListError = "並び順の対象の所有者は一覧にありません。";
                }
                else
                    StartOrder(OrderOwner);
                ReevaluatePermissions();
                NotifyState();
            }
        }, Failed);
    }

    public void CloseEditor()
    {
        if (recovery.CheckingTarget && HasListRetry)
            ListError = SaveError ?? MasterListRecovery.PendingListNotice;
        Name = FromText = ToText = "";
        SelectedOwner = null;
        recovery.ChangeTarget();
        Editing = null;
        Creation = null;
        creationUncertain = false;
        Operation = ManagementEditorOperation.None;
        editorDenied = false;
        capacity.Reset();
        ClearErrors();
        NotifyState();
    }

    public void ClearErrors() => InputError = null;
    public void ClearListError()
    {
        if (!HasListRetry) ListError = null;
    }
    public void ClearOrderNotice()
    {
        if (CanCloseOrderNotice) OrderNotice = null;
    }
    public void ShowError(string? field, string message) => InputError = new(field, message);

    [RelayCommand(CanExecute = nameof(CanOrder))]
    private async Task OrderAsync(Guid owner)
    {
        if (!CanOrder(owner)) return;
        if (recovery.NeedsFreshOrder(owner) && (!await recovery.RefreshListAsync(Context, LoadListAsync) || !CanOrder(owner)))
            return;
        StartOrder(owner);
    }

    private void StartOrder(Guid owner) => BeginOrder(owner, Info!.OwnerOrderRevisions.Single(p => p.OwnerPersonId == owner).OrderRevision, Info.PaymentMethods.Where(p => p.OwnerPersonId == owner));
    private void BeginOrder(Guid owner, Guid revision, IEnumerable<PaymentMethodInfo> people)
    {
        OrderOwner = owner;
        OrderOwnerName = OwnerLabel(owner);
        recovery.ChangeTarget();
        OrderRevision = revision;
        orderDenied = orderTooLarge = false;
        OrderNotice = null;
        Restored = false;
        OrderRows.Clear();
        foreach (var row in people)
            OrderRows.Add(new(row));
        originalOrder = OrderRows.Select(row => row.Payment.PaymentMethodId).ToArray();
        SelectedOrder = null;
        NotifyState();
        OnPropertyChanged(nameof(IsOrdering));
    }

    [RelayCommand(CanExecute = nameof(CanMoveUp))]
    private void MoveUp() => Move(-1);
    [RelayCommand(CanExecute = nameof(CanMoveDown))]
    private void MoveDown() => Move(1);
    private void Move(int delta)
    {
        if (!CanSaveOrder() || SelectedOrder is not { } row)
            return;
        var index = OrderRows.IndexOf(row);
        var target = index + delta;
        if (index < 0 || target < 0 || target >= OrderRows.Count)
            return;
        OrderRows.Move(index, target);
        SelectedOrder = row;
        OnPropertyChanged(nameof(SelectedOrder));
        NotifyState();
    }

    [RelayCommand(CanExecute = nameof(CanSaveOrder))]
    private async Task SaveOrderAsync()
    {
        if (!CanSaveOrder())
            return;
        var ids = OrderRows.Select(p => p.Payment.PaymentMethodId).ToArray();
        var revision = OrderRevision;
        var owner = OrderOwner;
        var current = recovery.CaptureTarget(Context);
        OrderNotice = null;
        await Context.RunAsync(async () =>
        {
            try
            {
                var result = await Context.Api.SavePaymentMethodOrderAsync(Context.LedgerId, owner, revision, ids, Context.Token, () =>
                {
                    if (!current()) return;
                    recovery.RequireOrderCheck(owner);
                    checkedOrderPeople = null;
                    RenderRows();
                });
                if (!current()) return;
                Apply(result, fromRead: false);
                FinishOrder();
            }
            catch (PaymentMethodRequestException error)
            {
                if (!current()) return;
                if (Context.Permissions is null)
                {
                    OrderNoticeInformational = false;
                    OrderNotice = ManagementContext.PermissionCheckFailure;
                    return;
                }
                if (error.StatusCode == HttpStatusCode.NotFound && CheckingOrder)
                {
                    await ReadOrderListsAsync(Context.Token);
                    return;
                }
                if (error.Code == "revision_conflict")
                {
                    recovery.RejectOrder(OrderOwner);
                    OrderNoticeInformational = true;
                    OrderNotice = MasterListRecovery.Notice;
                }
                else
                {
                    ApplyFailure(error);
                    orderDenied |= error.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.NotFound;
                    orderTooLarge |= error.StatusCode == HttpStatusCode.RequestEntityTooLarge;
                    OrderNoticeInformational = false;
                    OrderNotice = error.StatusCode switch
                    {
                        HttpStatusCode.RequestEntityTooLarge => WriteCapacity.FixedOrder,
                        HttpStatusCode.UnsupportedMediaType => WriteCapacity.Format,
                        HttpStatusCode.Forbidden => "並び順を変更する権限がありません。変更内容は保存されていません。",
                        HttpStatusCode.NotFound => "この家計簿を操作できません。変更内容は保存されていません。",
                        HttpStatusCode.ServiceUnavailable => ManagementContext.StoreUnavailable,
                        HttpStatusCode.TooManyRequests => "操作回数の上限に達しました。しばらく待って再試行してください。",
                        _ => "並び順を保存できませんでした。内容を確認してください。"
                    };
                }
            }
        }, message =>
        {
            if (!current()) return;
            OrderNoticeInformational = false;
            OrderNotice = message;
        });
        NotifyState();
    }

    [RelayCommand]
    private void CancelOrder()
    {
        if (Context.IsBusy)
            return;
        FinishOrder();
    }

    private void FinishOrder()
    {
        if (CheckingOrder)
            ListError = OrderNotice ?? MasterListRecovery.PendingListNotice;
        recovery.ChangeTarget();
        OrderRevision = Guid.Empty;
        originalOrder = [];
        OrderRows.Clear();
        SelectedOrder = null;
        OrderNotice = null;
        orderDenied = orderTooLarge = false;
        NotifyState();
        OnPropertyChanged(nameof(IsOrdering));
    }

    public void Leave()
    {
        CloseEditor();
        FinishOrder();
    }

    public async Task ResumeAsync(CancellationToken token)
    {
        if (CheckingOrder)
        {
            Restored = true;
            await ReadOrderListsAsync(token, resuming: Context.IsSuspended);
            return;
        }
        if (recovery.CheckingTarget)
        {
            Restored = true;
            await ReadEditorTargetAsync(token, resuming: Context.IsSuspended);
            return;
        }

        var (people, payments) = await Context.Api.RefreshTransferMastersAsync(Context.LedgerId, token);
        token.ThrowIfCancellationRequested();
        ApplyLists(people, payments);

        Restored = true;
        if (IsOrdering)
        {
            if (!HasOrderConflict)
            {
                var selectedId = SelectedOrder?.Payment.PaymentMethodId;
                var latest = (Info?.PaymentMethods ?? []).ToDictionary(p => p.PaymentMethodId);
                for (var i = 0; i < OrderRows.Count; i++)
                {
                    var previous = OrderRows[i].Payment;
                    OrderRows[i] = new(latest.GetValueOrDefault(previous.PaymentMethodId) ?? previous);
                }

                SelectedOrder = OrderRows.FirstOrDefault(row => row.Payment.PaymentMethodId == selectedId);
            }
            ReevaluatePermissions();
            OrderNoticeInformational = true;
            OrderNotice = orderDenied ? "現在の権限では保存できません。未保存の並び順は残しています。"
                : orderTooLarge ? WriteCapacity.FixedOrder : HasOrderConflict ? MasterListRecovery.Notice : "未保存の並び順を復元しました。内容を確認してください。";
        }
        else if (HasEditor)
        {
            if (Editing is not null && Info?.PaymentMethods.Any(p => p.PaymentMethodId == Editing.PaymentMethodId) != true)
                missing.Add(Editing.PaymentMethodId);
            ReevaluatePermissions();
        }

        NotifyState();
    }

    private void NotifyState()
    {
        foreach (var name in new[]
        {
            nameof(HasListRetry), nameof(CanCloseListNotice), nameof(HasOrderChanges), nameof(CanRetryOrderRead),
            nameof(IsAdmin),
            nameof(CanView),
            nameof(HasEditor),
            nameof(IsDeleting),
            nameof(HasRowConflict), nameof(HasOrderConflict), nameof(CanCloseOrderNotice), nameof(CanReloadConflict),
            nameof(CanSave),
            nameof(CanSubmit), nameof(CanRetryEditorRead), nameof(SaveError),
            nameof(RecoveryReadOnly),
            nameof(Title),
            nameof(PrimaryText), nameof(CloseText),
            nameof(DeleteNotice),
            nameof(ChooseOwner),
            nameof(OwnerName),
            nameof(OrderOwnerName),
            nameof(CanRestoreAuthentication)
        }

        )
            OnPropertyChanged(name);
        RetryListCommand.NotifyCanExecuteChanged();
        RetryOrderReadCommand.NotifyCanExecuteChanged();
        AddCommand.NotifyCanExecuteChanged();
        EditCommand.NotifyCanExecuteChanged();
        DeleteCommand.NotifyCanExecuteChanged();
        OrderCommand.NotifyCanExecuteChanged();
        MoveUpCommand.NotifyCanExecuteChanged();
        MoveDownCommand.NotifyCanExecuteChanged();
        SaveOrderCommand.NotifyCanExecuteChanged();
        ReloadConflictCommand.NotifyCanExecuteChanged();
    }

    public void Dispose()
    {
        Context.PropertyChanged -= ContextChanged;
        EditorRequested = null;
    }
}
