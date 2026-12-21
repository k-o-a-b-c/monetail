using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;

namespace Monetail.Authentication;

internal enum EnrollmentTargetStatus { Missing, ActiveOrHasPasskeys, Unregistered, Registered }

/// <summary>CLIとWebに共通する登録招待の判定・保存を、呼出元のトランザクションで行う。</summary>
internal sealed class EnrollmentInvitationService(AuthDbContext context, UserManager<AuthUser> users,
    PasskeyReadQueries reads, TimeProvider time, IConfiguration configuration, PasskeySettings? webSettings = null)
{
    internal async Task<(EnrollmentTargetStatus Status, AuthUser? User)> FindTargetAsync(string id, CancellationToken token)
    {
        var user = await context.Users.AsNoTracking().SingleOrDefaultAsync(row => row.Id == id, token);
        if (user is null)
            return (EnrollmentTargetStatus.Missing, null);
        if (user.IsEnabled || await reads.AnyAsync(user, token))
            return (EnrollmentTargetStatus.ActiveOrHasPasskeys, null);
        return (user.DisplayName is null ? EnrollmentTargetStatus.Unregistered : EnrollmentTargetStatus.Registered, user);
    }

    internal async Task<IssuedEnrollmentInvitation> IssueForExistingAsync(AuthUser user, bool recovery, CancellationToken token)
    {
        var purpose = recovery ? EnrollmentCode.RecoveryPurpose :
            await users.IsInRoleAsync(user, SessionValidator.AdminRole) ? EnrollmentCode.InitialAdminPurpose :
            EnrollmentCode.InvitationPurpose;
        return await IssueAsync(user.Id, purpose, token);
    }

    internal async Task<IssuedEnrollmentInvitation> IssueAsync(string userId, string purpose, CancellationToken token)
    {
        // Webは要求受付と同じ起動時のOriginを使う。CLIはリンク発行時だけOriginの設定を必要とする。
        var origin = (webSettings?.Origin ?? PasskeySettings.ReadOrigin(configuration)).GetLeftPart(UriPartial.Authority);
        var now = time.GetUtcNow().UtcDateTime;
        var validity = purpose switch
        {
            EnrollmentCode.InvitationPurpose => TimeSpan.FromDays(7),
            EnrollmentCode.InitialAdminPurpose => TimeSpan.FromMinutes(30),
            EnrollmentCode.RecoveryPurpose => TimeSpan.FromMinutes(10),
            _ => throw new ArgumentOutOfRangeException(nameof(purpose))
        };
        await RevokeUnusedAsync(userId, now, token);

        var rawCode = WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(32));
        var expires = now.Add(validity);
        context.EnrollmentCodes.Add(new EnrollmentCode
        {
            CodeHash = Hash(rawCode), AuthUserId = userId,
            CreatedAtUtc = now, ExpiresAtUtc = expires, Purpose = purpose
        });
        var path = purpose == EnrollmentCode.RecoveryPurpose ? "/auth/recover" : "/auth/enroll";
        return new IssuedEnrollmentInvitation(userId, origin + path + "#token=" + rawCode, expires);
    }

    internal Task RevokeUnusedAsync(string? userId, DateTime now, CancellationToken token) =>
        context.EnrollmentCodes.Where(code => (userId == null || code.AuthUserId == userId) &&
                code.ConsumedAtUtc == null && code.RevokedAtUtc == null)
            .ExecuteUpdateAsync(update => update.SetProperty(code => code.RevokedAtUtc, now), token);

    internal static byte[] Hash(string code) => SHA256.HashData(Encoding.UTF8.GetBytes(code));
}
