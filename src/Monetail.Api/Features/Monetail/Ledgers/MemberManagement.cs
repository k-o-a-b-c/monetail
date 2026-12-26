using Monetail.Domain.Ledgers;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Monetail.Authentication;

namespace Monetail.Api.Features.Monetail.Ledgers;

public sealed partial class LedgerManagementService
{
    public Task<object> GetMembersAsync(Guid id, string? unexpectedQueryName, CurrentSession actor, CancellationToken token) =>
        InLedgerAsync(id, actor, member => member.Role == LedgerRole.Admin, async _ =>
        {
            LedgerPayload.RequireEmptyQuery(unexpectedQueryName);
            return await MembersAsync(id, actor, token);
        }, token);

    private sealed record MemberInfo(string AccountId, string DisplayName, string Role, Guid? PersonId, Guid Revision)
    {
        public static MemberInfo Create(string accountId, string? displayName, LedgerRole role, Guid? personId, Guid revision) =>
            new(AuthAccountId.ForApi(accountId), displayName ?? throw new InvalidOperationException("参加者の表示名がありません。"),
                role.ToString(), personId, revision);
    }

    private sealed record MembersResponse(MemberInfo[] Members);

    private async Task<MembersResponse> MembersAsync(Guid ledgerId, CurrentSession actor, CancellationToken token)
    {
        await RequireLedgerAdminAsync(ledgerId, actor, token);
        var rows = from member in context.Set<LedgerMember>().AsNoTracking()
                   join account in context.Users.AsNoTracking() on member.AuthUserId equals account.Id
                   join person in context.Set<LedgerPerson>().AsNoTracking() on new { member.LedgerId, Id = member.PersonId }
                       equals new { person.LedgerId, Id = (Guid?)person.Id } into matches
                   from person in matches.DefaultIfEmpty()
                   where member.LedgerId == ledgerId
                   orderby member.AuthUserId == actor.AuthUserId descending, member.PersonId != null descending,
                       person == null ? (int?)null : person.DisplayOrder, member.PersonId, member.JoinedAtUtc, member.AuthUserId
                   select MemberInfo.Create(member.AuthUserId, account.DisplayName, member.Role, member.PersonId, member.Revision);
        return new(await rows.ToArrayAsync(token));
    }

    private async Task<LedgerApiFault> MemberConflictAsync(LedgerMember member, CancellationToken token)
    {
        var name = await context.Users.AsNoTracking().Where(account => account.Id == member.AuthUserId)
            .Select(account => account.DisplayName).SingleAsync(token);
        return Conflict(MemberInfo.Create(member.AuthUserId, name, member.Role, member.PersonId, member.Revision));
    }

    public Task<object> UpdateMemberAsync(Guid id, Guid accountId, LedgerPayload input, CurrentSession actor, CancellationToken token) =>
        InLedgerAsync(id, actor, member => member.Role == LedgerRole.Admin, async _ =>
        {
            var authUserId = AuthAccountId.ForStorage(accountId);
            var revision = input.Uuid("revision");
            LedgerRole? requestedRole = null;
            if (input.Has("role"))
            {
                var name = input.Text("role");
                if (!Enum.TryParse<LedgerRole>(name, ignoreCase: true, out var parsed) ||
                    !string.Equals(Enum.GetName(parsed), name, StringComparison.OrdinalIgnoreCase))
                    throw LedgerPayload.Bad("役割を確認してください。", "role");
                requestedRole = parsed;
            }
            var personValue = input.Value("personId");
            Guid? requestedPerson = personValue.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null
                ? null : input.Uuid("personId");

            var member = await context.Set<LedgerMember>().SingleOrDefaultAsync(row => row.LedgerId == id && row.AuthUserId == authUserId, token) ?? throw Missing();
            if (member.Revision != revision) throw await MemberConflictAsync(member, token);
            var role = requestedRole ?? member.Role;
            if (authUserId == actor.AuthUserId && role != member.Role)
                throw new LedgerApiFault(403, "self_role_change", "自分の役割は変更できません。別の管理者に依頼してください。");
            var personId = personValue.ValueKind == JsonValueKind.Undefined ? member.PersonId : requestedPerson;
            if (personId is not null)
            {
                if (!await context.Set<LedgerPerson>().AnyAsync(row => row.LedgerId == id && row.Id == personId, token))
                    throw LedgerPayload.Bad("指定した人物を確認できません。", "personId");
                if (await context.Set<LedgerMember>().AnyAsync(row => row.LedgerId == id && row.AuthUserId != authUserId && row.PersonId == personId, token))
                    throw new LedgerApiFault(409, "person_already_assigned", "この人物は別の参加者に設定されています。", "personId");
            }
            if (member.Role != role || member.PersonId != personId)
            {
                member.Role = role; member.PersonId = personId; member.Revision = Version();
                await context.SaveChangesAsync(token);
            }
            return await MembersAsync(id, actor, token);
        }, token);

    internal Task<object> ExcludeMemberAsync(Guid id, Guid accountId, BusinessDeleteInput input, CurrentSession actor, CancellationToken token) =>
        InLedgerAsync(id, actor, member => member.Role == LedgerRole.Admin, async _ =>
        {
            var authUserId = AuthAccountId.ForStorage(accountId);
            if (authUserId == actor.AuthUserId)
                throw new LedgerApiFault(403, "self_exclusion", "自分を除外できません。別の管理者に依頼してください。");
            var revision = input.RequireRevision();
            var member = await context.Set<LedgerMember>().SingleOrDefaultAsync(row => row.LedgerId == id && row.AuthUserId == authUserId, token) ?? throw Missing();
            if (member.Revision != revision) throw await MemberConflictAsync(member, token);
            context.Remove(member);
            await ledgers.AdvanceOrderAsync(authUserId, token);
            await context.SaveChangesAsync(token);
            return await MembersAsync(id, actor, token);
        }, token);
}
