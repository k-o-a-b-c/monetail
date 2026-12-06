using System.Security.Cryptography;
using Microsoft.AspNetCore.WebUtilities;

namespace Monetail.Authentication;

internal sealed record LoginChallenge(string AssertionState, TimeZoneInfo Zone);
internal sealed record ReauthenticationChallenge(string AssertionState, string AuthUserId, byte[] SessionHash);
internal sealed record PasskeyAdditionChallenge(string AuthUserId, byte[] SessionHash, string AttestationState);
internal sealed record EnrollmentChallenge(string AuthUserId, string DisplayName, byte[] CodeHash, string AttestationState);
internal sealed record SelfRegistrationChallenge(string AuthUserId, string DisplayName, string AttestationState);

/// <summary>用途型ごとに独立したメモリに、ブラウザーのCookieに対応する状態を保持する。</summary>
internal sealed class PasskeyChallenges<T>(TimeProvider time, string cookieName)
{
    private readonly object gate = new();
    private readonly Dictionary<string, Entry> entries = new(StringComparer.Ordinal);

    internal sealed record Entry(T State, DateTimeOffset ExpiresAtUtc);

    internal bool Issue(HttpContext http, T state)
    {
        var id = Add(state, http.Request.Cookies[cookieName], out var expires);
        if (id is null) return false;
        http.Response.Cookies.Append(cookieName, id, Cookie(expires));
        return true;
    }

    internal Entry? Take(HttpContext http)
    {
        var entry = Take(http.Request.Cookies[cookieName]);
        http.Response.Cookies.Delete(cookieName, Cookie(null));
        return entry;
    }

    internal string? Add(T state, string? previous, out DateTimeOffset expires)
    {
        lock (gate)
        {
            var now = time.GetUtcNow();
            expires = now.AddMinutes(5);
            foreach (var key in entries.Where(pair => pair.Value.ExpiresAtUtc <= now)
                .Select(pair => pair.Key).ToArray()) entries.Remove(key);
            if (previous is not null) entries.Remove(previous);
            if (entries.Count >= 1024) return null;
            var id = WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(32));
            entries.Add(id, new Entry(state, expires));
            return id;
        }
    }

    internal Entry? Take(string? id)
    {
        lock (gate)
            return id is not null && entries.Remove(id, out var entry) && entry.ExpiresAtUtc > time.GetUtcNow()
                ? entry : null;
    }

    private static CookieOptions Cookie(DateTimeOffset? expires) => new()
    {
        Secure = true, HttpOnly = true, SameSite = SameSiteMode.Lax, Path = "/", Expires = expires
    };
}

internal enum PasskeyStatus { Succeeded, Invalid, Forbidden, LimitReached, RateLimited }

internal readonly record struct PasskeyResult(PasskeyStatus Status, string? Options = null)
{
    internal IResult ToResponse(string detail) => Status switch
    {
        PasskeyStatus.Invalid => AuthProblems.Create(400, detail),
        PasskeyStatus.Forbidden => AuthProblems.Create(403, detail),
        PasskeyStatus.LimitReached => AuthProblems.Create(409, "パスキーは20個まで登録できます。"),
        PasskeyStatus.RateLimited => Results.StatusCode(429),
        _ => Options is null ? Results.NoContent() : Results.Content(Options, "application/json")
    };
}
