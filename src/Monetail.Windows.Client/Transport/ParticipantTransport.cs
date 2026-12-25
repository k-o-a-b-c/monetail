using Monetail.Domain.Ledgers;
using Monetail.Windows.Client.Ledgers;
using Monetail.Windows.Authentication;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace Monetail.Windows.Client.Transport;

public sealed record MemberInfo(Guid AccountId, string DisplayName, LedgerRole Role, Guid? PersonId, Guid Revision);
public sealed record MembersInfo(MemberInfo[] Members);

/// <summary>参加者・家計簿招待の業務拒否。サーバーの任意の本文や秘密URLを表示しない。</summary>
public sealed class ParticipantRequestException(HttpStatusCode status, string? code, string? field,
    MemberInfo? latest = null) : DefiniteApiResponseException("参加者・招待の操作を完了できませんでした。")
{
    public HttpStatusCode StatusCode { get; } = status;
    public string? Code { get; } = code;
    public string? Field { get; } = field;
    public MemberInfo? Latest { get; } = latest;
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

    public Task<MembersInfo> UpdateMemberAsync(Guid ledgerId, MemberInfo member, LedgerRole role,
        Guid? personId, Guid currentAccountId, CancellationToken token = default) =>
        ExecuteMasterAsync(ledgerId, async (access, cancellation) =>
        {
            var isSelf = member.AccountId == currentAccountId;
            if (!Enum.IsDefined(role) || isSelf && role != member.Role) throw new ArgumentException("自分の役割は変更できません。");
            // 本人の人物対応変更には役割を含めない。
            var bytes = await SendParticipantAsync(HttpMethod.Patch, $"{MemberPath(ledgerId)}/{member.AccountId:D}", access,
                isSelf ? new { member.Revision, personId } : (object)new { member.Revision, role = role.ToString(), personId }, cancellation, members: true, member: member, assignsPerson: personId.HasValue);
            var result = ReadMembers(bytes, currentAccountId);
            if (!result.Members.Any(row => row.AccountId == member.AccountId))
                throw new ApiConnectionException();
            return result;
        }, null, token, write: true, confirmPermissions: true);

    public Task<MembersInfo> ExcludeMemberAsync(Guid ledgerId, MemberInfo member, Guid currentAccountId,
        CancellationToken token = default)
    {
        if (member.AccountId == currentAccountId)
            throw new InvalidOperationException("自分は除外できません。");

        return ExecuteMasterAsync(ledgerId, async (access, cancellation) =>
        {
            var bytes = await SendParticipantAsync(HttpMethod.Delete, $"{MemberPath(ledgerId)}/{member.AccountId:D}?revision={member.Revision:D}", access, null, cancellation, members: true, member: member);
            var result = ReadMembers(bytes, currentAccountId);
            if (result.Members.Any(row => row.AccountId == member.AccountId))
                throw new ApiConnectionException();
            return result;
        }, null, token, write: true);
    }

    public Task<LedgerInvitationsInfo> ListInvitationsAsync(Guid ledgerId, CancellationToken token = default) =>
        ExecuteMasterAsync(ledgerId, async (access, cancellation) =>
        {
            using var json = ReadInvitationDocument(await SendParticipantAsync(HttpMethod.Get, InvitationPath(ledgerId), access, null, cancellation));
            return new LedgerInvitationsInfo(ReadInvitations(json.RootElement));
        }, null, token);
    public Task<LedgerInvitationIssueResult> CreateInvitationAsync(Guid ledgerId, LedgerInvitationDraft draft, CancellationToken token = default) =>
        CreateInvitationAsync(ledgerId, draft, token, null);

    public Task<LedgerInvitationIssueResult> CreateInvitationAsync(Guid ledgerId, LedgerInvitationDraft draft, CancellationToken token, Action? onNotFound, bool replay = false) =>
        ExecuteMasterAsync(ledgerId, async (access, cancellation) =>
        {
            using var body = draft.ReplaceInvitationId is Guid id ? JsonContent.Create(new { replaceInvitationId = id }) : JsonContent.Create(new { });
            var created = false;
            var bytes = await SendResponseAsync(HttpMethod.Post, InvitationPath(ledgerId), access, cancellation, ReadBoundedAsync, body,
                validateSuccess: response =>
                {
                    if (response.StatusCode is not (HttpStatusCode.Created or HttpStatusCode.OK))
                        throw new ApiConnectionException();
                    RequireJsonContent(response.Content);
                    created = response.StatusCode == HttpStatusCode.Created;
                },
                idempotencyKey: draft.RequestId, acceptsInvitationState: replay || draft.ReplaceInvitationId.HasValue, acceptsForbidden: true,
                requestFailure: (status, code, field) => new ParticipantRequestException(status, code, field));
            using var document = ReadInvitationDocument(bytes);
            var json = document.RootElement;
            var issued = ReadUuidProperty(json, "invitationId");
            var rows = ReadInvitations(json);
            if (!rows.Any(row => row.InvitationId == issued) || rows.Any(row => row.InvitationId == draft.ReplaceInvitationId) ||
                !json.TryGetProperty("url", out var url) || !created && url.ValueKind != JsonValueKind.Null)
                throw new ApiConnectionException();
            return new LedgerInvitationIssueResult(rows, issued, created ? ReadIssuedUrl(url) : null);
        }, null, token, write: true, onPermissionDenial: error => ReportInvitationNotFound(error, onNotFound));

    public Task<LedgerInvitationsInfo> CancelLedgerInvitationAsync(Guid ledgerId, Guid id, CancellationToken token = default,
        Action? onNotFound = null) =>
        ExecuteMasterAsync(ledgerId, async (access, cancellation) =>
        {
            using var json = ReadInvitationDocument(await SendParticipantAsync(HttpMethod.Delete, $"{InvitationPath(ledgerId)}/{id:D}", access, null, cancellation));
            var rows = ReadInvitations(json.RootElement);
            if (rows.Any(row => row.InvitationId == id))
                throw new ApiConnectionException();
            return new LedgerInvitationsInfo(rows);
        }, null, token, write: true, onPermissionDenial: error => ReportInvitationNotFound(error, onNotFound));

    // 後続の権限確認で認証が失効しても、確定済みの404を呼出元に残す。
    private static void ReportInvitationNotFound(DefiniteApiResponseException error, Action? onNotFound)
    {
        if (error is ParticipantRequestException { StatusCode: HttpStatusCode.NotFound })
            onNotFound?.Invoke();
    }

    private static string MemberPath(Guid ledgerId) => $"ledgers/{ledgerId:D}/members";
    private static string InvitationPath(Guid ledgerId) => $"ledgers/{ledgerId:D}/invitations";
    private async Task<byte[]> SendParticipantAsync(HttpMethod method, string path, string access, object? input,
        CancellationToken token, bool members = false, MemberInfo? member = null, bool assignsPerson = false)
    {
        using var body = input is null ? null : JsonContent.Create(input);
        return await SendResponseAsync(method, path, access, token, ReadBoundedAsync, body,
            successStatus: HttpStatusCode.OK, validateSuccess: response => RequireJsonContent(response.Content),
            requestFailure: (status, code, field) => code == "person_already_assigned" && !assignsPerson
                ? new ApiConnectionException() : new ParticipantRequestException(status, code, field),
            acceptsForbidden: true,
            master: members ? MasterResource.Members : null,
            revisionConflict: member is null ? null : latest =>
            {
                var value = ReadMember(latest);
                if (value.AccountId != member.AccountId || value.Revision == member.Revision)
                    throw new ApiConnectionException();
                return new ParticipantRequestException(HttpStatusCode.Conflict, "revision_conflict", null, value);
            });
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
        try
        {
            using var document = Parse(bytes, new JsonDocumentOptions { AllowDuplicateProperties = false });
            var json = document.RootElement;
            ValidateStrings(json);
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
        catch (InvalidOperationException)
        {
            // JsonDocumentの遅延デコード時に判明した不正なUnicodeも応答異常とする。
            throw new ApiConnectionException();
        }
    }

    private static JsonDocument ReadInvitationDocument(byte[] bytes)
    {
        var document = Parse(bytes, new JsonDocumentOptions { AllowDuplicateProperties = false });
        try
        {
            ValidateStrings(document.RootElement);
            return document;
        }
        catch (InvalidOperationException)
        {
            document.Dispose();
            throw new ApiConnectionException();
        }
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
