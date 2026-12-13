using Microsoft.EntityFrameworkCore;

namespace Monetail.Authentication;

/// <summary>元のブラウザー認証を再照合し、独立したWindowsセッションを確定する。</summary>
internal sealed class DesktopAuthorizationService(AuthDbContext context, SessionValidator validator,
    SessionService sessions, TimeProvider time)
{
    internal async Task<IssuedSession?> AuthorizeAsync(string? userId, string? sourceId, CancellationToken token)
    {
        await using var transaction = await context.Database.BeginTransactionAsync(token);
        var current = await validator.FindAsync(userId, sourceId, token);
        if (current is null)
            return null;

        var issued = sessions.Create(current.Session.AuthUserId, time.GetUtcNow(),
            current.Session.ExpiresAtUtc, current.Session.VerifiedAtUtc);
        await context.SaveChangesAsync(token);
        if (await validator.FindAsync(userId, sourceId, token) is null)
            return null;

        await transaction.CommitAsync(token);
        return issued;
    }
}
