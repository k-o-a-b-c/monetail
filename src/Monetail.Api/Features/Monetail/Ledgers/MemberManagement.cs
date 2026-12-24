using Monetail.Domain.Ledgers;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Monetail.Authentication;

namespace Monetail.Api.Features.Monetail.Ledgers;

public sealed partial class LedgerManagementService
{
    private static string ReadMemberAccountId(string accountId) =>
        Guid.TryParse(accountId, out var value) ? AuthAccountId.ForStorage(value) : throw Missing();

    public Task<object> GetMembersAsync(Guid id, CurrentSession actor, CancellationToken token) =>
        InLedgerAsync(id, actor, member => member.Role == LedgerRole.Admin, async _ => await MembersAsync(id, actor, token), token);

    public Task<object> GetMemberEditAsync(Guid id, string accountId, CurrentSession actor, CancellationToken token) =>
        InLedgerAsync(id, actor, member => member.Role == LedgerRole.Admin, async _ => await MemberEditAsync(id, ReadMemberAccountId(accountId), token), token);

    private async Task<MemberEditResponse> MemberEditAsync(Guid id, string accountId, CancellationToken token)
    {
        var member = await MemberRows(id, accountId).SingleOrDefaultAsync(token) ?? throw Missing();
        var assigned = await context.Set<LedgerMember>().Where(row => row.LedgerId == id && row.AuthUserId != accountId && row.PersonId != null)
            .Select(row => row.PersonId!.Value).ToArrayAsync(token);
        var people = await context.Set<LedgerPerson>().AsNoTracking().Where(row => row.LedgerId == id)
            .OrderBy(row => row.DisplayOrder).ThenBy(row => row.Id).Select(row => new { row.Id, row.Name }).ToArrayAsync(token);
        return new(member with { AccountId = AuthAccountId.ForApi(member.AccountId) }, people.Select(row => new PersonCandidate(row.Id.ToString("N"), row.Name, !assigned.Contains(row.Id))).ToArray());
    }

    private async Task<LedgerApiFault> MemberConflictAsync(LedgerMember member, CancellationToken token)
    {
        var name = await context.Users.AsNoTracking().Where(account => account.Id == member.AuthUserId)
            .Select(account => account.DisplayName).SingleAsync(token);
        return Conflict(new
        {
            AccountId = AuthAccountId.ForApi(member.AuthUserId),
            DisplayName = name ?? throw new InvalidOperationException("参加者の表示名がありません。"),
            Role = member.Role.ToString(),
            member.PersonId,
            member.Revision
        });
    }

    public Task<object> UpdateMemberAsync(Guid id, string accountId, LedgerPayload input, CurrentSession actor, CancellationToken token) =>
        InLedgerAsync(id, actor, member => member.Role == LedgerRole.Admin, async _ =>
        {
            accountId = ReadMemberAccountId(accountId);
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

            var member = await context.Set<LedgerMember>().SingleOrDefaultAsync(row => row.LedgerId == id && row.AuthUserId == accountId, token) ?? throw Missing();
            if (member.Revision != revision) throw await MemberConflictAsync(member, token);
            var role = requestedRole ?? member.Role;
            if (accountId == actor.AuthUserId && role != member.Role)
                throw new LedgerApiFault(403, "self_role_change", "自分の役割は変更できません。別の管理者に依頼してください。");
            var personId = personValue.ValueKind == JsonValueKind.Undefined ? member.PersonId : requestedPerson;
            if (personId is not null)
            {
                if (!await context.Set<LedgerPerson>().AnyAsync(row => row.LedgerId == id && row.Id == personId, token))
                    throw LedgerPayload.Bad("指定した人物を確認できません。", "personId");
                if (await context.Set<LedgerMember>().AnyAsync(row => row.LedgerId == id && row.AuthUserId != accountId && row.PersonId == personId, token))
                    throw new LedgerApiFault(409, "person_already_assigned", "この人物は別の参加者に設定されています。", "personId");
            }
            if (member.Role != role || member.PersonId != personId)
            {
                member.Role = role; member.PersonId = personId; member.Revision = Version();
                await context.SaveChangesAsync(token);
            }
            return await MembersAsync(id, actor, token);
        }, token);

    internal Task<object> ExcludeMemberAsync(Guid id, string accountId, BusinessDeleteInput input, CurrentSession actor, CancellationToken token) =>
        InLedgerAsync(id, actor, member => member.Role == LedgerRole.Admin, async _ =>
        {
            accountId = ReadMemberAccountId(accountId);
            if (accountId == actor.AuthUserId)
                throw new LedgerApiFault(403, "self_exclusion", "自分を除外できません。別の管理者に依頼してください。");
            var revision = input.RequireRevision();
            var member = await context.Set<LedgerMember>().SingleOrDefaultAsync(row => row.LedgerId == id && row.AuthUserId == accountId, token) ?? throw Missing();
            if (member.Revision != revision) throw await MemberConflictAsync(member, token);
            context.Remove(member);
            await context.SaveChangesAsync(token);
            return await MembersAsync(id, actor, token);
        }, token);
}
