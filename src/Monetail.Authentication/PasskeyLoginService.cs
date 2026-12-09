using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Monetail.Authentication;

/// <summary>名前入力なしのパスキー認証から、固定期限のセッションを作成する。</summary>
internal sealed class PasskeyLoginService(AuthDbContext context, UserManager<AuthUser> users,
    IPasskeyHandler<AuthUser> passkeys, PasskeyChallenges<LoginChallenge> challenges, TimeProvider time,
    SessionService sessions, SessionValidator validator)
{
    /// <summary>本人を先に指定せず、端末の地域を一時的に結び付けた認証オプションを発行する。</summary>
    public async Task<PasskeyResult> BeginAsync(string? timeZone, HttpContext http)
    {
        var options = await passkeys.MakeRequestOptionsAsync(null, http);
        if (options.AssertionState is null) return new(PasskeyStatus.Invalid);
        return challenges.Issue(http, new LoginChallenge(options.AssertionState, SessionLifetime.ResolveTimeZone(timeZone)))
            ? new(PasskeyStatus.Succeeded, options.RequestOptionsJson) : new(PasskeyStatus.RateLimited);
    }

    /// <summary>標準の署名検証と鍵状態更新・セッション保存を同じ書込トランザクションで行う。</summary>
    public async Task<(PasskeyStatus Status, IssuedSession? Session)> CompleteAsync(
        PasskeyChallenges<LoginChallenge>.Entry entry, string credentialJson, HttpContext http, CancellationToken token)
    {
        var (challenge, expiresAt) = entry;
        await using var transaction = await context.Database.BeginTransactionAsync(token);
        var result = await passkeys.PerformAssertionAsync(new PasskeyAssertionContext
        {
            HttpContext = http, CredentialJson = credentialJson, AssertionState = challenge.AssertionState
        });
        if (!result.Succeeded || expiresAt <= time.GetUtcNow()) return (PasskeyStatus.Invalid, null);
        if (!SessionValidator.IsActiveAccount(result.User)) return (PasskeyStatus.Forbidden, null);
        if (!(await users.AddOrUpdatePasskeyAsync(result.User, result.Passkey)).Succeeded)
            throw new InvalidOperationException("パスキーの認証状態を保存できません。");
        var now = time.GetUtcNow();
        var expires = SessionLifetime.Calculate(now, challenge.Zone);
        var issued = sessions.Create(result.User.Id, now, expires.UtcDateTime, now.UtcDateTime);
        await context.SaveChangesAsync(token);
        if (expiresAt <= time.GetUtcNow()) return (PasskeyStatus.Invalid, null);
        if (await validator.FindAsync(result.User.Id, issued.Id, token) is null) return (PasskeyStatus.Forbidden, null);
        await transaction.CommitAsync(token);
        return (PasskeyStatus.Succeeded, issued);
    }
}
