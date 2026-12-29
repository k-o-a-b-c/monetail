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
public enum ManagementEditorOperation
{
    None,
    Create,
    Edit,
    Delete
}

public sealed record ManagementInputError(string? Field, string Message);

/// <summary>人物の表示・編集・順序の唯一の画面状態。保存値と要求IDは既存Clientの型をそのまま使う。</summary>
public sealed partial class PeopleManagementViewModel : ObservableObject, IDisposable
{
    public ManagementContext Context { get; }
    public PeopleInfo? Info { get; private set; }
    public ObservableCollection<PersonRow> Rows { get; } = [];
    public ObservableCollection<PersonRow> OrderRows { get; } = [];

    private readonly HashSet<Guid> missing = [];
    public PersonInfo? Editing { get; private set; }
    private readonly MasterListRecovery recovery = new();
    public PersonCreationDraft? Creation { get; private set; }
    public Guid OrderRevision { get; private set; }
    private Guid[] originalOrder = [];
    public bool IncludesPeriod { get; private set; }

    private bool editorDenied, orderDenied, orderTooLarge;
    private readonly WriteCapacity capacity = new();
    [ObservableProperty]
    public partial bool IncludeInactive { get; set; }

    [ObservableProperty]
    public partial PersonRow? Selected { get; set; }

    [ObservableProperty]
    public partial PersonRow? SelectedOrder { get; set; }

    public bool IsOrdering => OrderRevision != Guid.Empty;
    public bool HasListRetry => recovery.HasListRetry;
    public bool CanCloseListNotice => !HasListRetry;
    private bool CanRetryList() => HasListRetry && !HasEditor && !IsOrdering &&
        (Context.CanRetryPermissionCheck || Context.CanOperate && recovery.CanReadPendingList);

    [RelayCommand(CanExecute = nameof(CanRetryList))]
    private Task RetryListAsync() => CanRetryList()
        ? recovery.RetryListAsync(Context, token => Context.Api.ListPeopleAsync(Context.LedgerId, token),
            Apply, message => ListError = message)
        : Task.CompletedTask;

    public bool HasOrderChanges => IsOrdering && !OrderRows.Select(row => row.Person.PersonId).SequenceEqual(originalOrder);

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
    [NotifyPropertyChangedFor(nameof(NameError), nameof(PeriodError), nameof(SaveError))]
    public partial ManagementInputError? InputError { get; private set; }
    public string? NameError => InputError?.Field == "name" ? InputError.Message : null;
    public string? PeriodError => InputError?.Field is "validFrom" or "validTo" ? InputError.Message : null;
    public string? SaveError => ManagementContext.MasterOperationNotice(creationUncertain,
        InputError is not null && NameError is null && PeriodError is null ? InputError.Message : null);

    [ObservableProperty]
    public partial string? ListError { get; private set; }

    [ObservableProperty]
    public partial string? OrderNotice { get; private set; }

    [ObservableProperty]
    public partial bool OrderNoticeInformational { get; private set; }

    [ObservableProperty]
    public partial bool Restored { get; private set; }

    public PeopleManagementViewModel(ManagementContext context)
    {
        Context = context;
        context.PropertyChanged += ContextChanged;
    }

    public event Func<Task>? EditorRequested;
    public bool IsAdmin => Context.Permissions?.CurrentRole == LedgerRole.Admin;
    public bool CanView => Context.Permissions?.CurrentRole is not null;
    public bool HasEditor => Operation != ManagementEditorOperation.None;
    public bool IsDeleting => Operation == ManagementEditorOperation.Delete;
    public bool HasRowConflict => Editing is not null && recovery.HasConflict;
    public bool HasOrderConflict => IsOrdering && recovery.HasConflict;
    public bool CanCloseOrderNotice => !HasOrderConflict;
    private bool CanWriteTarget => IsAdmin || Editing is { } person && !IsDeleting && !IncludesPeriod &&
        LedgerWriteRules.CanRenamePerson(Context.Permissions?.CurrentRole, Context.Permissions?.MyPersonId, person.PersonId);
    private bool HasActiveConflict => HasRowConflict && !editorDenied || HasOrderConflict && !orderDenied;
    public bool CanReloadConflict => HasActiveConflict && (Context.CanOperate && CanWriteTarget || Context.CanRetryPermissionCheck);
    public bool CanRestoreAuthentication => IsOrdering || HasEditor && !IsDeleting;
    public bool IsEmpty => Rows.Count == 0;
    public string EmptyText => Info is null ? "人物一覧を読み込んでいます。" : "表示対象の人物はありません。";
    public string Title => IsDeleting ? "人物の削除" : Editing is null ? "人物の追加" : "人物の編集";
    public string CloseText => editorDenied ? "閉じる" : creationUncertain ? "結果未確認のまま閉じる" : "キャンセル";
    public string PrimaryText => editorDenied ? "" : Context.Permissions is null || creationUncertain || recovery.CheckingTarget ? "再試行" : IsDeleting ? "削除" : Editing is null ? "登録" : "保存";
    public string DeleteNotice => $"「{Editing?.Name}」を削除しますか。参照が残っている人物は削除できません。";
    private bool creationUncertain;
    internal bool HasUnconfirmedCreation => creationUncertain;
    private bool CanReplayCreation => Creation is not null && ManagementContext.CanReplayCreation(Context.Permissions);
    public bool PeriodReadOnly => !IncludesPeriod || RecoveryReadOnly;
    public bool RecoveryReadOnly => Context.Permissions is null || creationUncertain || editorDenied || HasRowConflict || recovery.CheckingTarget;
    public bool CanRetryEditorRead => recovery.CheckingTarget && !editorDenied && HasEditor &&
        (Context.CanRetryPermissionCheck || Context.CanOperate && CanWriteTarget);
    public bool CanSubmit => CanSave || CanRetryEditorRead || Context.CanRetryPermissionCheck;
    public bool CanSave => Context.CanOperate && HasEditor &&
        (!capacity.HasRejection || !creationUncertain && capacity.AllowsMaster(IncludesPeriod ? FromText : "", IncludesPeriod ? ToText : "",
            (from, to) => Measure(EditorInput(from, to)))) &&
        !editorDenied && !HasRowConflict && !recovery.CheckingTarget && (creationUncertain ? CanReplayCreation : CanWriteEditor);

    private bool CanWriteEditor => Editing is { } row
        ? IsDeleting ? CanDelete(row) : CanEdit(row) && (!IncludesPeriod || IsAdmin)
        : IsAdmin;
    private bool CanEdit(PersonInfo row) => !missing.Contains(row.PersonId) &&
        LedgerWriteRules.CanRenamePerson(Context.Permissions?.CurrentRole, Context.Permissions?.MyPersonId, row.PersonId);
    private bool CanDelete(PersonInfo row) => IsAdmin && CanEdit(row);
    private bool CanAdd() => Context.CanOperate && IsAdmin && !HasEditor && !IsOrdering;
    private bool CanEditSelected() => Context.CanOperate && !HasEditor && !IsOrdering && Selected is { } row && !recovery.BlocksRow(row.Person.PersonId) && CanEdit(row.Person);
    private bool CanDeleteSelected() => Context.CanOperate && !HasEditor && !IsOrdering && Selected is { } row && !recovery.BlocksRow(row.Person.PersonId) && CanDelete(row.Person);
    private bool CanOrder() => CanAdd() && Info is not null && !recovery.BlocksOrder();
    private bool CanSaveOrder() => Context.CanOperate && IsOrdering && !orderDenied && !orderTooLarge && !HasOrderConflict && IsAdmin;
    private bool CanMoveUp() => CanSaveOrder() && SelectedOrder is not null && OrderRows.IndexOf(SelectedOrder) > 0;
    private bool CanMoveDown() => CanSaveOrder() && SelectedOrder is not null && OrderRows.IndexOf(SelectedOrder) < OrderRows.Count - 1;
    partial void OnIncludeInactiveChanged(bool value)
    {
        Selected = null;
        RenderRows();
    }
    partial void OnSelectedChanged(PersonRow? value) => NotifyState();
    partial void OnSelectedOrderChanged(PersonRow? value) => NotifyState();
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
        if (Context.Permissions is not { CurrentRole: not null })
            return;
        orderDenied |= IsOrdering && !IsAdmin;
        if (!HasEditor)
            return;
        if (!creationUncertain)
        {
            if (!editorDenied && !CanWriteEditor)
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
            var result = await Context.Api.ListPeopleAsync(Context.LedgerId, token);
            if (!token.IsCancellationRequested && !Context.IsDisposed && current() && HasAccess())
            {
                Apply(result);
                loaded?.Invoke();
            }
        }
        catch (PeopleRequestException error)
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

    public void Apply(PeopleInfo info) => Apply(info, fromRead: true);

    private void Apply(PeopleInfo info, bool fromRead)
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
        var id = Selected?.Person.PersonId;
        Rows.Clear();
        var today = DateOnly.FromDateTime(DateTime.Now);
        foreach (var person in (Info?.People ?? []).Where(p => IncludeInactive || ValidityPeriod.Contains(today, p.ValidFrom, p.ValidTo)).OrderByDescending(p => p.PersonId == Context.Permissions?.MyPersonId))
            Rows.Add(new(person, person.PersonId == Context.Permissions?.MyPersonId));
        Selected = Rows.FirstOrDefault(p => p.Person.PersonId == id);
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(EmptyText));
        NotifyState();
    }

    [RelayCommand(CanExecute = nameof(CanAdd))]
    private Task AddAsync() => OpenAsync(null, false);
    [RelayCommand(CanExecute = nameof(CanEditSelected))]
    private Task EditAsync() => OpenAsync(Selected!.Person, false);
    [RelayCommand(CanExecute = nameof(CanDeleteSelected))]
    private Task DeleteAsync() => OpenAsync(Selected!.Person, true);
    private async Task OpenAsync(PersonInfo? person, bool deletion)
    {
        if (person is not null && recovery.BlocksRow(person.PersonId)) return;
        if (person is not null && recovery.NeedsFreshRow(person.PersonId))
        {
            if (!await recovery.RefreshListAsync(Context, LoadListAsync) || !InitializeFromList(person, deletion))
                return;
        }
        else
            InitializeEditor(person, deletion);
        await (EditorRequested?.Invoke() ?? Task.CompletedTask);
    }

    private bool InitializeFromList(PersonInfo previous, bool deletion)
    {
        var row = Info!.People.SingleOrDefault(row => row.PersonId == previous.PersonId);
        if (row is null)
        {
            CloseEditor();
            ListError = "対象の人物は一覧にありません。";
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

    private void InitializeEditor(PersonInfo? person, bool deletion)
    {
        Editing = person;
        recovery.ChangeTarget();
        Creation = null;
        creationUncertain = false;
        editorDenied = false;
        capacity.Reset();
        IncludesPeriod = !deletion && IsAdmin;
        Operation = deletion ? ManagementEditorOperation.Delete : person is null ? ManagementEditorOperation.Create : ManagementEditorOperation.Edit;
        Name = person?.Name ?? "";
        FromText = DateTimeInput.FormatDate(person?.ValidFrom);
        ToText = DateTimeInput.FormatDate(person?.ValidTo);
        Restored = false;
        ClearErrors();
        NotifyState();
    }

    private PersonInput EditorInput(DateOnly? from, DateOnly? to) =>
        new(Name, IncludesPeriod ? from : Editing?.ValidFrom, IncludesPeriod ? to : Editing?.ValidTo);

    private int Measure(PersonInput input) => BusinessWriteSize.Person(input, Editing, IncludesPeriod);

    public async Task<bool> SaveEditorAsync(DateOnly? from, DateOnly? to)
    {
        if (!CanSave)
            return false;
        ClearErrors();
        PersonInput? input = null;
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
            catch (PersonInputException error)
            {
                ShowError(error.Field, error.Message);
                return false;
            }

            if (Editing is null && Creation?.Input != input)
                Creation = new(input);
        }

        var replaying = creationUncertain;
        var saved = false;
        var current = recovery.CaptureTarget(Context);
        await Context.RunEditorSaveAsync(async () =>
        {
            try
            {
                var result = IsDeleting
                    ? await Context.Api.DeletePersonAsync(Context.LedgerId, Editing!, Context.Token, OnNotFound)
                    : Editing is null ? await Context.Api.CreatePersonAsync(Context.LedgerId, Creation!, Context.Token)
                    : await Context.Api.UpdatePersonAsync(Context.LedgerId, Editing, input!, IncludesPeriod, Context.Token, OnNotFound);
                if (!current()) return;
                Selected = null;
                Apply(result, fromRead: false);
                saved = !Context.IsDisposed;
                creationUncertain = false;
            }
            catch (PeopleRequestException error)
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
                var adminOnly = IsDeleting || IncludesPeriod;
                recovery.RequireTargetCheck(edit.PersonId, Guid.Empty, () => IsAdmin || !adminOnly &&
                    LedgerWriteRules.CanRenamePerson(Context.Permissions?.CurrentRole, Context.Permissions?.MyPersonId, edit.PersonId));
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
            () => Context.Api.ListPeopleAsync(Context.LedgerId, token),
            list =>
            {
                Apply(list);
                if (!list.People.Any(row => row.PersonId == edit.PersonId))
                {
                    Selected = null;
                    editorDenied = true;
                    ListError = "対象の人物は一覧にありません。";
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

    public void ApplyFailure(PeopleRequestException error)
    {
        if (error.StatusCode == HttpStatusCode.NotFound && CanView && Editing is not null)
            missing.Add(Editing.PersonId);
        NotifyState();
    }

    private void HandleFailure(PeopleRequestException error)
    {
        if (error.Code == "revision_conflict" && Editing is not null)
            recovery.RejectRow(Editing.PersonId);
        else
        {
            ApplyFailure(error);
            if (error.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.NotFound)
                editorDenied = true;
            ShowError(error.Field, error.StatusCode switch
            {
                HttpStatusCode.RequestEntityTooLarge => creationUncertain ? "送信データ量が上限を超えているため再試行できません。" : WriteCapacity.Reduce,
                HttpStatusCode.UnsupportedMediaType => WriteCapacity.Format,
                HttpStatusCode.Forbidden => IsDeleting ? "この人物を削除する権限がありません。" : "この操作を行う権限がありません。入力内容は保存されていません。",
                HttpStatusCode.NotFound => IsDeleting || creationUncertain ? "対象が存在しないか、この家計簿に参加していません。" : "この人物を編集できないか、この家計簿に参加していません。入力内容は保存されていません。",
                HttpStatusCode.ServiceUnavailable => ManagementContext.StoreUnavailable,
                HttpStatusCode.TooManyRequests => "操作回数の上限に達しました。しばらく待って再試行してください。",
                _ => error.Code switch
                {
                    "referenced" when error.StatusCode == HttpStatusCode.Conflict => "参照が残っているため削除できません。参加者との対応など、人物の使用箇所を確認してください。",
                    "period_conflict" when error.StatusCode == HttpStatusCode.Conflict => "既存の記録が期間外になるため変更できません。",
                    "duplicate_name" when error.StatusCode == HttpStatusCode.Conflict => "同じ名前の人物が登録されています。",
                    "created_result_deleted" when error.StatusCode == HttpStatusCode.Conflict => "作成した人物は削除されています。",
                    "request_conflict" => "この登録操作を続けられません。キャンセルして、追加し直してください。",
                    "invalid_input" when error.Field == "name" => "人物名を1〜100文字で入力してください。",
                    "invalid_input" when error.Field is "validFrom" or "validTo" => "有効開始日は有効終了日以前の日付にしてください。",
                    _ => IsDeleting ? "人物を削除できませんでした。内容を確認してください。" : "人物を保存できませんでした。入力内容を確認してください。"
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
                StartOrder();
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
        if (!HasOrderConflict) OrderNotice = null;
    }
    public void ShowError(string? field, string message) => InputError = new(field, message);

    [RelayCommand(CanExecute = nameof(CanOrder))]
    private async Task OrderAsync()
    {
        if (!CanOrder()) return;
        if (recovery.NeedsFreshOrder() && (!await recovery.RefreshListAsync(Context, LoadListAsync) || !CanOrder()))
            return;
        StartOrder();
    }

    private void StartOrder() => BeginOrder(Info!.People, Info.OrderRevision);
    private void BeginOrder(IEnumerable<PersonInfo> people, Guid revision)
    {
        recovery.ChangeTarget();
        OrderRevision = revision;
        orderDenied = orderTooLarge = false;
        OrderNotice = null;
        Restored = false;
        OrderRows.Clear();
        foreach (var row in people)
            OrderRows.Add(new(row, row.PersonId == Context.Permissions?.MyPersonId));
        originalOrder = OrderRows.Select(row => row.Person.PersonId).ToArray();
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
        var ids = OrderRows.Select(p => p.Person.PersonId).ToArray();
        var revision = OrderRevision;
        var current = recovery.CaptureTarget(Context);
        OrderNotice = null;
        await Context.RunAsync(async () =>
        {
            try
            {
                var result = await Context.Api.SavePeopleOrderAsync(Context.LedgerId, revision, ids, Context.Token);
                if (!current()) return;
                Selected = null;
                Apply(result, fromRead: false);
                FinishOrder();
            }
            catch (PeopleRequestException error)
            {
                if (!current()) return;
                if (Context.Permissions is null)
                {
                    OrderNoticeInformational = false;
                    OrderNotice = ManagementContext.PermissionCheckFailure;
                    return;
                }
                if (error.Code == "revision_conflict")
                {
                    recovery.RejectOrder();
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
        if (recovery.CheckingTarget)
        {
            Restored = true;
            await ReadEditorTargetAsync(token, resuming: Context.IsSuspended);
            return;
        }

        var people = await Context.Api.ListPeopleAsync(Context.LedgerId, token);
        token.ThrowIfCancellationRequested();
        Apply(people);

        Restored = true;
        if (IsOrdering)
        {
            if (!HasOrderConflict)
            {
                var selectedId = SelectedOrder?.Person.PersonId;
                var latest = (Info?.People ?? []).ToDictionary(p => p.PersonId);
                for (var i = 0; i < OrderRows.Count; i++)
                {
                    var previous = OrderRows[i].Person;
                    OrderRows[i] = new(latest.GetValueOrDefault(previous.PersonId) ?? previous, previous.PersonId == Context.Permissions?.MyPersonId);
                }

                SelectedOrder = OrderRows.FirstOrDefault(row => row.Person.PersonId == selectedId);
            }
            ReevaluatePermissions();
            OrderNoticeInformational = false;
            OrderNotice = orderDenied ? "現在の権限では並び順を保存できません。未保存の並び順は残しています。" : orderTooLarge ? WriteCapacity.FixedOrder : HasOrderConflict ? MasterListRecovery.Notice : null;
        }
        else if (HasEditor)
        {
            if (Editing is not null && Info?.People.Any(p => p.PersonId == Editing.PersonId) != true)
                missing.Add(Editing.PersonId);
            ReevaluatePermissions();
        }

        NotifyState();
    }

    private void NotifyState()
    {
        foreach (var name in new[]
        {
            nameof(HasListRetry), nameof(CanCloseListNotice), nameof(HasOrderChanges),
            nameof(IsAdmin),
            nameof(CanView),
            nameof(HasEditor),
            nameof(IsDeleting),
            nameof(HasRowConflict), nameof(HasOrderConflict), nameof(CanCloseOrderNotice), nameof(CanReloadConflict),
            nameof(CanSave),
            nameof(CanSubmit), nameof(CanRetryEditorRead), nameof(SaveError),
            nameof(RecoveryReadOnly),
            nameof(PeriodReadOnly),
            nameof(IncludesPeriod),
            nameof(Title),
            nameof(PrimaryText), nameof(CloseText),
            nameof(DeleteNotice),
            nameof(CanRestoreAuthentication)
        }

        )
            OnPropertyChanged(name);
        RetryListCommand.NotifyCanExecuteChanged();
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
