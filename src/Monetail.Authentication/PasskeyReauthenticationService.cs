using System.Security.Cryptography;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Monetail.Authentication;

/// <summary>現在の本人をパスキーで再確認し、既存セッションの確認日時だけを更新する。</summary>
internal sealed class PasskeyReauthenticationService(AuthDbContext context, UserManager<AuthUser> users,
    IPasskeyHandler<AuthUser> passkeys, PasskeyChallenges<ReauthenticationChallenge> challenges, TimeProvider time,
    ILogger<PasskeyReauthenticationService> logger)
{
    /// <summary>現在の本人のパスキーだけを使う再確認を、既存セッションに結び付けて開始する。</summary>
    public async Task<PasskeyResult> BeginAsync(HttpContext http, CancellationToken token)
    {
        var current = (CurrentSession)http.Items[typeof(CurrentSession)]!;
        var user = await context.Users.AsNoTracking().SingleOrDefaultAsync(row => row.Id == current.Session.AuthUserId, token);
        if (user is null || !user.IsEnabled) return new(PasskeyStatus.Forbidden);
        var options = await passkeys.MakeRequestOptionsAsync(user, http);
        if (options.AssertionState is null) return new(PasskeyStatus.Forbidden);
        return challenges.Issue(http, new ReauthenticationChallenge(options.AssertionState, user.Id, current.Session.IdHash))
            ? new(PasskeyStatus.Succeeded, options.RequestOptionsJson) : new(PasskeyStatus.RateLimited);
    }

    /// <summary>同じ本人・セッションの署名を検証し、鍵状態と確認日時を同じトランザクションで更新する。</summary>
    public async Task<PasskeyResult> CompleteAsync(HttpContext http, CancellationToken token)
    {
        var current = (CurrentSession)http.Items[typeof(CurrentSession)]!;
        var attempt = await AuthJson.ReadVerificationAsync(http, challenges);
        if (attempt is null) return new(PasskeyStatus.Invalid);
        var (entry, credentialJson) = attempt.Value;
        var (challenge, expiresAt) = entry;
        if (challenge.AuthUserId != current.Session.AuthUserId ||
            !CryptographicOperations.FixedTimeEquals(challenge.SessionHash, current.Session.IdHash))
            return new(PasskeyStatus.Invalid);
        await using var transaction = await context.Database.BeginTransactionAsync(token);
        var result = await passkeys.PerformAssertionAsync(new PasskeyAssertionContext
        {
            HttpContext = http, CredentialJson = credentialJson, AssertionState = challenge.AssertionState
        });
        var now = time.GetUtcNow();
        if (!result.Succeeded || result.User.Id != challenge.AuthUserId ||
            expiresAt <= now) return new(PasskeyStatus.Invalid);
        if (!result.User.IsEnabled) return new(PasskeyStatus.Forbidden);
        if (!(await users.AddOrUpdatePasskeyAsync(result.User, result.Passkey)).Succeeded)
            throw new InvalidOperationException("パスキーの認証状態を保存できません。");
        now = time.GetUtcNow();
        if (expiresAt <= now) return new(PasskeyStatus.Invalid);
        var updated = await context.Sessions.Where(row => row.IdHash == challenge.SessionHash &&
            row.AuthUserId == challenge.AuthUserId && row.RevokedAtUtc == null && row.ExpiresAtUtc > now.UtcDateTime)
            .ExecuteUpdateAsync(update => update.SetProperty(row => row.VerifiedAtUtc, now.UtcDateTime), token);
        if (updated != 1 || !await context.Users.AnyAsync(row => row.Id == challenge.AuthUserId && row.IsEnabled, token))
            return new(PasskeyStatus.Forbidden);
        await transaction.CommitAsync(token);
        logger.LogInformation("本人を再確認しました。認証ID={AuthUserId} 日時={OccurredAtUtc} 結果=成功",
            challenge.AuthUserId, now);
        return new(PasskeyStatus.Succeeded);
    }

}
