using Monetail.Domain.Ledgers;
using Microsoft.EntityFrameworkCore;
using Monetail.Authentication;
using Monetail.Api.Features.Monetail.Operations;

namespace Monetail.Api.Features.Monetail.Ledgers;

public sealed record InvitationInfo(Guid InvitationId, DateTime CreatedAtUtc, DateTime ExpiresAtUtc);
public sealed record InvitationsResponse(InvitationInfo[] Invitations);
public sealed record InvitationPreview(string Status, Guid LedgerId, string LedgerName, DateTime ExpiresAtUtc);

public sealed partial class LedgerManagementService
{
    public Task<object> GetInvitationsAsync(Guid id, string? unexpectedQueryName, CurrentSession actor, CancellationToken token) =>
        InLedgerAsync(id, actor, member => member.Role == LedgerRole.Admin, async _ =>
        {
            LedgerPayload.RequireEmptyQuery(unexpectedQueryName);
            return await InvitationsAsync(id, Now, token);
        }, token);

    private async Task<InvitationsResponse> InvitationsAsync(Guid id, DateTime now, CancellationToken token)
    {
        var invitations = await context.Set<LedgerInvitation>().AsNoTracking().Where(row => row.LedgerId == id &&
            row.UsedAtUtc == null && row.RevokedAtUtc == null && row.ExpiresAtUtc > now)
            .OrderBy(row => row.CreatedAtUtc).ThenBy(row => row.Id)
            .Select(row => new InvitationInfo(row.Id, row.CreatedAtUtc, row.ExpiresAtUtc)).ToArrayAsync(token);
        return new(invitations);
    }

    internal Task<object> CreateInvitationAsync(Guid id, Guid? replaceId, BusinessRequestId requestKey, CurrentSession actor, CancellationToken token) =>
        InLedgerAsync(id, actor, member => member.Role == LedgerRole.Admin, async _ =>
        {
            var requestId = requestKey.Require();
            // 新規発行の既存の同一性を保ち、再発行は元の招待も区別する。
            var hash = replaceId is Guid originalId ? OperationRequest.Hash(id.ToString("N"), originalId.ToString("N"))
                : OperationRequest.Hash(id.ToString("N"));
            var previous = await PreviousAsync(requestId, "ledger-invitation.create", hash, actor, token);
            Guid invitationId;
            DateTime now;
            string? url = null;
            if (previous is not null)
            {
                var result = await context.Set<LedgerInvitation>().AsNoTracking().SingleOrDefaultAsync(
                    row => row.Id == previous.ResultId && row.LedgerId == id, token) ?? throw Missing();
                now = Now;
                InvitationActive(result, now);
                invitationId = result.Id;
            }
            else
            {
                var original = replaceId is Guid target
                    ? await context.Set<LedgerInvitation>().SingleOrDefaultAsync(row => row.Id == target && row.LedgerId == id, token)
                        ?? throw Missing()
                    : null;
                now = Now;
                if (original is not null)
                {
                    InvitationActive(original, now);
                    original.RevokedAtUtc = now;
                }
                var rawToken = InvitationToken.Create();
                invitationId = Version();
                context.Add(new LedgerInvitation
                {
                    Id = invitationId, LedgerId = id, TokenHash = InvitationToken.Hash(rawToken),
                    CreatedByAuthUserId = actor.AuthUserId, CreatedAtUtc = now, ExpiresAtUtc = now.AddDays(7)
                });
                Record(requestId, "ledger-invitation.create", hash, invitationId, actor);
                await context.SaveChangesAsync(token);
                url = settings.Origin.GetLeftPart(UriPartial.Authority) + "/ledger-invitation#token=" + rawToken;
            }

            var list = await InvitationsAsync(id, now, token);
            return new LedgerCreatedBody(new { list.Invitations, invitationId, url }, previous is not null);
        }, token);

    public Task<object> RevokeInvitationAsync(Guid id, Guid invitationId, string? unexpectedQueryName, CurrentSession actor, CancellationToken token) =>
        InLedgerAsync(id, actor, member => member.Role == LedgerRole.Admin, async _ =>
        {
            LedgerPayload.RequireEmptyQuery(unexpectedQueryName);
            var invite = await context.Set<LedgerInvitation>().SingleOrDefaultAsync(row => row.LedgerId == id && row.Id == invitationId, token) ?? throw Missing();
            // 参加確定後は参加を取り消さず、取消済みへの再送も状態を戻さない。
            if (invite.UsedAtUtc is null && invite.RevokedAtUtc is null)
            {
                invite.RevokedAtUtc = Now;
                await context.SaveChangesAsync(token);
            }
            return await InvitationsAsync(id, Now, token);
        }, token);

    public async Task<object> PreviewInvitationAsync(string value, CurrentSession actor, CancellationToken token)
    {
        await using var transaction = await context.Database.BeginTransactionAsync(token);
        await RequireLoginAsync(actor, token);
        var invite = await FindInvitationAsync(value, token);
        InvitationActive(invite, Now);
        var member = await context.Set<LedgerMember>().AnyAsync(row => row.LedgerId == invite.LedgerId && row.AuthUserId == actor.AuthUserId, token);
        var ledger = await context.Set<Ledger>().AsNoTracking().SingleAsync(row => row.Id == invite.LedgerId, token);
        await RequireLoginAsync(actor, token);
        await transaction.CommitAsync(token);
        return new InvitationPreview(member ? "already_member" : "valid", ledger.Id, ledger.Name, invite.ExpiresAtUtc);
    }

    public async Task<object> AcceptInvitationAsync(string value, CurrentSession actor, CancellationToken token)
    {
        await using var transaction = await context.Database.BeginTransactionAsync(token);
        await RequireLoginAsync(actor, token);
        var invite = await FindInvitationAsync(value, token);
        InvitationActive(invite, Now);
        var accountId = actor.AuthUserId;
        if (await context.Set<LedgerMember>().AnyAsync(row => row.LedgerId == invite.LedgerId && row.AuthUserId == accountId, token))
        {
            var ledgerName = await context.Set<Ledger>().Where(row => row.Id == invite.LedgerId).Select(row => row.Name).SingleAsync(token);
            await RequireLoginAsync(actor, token);
            await transaction.CommitAsync(token);
            return new InvitationPreview("already_member", invite.LedgerId, ledgerName, invite.ExpiresAtUtc);
        }
        context.Add(new LedgerMember
        {
            LedgerId = invite.LedgerId, AuthUserId = accountId, Role = LedgerRole.Viewer, JoinedAtUtc = Now, Revision = Version()
        });
        invite.UsedByAuthUserId = accountId;
        invite.UsedAtUtc = Now;
        await context.SaveChangesAsync(token);
        await ledgers.RememberOpenedAsync(invite.LedgerId, actor, token);
        await RequireLoginAsync(actor, token);
        if (!await context.Set<LedgerMember>().AsNoTracking().AnyAsync(row => row.LedgerId == invite.LedgerId &&
            row.AuthUserId == accountId && row.Role == LedgerRole.Viewer && row.PersonId == null, token))
            throw new InvalidOperationException("新しい参加者の状態を確認できません。");
        var saved = await context.Set<LedgerInvitation>().AsNoTracking().SingleAsync(row => row.Id == invite.Id, token);
        if (saved.ExpiresAtUtc <= Now) throw new LedgerApiFault(409, "invitation_expired", "招待の期限が切れています。");
        if (saved.UsedByAuthUserId != accountId || saved.UsedAtUtc is null || saved.RevokedAtUtc is not null)
            throw new InvalidOperationException("招待の使用状態を確認できません。");
        var ledger = await ledgers.VisibleLedgers(actor, invite.LedgerId).SingleAsync(token);
        await transaction.CommitAsync(token);
        return new { status = "joined", ledger };
    }

    private async Task<LedgerInvitation> FindInvitationAsync(string value, CancellationToken token)
    {
        var hash = InvitationToken.Hash(value);
        var invite = await context.Set<LedgerInvitation>().SingleOrDefaultAsync(row => row.TokenHash == hash, token);
        return invite ?? throw new LedgerApiFault(404, "invitation_invalid", "無効な招待です。");
    }
    private static void InvitationActive(LedgerInvitation invite, DateTime now)
    {
        if (invite.UsedAtUtc is not null) throw new LedgerApiFault(409, "invitation_used", "この招待リンクは使用済みです。");
        if (invite.RevokedAtUtc is not null) throw new LedgerApiFault(409, "invitation_revoked", "無効な招待です。");
        if (invite.ExpiresAtUtc <= now) throw new LedgerApiFault(409, "invitation_expired", "招待の期限が切れています。");
    }
}
