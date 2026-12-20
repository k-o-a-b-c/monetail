using System.Security.Claims;
using Microsoft.EntityFrameworkCore;

namespace Monetail.Authentication;

/// <summary>CookieとAPIトークンに対応するセッション・アカウント・役割を最新DBで検証する。</summary>
internal sealed class SessionValidator(AuthDbContext context, TimeProvider time, AuthApplication application)
{
    internal const string AdminRole = "Admin";
    private static readonly TimeSpan RecentWindow = TimeSpan.FromMinutes(5);

    /// <summary>現在のセッションを照合し、有効な場合だけ要求用の認証情報を構成する。</summary>
    internal async Task<(CurrentSession Current, ClaimsPrincipal Principal)?> ValidateRequestAsync(
        string? userId, string? sessionId, string scheme, CancellationToken token)
    {
        var hash = SessionService.Hash(sessionId);
        if (userId is null || hash is null || !AuthAccountId.IsStored(userId))
            return null;

        // 受付時はセッション・本人・現在の全体ロールを同じ読み取りで取得する。
        var roles = from member in context.UserRoles.AsNoTracking()
                    join role in context.Roles.AsNoTracking() on member.RoleId equals role.Id
                    select new { member.UserId, role.Name };
        var rows = await (from match in MatchingSessions(userId, hash)
            join role in roles on match.Session.AuthUserId equals role.UserId into assigned
            from role in assigned.DefaultIfEmpty()
            select new { match.Session, match.DisplayName, RoleName = role.Name }).ToListAsync(token);
        var first = rows.FirstOrDefault();
        if (first is null || ToCurrentSession(first.Session, first.DisplayName) is not { } current)
            return null;

        var principal = Principal(current, sessionId!, scheme, rows.Select(row => row.RoleName));
        return (current, principal);
    }

    /// <summary>安定した認証IDとセッション識別子から、現在も有効な本人情報を取得する。</summary>
    public Task<CurrentSession?> FindAsync(string? userId, string? sessionId, CancellationToken token) =>
        FindCoreAsync(userId, SessionService.Hash(sessionId), token);

    internal Task<CurrentSession?> FindAsync(CurrentSession current, CancellationToken token) =>
        FindCoreAsync(current.Session.AuthUserId, current.Session.IdHash, token);

    internal async Task<CurrentSession?> FindRecentAsync(CurrentSession current, CancellationToken token)
    {
        var latest = await FindAsync(current, token);
        return latest is not null && IsRecent(latest) ? latest : null;
    }

    internal async Task<bool> IsCurrentAdminAsync(CurrentSession current, CancellationToken token)
    {
        var latest = await FindAsync(current, token);
        return latest is not null && await (from membership in context.UserRoles
            join role in context.Roles on membership.RoleId equals role.Id
            where membership.UserId == latest.Session.AuthUserId && role.Name == AdminRole
            select membership).AnyAsync(token) && IsRecent(latest);
    }

    internal bool IsRecent(CurrentSession current)
    {
        var now = time.GetUtcNow().UtcDateTime;
        return current.Session.RevokedAtUtc is null && current.Session.ExpiresAtUtc > now &&
            current.Session.VerifiedAtUtc <= now && current.Session.VerifiedAtUtc > now - RecentWindow;
    }

    internal static bool IsActiveAccount(AuthUser user) =>
        user.IsEnabled && AuthAccountId.IsStored(user.Id) && !string.IsNullOrWhiteSpace(user.DisplayName);

    private async Task<CurrentSession?> FindCoreAsync(string? userId, byte[]? hash, CancellationToken token)
    {
        if (userId is null || hash is null || !AuthAccountId.IsStored(userId))
            return null;
        var match = await MatchingSessions(userId, hash).SingleOrDefaultAsync(token);
        return match is null ? null : ToCurrentSession(match.Session, match.DisplayName);
    }

    // 確定前も追跡済みのエンティティを再利用せず、同じ読み取りで本人とセッションを照合する。
    private IQueryable<SessionMatch> MatchingSessions(string userId, byte[] hash) =>
        from session in context.Sessions.AsNoTracking()
        join user in context.Users.AsNoTracking() on session.AuthUserId equals user.Id
        where session.IdHash == hash && user.Id == userId && user.IsEnabled &&
            session.RevokedAtUtc == null
        select new SessionMatch { Session = session, DisplayName = user.DisplayName };

    private CurrentSession? ToCurrentSession(AuthSession session, string? displayName) =>
        session.ExpiresAtUtc > time.GetUtcNow().UtcDateTime && !string.IsNullOrWhiteSpace(displayName)
            ? new CurrentSession(session, displayName) : null;

    private sealed class SessionMatch
    {
        public required AuthSession Session { get; init; }
        public string? DisplayName { get; init; }
    }

    /// <summary>検証済みアカウントの表示名と現在の全体ロールをプリンシパルへ反映する。</summary>
    private ClaimsPrincipal Principal(CurrentSession current, string sessionId, string scheme, IEnumerable<string?> roles)
    {
        var identity = new ClaimsIdentity([
            new Claim(ClaimTypes.NameIdentifier, current.Session.AuthUserId),
            new Claim(application.SessionClaim, sessionId)], scheme);
        identity.AddClaim(new Claim(ClaimTypes.Name, current.DisplayName));
        foreach (var role in roles)
            if (role is not null) identity.AddClaim(new Claim(ClaimTypes.Role, role));
        return new ClaimsPrincipal(identity);
    }
}
