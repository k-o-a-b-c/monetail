using Monetail.Domain.Ledgers;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Net;
using Monetail.Windows.Authentication;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Monetail.Windows.Client.Ledgers;
using Monetail.Windows.Client.Transport;

namespace Monetail.Windows.Presentation.Management;
public sealed record ParticipantPersonChoice(Guid? PersonId, string Name, bool IsSelectable);
/// <summary>参加者の編集と、招待管理で保留中の発行要求を保持する。</summary>
public sealed partial class ParticipantsManagementViewModel : ObservableObject, IDisposable
{
    public ManagementContext Context { get; }
    public MembersInfo? Info { get; private set; }
    public MemberEditInfo? Editing { get; private set; }
    public MemberConflictInfo? Latest { get; private set; }
    private (LedgerInvitationsInfo Value, MonetailApiClient Api, long Version)? invitations;
    public LedgerInvitationsInfo? Invitations => invitations is { } current &&
        IsCurrentInvitationAccess(current.Api, current.Version, Context.Token) ? current.Value : null;
    public LedgerInvitationDraft? InvitationDraft { get; private set; }
    public LedgerInvitationInfo? Cancelling { get; private set; }
    public ObservableCollection<ParticipantRow> Rows { get; } = [];
    public ObservableCollection<LedgerInvitationRow> InvitationRows { get; } = [];
    public ParticipantPersonChoice[] PersonChoices { get; private set; } = [];

    private bool editorDenied;
    private enum PersonRefresh { None, Assignment, Missing }
    private PersonRefresh personRefresh;
    private enum InvitationReplay { None, Unknown, NotFound }
    private InvitationReplay invitationReplay;
    private long invitationVisit;
    private string? invitationRefreshNotice;
    private const string MissingInvitation = "発行した招待を確認できませんでした。";
    private CancellationToken readToken;
    [ObservableProperty]
    public partial bool IsInvitations { get; private set; }

    [ObservableProperty]
    public partial bool IsExcluding { get; private set; }

    [ObservableProperty]
    public partial string Role { get; set; } = nameof(LedgerRole.Viewer);

    [ObservableProperty]
    public partial ParticipantPersonChoice? SelectedPerson { get; set; }

    partial void OnSelectedPersonChanged(ParticipantPersonChoice? value)
    {
        OnPropertyChanged(nameof(CanSave));
        OnPropertyChanged(nameof(CanSubmit));
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LatestActionText))]
    public partial string? EditorError { get; private set; }

    [ObservableProperty]
    public partial string? PersonError { get; private set; }

    [ObservableProperty]
    public partial string? ListError { get; private set; }

    [ObservableProperty]
    public partial string? InvitationNotice { get; private set; }

    [ObservableProperty]
    public partial string? CancelError { get; private set; }

    public event Func<Task>? EditorRequested;
    public ParticipantsManagementViewModel(ManagementContext context)
    {
        Context = context;
        context.PropertyChanged += ContextChanged;
    }

    public bool CanManage => !Context.IsDisposed && Context.Permissions?.CurrentRole == LedgerRole.Admin;
    public bool HasEditor => Editing is not null;
    public bool HasLatest => Latest is not null;
    public bool IsSelf => Editing?.Member.AccountId == Context.AccountId;
    public bool RecoveryReadOnly => Context.Permissions is null || editorDenied;
    public bool CanSubmit => CanSave || Context.CanRetryPermissionCheck || CanRetryPersonChoices;
    public bool CanRetryPersonChoices => personRefresh != PersonRefresh.None && HasEditor && !editorDenied && CanManage && Context.CanOperate;
    public bool CanSubmitCancellation => CanCancelInvitation || Context.CanRetryPermissionCheck;
    public bool CanSave => Context.CanOperate && CanManage && !editorDenied && !HasLatest && personRefresh == PersonRefresh.None && HasEditor &&
        (IsExcluding || SelectedPerson is { IsSelectable: true });
    public bool CanCancelInvitation => Context.CanOperate && CanManage && !InvitationsRefreshFailed && Cancelling is not null;
    public bool CanRestoreAuthentication => HasEditor && !IsExcluding || IsInvitations && (InvitationDraft is not null || invitationRefreshNotice is not null);
    public bool HasInvitationDraft => InvitationDraft is not null;
    private bool InvitationResultUnknown => invitationReplay != InvitationReplay.None;
    public bool RequiresInvitationLeaveConfirmation => IsInvitations && InvitationResultUnknown;
    public bool InvitationReplayNotFound => IsInvitations && invitationReplay == InvitationReplay.NotFound;
    public bool ShowInvitationDraftNotice => HasInvitationDraft && !InvitationReplayNotFound;
    public bool InvitationsRefreshFailed { get; private set; }
    public bool ShowInvitationsRetry => InvitationsRefreshFailed || InvitationReplayNotFound;
    private bool CanRetryInvitations => ShowInvitationsRetry && (CanOperate() || Context.CanRetryPermissionCheck);
    public string IssueText => HasInvitationDraft ? "再試行" : "新しい招待リンクを発行";
    public bool EmptyInvitations => !InvitationsRefreshFailed && InvitationRows.Count == 0;
    public string Title => IsExcluding ? "参加者の除外" : "参加者の編集";
    public string PrimaryText => Context.Permissions is null || personRefresh != PersonRefresh.None ? "再試行" : IsExcluding ? "除外する" : "保存";
    public string Name => Editing is { } edit ? edit.Member.DisplayName : "";
    public string OwnRole => $"家計簿内の役割：{ParticipantRow.RoleName(Editing?.Member.Role ?? LedgerRole.Viewer)}（本人の役割は変更できません）";
    public string ExcludeNotice => $"「{Name}」をこの家計簿から除外しますか。アカウント・人物・過去の記録は削除しません。";
    public string LatestActionText => EditorError is null ? "最新を読み込む" : "再試行";
    public string LatestText => Latest is not { } latest ? "" : $"アカウント：{latest.DisplayName}\n役割：{ParticipantRow.RoleName(latest.Role)}\n対応する人物：{PersonName(latest.PersonId)}";

    private string PersonName(Guid? id) => id is null ? "未設定" :
        Context.Api.CachedPeople(Context.LedgerId)?.People.FirstOrDefault(person => person.PersonId == id)?.Name ??
        PersonChoices.FirstOrDefault(person => person.PersonId == id)?.Name ??
        Info?.Members.FirstOrDefault(member => member.PersonId == id)?.PersonName ?? "取得できない人物";
    public string CancelPrimaryText => Context.Permissions is null ? "再試行" : "取消する";
    public string CancelTarget => $"有効期限が{Cancelling?.ExpiresAtUtc.ToLocalTime():yyyy/MM/dd HH:mm}の招待リンクを取り消しますか。既に参加した人は除外されません。";

    private bool CanOperate() => Context.CanOperate && CanManage && !HasEditor && Cancelling is null;
    private bool CanEdit(MemberInfo? row) => row is not null && CanOperate();
    private bool CanExclude(MemberInfo? row) => CanEdit(row) && row!.AccountId != Context.AccountId;
    private bool CanUseInvitation(LedgerInvitationInfo? row) => row is not null && CanOperate() && Invitations?.Invitations.Contains(row) == true;
    private void ContextChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName == nameof(ManagementContext.Permissions))
            ApplyConfirmedPermissionLoss();
        else
            NotifyState();
    }
    public void ActivateReads(CancellationToken token) => readToken = token;
    public Task LoadAsync(CancellationToken token)
    {
        readToken = token;
        return Context.ReadAsync(async () =>
        {
            try
            {
                var result = await Context.Api.ListMembersAsync(Context.LedgerId, token);
                if (!token.IsCancellationRequested)
                    Apply(result);
            }
            catch (ParticipantRequestException error)
            {
                if (!token.IsCancellationRequested)
                {
                    ApplyConfirmedPermissionLoss();
                    ListError = Message(error);
                }
            }
        }, token, message =>
        {
            if (!token.IsCancellationRequested)
                ListError = message;
        });
    }

    public void Apply(MembersInfo info)
    {
        if (Context.IsDisposed || !CanManage)
            return;
        Info = info;
        Rows.Clear();
        foreach (var member in info.Members)
            Rows.Add(new(member, member.AccountId == info.CurrentAccountId));
        ListError = null;
        NotifyState();
    }

    [RelayCommand(CanExecute = nameof(CanEdit))]
    private async Task EditAsync(MemberInfo? member)
    {
        MemberEditInfo? result = null;
        await Context.ReadAsync(async () =>
        {
            try
            {
                result = await Context.Api.GetMemberEditAsync(Context.LedgerId, member!.AccountId, readToken);
            }
            catch (ParticipantRequestException error)
            {
                readToken.ThrowIfCancellationRequested();
                ApplyConfirmedPermissionLoss();
                ListError = Message(error);
            }
        }, readToken, message => ListError = message);
        if (result is not null && Context.CanOperate && !readToken.IsCancellationRequested)
            await OpenEditorAsync(result, false);
    }

    [RelayCommand(CanExecute = nameof(CanExclude))]
    private Task ExcludeAsync(MemberInfo? member) => OpenEditorAsync(new(member!, []), true);
    private async Task OpenEditorAsync(MemberEditInfo edit, bool excluding)
    {
        Editing = edit;
        Latest = null;
        IsExcluding = excluding;
        editorDenied = false;
        personRefresh = PersonRefresh.None;
        EditorError = PersonError = null;
        FillFields(edit);
        NotifyState();
        await (EditorRequested?.Invoke() ?? Task.CompletedTask);
    }

    private void FillFields(MemberEditInfo edit)
    {
        Role = edit.Member.Role.ToString();
        FillPersonChoices(edit.PersonCandidates, edit.Member.PersonId);
    }

    private void FillPersonChoices(MemberPersonCandidate[] candidates, Guid? selected)
    {
        var choices = new[] { new ParticipantPersonChoice(null, "未設定", true) }
            .Concat(candidates.Select(p => new ParticipantPersonChoice(p.PersonId, p.Name, p.IsSelectable)));
        if (selected is Guid id && !candidates.Any(candidate => candidate.PersonId == id))
            choices = choices.Append(new(id, "取得できない人物", false));
        PersonChoices = choices.ToArray();
        OnPropertyChanged(nameof(PersonChoices));
        SelectedPerson = PersonChoices.Single(p => p.PersonId == selected);
    }

    private bool IsCurrentEditor(MonetailApiClient api, CancellationToken token, MemberEditInfo edit) =>
        !Context.IsDisposed && !Context.IsSuspended && !token.IsCancellationRequested &&
        ReferenceEquals(api, Context.Api) && ReferenceEquals(edit, Editing);

    private bool IsCurrentEditorAccess(MonetailApiClient api, long version, CancellationToken token, MemberEditInfo edit) =>
        IsCurrentEditor(api, token, edit) && CanManage && api.AdminAccessVersion(Context.LedgerId) == version && !editorDenied;

    public async Task<bool> SaveEditorAsync()
    {
        if (!CanSave || Editing is not { } edit || !IsExcluding && (Role is not (nameof(LedgerRole.Admin) or nameof(LedgerRole.Editor) or nameof(LedgerRole.Viewer)) || SelectedPerson is not { IsSelectable: true }))
            return false;
        var api = Context.Api;
        var token = Context.Token;
        if (api.AdminAccessVersion(Context.LedgerId) is not long version)
            return false;
        var saved = false;
        EditorError = PersonError = null;
        await Context.RunAsync(async () =>
        {
            try
            {
                var result = IsExcluding ? await api.ExcludeMemberAsync(Context.LedgerId, edit.Member, Context.AccountId, token) : await api.UpdateMemberAsync(Context.LedgerId, edit.Member, IsSelf ? edit.Member.Role : Enum.Parse<LedgerRole>(Role), SelectedPerson?.PersonId, Context.AccountId, token);
                saved = IsCurrentEditor(api, token, edit) && result.CurrentAccountId == Context.AccountId;
                if (saved && IsCurrentEditorAccess(api, version, token, edit))
                    Apply(result);
            }
            catch (ParticipantRequestException error)
            {
                if (!IsCurrentEditor(api, token, edit))
                    return;
                if (Context.Permissions is null)
                {
                    EditorError = ManagementContext.PermissionCheckFailure;
                    return;
                }
                if (error.Latest is { } latest)
                {
                    if (IsCurrentEditorAccess(api, version, token, edit) && latest.AccountId == edit.Member.AccountId)
                        Latest = latest;
                    else if (CanManage && ReferenceEquals(edit, Editing))
                        EditorError = "応答を確認できませんでした。入力は保持しています。";
                }
                else
                {
                    ApplyConfirmedPermissionLoss();
                    editorDenied |= error.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.NotFound;
                    if (error.Code == "person_already_assigned" && IsCurrentEditorAccess(api, version, token, edit))
                    {
                        PersonError = "この人物は別の参加者に設定されています。人物を選び直してください。";
                        personRefresh = PersonRefresh.Assignment;
                        await RefreshEditorChoicesAsync(api, version, token, edit, adopt: false);
                    }
                    else if (!IsExcluding && error is { Code: "invalid_input", Field: "personId" } &&
                        SelectedPerson?.PersonId is Guid personId && personId != Guid.Empty && IsCurrentEditorAccess(api, version, token, edit))
                    {
                        PersonError = "この人物は存在しません。人物を選び直してください。";
                        personRefresh = PersonRefresh.Missing;
                        await RefreshEditorChoicesAsync(api, version, token, edit, adopt: false);
                    }
                    else
                        EditorError = Message(error);
                }

                NotifyState();
            }
        }, message =>
        {
            if (IsCurrentEditor(api, token, edit))
                EditorError = message;
        });
        return saved;
    }

    [RelayCommand]
    private async Task AdoptLatestAsync()
    {
        if (!Context.CanOperate || !CanManage || editorDenied || Latest is not { } latest || Editing is not { } edit)
            return;
        if (IsExcluding)
        {
            Editing = new(edit.Member with
            {
                DisplayName = latest.DisplayName,
                Role = latest.Role,
                PersonId = latest.PersonId,
                PersonName = latest.PersonId is null ? null : PersonName(latest.PersonId),
                PersonDisplayOrder = latest.PersonId is null ? null : Context.Api.CachedPeople(Context.LedgerId)?.People
                    .FirstOrDefault(person => person.PersonId == latest.PersonId)?.DisplayOrder,
                Revision = latest.Revision
            }, []);
            Latest = null;
            EditorError = PersonError = null;
            NotifyState();
            return;
        }

        var api = Context.Api;
        var token = Context.Token;
        if (api.AdminAccessVersion(Context.LedgerId) is long version)
            await Context.RunAsync(() => RefreshEditorChoicesAsync(api, version, token, edit, adopt: true),
                message =>
                {
                    if (IsCurrentEditor(api, token, edit))
                        EditorError = message;
                });
    }

    public Task RetryPersonChoicesAsync()
    {
        var api = Context.Api;
        var token = Context.Token;
        return CanRetryPersonChoices && Editing is { } edit && api.AdminAccessVersion(Context.LedgerId) is long version
            ? Context.RunAsync(() => RefreshEditorChoicesAsync(api, version, token, edit, adopt: false),
                message =>
                {
                    if (IsCurrentEditor(api, token, edit))
                        EditorError = message;
                })
            : Task.CompletedTask;
    }

    private async Task RefreshEditorChoicesAsync(MonetailApiClient api, long version, CancellationToken token, MemberEditInfo edit, bool adopt)
    {
        try
        {
            if (!adopt && personRefresh == PersonRefresh.Missing)
            {
                var people = await api.ListPeopleAsync(Context.LedgerId, token);
                if (!IsCurrentEditorAccess(api, version, token, edit))
                    return;
                if (people.CurrentRole != LedgerRole.Admin)
                    throw new ApiConnectionException();

                var previous = edit.PersonCandidates.ToDictionary(person => person.PersonId);
                var assignedPeople = Info?.Members.Where(row => row.AccountId != edit.Member.AccountId)
                    .Select(row => row.PersonId).ToHashSet();
                var refreshed = people.People.Select(person => new MemberPersonCandidate(person.PersonId, person.Name,
                    previous.TryGetValue(person.PersonId, out var candidate) ? candidate.IsSelectable : assignedPeople?.Contains(person.PersonId) != true)).ToArray();
                var selectedId = SelectedPerson?.PersonId;
                Editing = edit with { PersonCandidates = refreshed };
                FillPersonChoices(refreshed, selectedId);
                personRefresh = PersonRefresh.None;
                EditorError = null;
                NotifyState();
                return;
            }
            var members = await api.ListMembersAsync(Context.LedgerId, token);
            if (!IsCurrentEditorAccess(api, version, token, edit))
                return;
            if (members.CurrentAccountId != Context.AccountId || members.CurrentRole != LedgerRole.Admin)
                throw new ApiConnectionException();

            var target = members.Members.SingleOrDefault(row => row.AccountId == edit.Member.AccountId);
            if (target is null)
            {
                Apply(members);
                editorDenied = true;
                Latest = null;
                personRefresh = PersonRefresh.None;
                EditorError = "この参加者は除外されています。未保存の入力は残しています。";
                NotifyState();
                return;
            }

            var selected = adopt ? target.PersonId : SelectedPerson?.PersonId;
            var candidates = edit.PersonCandidates;
            if (adopt || members.Members.Any(row => row.PersonId is Guid id && !candidates.Any(candidate => candidate.PersonId == id)))
            {
                var people = await api.ListPeopleAsync(Context.LedgerId, token);
                if (!IsCurrentEditorAccess(api, version, token, edit))
                    return;
                if (people.CurrentRole != LedgerRole.Admin)
                    throw new ApiConnectionException();
                candidates = people.People.Select(person => new MemberPersonCandidate(person.PersonId, person.Name, true)).ToArray();
            }
            var assigned = members.Members.Where(row => row.AccountId != edit.Member.AccountId)
                .Select(row => row.PersonId).ToHashSet();
            candidates = candidates.Select(person => person with { IsSelectable = !assigned.Contains(person.PersonId) }).ToArray();

            // 一覧・候補の取得完了時だけ反映し、明示採用以外で版・役割を変更しない。
            Apply(members);
            if (adopt)
            {
                Editing = new(target, candidates);
                Latest = null;
                Role = target.Role.ToString();
                PersonError = null;
            }
            else
                Editing = edit with { PersonCandidates = candidates };
            FillPersonChoices(candidates, selected);
            personRefresh = PersonRefresh.None;
            EditorError = null;
            NotifyState();
        }
        catch (Exception error) when (error is ApiConnectionException or ParticipantRequestException or PeopleRequestException)
        {
            if (!IsCurrentEditor(api, token, edit))
                return;
            ApplyConfirmedPermissionLoss();
            if (CanManage)
                EditorError = "最新の参加者・人物情報を取得できませんでした。再試行してください。";
            else if (Context.Permissions is null)
                EditorError = ManagementContext.PermissionCheckFailure;
            NotifyState();
        }
    }

    public void CloseEditor()
    {
        Role = nameof(LedgerRole.Viewer);
        SelectedPerson = null;
        PersonChoices = [];
        OnPropertyChanged(nameof(PersonChoices));
        Editing = null;
        Latest = null;
        personRefresh = PersonRefresh.None;
        IsExcluding = false;
        EditorError = PersonError = null;
        NotifyState();
    }

    private void ApplyConfirmedPermissionLoss()
    {
        if (Context.Permissions is { CurrentRole: not LedgerRole.Admin })
            DropAdminData();
        else if (invitations is not null)
            RenderInvitations();
        else
            NotifyState();
    }

    private static string Message(ParticipantRequestException error) => error.StatusCode switch
    {
        HttpStatusCode.Forbidden => "この操作を行う権限がありません。入力内容は保存されていません。",
        HttpStatusCode.NotFound => "対象が存在しないか、この家計簿に参加していません。入力内容は保存されていません。",
        HttpStatusCode.ServiceUnavailable => ManagementContext.StoreUnavailable,
        HttpStatusCode.TooManyRequests => "操作回数の上限に達しました。しばらく待って再試行してください。",
        _ => error.Code switch
        {
            "request_conflict" => "この招待発行の要求を続けられません。内容を確認してください。",
            "invitation_expired" => "この招待リンクは期限切れです。",
            "invitation_revoked" => "この招待リンクは取消済みです。",
            "invitation_used" => "この招待リンクは使用済みです。",
            _ => "操作を完了できませんでした。入力内容を確認して再試行してください。"
        }};
    [RelayCommand(CanExecute = nameof(CanOperate))]
    private async Task OpenInvitationsAsync()
    {
        invitationVisit++;
        IsInvitations = true;
        await LoadInvitationsAsync(readToken);
    }

    [RelayCommand]
    private void Back()
    {
        if (Context.IsBusy || Context.IsSuspended || Context.IsDisposed)
            return;
        LeaveInvitations();
    }

    private void LeaveInvitations()
    {
        invitationVisit++;
        invitationRefreshNotice = null;
        InvitationsRefreshFailed = false;
        ClearInvitationDraft();
        IsInvitations = false;
        InvitationNotice = null;
        NotifyState();
    }

    private void ClearInvitationDraft()
    {
        InvitationDraft = null;
        invitationReplay = InvitationReplay.None;
    }

    [RelayCommand(CanExecute = nameof(CanRetryInvitations))]
    private Task RetryInvitationsAsync() => LoadInvitationsAsync(readToken);

    private Task LoadInvitationsAsync(CancellationToken token)
    {
        var api = Context.Api;
        var visit = invitationVisit;
        return Context.ReadAsync(async () =>
        {
            if (!CanManage)
            {
                ApplyConfirmedPermissionLoss();
                return;
            }
            if (InvitationReplayNotFound)
                await EndInvitationReplayAsync(MissingInvitation, refresh: true, token);
            else
                await RefreshInvitationsAsync(token);
        }, token, message =>
        {
            if (visit != invitationVisit || !ReferenceEquals(api, Context.Api) || Context.IsDisposed)
                return;
            if (InvitationReplayNotFound && Context.Permissions is null)
                InvitationNotice = ManagementContext.PermissionCheckFailure;
            else
                ReportInvitationRefreshFailure(invitationRefreshNotice is { } notice ? notice + " " + message : message);
        });
    }

    private async Task EndInvitationReplayAsync(string reason, bool refresh, CancellationToken token)
    {
        ClearInvitationDraft();
        InvitationNotice = reason + " 元の発行結果は未確認です。再試行を終了しました。";
        if (refresh)
        {
            invitationRefreshNotice = InvitationNotice;
            InvitationsRefreshFailed = true;
            NotifyState();
            await RefreshInvitationsAsync(token);
        }
    }

    private async Task RefreshInvitationsAsync(CancellationToken token)
    {
        var api = Context.Api;
        var visit = invitationVisit;
        var notice = invitationRefreshNotice;
        try
        {
            if (await ReadInvitationsAsync(token) && visit == invitationVisit && ReferenceEquals(api, Context.Api) && !Context.IsDisposed)
            {
                InvitationNotice = notice;
                invitationRefreshNotice = null;
            }
        }
        catch (Exception error) when (error is ApiConnectionException or ParticipantRequestException)
        {
            token.ThrowIfCancellationRequested();
            if (!ReferenceEquals(api, Context.Api) || visit != invitationVisit || Context.IsDisposed)
                return;
            if (!CanManage)
                ApplyConfirmedPermissionLoss();
            var message = Context.Permissions is null ? ManagementContext.PermissionCheckFailure :
                "有効な招待一覧を取得できませんでした。";
            ReportInvitationRefreshFailure(notice is null ? message : notice + " " + message);
        }
    }

    private void ReportInvitationRefreshFailure(string message)
    {
        if (Context.IsDisposed || Context.Permissions is { CurrentRole: not LedgerRole.Admin })
            return;
        InvitationsRefreshFailed = true;
        InvitationNotice = message;
        NotifyState();
    }

    private async Task<bool> ReadInvitationsAsync(CancellationToken token)
    {
        var api = Context.Api;
        if (api.AdminAccessVersion(Context.LedgerId) is not long version)
            return false;
        var visit = invitationVisit;
        var result = await api.ListInvitationsAsync(Context.LedgerId, token);
        return visit == invitationVisit && ApplyInvitations(result, api, version, token);
    }

    private bool IsCurrentInvitationAccess(MonetailApiClient api, long version, CancellationToken token) =>
        !token.IsCancellationRequested && !Context.IsDisposed && ReferenceEquals(api, Context.Api) &&
        api.AdminAccessVersion(Context.LedgerId) == version;

    private bool ApplyInvitations(LedgerInvitationsInfo info, MonetailApiClient api, long version, CancellationToken token)
    {
        if (!IsCurrentInvitationAccess(api, version, token))
            return false;
        invitations = (info, api, version);
        InvitationsRefreshFailed = false;
        RenderInvitations();
        return true;
    }

    private void RenderInvitations()
    {
        InvitationRows.Clear();
        foreach (var invitation in (Invitations?.Invitations ?? []).Where(i => i.ExpiresAtUtc > DateTimeOffset.UtcNow).OrderByDescending(i => i.CreatedAtUtc).ThenBy(i => i.InvitationId))
            InvitationRows.Add(new(invitation, CancelCommand));
        NotifyState();
    }

    private bool CanIssue() => !ShowInvitationsRetry && CanOperate();

    [RelayCommand(CanExecute = nameof(CanIssue))]
    private async Task IssueAsync()
    {
        var api = Context.Api;
        var token = Context.Token;
        if (!CanIssue() || api.AdminAccessVersion(Context.LedgerId) is not long version)
            return;
        var draft = InvitationDraft ??= new();
        var replay = InvitationResultUnknown;
        var visit = invitationVisit;
        NotifyState();
        await Context.RunAsync(async () =>
        {
            try
            {
                var result = await api.CreateInvitationAsync(Context.LedgerId, draft, token, () =>
                {
                    if (InvitationResultUnknown && ReferenceEquals(api, Context.Api) && ReferenceEquals(InvitationDraft, draft))
                        invitationReplay = InvitationReplay.NotFound;
                }, replay: replay);
                if (!ReferenceEquals(api, Context.Api) || !ReferenceEquals(InvitationDraft, draft) || visit != invitationVisit)
                    return;
                ClearInvitationDraft();
                if (ApplyInvitations(result, api, version, token))
                    InvitationNotice = "招待リンクを発行しました。";
            }
            catch (AuthenticationContextChangedException)
            {
                if (!InvitationResultUnknown && ReferenceEquals(InvitationDraft, draft))
                    invitationReplay = InvitationReplay.Unknown;
                throw;
            }
            catch (ApiConnectionException)
            {
                if (!ReferenceEquals(InvitationDraft, draft))
                    return;
                invitationReplay = InvitationReplay.Unknown;
                InvitationNotice = "保存結果を確認できませんでした。同じ要求で再試行してください。";
            }
            catch (ParticipantRequestException error)
            {
                ApplyConfirmedPermissionLoss();
                if (!ReferenceEquals(InvitationDraft, draft))
                    return;

                if (!InvitationResultUnknown)
                {
                    ClearInvitationDraft();
                    InvitationNotice = Context.Permissions is null ? ManagementContext.PermissionCheckFailure :
                        error.Code == "request_conflict"
                            ? "この招待発行の要求を終了しました。続ける場合は新しい招待リンクを発行してください。"
                            : Message(error);
                    return;
                }
                if (Context.Permissions is null)
                {
                    InvitationNotice = ManagementContext.PermissionCheckFailure;
                    return;
                }

                var reason = error.StatusCode == HttpStatusCode.NotFound
                    ? MissingInvitation
                    : error.StatusCode == HttpStatusCode.Forbidden ? "招待発行の再試行は拒否されました。" : Message(error);
                var refresh = error.StatusCode == HttpStatusCode.NotFound || error.StatusCode == HttpStatusCode.Conflict &&
                    error.Code is "invitation_expired" or "invitation_revoked" or "invitation_used";
                if (refresh || error.Code == "request_conflict")
                    await EndInvitationReplayAsync(reason, refresh, token);
                else
                    InvitationNotice = reason + " 元の要求を保持しています。";
            }
        }, message =>
        {
            if (visit == invitationVisit && ReferenceEquals(api, Context.Api) && !Context.IsDisposed)
                InvitationNotice = message;
        });
        NotifyState();
    }

    public bool CanCopy(LedgerInvitationInfo invitation)
    {
        if (!CanUseInvitation(invitation))
            return false;
        if (invitation.ExpiresAtUtc > DateTimeOffset.UtcNow)
            return true;
        RenderInvitations();
        InvitationNotice = "この招待リンクは期限切れです。";
        return false;
    }

    public void Copied(bool success) => InvitationNotice = success ? "招待リンクをコピーしました。送付先を限定してください。" : "コピーできませんでした。クリップボードへのアクセスを確認してください。";
    private bool CanCancel(LedgerInvitationInfo? invitation) => !InvitationsRefreshFailed && !InvitationResultUnknown && CanUseInvitation(invitation);
    [RelayCommand(CanExecute = nameof(CanCancel))]
    private async Task CancelAsync(LedgerInvitationInfo? invitation)
    {
        Cancelling = invitation;
        CancelError = null;
        NotifyState();
        await (EditorRequested?.Invoke() ?? Task.CompletedTask);
    }

    public async Task<bool> CancelInvitationAsync()
    {
        var api = Context.Api;
        var token = Context.Token;
        if (!CanCancelInvitation || Cancelling is not { } invitation || api.AdminAccessVersion(Context.LedgerId) is not long version)
            return false;
        var saved = false;
        await Context.RunAsync(async () =>
        {
            try
            {
                var result = await api.CancelLedgerInvitationAsync(Context.LedgerId, invitation.InvitationId, token);
                ApplyInvitations(result, api, version, token);
                saved = !token.IsCancellationRequested && ReferenceEquals(api, Context.Api);
            }
            catch (ParticipantRequestException error)
            {
                ApplyConfirmedPermissionLoss();
                CancelError = Context.Permissions is null ? ManagementContext.PermissionCheckFailure : Message(error);
            }
        }, message => CancelError = message);
        return saved;
    }

    public Task RetryPermissionCheckAsync(bool cancelling = false) => Context.RetryPermissionCheckAsync(message =>
    {
        if (cancelling)
            CancelError = message;
        else
            EditorError = message;
    });

    public void CloseCancellation()
    {
        Cancelling = null;
        CancelError = null;
        NotifyState();
    }

    public void ClearListError() => ListError = null;
    public void Leave()
    {
        CloseEditor();
        CloseCancellation();
        LeaveInvitations();
    }

    public void DropAdminData()
    {
        editorDenied = true;
        personRefresh = PersonRefresh.None;
        Info = null;
        Latest = null;
        Rows.Clear();
        invitations = null;
        InvitationsRefreshFailed = false;
        invitationRefreshNotice = null;
        Cancelling = null;
        InvitationRows.Clear();
        if (InvitationResultUnknown)
            InvitationNotice = ManagementContext.LostCreationReplayPermission;
        else if (InvitationDraft is not null)
            InvitationNotice = null;
        ClearInvitationDraft();
        if (HasEditor)
            EditorError = "現在の権限では保存できません。未保存の入力は残しています。";
        NotifyState();
    }

    public async Task ResumeAsync(CancellationToken token)
    {
        if (Context.Permissions is null)
            throw new ApiConnectionException();
        if (!CanManage)
        {
            ApplyConfirmedPermissionLoss();
            return;
        }

        if (HasEditor)
        {
            MembersInfo members;
            try
            {
                members = await Context.Api.ListMembersAsync(Context.LedgerId, token);
            }
            catch (ParticipantRequestException) when (Context.Permissions is { CurrentRole: LedgerRole.Editor or LedgerRole.Viewer })
            {
                DropAdminData();
                return;
            }
            token.ThrowIfCancellationRequested();
            if (members.CurrentAccountId != Context.AccountId)
                throw new ApiConnectionException();
            if (!CanManage)
            {
                ApplyConfirmedPermissionLoss();
                return;
            }

            Apply(members);
            if (Editing is { } edit && !members.Members.Any(row => row.AccountId == edit.Member.AccountId))
            {
                editorDenied = true;
                Latest = null;
                EditorError = "この参加者は除外されています。未保存の入力は残しています。";
            }
            else if (!editorDenied)
                EditorError = "未保存の入力と元の更新版を復元しました。内容を確認して保存してください。";
        }
        else if (InvitationReplayNotFound)
        {
            await EndInvitationReplayAsync(MissingInvitation, refresh: true, token);
        }
        else if (invitationRefreshNotice is not null)
        {
            await RefreshInvitationsAsync(token);
        }
        else
        {
            try
            {
                if (await ReadInvitationsAsync(token))
                    InvitationNotice = "未完了の発行要求を復元しました。再試行には同じ要求IDを使います。";
            }
            catch (ParticipantRequestException) when (Context.Permissions is { CurrentRole: LedgerRole.Editor or LedgerRole.Viewer })
            {
                DropAdminData();
            }
        }
        NotifyState();
    }

    private void NotifyState()
    {
        foreach (var property in new[]
        {
            nameof(CanManage),
            nameof(HasEditor),
            nameof(HasLatest),
            nameof(IsSelf),
            nameof(CanSave),
            nameof(CanSubmit),
            nameof(CanRetryPersonChoices),
            nameof(CanSubmitCancellation),
            nameof(CancelPrimaryText),
            nameof(RecoveryReadOnly),
            nameof(CanCancelInvitation),
            nameof(CanRestoreAuthentication),
            nameof(HasInvitationDraft), nameof(IssueText), nameof(InvitationReplayNotFound), nameof(ShowInvitationDraftNotice),
            nameof(InvitationsRefreshFailed), nameof(ShowInvitationsRetry),
            nameof(EmptyInvitations),
            nameof(Title),
            nameof(PrimaryText),
            nameof(Name),
            nameof(OwnRole),
            nameof(ExcludeNotice),
            nameof(LatestText),
            nameof(CancelTarget)
        }

        )
            OnPropertyChanged(property);
        EditCommand.NotifyCanExecuteChanged();
        ExcludeCommand.NotifyCanExecuteChanged();
        OpenInvitationsCommand.NotifyCanExecuteChanged();
        IssueCommand.NotifyCanExecuteChanged();
        RetryInvitationsCommand.NotifyCanExecuteChanged();
        CancelCommand.NotifyCanExecuteChanged();
    }

    public void Dispose()
    {
        Context.PropertyChanged -= ContextChanged;
        EditorRequested = null;
    }
}
