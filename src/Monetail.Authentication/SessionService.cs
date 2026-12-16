using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;

namespace Monetail.Authentication;

/// <summary>呼出元の確定範囲でセッションを生成・失効し、有効性も確認する。</summary>
public sealed class SessionService(AuthDbContext context, TimeProvider time)
{
    internal IssuedSession Create(string userId, DateTimeOffset now, DateTime expiresAtUtc, DateTime verifiedAtUtc)
    {
        var id = WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(32));
        var session = new AuthSession
        {
            IdHash = Hash(id)!, AuthUserId = userId, CreatedAtUtc = now.UtcDateTime,
            ExpiresAtUtc = expiresAtUtc, VerifiedAtUtc = verifiedAtUtc
        };
        context.Sessions.Add(session);
        return new(id, session);
    }

    /// <summary>検証済みセッションと同じアカウント・セッションが現在も有効か、呼出元の確定範囲内で最新のDB値を確認する。</summary>
    /// <remarks>トークンの認証や、呼出元の業務権限の判定は行わない。</remarks>
    public Task<bool> IsCurrentAsync(CurrentSession current, CancellationToken token)
    {
        var now = time.GetUtcNow().UtcDateTime;
        return (from session in context.Sessions.AsNoTracking()
                join user in context.Users.AsNoTracking() on session.AuthUserId equals user.Id
                where session.IdHash == current.Session.IdHash && user.Id == current.Session.AuthUserId &&
                    user.IsEnabled && session.RevokedAtUtc == null && session.ExpiresAtUtc > now
                select user.Id).AnyAsync(token);
    }

    internal Task<int> RevokeAsync(CurrentSession current, CancellationToken token)
    {
        var now = time.GetUtcNow().UtcDateTime;
        return context.Sessions.Where(session => session.IdHash == current.Session.IdHash &&
                session.AuthUserId == current.Session.AuthUserId && session.RevokedAtUtc == null)
            .ExecuteUpdateAsync(update => update.SetProperty(session => session.RevokedAtUtc, now), token);
    }

    internal Task<int> RevokeAllAsync(string? userId, DateTime now, CancellationToken token) =>
        context.Sessions.Where(session => (userId == null || session.AuthUserId == userId) && session.RevokedAtUtc == null)
            .ExecuteUpdateAsync(update => update.SetProperty(session => session.RevokedAtUtc, now), token);

    internal static byte[]? Hash(string? id) => id is { Length: 43 } &&
        id.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_')
            ? SHA256.HashData(Encoding.UTF8.GetBytes(id)) : null;
}

internal sealed record IssuedSession(string Id, AuthSession Session)
{
    public override string ToString() => nameof(IssuedSession);
}
