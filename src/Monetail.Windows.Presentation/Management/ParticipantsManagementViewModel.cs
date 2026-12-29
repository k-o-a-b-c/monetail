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
    public MembersInfo? Info => CanViewMembers ? shownMembers?.Members : null;
    public MemberInfo? Editing { get; private set; }
    private (LedgerInvitationsInfo Value, MonetailApiClient Api, long Version)? invitations;
    public LedgerInvitationsInfo? Invitations => invitations is { } current &&
        IsCurrentInvitationAccess(current.Api, current.Version, Context.Token) ? current.Value : null;
    public LedgerInvitationDraft? InvitationDraft { get; private set; }
    public LedgerInvitationInfo? Cancelling { get; private set; }
    public ObservableCollection<ParticipantRow> Rows { get; } = [];
    public ObservableCollection<LedgerInvitationRow> InvitationRows { get; } = [];
    public ParticipantPersonChoice[] PersonChoices { get; private set; } = [];

    private sealed record MemberRead(MembersInfo Members, MonetailApiClient Api, long Version, string? Success);
    private MemberRead? pendingMembers;
    private MemberRead? shownMembers;
    private PeopleInfo? shownPeople;
    private bool memberAuthentication;
    private bool forcePeopleRead;
    private long memberVisit;
    public bool ShowMembersRetry { get; private set; }
    public bool CanViewMembers => shownMembers is { } shown && IsCurrentInvitationAccess(shown.Api, shown.Version, Context.Token);
    public bool CanUseMembers => CanViewMembers && !ShowMembersRetry && Context.CanOperate;

    private bool editorDenied;
    private readonly WriteCapacity memberCapacity = new();
    // 通常発行の本文は空オブジェクト、再発行は固定長の対象ID一つ。
    private bool? rejectedInvitationWithTarget;
    private enum EditorRefresh { None, Assignment, MissingPerson, MissingParticipant }
    private EditorRefresh editorRefresh;
    private enum InvitationReplay { None, Unknown, NotFound, ReplacementNotFound, EndedUnknown }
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
    [NotifyPropertyChangedFor(nameof(CanSave), nameof(CanSubmit))]
    public partial string Role { get; set; } = nameof(LedgerRole.Viewer);

    [ObservableProperty]
    public partial ParticipantPersonChoice? SelectedPerson { get; set; }

    partial void OnSelectedPersonChanged(ParticipantPersonChoice? value)
    {
        OnPropertyChanged(nameof(CanSave));
        OnPropertyChanged(nameof(CanSubmit));
    }

    [ObservableProperty]
    public partial string? EditorError { get; private set; }

    [ObservableProperty]
    public partial string? PersonError { get; private set; }

    [ObservableProperty]
    public partial string? ListError { get; private set; }

    private string? invitationReason;
    public string? InvitationNotice
    {
        get => InvitationResultUnknown
            ? "招待の発行結果を確認できませんでした。" + (invitationReason is null ? "" : " " + invitationReason)
            : invitationReason;
        private set => SetInvitationNotice(value);
    }
    public bool InvitationNoticeIsInformation { get; private set; }
    private void SetInvitationNotice(string? reason, bool information = false)
    {
        invitationReason = reason;
        InvitationNoticeIsInformation = information;
        OnPropertyChanged(nameof(InvitationNotice));
        OnPropertyChanged(nameof(InvitationNoticeIsInformation));
    }
    // 要求が終了していても、終了を伝える一覧取得中・画面遷移中はその理由だけを渡す。
    internal string? InvitationNoticeOnAccessLoss => InvitationResultUnknown ? ManagementContext.LostCreationReplayPermission :
        invitationReplay == InvitationReplay.EndedUnknown ? invitationRefreshNotice ?? invitationReason : null;

    [ObservableProperty]
    public partial string? CancelError { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SelectedMember))]
    public partial ParticipantRow? SelectedParticipant { get; set; }
    public MemberInfo? SelectedMember => SelectedParticipant?.Member;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanReissueSelected), nameof(SelectedInvitationInfo))]
    public partial LedgerInvitationRow? SelectedInvitation { get; set; }

    public LedgerInvitationInfo? SelectedInvitationInfo => SelectedInvitation?.Invitation;
    public bool CanReissueSelected => !HasInvitationDraft && CanSendInvitation(replacement: true) && CanCancel(SelectedInvitation?.Invitation);
    public event Func<string, Func<bool>, Task>? IssuedUrlRequested;
    public event Func<Task>? EditorRequested;
    public ParticipantsManagementViewModel(ManagementContext context)
    {
        Context = context;
        context.PropertyChanged += ContextChanged;
    }

    public bool CanManage => !Context.IsDisposed && Context.Permissions?.CurrentRole == LedgerRole.Admin;
    public bool HasEditor => Editing is not null;
    public bool IsConflicted { get; private set; }
    public bool CanReloadConflict => IsConflicted && !editorDenied && CanManage && Context.CanOperate;
    public bool IsSelf => Editing?.AccountId == Context.AccountId;
    public bool RecoveryReadOnly => Context.Permissions is null || editorDenied || IsConflicted || editorRefresh == EditorRefresh.MissingParticipant;
    public bool CanSubmit => CanSave || Context.CanRetryPermissionCheck || CanRetryEditorRead;
    public bool CanRetryEditorRead => editorRefresh != EditorRefresh.None && HasEditor && !editorDenied && CanManage && Context.CanOperate;
    public bool CanSubmitCancellation => CanCancelInvitation || Cancelling is not null && Context.CanRetryPermissionCheck;
    public bool CanSave => Context.CanOperate && CanManage && !editorDenied && !IsConflicted && editorRefresh == EditorRefresh.None && HasEditor &&
        (IsExcluding || SelectedPerson is { IsSelectable: true } && (!memberCapacity.HasRejection ||
            Editing is { } edit && Enum.TryParse<LedgerRole>(Role, out var role) &&
            memberCapacity.Allows(BusinessWriteSize.Member(edit, role, SelectedPerson.PersonId, Context.AccountId))));
    public bool CanCancelInvitation => Context.CanOperate && CanManage && !InvitationsRefreshFailed && Cancelling is not null;
    public bool CanRestoreAuthentication => memberAuthentication || HasEditor && !IsExcluding || IsInvitations && (InvitationDraft is not null || invitationRefreshNotice is not null);
    public bool HasInvitationDraft => InvitationDraft is not null;
    private bool InvitationResultUnknown => invitationReplay is InvitationReplay.Unknown or InvitationReplay.NotFound;
    public bool RequiresInvitationLeaveConfirmation => IsInvitations && InvitationResultUnknown;
    public bool InvitationReplayNotFound => IsInvitations && invitationReplay is (InvitationReplay.NotFound or InvitationReplay.ReplacementNotFound);
    public bool InvitationsRefreshFailed { get; private set; }
    public bool NeedsInvitationPermissionCheck => IsInvitations && (InvitationDraft is not null || InvitationsRefreshFailed) && Context.Permissions is null;
    public bool ShowInvitationsRetry => InvitationsRefreshFailed || InvitationReplayNotFound || NeedsInvitationPermissionCheck;
    private bool CanRetryInvitations => ShowInvitationsRetry && (CanOperate() || Context.CanRetryPermissionCheck);
    public string IssueText => HasInvitationDraft ? "再試行" : "新しい招待リンクを発行";
    public bool EmptyInvitations => !InvitationsRefreshFailed && InvitationRows.Count == 0;
    public string Title => IsExcluding ? "参加者の除外" : "参加者の編集";
    public string PrimaryText => Context.Permissions is null || editorRefresh != EditorRefresh.None ? "再試行" : IsExcluding ? "除外する" : "保存";
    public string Name => Editing is { } edit ? edit.DisplayName : "";
    public string OwnRole => $"家計簿内の役割：{ParticipantRow.RoleName(Editing?.Role ?? LedgerRole.Viewer)}（本人の役割は変更できません）";
    public string ExcludeNotice => $"「{Name}」をこの家計簿から除外しますか。アカウント・人物・過去の記録は削除しません。";
    public string CancelPrimaryText => Context.Permissions is null ? "再試行" : "取消する";
    public string CancelTarget => Cancelling is { } invitation ? $"有効期限が{invitation.ExpiresAtUtc.ToLocalTime():yyyy/MM/dd HH:mm}の招待リンクを取り消しますか。既に参加した人は除外されません。" : "";

    private bool CanOperate() => Context.CanOperate && CanManage && !HasEditor && Cancelling is null;
    private bool CanEdit(MemberInfo? row) => row is not null && CanUseMembers && Info?.Members.Contains(row) == true && CanOperate();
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
        pendingMembers = null;
        memberVisit++;
        return LoadMembersAsync(token);
    }

    [RelayCommand(CanExecute = nameof(CanRetryMembers))]
    private Task RetryMembersAsync() => LoadMembersAsync(readToken);

    private bool CanRetryMembers() => ShowMembersRetry && (CanOperate() || Context.CanRetryPermissionCheck);

    private Task LoadMembersAsync(CancellationToken token)
    {
        var api = Context.Api;
        var visit = memberVisit;
        return Context.ReadAsync(async () =>
        {
            if (!IsCurrentVisit() || api.AdminAccessVersion(Context.LedgerId) is not long version)
                return;
            try
            {
                if (pendingMembers is not { } pending || pending.Api != api || pending.Version != version)
                {
                    var members = await api.ListMembersAsync(Context.LedgerId, Context.AccountId, token);
                    if (!IsCurrentVisit() || !IsCurrentInvitationAccess(api, version, token))
                        return;
                    BeginMembers(members, api, version, null);
                }
                await CompleteMembersAsync(pendingMembers!, token);
            }
            catch (ParticipantRequestException error)
            {
                if (IsCurrentVisit())
                    FailMembers(Message(error));
            }
        }, token, message =>
        {
            if (IsCurrentVisit())
                FailMembers(message);
        });

        bool IsCurrentVisit() => visit == memberVisit && !token.IsCancellationRequested && !Context.IsDisposed &&
            ReferenceEquals(api, Context.Api);
    }

    private void BeginMembers(MembersInfo members, MonetailApiClient api, long version, string? success)
    {
        pendingMembers = new(members, api, version, success);
        forcePeopleRead = false;
    }

    private async Task CompleteMembersAsync(MemberRead pending, CancellationToken token)
    {
        bool Current() => ReferenceEquals(pendingMembers, pending) && IsCurrentInvitationAccess(pending.Api, pending.Version, token);
        if (!Current())
            return;
        try
        {
            var people = forcePeopleRead
                ? await pending.Api.ListPeopleAsync(Context.LedgerId, token)
                : await pending.Api.GetPeopleAsync(Context.LedgerId, token);
            if (!Current())
                return;
            if (!forcePeopleRead && MissingAssignedPerson(pending.Members, people))
            {
                forcePeopleRead = true;
                people = await pending.Api.ListPeopleAsync(Context.LedgerId, token);
            }
            if (Current())
            {
                Apply(pending.Members, people);
                pendingMembers = null;
                memberAuthentication = false;
            }
        }
        catch (Exception error) when (error is AuthenticationContextChangedException or AuthenticationRejectedException)
        {
            if (ReferenceEquals(pendingMembers, pending) && !token.IsCancellationRequested && ReferenceEquals(Context.Api, pending.Api))
            {
                memberAuthentication = true;
                FailMembers("人物情報を取得するには再ログインしてください。");
            }
            throw;
        }
        catch (Exception error) when (error is ApiConnectionException or PeopleRequestException)
        {
            if (ReferenceEquals(pendingMembers, pending) && !token.IsCancellationRequested && ReferenceEquals(Context.Api, pending.Api))
                FailMembers("人物情報を取得できませんでした。再試行してください。");
        }
    }

    private static bool MissingAssignedPerson(MembersInfo members, PeopleInfo people)
    {
        var ids = people.People.Select(person => person.PersonId).ToHashSet();
        return members.Members.Any(member => member.PersonId is Guid id && !ids.Contains(id));
    }

    private void FailMembers(string message)
    {
        ApplyConfirmedPermissionLoss();
        ShowMembersRetry = CanManage || Context.Permissions is null;
        ListError = pendingMembers?.Success is { } success ? $"{success} {message}" : message;
        NotifyState();
    }

    public void Apply(MembersInfo info, PeopleInfo people)
    {
        if (Context.IsDisposed || Context.Api.AdminAccessVersion(Context.LedgerId) is not long version)
            return;
        // 人物だけの再取得は参加者行を新しくしない。
        var previous = ReferenceEquals(shownMembers?.Members, info) ? Rows.ToArray() : null;
        var selectedId = SelectedMember?.AccountId;
        shownMembers = new(info, Context.Api, version, null);
        shownPeople = people;
        Rows.Clear();
        var names = people.People.ToDictionary(person => person.PersonId, person => person.Name);
        foreach (var member in info.Members)
        {
            var needsReload = previous?[Rows.Count].NeedsReload == true;
            Rows.Add(new(member, member.AccountId == Context.AccountId,
                member.PersonId is Guid id ? names.GetValueOrDefault(id, "取得できない人物") : "未設定")
                { NeedsReload = needsReload });
        }
        SelectedParticipant = Rows.FirstOrDefault(row => row.Member.AccountId == selectedId);
        ListError = null;
        ShowMembersRetry = false;
        NotifyState();
    }

    [RelayCommand(CanExecute = nameof(CanEdit))]
    private Task EditAsync(MemberInfo? member) => OpenEditorAsync(member!, false);

    [RelayCommand(CanExecute = nameof(CanExclude))]
    private Task ExcludeAsync(MemberInfo? member) => OpenEditorAsync(member!, true);

    private Task OpenEditorAsync(MemberInfo edit, bool excluding)
    {
        InitializeEditor(edit, excluding, Rows.Any(row => row.Member == edit && row.NeedsReload));
        return EditorRequested?.Invoke() ?? Task.CompletedTask;
    }

    private void InitializeEditor(MemberInfo edit, bool excluding, bool needsReload = false)
    {
        // 同じ一覧行を閉じて開き直した場合も、旧ダイアログへの遅着を識別する。
        memberCapacity.Reset();
        Editing = edit with { };
        IsConflicted = needsReload;
        IsExcluding = excluding;
        editorDenied = false;
        editorRefresh = EditorRefresh.None;
        EditorError = PersonError = null;
        Role = edit.Role.ToString();
        if (!excluding)
            FillPersonChoices(edit, edit.PersonId);
        NotifyState();
    }

    private void FillPersonChoices(MemberInfo edit, Guid? selected)
    {
        var assigned = Info!.Members.Where(member => member.AccountId != edit.AccountId && member.PersonId.HasValue)
            .Select(member => member.PersonId).ToHashSet();
        var choices = new List<ParticipantPersonChoice> { new(null, "未設定", true) };
        foreach (var person in shownPeople!.People)
            choices.Add(new(person.PersonId, person.Name, !assigned.Contains(person.PersonId)));
        if (selected is Guid id && !choices.Any(person => person.PersonId == id))
            choices.Add(new(id, "取得できない人物", false));
        PersonChoices = choices.ToArray();
        OnPropertyChanged(nameof(PersonChoices));
        SelectedPerson = PersonChoices.Single(person => person.PersonId == selected);
    }

    private bool IsCurrentEditor(MonetailApiClient api, CancellationToken token, MemberInfo edit) =>
        !Context.IsDisposed && !Context.IsSuspended && !token.IsCancellationRequested &&
        ReferenceEquals(api, Context.Api) && ReferenceEquals(edit, Editing);

    private bool IsCurrentEditorAccess(MonetailApiClient api, long version, CancellationToken token, MemberInfo edit) =>
        IsCurrentEditor(api, token, edit) && CanManage && api.AdminAccessVersion(Context.LedgerId) == version && !editorDenied;

    public async Task<bool> SaveEditorAsync()
    {
        if (!CanSave || Editing is not { } edit || !IsExcluding && (Role is not (nameof(LedgerRole.Admin) or nameof(LedgerRole.Editor) or nameof(LedgerRole.Viewer)) || SelectedPerson is not { IsSelectable: true }))
            return false;
        var api = Context.Api;
        var token = Context.Token;
        if (api.AdminAccessVersion(Context.LedgerId) is not long version)
            return false;
        var role = IsExcluding || IsSelf ? edit.Role : Enum.Parse<LedgerRole>(Role);
        var personIdToSave = SelectedPerson?.PersonId;
        var saved = false;
        EditorError = PersonError = null;
        await Context.RunAsync(async () =>
        {
            try
            {
                var (result, authentication) = IsExcluding
                    ? (await api.ExcludeMemberAsync(Context.LedgerId, edit, Context.AccountId, token, OnNotFound), (Exception?)null)
                    : await api.UpdateMemberAsync(Context.LedgerId, edit, role, personIdToSave, Context.AccountId, token, OnNotFound);
                saved = IsCurrentEditor(api, token, edit);
                if (!saved)
                    return;
                SelectedParticipant = null;
                var success = IsExcluding ? "除外しました。" : "保存しました。";
                CloseEditor();
                if (IsCurrentInvitationAccess(api, version, token))
                {
                    BeginMembers(result, api, version, success);
                    await CompleteMembersAsync(pendingMembers!, token);
                }
                else if (Context.Permissions is null)
                {
                    BeginMembers(result, api, version, success);
                    if (authentication is not null && !editorDenied)
                    {
                        memberAuthentication = true;
                        FailMembers("権限を確認するには再ログインしてください。");
                        System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(authentication);
                    }
                    FailMembers(ManagementContext.PermissionCheckFailure);
                }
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
                if (error.Code == "revision_conflict")
                {
                    if (IsCurrentEditorAccess(api, version, token, edit))
                    {
                        IsConflicted = true;
                        if (Rows.FirstOrDefault(row => row.Member == edit) is { } shown)
                            shown.NeedsReload = true;
                    }
                    else if (CanManage && ReferenceEquals(edit, Editing))
                        EditorError = "応答を確認できませんでした。入力は保持しています。";
                }
                else
                {
                    ApplyConfirmedPermissionLoss();
                    if (error.StatusCode == HttpStatusCode.NotFound && editorRefresh == EditorRefresh.MissingParticipant &&
                        IsCurrentEditorAccess(api, version, token, edit))
                    {
                        await RefreshEditorChoicesAsync(api, version, token, edit, reload: false);
                    }
                    else if (error.Code == "person_already_assigned" && IsCurrentEditorAccess(api, version, token, edit))
                    {
                        PersonError = "この人物は別の参加者に設定されています。人物を選び直してください。";
                        editorRefresh = EditorRefresh.Assignment;
                        await RefreshEditorChoicesAsync(api, version, token, edit, reload: false);
                    }
                    else if (!IsExcluding && error is { Code: "invalid_input", Field: "personId" } &&
                        SelectedPerson?.PersonId is Guid personId && personId != Guid.Empty && IsCurrentEditorAccess(api, version, token, edit))
                    {
                        PersonError = "この人物は存在しません。人物を選び直してください。";
                        editorRefresh = EditorRefresh.MissingPerson;
                        await RefreshEditorChoicesAsync(api, version, token, edit, reload: false);
                    }
                    else
                    {
                        editorDenied |= error.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.NotFound;
                        if (!IsExcluding && error.StatusCode == HttpStatusCode.RequestEntityTooLarge)
                            memberCapacity.Reject(BusinessWriteSize.Member(edit, role, personIdToSave, Context.AccountId));
                        EditorError = Message(error);
                    }
                }

                NotifyState();
            }
        }, message =>
        {
            if (IsCurrentEditor(api, token, edit))
                EditorError = message;
        });
        return saved;

        // 後続の権限確認GETが失敗・401でも、対象を確認する前に書込を再開しない。
        void OnNotFound()
        {
            if (!IsCurrentEditorAccess(api, version, token, edit))
                return;
            editorRefresh = EditorRefresh.MissingParticipant;
            ShowMembersRetry = true;
            pendingMembers = null;
            ListError = "対象を確認できませんでした。参加者一覧を再取得してください。";
            NotifyState();
        }
    }

    [RelayCommand(CanExecute = nameof(CanReloadConflict))]
    private async Task ReloadConflictAsync()
    {
        if (!CanReloadConflict || Editing is not { } edit)
            return;
        var api = Context.Api;
        var token = Context.Token;
        if (api.AdminAccessVersion(Context.LedgerId) is long version)
            await Context.RunAsync(() => RefreshEditorChoicesAsync(api, version, token, edit, reload: true),
                message =>
                {
                    if (IsCurrentEditor(api, token, edit))
                        EditorError = message;
                });
    }

    public Task RetryEditorReadAsync()
    {
        var api = Context.Api;
        var token = Context.Token;
        return CanRetryEditorRead && Editing is { } edit && api.AdminAccessVersion(Context.LedgerId) is long version
            ? Context.RunAsync(() => RefreshEditorChoicesAsync(api, version, token, edit, reload: false),
                message =>
                {
                    if (IsCurrentEditor(api, token, edit))
                        EditorError = message;
                })
            : Task.CompletedTask;
    }

    private async Task RefreshEditorChoicesAsync(MonetailApiClient api, long version, CancellationToken token, MemberInfo edit, bool reload)
    {
        try
        {
            if (!reload && editorRefresh == EditorRefresh.MissingPerson)
            {
                var people = await api.ListPeopleAsync(Context.LedgerId, token);
                if (!IsCurrentEditorAccess(api, version, token, edit))
                    return;

                Apply(Info!, people);
                FillPersonChoices(edit, SelectedPerson?.PersonId);
                editorRefresh = EditorRefresh.None;
                EditorError = null;
                NotifyState();
                return;
            }
            var checkingTarget = editorRefresh == EditorRefresh.MissingParticipant;
            var members = checkingTarget && pendingMembers is { } pending && pending.Api == api && pending.Version == version
                ? pending.Members
                : await api.ListMembersAsync(Context.LedgerId, Context.AccountId, token);
            if (!IsCurrentEditorAccess(api, version, token, edit))
                return;
            var target = members.Members.SingleOrDefault(row => row.AccountId == edit.AccountId);
            var peopleForChoices = shownPeople!;
            if (reload || MissingAssignedPerson(members, peopleForChoices))
            {
                if (checkingTarget)
                {
                    BeginMembers(members, api, version, null);
                    forcePeopleRead = true;
                }
                peopleForChoices = await api.ListPeopleAsync(Context.LedgerId, token);
                if (!IsCurrentEditorAccess(api, version, token, edit))
                    return;
            }
            if (checkingTarget)
                pendingMembers = null;
            Apply(members, peopleForChoices);
            if (reload)
            {
                if (target is null)
                {
                    CloseEditor();
                    ListError = "この参加者は除外されています。";
                }
                else
                {
                    InitializeEditor(target, IsExcluding);
                }
                return;
            }
            if (target is null)
            {
                editorDenied = true;
                editorRefresh = EditorRefresh.None;
                EditorError = "この参加者は除外されています。未保存の入力は残しています。";
                if (checkingTarget)
                    ListError = "この参加者は除外されています。";
                NotifyState();
                return;
            }

            if (!IsExcluding)
                FillPersonChoices(edit, SelectedPerson?.PersonId);
            editorRefresh = EditorRefresh.None;
            EditorError = checkingTarget ? "現在の参加者一覧を取得しました。内容を確認してください。" : null;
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
        IsConflicted = false;
        editorRefresh = EditorRefresh.None;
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
        HttpStatusCode.RequestEntityTooLarge => WriteCapacity.Reduce,
        HttpStatusCode.UnsupportedMediaType => WriteCapacity.Format,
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
        if (Context.Permissions is null)
            FailMembers(ManagementContext.PermissionCheckFailure);
    }

    private void LeaveInvitations()
    {
        invitationVisit++;
        rejectedInvitationWithTarget = null;
        SelectedInvitation = null;
        invitations = null;
        InvitationRows.Clear();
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
    private async Task RetryInvitationsAsync()
    {
        if (NeedsInvitationPermissionCheck && !InvitationReplayNotFound && !InvitationsRefreshFailed)
        {
            var draft = InvitationDraft;
            await Context.RetryPermissionCheckAsync(message =>
            {
                if (ReferenceEquals(InvitationDraft, draft)) InvitationNotice = message;
            });
            if (Context.CanOperate && CanManage && ReferenceEquals(InvitationDraft, draft))
                InvitationNotice = "元の要求を保持しています。";
            NotifyState();
            return;
        }
        await LoadInvitationsAsync(readToken);
    }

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
        var knownRejection = invitationReplay == InvitationReplay.ReplacementNotFound;
        ClearInvitationDraft();
        SelectedInvitation = null;
        InvitationNotice = knownRejection ? "再発行対象の招待を確認できませんでした。" :
            reason + " 元の発行結果は未確認です。再試行を終了しました。";
        if (refresh)
        {
            if (!knownRejection)
                invitationReplay = InvitationReplay.EndedUnknown;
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
                if (invitationReplay == InvitationReplay.EndedUnknown)
                    invitationReplay = InvitationReplay.None;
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
        SelectedInvitation = null;
        invitations = (info, api, version);
        InvitationsRefreshFailed = false;
        RenderInvitations();
        return true;
    }

    private void RenderInvitations()
    {
        var previous = SelectedInvitation?.Invitation.InvitationId;
        InvitationRows.Clear();
        foreach (var invitation in (Invitations?.Invitations ?? []).OrderByDescending(i => i.CreatedAtUtc).ThenBy(i => i.InvitationId))
            InvitationRows.Add(new(invitation));
        SelectedInvitation = InvitationRows.FirstOrDefault(row => row.Invitation.InvitationId == previous);
        NotifyState();
    }

    private bool CanSendInvitation(bool replacement) => rejectedInvitationWithTarget is null ||
        rejectedInvitationWithTarget == true && !replacement;

    private bool CanIssue() => !ShowInvitationsRetry && CanOperate() &&
        CanSendInvitation(InvitationDraft?.ReplaceInvitationId.HasValue == true);

    [RelayCommand(CanExecute = nameof(CanIssue))]
    private Task IssueAsync() => SubmitInvitationAsync(null);

    public Task ReissueAsync(LedgerInvitationInfo target) =>
        CanReissueSelected && SelectedInvitation?.Invitation == target
            ? SubmitInvitationAsync(target.InvitationId) : Task.CompletedTask;

    private async Task SubmitInvitationAsync(Guid? replacement)
    {
        var api = Context.Api;
        var token = Context.Token;
        if (!CanIssue() || !CanSendInvitation((InvitationDraft?.ReplaceInvitationId ?? replacement).HasValue) || api.AdminAccessVersion(Context.LedgerId) is not long version)
            return;
        if (InvitationDraft is null)
            invitationReplay = InvitationReplay.None;
        var draft = InvitationDraft ??= new(replacement);
        var replay = InvitationResultUnknown;
        string? issuedUrl = null;
        var visit = invitationVisit;
        NotifyState();
        await Context.RunAsync(async () =>
        {
            try
            {
                var result = await api.CreateInvitationAsync(Context.LedgerId, draft, token, () =>
                {
                    if (ReferenceEquals(api, Context.Api) && ReferenceEquals(InvitationDraft, draft))
                    {
                        if (replay)
                            invitationReplay = InvitationReplay.NotFound;
                        else if (draft.ReplaceInvitationId is not null)
                            invitationReplay = InvitationReplay.ReplacementNotFound;
                    }
                }, replay: replay);
                if (!ReferenceEquals(api, Context.Api) || !ReferenceEquals(InvitationDraft, draft) || visit != invitationVisit)
                    return;
                ClearInvitationDraft();
                if (ApplyInvitations(new(result.Invitations), api, version, token))
                {
                    issuedUrl = result.Url;
                    SetInvitationNotice(issuedUrl is null
                        ? "招待リンクを取得できませんでした。必要に応じて再発行してください。"
                        : "招待リンクを発行しました。", information: true);
                }
            }
            catch (AuthenticationContextChangedException)
            {
                if (invitationReplay == InvitationReplay.None && ReferenceEquals(InvitationDraft, draft))
                    invitationReplay = InvitationReplay.Unknown;
                throw;
            }
            catch (ApiConnectionException)
            {
                if (!ReferenceEquals(InvitationDraft, draft))
                    return;
                invitationReplay = InvitationReplay.Unknown;
                InvitationNotice = "同じ要求で再試行してください。";
            }
            catch (ParticipantRequestException error)
            {
                ApplyConfirmedPermissionLoss();
                if (!ReferenceEquals(InvitationDraft, draft))
                    return;

                if (invitationReplay == InvitationReplay.ReplacementNotFound)
                {
                    if (Context.Permissions is null)
                        InvitationNotice = ManagementContext.PermissionCheckFailure;
                    else
                        await EndInvitationReplayAsync(MissingInvitation, refresh: true, token);
                    return;
                }
                if (error.StatusCode == HttpStatusCode.RequestEntityTooLarge)
                {
                    rejectedInvitationWithTarget = draft.ReplaceInvitationId.HasValue;
                    if (!InvitationResultUnknown)
                        ClearInvitationDraft();
                    InvitationNotice = "送信データ量が上限を超えています。この招待要求は再送できません。" +
                        (InvitationResultUnknown ? " 元の要求を保持しています。" : "");
                    return;
                }
                if (!InvitationResultUnknown)
                {
                    ClearInvitationDraft();
                    InvitationNotice = Context.Permissions is null ? ManagementContext.PermissionCheckFailure :
                        error.Code == "request_conflict"
                            ? "この招待発行の要求を終了しました。続ける場合は新しい招待リンクを発行してください。"
                            : Message(error);
                    if (draft.ReplaceInvitationId is not null && CanManage &&
                        error.StatusCode is HttpStatusCode.Conflict or HttpStatusCode.NotFound)
                    {
                        invitationRefreshNotice = InvitationNotice;
                        InvitationsRefreshFailed = true;
                        SelectedInvitation = null;
                        await RefreshInvitationsAsync(token);
                    }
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
        bool CanShowUrl() => IsInvitations && visit == invitationVisit && !Context.IsSuspended &&
            CanManage && IsCurrentInvitationAccess(api, version, token);
        if (issuedUrl is not null && CanShowUrl() && IssuedUrlRequested is { } show)
            await show(issuedUrl, CanShowUrl);
    }

    public void Copied(bool success) => SetInvitationNotice(success ? "招待リンクをコピーしました。送付先を限定してください。" :
        "コピーできませんでした。クリップボードへのアクセスを確認してください。", information: success);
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
        var visit = invitationVisit;
        var closeDialog = false;
        bool CurrentVisit() => visit == invitationVisit && ReferenceEquals(api, Context.Api) &&
            !Context.IsDisposed && !token.IsCancellationRequested;

        await Context.RunAsync(async () =>
        {
            try
            {
                var result = await api.CancelLedgerInvitationAsync(Context.LedgerId, invitation.InvitationId, token, () =>
                {
                    // 正常404は権限確認GETより先に確定する。そのGET中に401になっても取消を復元しない。
                    if (!CurrentVisit() || Cancelling != invitation || !IsCurrentInvitationAccess(api, version, token))
                        return;
                    closeDialog = true;
                    Cancelling = null;
                    SelectedInvitation = null;
                    invitationRefreshNotice = "取消対象の招待を確認できませんでした。";
                    InvitationsRefreshFailed = true;
                    NotifyState();
                });
                if (CurrentVisit() && Cancelling == invitation)
                    closeDialog = ApplyInvitations(result, api, version, token);
            }
            catch (OperationCanceledException) when (closeDialog && CurrentVisit() && Context.Permissions is { CurrentRole: null })
            {
                // 権限確認GETで参加解除を確定し、操作前の家計簿世代が無効になった。
                DropAdminData();
            }
            catch (ParticipantRequestException error)
            {
                if (!CurrentVisit())
                    return;
                ApplyConfirmedPermissionLoss();
                if (error.StatusCode == HttpStatusCode.NotFound)
                {
                    if (closeDialog && invitationRefreshNotice is not null)
                    {
                        if (CanManage)
                            await RefreshInvitationsAsync(token);
                        else if (Context.Permissions is null)
                            ReportInvitationRefreshFailure(ManagementContext.PermissionCheckFailure);
                    }
                    return;
                }
                if (Cancelling == invitation)
                    CancelError = Context.Permissions is null ? ManagementContext.PermissionCheckFailure : Message(error);
            }
        }, message =>
        {
            if (CurrentVisit() && Cancelling == invitation)
                CancelError = message;
        });
        return closeDialog;
    }

    public async Task RetryPermissionCheckAsync(bool cancelling = false)
    {
        var edit = Editing;
        var api = Context.Api;
        await Context.RetryPermissionCheckAsync(message =>
        {
            if (cancelling)
                CancelError = message;
            else
                EditorError = message;
        });
        if (!cancelling && edit is not null && IsCurrentEditor(api, Context.Token, edit) &&
            editorRefresh == EditorRefresh.MissingParticipant && CanRetryEditorRead)
            await RetryEditorReadAsync();
    }

    public void CloseCancellation()
    {
        Cancelling = null;
        CancelError = null;
        NotifyState();
    }

    public void ClearListError() => ListError = null;
    private void InvalidateMemberList()
    {
        memberVisit++;
        pendingMembers = null;
        shownMembers = null;
        shownPeople = null;
        memberAuthentication = ShowMembersRetry = false;
        SelectedParticipant = null;
        Rows.Clear();
    }

    public void Leave()
    {
        InvalidateMemberList();
        CloseEditor();
        CloseCancellation();
        LeaveInvitations();
    }

    public void DropAdminData()
    {
        var notice = InvitationNoticeOnAccessLoss;
        editorDenied = true;
        editorRefresh = EditorRefresh.None;
        InvalidateMemberList();
        invitations = null;
        InvitationsRefreshFailed = false;
        invitationRefreshNotice = null;
        if (Cancelling is not null)
            CancelError = "現在の権限では招待を取り消せません。";
        Cancelling = null;
        SelectedInvitation = null;
        InvitationRows.Clear();
        if (notice is not null)
        {
            ClearInvitationDraft();
            invitationReplay = InvitationReplay.EndedUnknown;
            InvitationNotice = notice;
        }
        else if (InvitationDraft is not null)
        {
            ClearInvitationDraft();
            InvitationNotice = null;
        }
        if (HasEditor)
        {
            // 選び直せない古い対応候補を解放し、表示する入力だけ残す。
            PersonChoices = SelectedPerson is { } selected ? [selected] : [];
            OnPropertyChanged(nameof(PersonChoices));
            EditorError = "現在の権限では保存できません。未保存の入力は残しています。";
        }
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

        if (memberAuthentication && pendingMembers is { } pending)
        {
            // Window が同じ本人・接続先・家計簿の Admin を確認した復帰だけで引き継ぐ。
            if (Context.Api.AdminAccessVersion(Context.LedgerId) is not long version)
                throw new ApiConnectionException();
            pendingMembers = pending with { Api = Context.Api, Version = version };
            memberAuthentication = false;
            await CompleteMembersAsync(pendingMembers, token);
        }
        else if (Editing is { } edit && Context.Api.AdminAccessVersion(Context.LedgerId) is long currentVersion)
        {
            var api = Context.Api;
            try
            {
                var members = await api.ListMembersAsync(Context.LedgerId, Context.AccountId, token);
                if (!IsCurrentInvitationAccess(api, currentVersion, token) || !ReferenceEquals(Editing, edit))
                    return;
                var people = await api.ListPeopleAsync(Context.LedgerId, token);
                if (!IsCurrentInvitationAccess(api, currentVersion, token) || !ReferenceEquals(Editing, edit))
                    return;
                if (editorRefresh == EditorRefresh.MissingParticipant)
                {
                    pendingMembers = null;
                    editorRefresh = EditorRefresh.None;
                }
                Apply(members, people);
                FillPersonChoices(edit, SelectedPerson?.PersonId);
                if (!members.Members.Any(row => row.AccountId == edit.AccountId))
                {
                    editorDenied = true;
                    EditorError = "この参加者は除外されています。未保存の入力は残しています。";
                }
                else if (IsConflicted)
                    EditorError = null;
                else if (!editorDenied)
                    EditorError = "未保存の入力と元の更新版を復元しました。内容を確認して保存してください。";
            }
            catch (DefiniteApiResponseException) when (Context.Permissions is { CurrentRole: LedgerRole.Editor or LedgerRole.Viewer })
            {
                DropAdminData();
            }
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
            nameof(ShowMembersRetry),
            nameof(CanViewMembers),
            nameof(CanUseMembers),
            nameof(CanManage),
            nameof(HasEditor),
            nameof(IsConflicted),
            nameof(CanReloadConflict),
            nameof(IsSelf),
            nameof(CanSave),
            nameof(CanSubmit),
            nameof(CanRetryEditorRead),
            nameof(CanSubmitCancellation),
            nameof(CancelPrimaryText),
            nameof(RecoveryReadOnly),
            nameof(CanCancelInvitation),
            nameof(CanReissueSelected),
            nameof(CanRestoreAuthentication),
            nameof(HasInvitationDraft), nameof(IssueText), nameof(InvitationReplayNotFound), nameof(InvitationNotice), nameof(NeedsInvitationPermissionCheck),
            nameof(InvitationsRefreshFailed), nameof(ShowInvitationsRetry),
            nameof(EmptyInvitations),
            nameof(Title),
            nameof(PrimaryText),
            nameof(Name),
            nameof(OwnRole),
            nameof(ExcludeNotice),
            nameof(CancelTarget)
        }

        )
            OnPropertyChanged(property);
        ReloadConflictCommand.NotifyCanExecuteChanged();
        RetryMembersCommand.NotifyCanExecuteChanged();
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
        invitationVisit++;
        IssuedUrlRequested = null;
        EditorRequested = null;
    }
}
