using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Monetail.Authentication;

/// <summary>検証済みパスキーと一般アカウントを、一つの書込で確定する。</summary>
internal sealed class SelfRegistrationService(AuthDbContext context, UserManager<AuthUser> users,
    IPasskeyHandler<AuthUser> passkeys, PasskeyChallenges<SelfRegistrationChallenge> challenges,
    RegistrationSettings settings, TimeProvider time, ILogger<SelfRegistrationService> logger)
{
    /// <summary>DBへアカウントを作らず、表示名と候補認証IDをチャレンジへ固定する。</summary>
    public async Task<PasskeyResult> BeginAsync(string? displayName, HttpContext http)
    {
        if (settings.Mode != RegistrationMode.Public) return new(PasskeyStatus.Forbidden);
        var name = AuthText.Normalize(displayName);
        if (name is null || name.Length > AuthUser.DisplayNameMaxLength)
            return new(PasskeyStatus.Invalid);
        var id = AuthAccountId.New();
        var options = await passkeys.MakeCreationOptionsAsync(new PasskeyUserEntity
        {
            Id = id, Name = name, DisplayName = name
        }, http);
        if (options.AttestationState is null) return new(PasskeyStatus.Invalid);
        return challenges.Issue(http, new SelfRegistrationChallenge(id, name, options.AttestationState))
            ? new(PasskeyStatus.Succeeded, options.CreationOptionsJson) : new(PasskeyStatus.RateLimited);
    }

    /// <summary>消費済みチャレンジで資格情報を検証し、排他的なSQLite書込で資格情報の重複を防いで保存する。</summary>
    public async Task<PasskeyResult> CompleteAsync(PasskeyChallenges<SelfRegistrationChallenge>.Entry entry, string credentialJson,
        HttpContext http, CancellationToken token)
    {
        var (challenge, expiresAt) = entry;
        var result = await passkeys.PerformAttestationAsync(new PasskeyAttestationContext
        {
            HttpContext = http, CredentialJson = credentialJson, AttestationState = challenge.AttestationState
        });
        if (!result.Succeeded || result.UserEntity.Id != challenge.AuthUserId || expiresAt <= time.GetUtcNow())
            return new(PasskeyStatus.Invalid);

        // Microsoft.Data.Sqliteの既定はBEGIN IMMEDIATE。資格情報の重複確認前に書込権を確保する。
        await using var transaction = await context.Database.BeginTransactionAsync(token);
        if (expiresAt <= time.GetUtcNow()) return new(PasskeyStatus.Invalid);
        // 標準検証後に別要求が同じ鍵を登録した場合も、他アカウントへ付け替えない。
        if (await users.FindByPasskeyIdAsync(result.Passkey.CredentialId) is not null)
            return new(PasskeyStatus.Invalid);
        var user = new AuthUser { Id = challenge.AuthUserId, UserName = challenge.AuthUserId, DisplayName = challenge.DisplayName };
        RequireSuccess(await users.CreateAsync(user));
        result.Passkey.Name = PasskeyNames.ForVerifiedRegistration(result.Passkey);
        RequireSuccess(await users.AddOrUpdatePasskeyAsync(user, result.Passkey));
        user.IsEnabled = true;
        RequireSuccess(await users.UpdateAsync(user));
        await transaction.CommitAsync(token);
        logger.LogInformation("匿名自己登録が完了しました。認証ID={AuthUserId} 日時={OccurredAtUtc} 結果=成功", user.Id, time.GetUtcNow());
        return new(PasskeyStatus.Succeeded);
    }

    private static void RequireSuccess(IdentityResult result)
    {
        if (!result.Succeeded) throw new InvalidOperationException("自己登録を保存できませんでした。");
    }

}
