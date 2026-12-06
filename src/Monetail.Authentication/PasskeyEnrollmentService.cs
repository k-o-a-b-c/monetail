using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Monetail.Authentication;

/// <summary>登録リンクの対象へパスキーを登録し、成功時だけ利用可能にする。</summary>
internal sealed class PasskeyEnrollmentService(AuthDbContext context, UserManager<AuthUser> users,
    IPasskeyHandler<AuthUser> passkeys, PasskeyChallenges<EnrollmentChallenge> challenges, TimeProvider time,
    ILogger<PasskeyEnrollmentService> logger)
{
    /// <summary>有効な登録リンクの対象に固定した、端末向けの作成オプションを発行する。</summary>
    public async Task<PasskeyResult> BeginAsync(string? code, string? displayName, HttpContext http, CancellationToken token)
    {
        if (code is null || code.Length != 43 || code.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not '-' and not '_'))
            return new(PasskeyStatus.Invalid);
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(code));
        var stored = await context.EnrollmentCodes.SingleOrDefaultAsync(row => row.CodeHash == hash, token);
        if (!IsUsable(stored)) return new(PasskeyStatus.Invalid);
        var target = await FindTargetAsync(stored!.AuthUserId, token);
        if (target is null) return new(PasskeyStatus.Invalid);
        var name = target.DisplayName ?? AuthText.Normalize(displayName);
        if (string.IsNullOrWhiteSpace(name) || name.Length > AuthUser.DisplayNameMaxLength) return new(PasskeyStatus.Invalid);
        var options = await passkeys.MakeCreationOptionsAsync(new PasskeyUserEntity
        {
            Id = target.Id, Name = name, DisplayName = name
        }, http);
        if (options.AttestationState is null) return new(PasskeyStatus.Invalid);
        return challenges.Issue(http, new EnrollmentChallenge(target.Id, name, hash, options.AttestationState))
            ? new(PasskeyStatus.Succeeded, options.CreationOptionsJson) : new(PasskeyStatus.RateLimited);
    }

    /// <summary>標準検証後に、表示名・パスキー・利用可否・コード消費を一つのトランザクションで確定する。</summary>
    public async Task<PasskeyResult> CompleteAsync(HttpContext http, CancellationToken token)
    {
        var attempt = await AuthJson.ReadVerificationAsync(http, challenges);
        if (attempt is null) return new(PasskeyStatus.Invalid);
        var (entry, credentialJson) = attempt.Value;
        var (challenge, expiresAt) = entry;
        await using var transaction = await context.Database.BeginTransactionAsync(token);
        var code = await context.EnrollmentCodes.SingleOrDefaultAsync(row => row.CodeHash == challenge.CodeHash, token);
        if (!IsUsable(code) || code!.AuthUserId != challenge.AuthUserId) return new(PasskeyStatus.Invalid);
        var target = await FindTargetAsync(challenge.AuthUserId, token);
        if (target is null) return new(PasskeyStatus.Invalid);
        var result = await passkeys.PerformAttestationAsync(new PasskeyAttestationContext
        {
            HttpContext = http, CredentialJson = credentialJson, AttestationState = challenge.AttestationState
        });
        if (!result.Succeeded || result.UserEntity.Id != challenge.AuthUserId ||
            expiresAt <= time.GetUtcNow()) return new(PasskeyStatus.Invalid);
        if (!IsUsable(code) || await FindTargetAsync(challenge.AuthUserId, token) is null)
            return new(PasskeyStatus.Forbidden);
        result.Passkey.Name = PasskeyNames.ForVerifiedRegistration(result.Passkey);
        var user = target;
        if (!(await users.AddOrUpdatePasskeyAsync(user, result.Passkey)).Succeeded)
            throw new InvalidOperationException("パスキーの保存に失敗しました。");
        if (code.Purpose != EnrollmentCode.RecoveryPurpose) user.DisplayName ??= challenge.DisplayName;
        user.IsEnabled = true;
        code.ConsumedAtUtc = time.GetUtcNow().UtcDateTime;
        if (!(await users.UpdateAsync(user)).Succeeded)
            throw new InvalidOperationException("アカウントの有効化に失敗しました。");
        await context.SaveChangesAsync(token);
        await transaction.CommitAsync(token);
        logger.LogInformation("パスキーを登録しました。認証ID={AuthUserId} 日時={OccurredAtUtc} 結果=成功",
            user.Id, time.GetUtcNow());
        return new(PasskeyStatus.Succeeded);
    }

    /// <summary>登録待ちでパスキーのないアカウントを取得する。</summary>
    private async Task<AuthUser?> FindTargetAsync(string id, CancellationToken token)
    {
        var user = await users.FindByIdAsync(id);
        if (user is null || user.IsEnabled || (await users.GetPasskeysAsync(user)).Count > 0) return null;
        return user;
    }

    /// <summary>登録用途・未使用・未失効・期限内のコードだけを受け付ける。</summary>
    private bool IsUsable(EnrollmentCode? code) => code is not null &&
        code.Purpose is EnrollmentCode.InvitationPurpose or EnrollmentCode.InitialAdminPurpose or EnrollmentCode.RecoveryPurpose &&
        code.ConsumedAtUtc is null && code.RevokedAtUtc is null && code.ExpiresAtUtc > time.GetUtcNow().UtcDateTime;

}
