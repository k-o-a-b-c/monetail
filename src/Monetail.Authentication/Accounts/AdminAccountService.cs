using Microsoft.EntityFrameworkCore;

namespace Monetail.Authentication.Accounts;

/// <summary>秘密の鍵・セッション・復旧リンクを含めず管理用の状態を返す。</summary>
internal sealed record AdminAccountSummary(string AuthUserId, string? DisplayName, bool IsEnabled,
    string? AdminNote, bool IsGlobalAdmin, string RegistrationStatus, DateTime? InvitationExpiresAtUtc);

/// <summary>認証ストアの表示名・招待用途・現在のロールから管理一覧を作る。</summary>
internal sealed class AdminAccountService(AuthDbContext context, TimeProvider time)
{
    public async Task<AdminAccountSummary[]> ListAsync(CancellationToken token)
    {
        var now = time.GetUtcNow().UtcDateTime;
        var rows = await context.Users.AsNoTracking().OrderBy(user => user.Id).Select(user => new
        {
            user.Id, user.DisplayName, user.IsEnabled,
            AdminNote = context.Set<AccountAdminNote>().Where(note => note.AuthUserId == user.Id).Select(note => note.AdminNote).FirstOrDefault(),
            Admin = context.UserRoles.Any(membership => membership.UserId == user.Id &&
                context.Roles.Any(role => role.Id == membership.RoleId && role.Name == SessionValidator.AdminRole)),
            Expiry = context.EnrollmentCodes.Where(link => link.AuthUserId == user.Id &&
                link.ConsumedAtUtc == null && link.RevokedAtUtc == null && link.ExpiresAtUtc > now &&
                (link.Purpose == EnrollmentCode.InvitationPurpose || link.Purpose == EnrollmentCode.InitialAdminPurpose))
                .Select(link => (DateTime?)link.ExpiresAtUtc).FirstOrDefault()
        }).ToArrayAsync(token);
        return rows.Select(row => {
            if (row.IsEnabled && string.IsNullOrWhiteSpace(row.DisplayName))
                throw new InvalidOperationException("有効なアカウントの表示名が不正です。");
            var registered = row.DisplayName is not null;
            return new AdminAccountSummary(AuthAccountId.ForApi(row.Id), row.DisplayName, row.IsEnabled, row.AdminNote, row.Admin,
                row.IsEnabled ? "active" : registered ? "suspended" : row.Expiry is not null ? "invited" : "unregistered",
                registered ? null : row.Expiry);
        }).ToArray();
    }
}
