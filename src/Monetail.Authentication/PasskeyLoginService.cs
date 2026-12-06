using System.Security.Cryptography;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;

namespace Monetail.Authentication;

/// <summary>名前入力なしのパスキー認証から、固定期限のセッションを作成する。</summary>
internal sealed class PasskeyLoginService(AuthDbContext context, UserManager<AuthUser> users,
    IPasskeyHandler<AuthUser> passkeys, PasskeyChallenges<LoginChallenge> challenges, TimeProvider time, AuthApplication application,
    ILogger<PasskeyLoginService> logger)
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
    public async Task<PasskeyResult> CompleteAsync(PasskeyChallenges<LoginChallenge>.Entry entry, string credentialJson,
        HttpContext http, CancellationToken token)
    {
        var (challenge, expiresAt) = entry;
        await using var transaction = await context.Database.BeginTransactionAsync(token);
        var result = await passkeys.PerformAssertionAsync(new PasskeyAssertionContext
        {
            HttpContext = http, CredentialJson = credentialJson, AssertionState = challenge.AssertionState
        });
        if (!result.Succeeded || expiresAt <= time.GetUtcNow()) return new(PasskeyStatus.Invalid);
        if (!result.User.IsEnabled || string.IsNullOrWhiteSpace(result.User.DisplayName) || !AuthAccountId.IsStored(result.User.Id))
            return new(PasskeyStatus.Forbidden);
        if (!(await users.AddOrUpdatePasskeyAsync(result.User, result.Passkey)).Succeeded)
            throw new InvalidOperationException("パスキーの認証状態を保存できません。");
        var now = time.GetUtcNow();
        var expires = SessionLifetime.Calculate(now, challenge.Zone);
        var id = WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(32));
        context.Sessions.Add(new AuthSession
        {
            IdHash = SessionCookieEvents.Hash(id)!, AuthUserId = result.User.Id,
            CreatedAtUtc = now.UtcDateTime, VerifiedAtUtc = now.UtcDateTime, ExpiresAtUtc = expires.UtcDateTime
        });
        await context.SaveChangesAsync(token);
        if (expiresAt <= time.GetUtcNow()) return new(PasskeyStatus.Invalid);
        if (!await context.Users.AnyAsync(row => row.Id == result.User.Id && row.IsEnabled && row.DisplayName != null, token))
            return new(PasskeyStatus.Forbidden);
        await transaction.CommitAsync(token);
        await http.SignInAsync(application.CookieScheme, SessionCookieEvents.Principal(application, result.User.Id, id),
            new AuthenticationProperties { IsPersistent = true, AllowRefresh = false, IssuedUtc = now, ExpiresUtc = expires });
        logger.LogInformation("ログインしました。認証ID={AuthUserId} 日時={OccurredAtUtc} 結果=成功",
            result.User.Id, now);
        return new(PasskeyStatus.Succeeded);
    }

    /// <summary>現在のセッションだけをDBで失効させ、Cookieを削除する。</summary>
    public async Task LogoutAsync(HttpContext http, CancellationToken token)
    {
        var hash = SessionCookieEvents.Hash(http.User.FindFirst(application.SessionClaim)?.Value)!;
        await context.Sessions.Where(row => row.IdHash == hash && row.RevokedAtUtc == null)
            .ExecuteUpdateAsync(update => update.SetProperty(row => row.RevokedAtUtc, time.GetUtcNow().UtcDateTime), token);
        await http.SignOutAsync(application.CookieScheme);
        logger.LogInformation("ログアウトしました。認証ID={AuthUserId} 日時={OccurredAtUtc} 結果=成功",
            http.User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value, time.GetUtcNow());
    }

}
