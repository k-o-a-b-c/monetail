using Monetail.Domain.Ledgers;
using Monetail.Windows.Client.Ledgers;
using Monetail.Windows.Authentication;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace Monetail.Windows.Client.Transport;

public sealed record MemberInfo(Guid AccountId, string DisplayName, LedgerRole Role, Guid? PersonId,
    string? PersonName, int? PersonDisplayOrder, DateTimeOffset JoinedAtUtc, Guid Revision);
public sealed record MemberConflictInfo(Guid AccountId, string DisplayName, LedgerRole Role, Guid? PersonId, Guid Revision);
public sealed record MembersInfo(MemberInfo[] Members, Guid CurrentAccountId, LedgerRole CurrentRole);
public sealed record MemberPersonCandidate(Guid PersonId, string Name, bool IsSelectable);
public sealed record MemberEditInfo(MemberInfo Member, MemberPersonCandidate[] PersonCandidates);

/// <summary>参加者・家計簿招待の業務拒否。サーバーの任意の本文や秘密URLを表示しない。</summary>
public sealed class ParticipantRequestException(HttpStatusCode status, string? code, string? field,
    MemberConflictInfo? latest = null, PeoplePermissions? permissions = null) : DefiniteApiResponseException("参加者・招待の操作を完了できませんでした。")
{
    public HttpStatusCode StatusCode { get; } = status;
    public string? Code { get; } = code;
    public string? Field { get; } = field;
    public MemberConflictInfo? Latest { get; } = latest;
    public PeoplePermissions? Permissions { get; } = permissions;
}

/// <summary>コピー時だけURLを使用し、通常の文字列化で秘密を出さない。</summary>
public sealed record LedgerInvitationInfo(Guid InvitationId, string Url, DateTimeOffset CreatedAtUtc, DateTimeOffset ExpiresAtUtc)
{
    public override string ToString() => $"Ledger invitation {InvitationId}";
}
public sealed record LedgerInvitationsInfo(LedgerInvitationInfo[] Invitations);

public sealed partial class MonetailApiClient
{
    public Task<MembersInfo> ListMembersAsync(Guid ledgerId, CancellationToken token = default) =>
        ExecuteMasterAsync(ledgerId, async (access, cancellation) =>
        {
            using var json = await SendParticipantAsync(HttpMethod.Get, MemberPath(ledgerId), access, null, cancellation);
            return ReadMembers(json.RootElement);
        }, null, token);

    public Task<MemberEditInfo> GetMemberEditAsync(Guid ledgerId, Guid accountId, CancellationToken token = default) =>
        ExecuteMasterAsync(ledgerId, async (access, cancellation) =>
        {
            using var json = await SendParticipantAsync(HttpMethod.Get, $"{MemberPath(ledgerId)}/{accountId:D}/edit", access, null, cancellation);
            var result = ReadMemberEdit(json.RootElement);
            if (result.Member.AccountId != accountId) throw new ApiConnectionException();
            return result;
        }, null, token);

    public Task<MembersInfo> UpdateMemberAsync(Guid ledgerId, MemberInfo member, LedgerRole role,
        Guid? personId, Guid currentAccountId, CancellationToken token = default) =>
        ExecuteMasterAsync(ledgerId, async (access, cancellation) =>
        {
            var isSelf = member.AccountId == currentAccountId;
            if (!Enum.IsDefined(role) || isSelf && role != member.Role) throw new ArgumentException("自分の役割は変更できません。");
            // 本人の人物対応変更には役割を含めない。
            using var json = await SendParticipantAsync(HttpMethod.Patch, $"{MemberPath(ledgerId)}/{member.AccountId:D}", access,
                isSelf ? new { member.Revision, personId } : (object)new { member.Revision, role = role.ToString(), personId }, cancellation, member: member, assignsPerson: personId.HasValue);
            return ReadMembers(json.RootElement);
        }, null, token, write: true, confirmPermissions: true);

    public Task<MembersInfo> ExcludeMemberAsync(Guid ledgerId, MemberInfo member, Guid currentAccountId,
        CancellationToken token = default)
    {
        if (member.AccountId == currentAccountId)
            throw new InvalidOperationException("自分は除外できません。");

        return ExecuteMasterAsync(ledgerId, async (access, cancellation) =>
        {
            using var json = await SendParticipantAsync(HttpMethod.Delete, $"{MemberPath(ledgerId)}/{member.AccountId:D}?revision={member.Revision:D}", access, null, cancellation, member: member);
            return ReadMembers(json.RootElement);
        }, null, token, write: true);
    }

    public Task<LedgerInvitationsInfo> ListInvitationsAsync(Guid ledgerId, CancellationToken token = default) =>
        ExecuteMasterAsync(ledgerId, async (access, cancellation) =>
        {
            using var json = await SendParticipantAsync(HttpMethod.Get, InvitationPath(ledgerId), access, null, cancellation);
            return ReadInvitations(json.RootElement);
        }, null, token);
    public Task<LedgerInvitationsInfo> CreateInvitationAsync(Guid ledgerId, LedgerInvitationDraft draft, CancellationToken token = default) =>
        CreateInvitationAsync(ledgerId, draft, token, null);

    public Task<LedgerInvitationsInfo> CreateInvitationAsync(Guid ledgerId, LedgerInvitationDraft draft, CancellationToken token, Action? onNotFound, bool replay = false) =>
        ExecuteMasterAsync(ledgerId, async (access, cancellation) =>
        {
            using var json = await SendParticipantAsync(HttpMethod.Post, InvitationPath(ledgerId), access, new { }, cancellation, idempotencyKey: draft.RequestId, invitationReplay: replay);
            if (!json.RootElement.TryGetProperty("invitation", out var created)) throw new ApiConnectionException();
            var issued = ReadInvitation(created);
            var result = ReadInvitations(json.RootElement);
            if (!result.Invitations.Any(row => row == issued)) throw new ApiConnectionException();
            return result;
        }, null, token, write: true, onPermissionDenial: error =>
        {
            // 後続の権限確認で認証が失効しても、確定済みの404を呼出元に残す。
            if (error is ParticipantRequestException { StatusCode: HttpStatusCode.NotFound })
                onNotFound?.Invoke();
        });
    public Task<LedgerInvitationsInfo> CancelLedgerInvitationAsync(Guid ledgerId, Guid id, CancellationToken token = default) =>
        ExecuteMasterAsync(ledgerId, async (access, cancellation) =>
        {
            using var json = await SendParticipantAsync(HttpMethod.Delete, $"{InvitationPath(ledgerId)}/{id:N}", access, null, cancellation);
            return ReadInvitations(json.RootElement);
        }, null, token, write: true);
    private static string MemberPath(Guid ledgerId) => $"ledgers/{ledgerId:N}/members";
    private static string InvitationPath(Guid ledgerId) => $"ledgers/{ledgerId:N}/invitations";
    private async Task<JsonDocument> SendParticipantAsync(HttpMethod method, string path, string access, object? input, CancellationToken token, Guid? idempotencyKey = null, MemberInfo? member = null, bool assignsPerson = false, bool invitationReplay = false)
    {
        using var body = input is null ? null : JsonContent.Create(input);
        return Parse(await SendAsync(method, path, access, token, body, ReadParticipantFailure,
            problemFailure: (status, code, field) => code == "person_already_assigned" && !assignsPerson
                ? new ApiConnectionException() : new ParticipantRequestException(status, code, field),
            idempotencyKey: idempotencyKey, invitationReplay: invitationReplay,
            master: member is null ? null : MasterResource.Members,
            revisionConflict: member is null ? null : latest =>
            {
                var value = ReadMemberConflict(latest);
                if (value.AccountId != member.AccountId || value.Revision == member.Revision)
                    throw new ApiConnectionException();
                return new ParticipantRequestException(HttpStatusCode.Conflict, "revision_conflict", null, value);
            }));
    }
    private static ParticipantRequestException ReadParticipantFailure(HttpStatusCode status, byte[] bytes)
    {
        if (status is HttpStatusCode.Forbidden or HttpStatusCode.NotFound or HttpStatusCode.TooManyRequests)
        {
            var error = ReadPeopleFailure(status, bytes);
            return new(status, error.Code, error.Field, permissions: error.Permissions);
        }
        using var json = Parse(bytes);
        var code = String(json.RootElement, "code");
        return new(status, code, String(json.RootElement, "field"));
    }

    private static MemberConflictInfo ReadMemberConflict(JsonElement row)
    {
        if (String(row, "displayName") is not { Length: > 0 and <= 100 } name || string.IsNullOrWhiteSpace(name) ||
            !TryReadEnum<LedgerRole>(String(row, "role"), out var role) || !row.TryGetProperty("personId", out var person))
            throw new ApiConnectionException();
        return new(ReadUuidProperty(row, "accountId"), name, role,
            person.ValueKind == JsonValueKind.Null ? null : ReadUuid(person), ReadUuidProperty(row, "revision"));
    }

    private static MembersInfo ReadMembers(JsonElement json)
    {
        if (!json.TryGetProperty("members", out var rows) || rows.ValueKind != JsonValueKind.Array ||
            !TryReadEnum<LedgerRole>(String(json, "currentRole"), out var currentRole)) throw new ApiConnectionException();
        // 順序はAPIの契約。クライアントで並べ替えない。
        var members = rows.EnumerateArray().Select(ReadMember).ToArray();
        var me = ReadUuidProperty(json, "currentAccountId");
        if (members.Select(row => row.AccountId).Distinct().Count() != members.Length ||
            !members.Any(row => row.AccountId == me && row.Role == currentRole)) throw new ApiConnectionException();
        return new(members, me, currentRole);
    }
    private static MemberInfo ReadMember(JsonElement json)
    {
        if (json.ValueKind != JsonValueKind.Object || !TryReadEnum<LedgerRole>(String(json, "role"), out var role) ||
            !json.TryGetProperty("personId", out var person) || !Date(json, "joinedAtUtc", out var joined)) throw new ApiConnectionException();
        Guid? personId = person.ValueKind == JsonValueKind.Null ? null : ReadUuid(person);
        var personName = String(json, "personName");
        int? order = null;
        if (!json.TryGetProperty("personDisplayOrder", out var position)) throw new ApiConnectionException();
        if (position.ValueKind != JsonValueKind.Null)
        {
            if (position.ValueKind != JsonValueKind.Number || !position.TryGetInt32(out var value) || value < 0) throw new ApiConnectionException();
            order = value;
        }
        if (personId is null && (personName is not null || order is not null) ||
            personId is not null && (string.IsNullOrWhiteSpace(personName) || order is null)) throw new ApiConnectionException();
        if (String(json, "displayName") is not { Length: > 0 } displayName) throw new ApiConnectionException();
        return new(ReadUuidProperty(json, "accountId"), displayName, role, personId,
            personName, order, joined, ReadUuidProperty(json, "revision"));
    }
    private static MemberEditInfo ReadMemberEdit(JsonElement json)
    {
        if (json.ValueKind != JsonValueKind.Object || !json.TryGetProperty("member", out var member) ||
            !json.TryGetProperty("personCandidates", out var rows) || rows.ValueKind != JsonValueKind.Array) throw new ApiConnectionException();
        var candidates = rows.EnumerateArray().Select(row =>
        {
            if (row.ValueKind != JsonValueKind.Object || String(row, "name") is not { Length: > 0 and <= 100 } name || !row.TryGetProperty("isSelectable", out var selectable) ||
                selectable.ValueKind is not (JsonValueKind.True or JsonValueKind.False)) throw new ApiConnectionException();
            return new MemberPersonCandidate(ReadUuidProperty(row, "personId"), name, selectable.GetBoolean());
        }).ToArray();
        if (candidates.Select(row => row.PersonId).Distinct().Count() != candidates.Length) throw new ApiConnectionException();
        return new(ReadMember(member), candidates);
    }
    private LedgerInvitationsInfo ReadInvitations(JsonElement json)
    {
        if (!json.TryGetProperty("invitations", out var rows) || rows.ValueKind != JsonValueKind.Array) throw new ApiConnectionException();
        var invitations = rows.EnumerateArray().Select(ReadInvitation).ToArray();
        if (invitations.Select(row => row.InvitationId).Distinct().Count() != invitations.Length) throw new ApiConnectionException();
        return new(invitations);
    }
    private LedgerInvitationInfo ReadInvitation(JsonElement json)
    {
        if (json.ValueKind != JsonValueKind.Object || !Uri.TryCreate(String(json, "url"), UriKind.Absolute, out var url) ||
            url.GetLeftPart(UriPartial.Authority) != Endpoint.BaseUri.GetLeftPart(UriPartial.Authority) ||
            url.AbsolutePath != "/ledger-invitation" || url.Query.Length != 0 || url.UserInfo.Length != 0 ||
            !url.Fragment.StartsWith("#token=", StringComparison.Ordinal) || url.Fragment.Length != 50 ||
            url.Fragment[7..].Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('-' or '_')) ||
            !Date(json, "createdAtUtc", out var created) || !Date(json, "expiresAtUtc", out var expires) || expires <= created)
            throw new ApiConnectionException();
        return new(ReadUuidProperty(json, "invitationId"), url.AbsoluteUri, created, expires);
    }
}
