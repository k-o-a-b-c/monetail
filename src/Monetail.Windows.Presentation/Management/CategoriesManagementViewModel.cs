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
/// <summary>科目の表示・編集・順序の唯一の画面状態。保存値と要求IDは既存Clientの型をそのまま使う。</summary>
public sealed partial class CategoriesManagementViewModel : ObservableObject, IDisposable
{
    public ManagementContext Context { get; }
    public CategoriesInfo? Info { get; private set; }
    public ObservableCollection<CategoryRow> Rows { get; } = [];
    public ObservableCollection<CategoryRow> OrderRows { get; } = [];

    private readonly HashSet<Guid> missing = [];
    public CategoryInfo? Editing { get; private set; }
    private readonly MasterListRecovery recovery = new();
    public CategoryCreationDraft? Creation { get; private set; }
    public Guid OrderRevision { get; private set; }
    private Guid[] originalOrder = [];

    private bool editorDenied, orderDenied, orderTooLarge;
    private readonly WriteCapacity capacity = new();
    [ObservableProperty]
    public partial bool IncludeInactive { get; set; }

    [ObservableProperty]
    public partial CategoryRow? Selected { get; set; }

    [ObservableProperty]
    public partial CategoryRow? SelectedOrder { get; set; }

    public bool IsOrdering => OrderRevision != Guid.Empty;
    public bool HasListRetry => recovery.HasListRetry;
    public bool CanCloseListNotice => !HasListRetry;
    private bool CanRetryList() => HasListRetry && !HasEditor && !IsOrdering &&
        (Context.CanRetryPermissionCheck || Context.CanOperate && recovery.CanReadPendingList);

    [RelayCommand(CanExecute = nameof(CanRetryList))]
    private Task RetryListAsync() => CanRetryList()
        ? recovery.RetryListAsync(Context, token => Context.Api.ListCategoriesAsync(Context.LedgerId, token),
            Apply, message => ListError = message)
        : Task.CompletedTask;

    public bool HasOrderChanges => IsOrdering && !OrderRows.Select(row => row.Category.CategoryId).SequenceEqual(originalOrder);

    [ObservableProperty]
    public partial ManagementEditorOperation Operation { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanSave), nameof(CanSubmit))]
    public partial string Name { get; set; } = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanSave), nameof(CanSubmit))]
    public partial string Income { get; set; } = "Expense";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanSave), nameof(CanSubmit))]
    public partial string Tax { get; set; } = "Standard";


    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanSave), nameof(CanSubmit))]
    public partial string FromText { get; set; } = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanSave), nameof(CanSubmit))]
    public partial string ToText { get; set; } = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NameError), nameof(PeriodError), nameof(SaveError), nameof(IncomeError), nameof(TaxError))]
    public partial ManagementInputError? InputError { get; private set; }
    public string? NameError => InputError?.Field == "name" ? InputError.Message : null;
    public string? PeriodError => InputError?.Field is "validFrom" or "validTo" ? InputError.Message : null;
    public string? IncomeError => InputError?.Field == "incomeExpense" ? InputError.Message : null;
    public string? TaxError => InputError?.Field == "taxCategoryCode" ? InputError.Message : null;
    public string? SaveError => ManagementContext.MasterOperationNotice(creationUncertain,
        InputError is not null && NameError is null && PeriodError is null && IncomeError is null && TaxError is null ? InputError.Message : null);

    [ObservableProperty]
    public partial string? ListError { get; private set; }

    [ObservableProperty]
    public partial string? OrderNotice { get; private set; }

    [ObservableProperty]
    public partial bool OrderNoticeInformational { get; private set; }

    [ObservableProperty]
    public partial bool Restored { get; private set; }

    public CategoriesManagementViewModel(ManagementContext context)
    {
        Context = context;
        context.PropertyChanged += ContextChanged;
    }

    public event Func<Task>? EditorRequested;
    public bool IsAdmin => Info is not null && Context.Permissions?.CurrentRole == LedgerRole.Admin;
    public bool CanView => Context.Permissions?.CurrentRole is not null;

    public bool HasEditor => Operation != ManagementEditorOperation.None;
    public bool IsDeleting => Operation == ManagementEditorOperation.Delete;
    public bool HasRowConflict => Editing is not null && recovery.HasConflict;
    public bool HasOrderConflict => IsOrdering && recovery.HasConflict;
    public bool CanCloseOrderNotice => !HasOrderConflict;
    private bool CanWriteTarget => IsAdmin;
    private bool HasActiveConflict => HasRowConflict && !editorDenied || HasOrderConflict && !orderDenied;
    public bool CanReloadConflict => HasActiveConflict && (Context.CanOperate && CanWriteTarget || Context.CanRetryPermissionCheck);
    public bool CanRestoreAuthentication => IsOrdering || HasEditor && !IsDeleting;
    public bool IsEmpty => Rows.Count == 0;

    public string Title => IsDeleting ? "科目の削除" : Editing is null ? "科目の追加" : "科目の編集";
    public string CloseText => editorDenied ? "閉じる" : creationUncertain ? "結果未確認のまま閉じる" : "キャンセル";
    public string PrimaryText => editorDenied ? "" : Context.Permissions is null || creationUncertain || recovery.CheckingTarget ? "再試行" : IsDeleting ? "削除" : Editing is null ? "登録" : "保存";
    public string DeleteNotice => $"「{Editing?.Name}」を削除しますか。参照がある科目は削除できません。";

    private bool creationUncertain;
    internal bool HasUnconfirmedCreation => creationUncertain;
    private bool CanReplayCreation => Creation is not null && ManagementContext.CanReplayCreation(Context.Permissions);
    public bool RecoveryReadOnly => Context.Permissions is null || creationUncertain || editorDenied || HasRowConflict || recovery.CheckingTarget;
    public bool CanRetryEditorRead => recovery.CheckingTarget && !editorDenied && HasEditor &&
        (Context.CanRetryPermissionCheck || Context.CanOperate && CanWriteTarget);
    public bool CanSubmit => CanSave || CanRetryEditorRead || Context.CanRetryPermissionCheck;
    public bool CanSave => Context.CanOperate && HasEditor &&
        (!capacity.HasRejection || !creationUncertain && capacity.AllowsMaster(FromText, ToText,
            (from, to) => Measure(EditorInput(from, to)))) &&
        !editorDenied && !HasRowConflict && !recovery.CheckingTarget && (creationUncertain ? CanReplayCreation : IsDeleting ? Editing is not null && CanDelete(Editing) : Editing is null ? IsAdmin : CanEdit(Editing));

    private bool CanEdit(CategoryInfo row) => IsAdmin && !missing.Contains(row.CategoryId);
    private bool CanDelete(CategoryInfo row) => IsAdmin && CanEdit(row);
    private bool CanAdd() => Context.CanOperate && IsAdmin && !HasEditor && !IsOrdering;
    private bool CanEditSelected() => Context.CanOperate && !HasEditor && !IsOrdering && Selected is { } row && !recovery.BlocksRow(row.Category.CategoryId) && CanEdit(row.Category);
    private bool CanDeleteSelected() => Context.CanOperate && !HasEditor && !IsOrdering && Selected is { } row && !recovery.BlocksRow(row.Category.CategoryId) && CanDelete(row.Category);
    private bool CanOrder() => CanAdd() && Info is not null && !recovery.BlocksOrder();
    private bool CanSaveOrder() => Context.CanOperate && IsOrdering && !orderDenied && !orderTooLarge && !HasOrderConflict && IsAdmin;
    private bool CanMoveUp() => CanSaveOrder() && SelectedOrder is not null && OrderRows.IndexOf(SelectedOrder) > 0;
    private bool CanMoveDown() => CanSaveOrder() && SelectedOrder is not null && OrderRows.IndexOf(SelectedOrder) < OrderRows.Count - 1;
    partial void OnIncludeInactiveChanged(bool value)
    {
        Selected = null;
        RenderRows();
    }
    partial void OnSelectedChanged(CategoryRow? value) => NotifyState();
    partial void OnSelectedOrderChanged(CategoryRow? value) => NotifyState();
    private void ContextChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName == nameof(ManagementContext.Permissions))
        {
            ReevaluatePermissions();
            NotifyState();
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
            if (!editorDenied && (!IsAdmin || Editing is { } row && !CanEdit(row)))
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
            var result = await Context.Api.ListCategoriesAsync(Context.LedgerId, token);
            if (!token.IsCancellationRequested && !Context.IsDisposed && current() && HasAccess())
            {
                Apply(result);
                loaded?.Invoke();
            }
        }
        catch (CategoryRequestException error)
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

    public void Apply(CategoriesInfo info) => Apply(info, fromRead: true);

    private void Apply(CategoriesInfo info, bool fromRead)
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
        var id = Selected?.Category.CategoryId;
        Rows.Clear();
        var today = DateOnly.FromDateTime(DateTime.Now);
        foreach (var person in (Info?.Categories ?? []).Where(p => IncludeInactive || ValidityPeriod.Contains(today, p.ValidFrom, p.ValidTo)))
            Rows.Add(new(person));
        Selected = Rows.FirstOrDefault(p => p.Category.CategoryId == id);
        OnPropertyChanged(nameof(IsEmpty));
        NotifyState();
    }

    [RelayCommand(CanExecute = nameof(CanAdd))]
    private Task AddAsync() => OpenAsync(null, false);
    [RelayCommand(CanExecute = nameof(CanEditSelected))]
    private Task EditAsync() => OpenAsync(Selected!.Category, false);
    [RelayCommand(CanExecute = nameof(CanDeleteSelected))]
    private Task DeleteAsync() => OpenAsync(Selected!.Category, true);
    private async Task OpenAsync(CategoryInfo? person, bool deletion)
    {
        if (person is not null && recovery.BlocksRow(person.CategoryId)) return;
        if (person is not null && recovery.NeedsFreshRow(person.CategoryId))
        {
            if (!await recovery.RefreshListAsync(Context, LoadListAsync) || !InitializeFromList(person, deletion))
                return;
        }
        else
            InitializeEditor(person, deletion);
        await (EditorRequested?.Invoke() ?? Task.CompletedTask);
    }

    private bool InitializeFromList(CategoryInfo previous, bool deletion)
    {
        var row = Info!.Categories.SingleOrDefault(row => row.CategoryId == previous.CategoryId);
        if (row is null)
        {
            CloseEditor();
            ListError = "対象の科目は一覧にありません。";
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

    private void InitializeEditor(CategoryInfo? person, bool deletion)
    {
        Editing = person;
        recovery.ChangeTarget();
        Creation = null;
        creationUncertain = false;
        editorDenied = false;
        capacity.Reset();
        Income = person?.IncomeExpense.ToString() ?? nameof(IncomeExpenseKind.Expense);
        Tax = person?.TaxCategoryCode ?? "Standard";
        Operation = deletion ? ManagementEditorOperation.Delete : person is null ? ManagementEditorOperation.Create : ManagementEditorOperation.Edit;
        Name = person?.Name ?? "";
        FromText = DateTimeInput.FormatDate(person?.ValidFrom);
        ToText = DateTimeInput.FormatDate(person?.ValidTo);
        Restored = false;
        ClearErrors();
        NotifyState();
    }

    private CategoryInput EditorInput(DateOnly? from, DateOnly? to) =>
        new(Name, Income switch
        {
            nameof(IncomeExpenseKind.Income) => IncomeExpenseKind.Income,
            nameof(IncomeExpenseKind.Expense) => IncomeExpenseKind.Expense,
            _ => (IncomeExpenseKind)(-1)
        }, Tax, from, to);

    private int Measure(CategoryInput input) => Editing is { } row
        ? BusinessWriteSize.Category(Changes(input), row) : BusinessWriteSize.Category(input);

    private static CategoryChanges Changes(CategoryInput input) =>
        new(input.Name, input.IncomeExpense, input.TaxCategoryCode, new(input.ValidFrom), new(input.ValidTo));

    public async Task<bool> SaveEditorAsync(DateOnly? from, DateOnly? to)
    {
        if (!CanSave)
            return false;
        ClearErrors();
        CategoryInput? input = null;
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
            catch (CategoryInputException error)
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
                    ? await Context.Api.DeleteCategoryAsync(Context.LedgerId, Editing!, Context.Token, OnNotFound)
                    : Editing is null ? await Context.Api.CreateCategoryAsync(Context.LedgerId, Creation!, Context.Token)
                    : await Context.Api.UpdateCategoryAsync(Context.LedgerId, Editing, Changes(input!), Context.Token, OnNotFound);
                if (!current()) return;
                Selected = null;
                Apply(result, fromRead: false);
                saved = !Context.IsDisposed;
                creationUncertain = false;
            }
            catch (CategoryRequestException error)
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
                recovery.RequireTargetCheck(edit.CategoryId, Guid.Empty, () => IsAdmin);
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
            () => Context.Api.ListCategoriesAsync(Context.LedgerId, token),
            list =>
            {
                Apply(list);
                if (!list.Categories.Any(row => row.CategoryId == edit.CategoryId))
                {
                    Selected = null;
                    editorDenied = true;
                    ListError = "対象の科目は一覧にありません。";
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

    public void ApplyFailure(CategoryRequestException error)
    {
        if (error.StatusCode == HttpStatusCode.NotFound && CanView && Editing is not null)
            missing.Add(Editing.CategoryId);
        NotifyState();
    }

    private void HandleFailure(CategoryRequestException error)
    {
        if (error.Code == "revision_conflict" && Editing is not null)
            recovery.RejectRow(Editing.CategoryId);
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
                    "duplicate_name" when error.StatusCode == HttpStatusCode.Conflict => "同じ名前の科目が登録されています。",
                    "created_result_deleted" when error.StatusCode == HttpStatusCode.Conflict => "作成した科目は削除されています。",
                    "request_conflict" => "この登録操作を続けられません。キャンセルして追加し直してください。",
                    "category_income_expense_conflict" when error.StatusCode == HttpStatusCode.Conflict => "使用済み科目の収支区分は変更できません。",
                    "period_conflict" when error.StatusCode == HttpStatusCode.Conflict => "既存の記録が期間外になるため変更できません。",
                    "revision_conflict" => "ほかの操作で変更されています。入力を確認して再試行してください。",
                    _ => "科目の操作を完了できませんでした。入力内容を確認してください。"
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

    private void StartOrder() => BeginOrder(Info!.Categories, Info.OrderRevision);
    private void BeginOrder(IEnumerable<CategoryInfo> people, Guid revision)
    {
        recovery.ChangeTarget();
        OrderRevision = revision;
        orderDenied = orderTooLarge = false;
        OrderNotice = null;
        Restored = false;
        OrderRows.Clear();
        foreach (var row in people)
            OrderRows.Add(new(row));
        originalOrder = OrderRows.Select(row => row.Category.CategoryId).ToArray();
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
        var ids = OrderRows.Select(p => p.Category.CategoryId).ToArray();
        var revision = OrderRevision;
        var current = recovery.CaptureTarget(Context);
        OrderNotice = null;
        await Context.RunAsync(async () =>
        {
            try
            {
                var result = await Context.Api.SaveCategoryOrderAsync(Context.LedgerId, revision, ids, Context.Token);
                if (!current()) return;
                Selected = null;
                Apply(result, fromRead: false);
                FinishOrder();
            }
            catch (CategoryRequestException error)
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

        var categories = await Context.Api.ListCategoriesAsync(Context.LedgerId, token);
        token.ThrowIfCancellationRequested();
        Apply(categories);

        Restored = true;
        if (IsOrdering)
        {
            if (!HasOrderConflict)
            {
                var selectedId = SelectedOrder?.Category.CategoryId;
                var latest = (Info?.Categories ?? []).ToDictionary(p => p.CategoryId);
                for (var i = 0; i < OrderRows.Count; i++)
                {
                    var previous = OrderRows[i].Category;
                    OrderRows[i] = new(latest.GetValueOrDefault(previous.CategoryId) ?? previous);
                }

                SelectedOrder = OrderRows.FirstOrDefault(row => row.Category.CategoryId == selectedId);
            }
            ReevaluatePermissions();
            OrderNoticeInformational = true;
            OrderNotice = orderDenied ? "現在の権限では保存できません。未保存の並び順は残しています。"
                : orderTooLarge ? WriteCapacity.FixedOrder : HasOrderConflict ? MasterListRecovery.Notice : "未保存の並び順を復元しました。内容を確認してください。";
        }
        else if (HasEditor)
        {
            if (Editing is not null && Info?.Categories.Any(p => p.CategoryId == Editing.CategoryId) != true)
                missing.Add(Editing.CategoryId);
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
