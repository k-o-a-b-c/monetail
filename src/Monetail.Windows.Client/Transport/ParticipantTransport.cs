using Monetail.Domain.Ledgers;
using Monetail.Windows.Client.Ledgers;
using Monetail.Windows.Authentication;
using System.Net;
using System.Text.Json;

namespace Monetail.Windows.Client.Transport;

public sealed record MemberInfo(Guid AccountId, string DisplayName, LedgerRole Role, Guid? PersonId, Guid Revision);
public sealed record MembersInfo(MemberInfo[] Members);

/// <summary>参加者・家計簿招待の業務拒否。サーバーの任意の本文や秘密URLを表示しない。</summary>
public sealed class ParticipantRequestException(HttpStatusCode status, string? code, string? field) : DefiniteApiResponseException("参加者・招待の操作を完了できませんでした。")
{
    public HttpStatusCode StatusCode { get; } = status;
    public string? Code { get; } = code;
    public string? Field { get; } = field;
}

public sealed record LedgerInvitationInfo(Guid InvitationId, DateTimeOffset CreatedAtUtc, DateTimeOffset ExpiresAtUtc);
public sealed record LedgerInvitationsInfo(LedgerInvitationInfo[] Invitations);

/// <summary>初回成功時だけURLを持つ。一覧の行や通常の文字列化には含めない。</summary>
public sealed record LedgerInvitationIssueResult(LedgerInvitationInfo[] Invitations, Guid InvitationId, string? Url)
{
    public override string ToString() => $"Issued ledger invitation {InvitationId}";
}

public sealed partial class MonetailApiClient
{
    public Task<MembersInfo> ListMembersAsync(Guid ledgerId, Guid currentAccountId, CancellationToken token = default) =>
        ExecuteMasterAsync(ledgerId, async (access, cancellation) =>
        {
            var bytes = await SendParticipantAsync(HttpMethod.Get, MemberPath(ledgerId), access, null, cancellation, members: true);
            return ReadMembers(bytes, currentAccountId);
        }, null, token);

    public async Task<(MembersInfo Saved, Exception? AuthenticationFailure)> UpdateMemberAsync(Guid ledgerId, MemberInfo member, LedgerRole role,
        Guid? personId, Guid currentAccountId, CancellationToken token = default, Action? onNotFound = null)
    {
        if (!Enum.IsDefined(role) || member.AccountId == currentAccountId && role != member.Role)
            throw new ArgumentException("自分の役割は変更できません。");
        var body = ParticipantBody(BusinessWriteSize.MemberBody(member, role, personId, currentAccountId));
        MasterCache.Generation? confirmation = null;
        var saved = await ExecuteMasterAsync(ledgerId, async (access, cancellation) =>
        {
            var bytes = await SendParticipantAsync(HttpMethod.Patch, $"{MemberPath(ledgerId)}/{member.AccountId:D}", access,
                body, cancellation, members: true, assignsPerson: personId.HasValue);
            var result = ReadMembers(bytes, currentAccountId);
            if (!result.Members.Any(row => row.AccountId == member.AccountId))
                throw new ApiConnectionException();
            return result;
        }, (generation, ledger, _) =>
        {
            if (Masters.InvalidatePermissions(generation, ledger, token))
                confirmation = generation;
        }, token, write: true, onNotFound: onNotFound);
        var authentication = confirmation is { } read
            ? await ConfirmMasterPermissionsAsync(read, ledgerId, token, write: true)
            : null;
        return (saved, authentication);
    }

    public Task<MembersInfo> ExcludeMemberAsync(Guid ledgerId, MemberInfo member, Guid currentAccountId,
        CancellationToken token = default, Action? onNotFound = null)
    {
        if (member.AccountId == currentAccountId)
            throw new InvalidOperationException("自分は除外できません。");

        return ExecuteMasterAsync(ledgerId, async (access, cancellation) =>
        {
            var bytes = await SendParticipantAsync(HttpMethod.Delete, $"{MemberPath(ledgerId)}/{member.AccountId:D}?revision={member.Revision:D}", access, null, cancellation, members: true);
            var result = ReadMembers(bytes, currentAccountId);
            if (result.Members.Any(row => row.AccountId == member.AccountId))
                throw new ApiConnectionException();
            return result;
        }, null, token, write: true, onNotFound: onNotFound);
    }

    public Task<LedgerInvitationsInfo> ListInvitationsAsync(Guid ledgerId, CancellationToken token = default) =>
        ExecuteMasterAsync(ledgerId, async (access, cancellation) =>
        {
            using var json = ReadBusinessJson(await SendParticipantAsync(HttpMethod.Get, InvitationPath(ledgerId), access, null, cancellation));
            return new LedgerInvitationsInfo(ReadInvitations(json.RootElement));
        }, null, token);
    public Task<LedgerInvitationIssueResult> CreateInvitationAsync(Guid ledgerId, LedgerInvitationDraft draft, CancellationToken token = default) =>
        CreateInvitationAsync(ledgerId, draft, token, null);

    public Task<LedgerInvitationIssueResult> CreateInvitationAsync(Guid ledgerId, LedgerInvitationDraft draft, CancellationToken token, Action? onNotFound, bool replay = false)
    {
        var body = ParticipantBody(draft.ReplaceInvitationId is Guid id
            ? BusinessWriteSize.Serialize(new { replaceInvitationId = id })
            : BusinessWriteSize.Serialize(new { }));
        return ExecuteMasterAsync(ledgerId, async (access, cancellation) =>
        {
            var created = false;
            var bytes = await SendResponseAsync(HttpMethod.Post, InvitationPath(ledgerId), access, cancellation, ReadBusinessResponseAsync, body,
                validateSuccess: response =>
                {
                    if (response.StatusCode is not (HttpStatusCode.Created or HttpStatusCode.OK))
                        throw new ApiConnectionException();
                    RequireJsonContent(response.Content);
                    created = response.StatusCode == HttpStatusCode.Created;
                },
                idempotencyKey: draft.RequestId, acceptsZstd: false, acceptsInvitationState: replay || draft.ReplaceInvitationId.HasValue, acceptsForbidden: true,
                requestFailure: (status, code, field) => new ParticipantRequestException(status, code, field));
            using var document = ReadBusinessJson(bytes);
            var json = document.RootElement;
            var issued = ReadUuidProperty(json, "invitationId");
            var rows = ReadInvitations(json);
            if (!rows.Any(row => row.InvitationId == issued) || rows.Any(row => row.InvitationId == draft.ReplaceInvitationId) ||
                !json.TryGetProperty("url", out var url) || !created && url.ValueKind != JsonValueKind.Null)
                throw new ApiConnectionException();
            return new LedgerInvitationIssueResult(rows, issued, created ? ReadIssuedUrl(url) : null);
        }, null, token, write: true, onNotFound: onNotFound);
    }

    public Task<LedgerInvitationsInfo> CancelLedgerInvitationAsync(Guid ledgerId, Guid id, CancellationToken token = default,
        Action? onNotFound = null) =>
        ExecuteMasterAsync(ledgerId, async (access, cancellation) =>
        {
            using var json = ReadBusinessJson(await SendParticipantAsync(HttpMethod.Delete, $"{InvitationPath(ledgerId)}/{id:D}", access, null, cancellation));
            var rows = ReadInvitations(json.RootElement);
            if (rows.Any(row => row.InvitationId == id))
                throw new ApiConnectionException();
            return new LedgerInvitationsInfo(rows);
        }, null, token, write: true, onNotFound: onNotFound);

    private static byte[] ParticipantBody(byte[] bytes) =>
        CheckRequestSize(bytes, static () => new ParticipantRequestException(HttpStatusCode.RequestEntityTooLarge, null, null));

    private static string MemberPath(Guid ledgerId) => $"ledgers/{ledgerId:D}/members";
    private static string InvitationPath(Guid ledgerId) => $"ledgers/{ledgerId:D}/invitations";
    private async Task<byte[]> SendParticipantAsync(HttpMethod method, string path, string access, byte[]? body,
        CancellationToken token, bool members = false, bool assignsPerson = false)
    {
        return await SendResponseAsync(method, path, access, token, ReadBusinessResponseAsync, body,
            successStatus: HttpStatusCode.OK, validateSuccess: response => RequireJsonContent(response.Content),
            requestFailure: (status, code, field) => code == "person_already_assigned" && !assignsPerson
                ? new ApiConnectionException() : new ParticipantRequestException(status, code, field),
            acceptsForbidden: true,
            master: members ? MasterResource.Members : null, acceptsZstd: members);
    }

    private static MemberInfo ReadMember(JsonElement row)
    {
        if (row.ValueKind != JsonValueKind.Object || String(row, "displayName") is not { Length: > 0 and <= 100 } name || string.IsNullOrWhiteSpace(name) ||
            !TryReadEnum<LedgerRole>(String(row, "role"), out var role) || !row.TryGetProperty("personId", out var person))
            throw new ApiConnectionException();
        return new(ReadUuidProperty(row, "accountId"), name, role,
            person.ValueKind == JsonValueKind.Null ? null : ReadUuid(person), ReadUuidProperty(row, "revision"));
    }

    private static MembersInfo ReadMembers(byte[] bytes, Guid currentAccountId)
    {
        using var document = ReadBusinessJson(bytes);
        var json = document.RootElement;
        if (!json.TryGetProperty("members", out var rows) || rows.ValueKind != JsonValueKind.Array)
            throw new ApiConnectionException();

        // APIの配列順を保つ。本人行は整合性の確認だけに使い、家計簿の権限を更新しない。
        var accounts = new HashSet<Guid>();
        var people = new HashSet<Guid>();
        var members = rows.EnumerateArray().Select(ReadMember).ToArray();
        if (members.Length == 0 || members[0].AccountId != currentAccountId || members[0].Role != LedgerRole.Admin ||
            members.Any(row => !accounts.Add(row.AccountId) || row.PersonId is Guid id && !people.Add(id)))
            throw new ApiConnectionException();
        return new(members);
    }

    private static LedgerInvitationInfo[] ReadInvitations(JsonElement json)
    {
        if (!json.TryGetProperty("invitations", out var rows) || rows.ValueKind != JsonValueKind.Array)
            throw new ApiConnectionException();
        var result = new List<LedgerInvitationInfo>();
        var ids = new HashSet<Guid>();
        foreach (var row in rows.EnumerateArray())
        {
            if (row.ValueKind != JsonValueKind.Object || !ReadUtcDate(row, "createdAtUtc", out var created) ||
                !ReadUtcDate(row, "expiresAtUtc", out var expires) || expires <= created)
                throw new ApiConnectionException();
            var id = ReadUuidProperty(row, "invitationId");
            if (!ids.Add(id))
                throw new ApiConnectionException();
            if (result.Count != 0)
            {
                var prior = result[^1];
                if (created < prior.CreatedAtUtc || created == prior.CreatedAtUtc && id.CompareTo(prior.InvitationId) <= 0)
                    throw new ApiConnectionException();
            }
            result.Add(new(id, created, expires));
        }
        return result.ToArray();
    }

    private string ReadIssuedUrl(JsonElement value)
    {
        var prefix = Endpoint.BaseUri.GetLeftPart(UriPartial.Authority) + "/ledger-invitation#token=";
        if (value.ValueKind != JsonValueKind.String || value.GetString() is not string url ||
            url.Length != prefix.Length + 43 || !url.StartsWith(prefix, StringComparison.Ordinal) ||
            url.AsSpan(prefix.Length).ContainsAnyExcept("ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789-_"))
            throw new ApiConnectionException();
        return url;
    }
}
