using System.Security.Cryptography;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;

namespace Monetail.Authentication;

/// <summary>本人へ公開するパスキーの識別子・表示名・登録日時だけを保持する。</summary>
internal sealed record PasskeySummary(string Id, string Name, DateTimeOffset CreatedAtUtc);

/// <summary>本人によるパスキー削除の結果をHTTP受付へ渡す。</summary>
internal enum PasskeyRemovalResult { Removed, NotFound, LastPasskey, AuthenticationChanged }

internal enum PasskeyRenameResult { Renamed, NotFound, AuthenticationChanged }

/// <summary>現在の本人のパスキーを一覧・追加・名前変更・削除し、削除時は全セッションを失効させる。</summary>
internal sealed class PasskeyManagementService(AuthDbContext context, UserManager<AuthUser> users,
    IPasskeyHandler<AuthUser> passkeys, PasskeyChallenges<PasskeyAdditionChallenge> challenges, TimeProvider time,
    SessionValidator validator, SessionService sessions,
    ILogger<PasskeyManagementService> logger, IUserStore<AuthUser> store)
{
    private const int MaximumPasskeys = 20;

    /// <summary>現在の本人のパスキーだけを、公開鍵や検証用データを含めず返す。</summary>
    public async Task<PasskeySummary[]> ListAsync(CurrentSession current, CancellationToken token)
    {
        var user = await context.Users.AsNoTracking().SingleAsync(row => row.Id == current.Session.AuthUserId, token);
        return (await users.GetPasskeysAsync(user))
            .Select(key => new PasskeySummary(WebEncoders.Base64UrlEncode(key.CredentialId),
                key.Name ?? throw new InvalidOperationException("保存済みのパスキー名が不正です。"), key.CreatedAt.ToUniversalTime()))
            .OrderBy(key => key.CreatedAtUtc).ThenBy(key => key.Id, StringComparer.Ordinal).ToArray();
    }

    /// <summary>直近に確認した本人とセッションへ、新しいパスキーの作成を結び付ける。</summary>
    public async Task<PasskeyResult> BeginAsync(CurrentSession current, HttpContext http, CancellationToken token)
    {
        var latest = await validator.FindRecentAsync(current, token);
        if (latest is null) return new(PasskeyStatus.Forbidden);
        var user = (await context.Users.FindAsync([latest.Session.AuthUserId], token))!;
        if ((await users.GetPasskeysAsync(user)).Count >= MaximumPasskeys) return new(PasskeyStatus.LimitReached);
        var options = await passkeys.MakeCreationOptionsAsync(new PasskeyUserEntity
        {
            Id = user.Id, Name = latest.DisplayName, DisplayName = latest.DisplayName
        }, http);
        if (options.AttestationState is null) return new(PasskeyStatus.Forbidden);
        return challenges.Issue(http, new PasskeyAdditionChallenge(user.Id, current.Session.IdHash, options.AttestationState))
            ? new(PasskeyStatus.Succeeded, options.CreationOptionsJson) : new(PasskeyStatus.RateLimited);
    }

    /// <summary>標準の登録検証後も本人・期限を確認し、同じアカウントへ鍵だけを追加する。</summary>
    public async Task<PasskeyResult> CompleteAsync(PasskeyChallenges<PasskeyAdditionChallenge>.Entry entry, string credentialJson,
        CurrentSession current, HttpContext http, CancellationToken token)
    {
        var (challenge, expiresAt) = entry;
        if (challenge.AuthUserId != current.Session.AuthUserId ||
            !CryptographicOperations.FixedTimeEquals(challenge.SessionHash, current.Session.IdHash))
            return new(PasskeyStatus.Invalid);
        await using var transaction = await context.Database.BeginTransactionAsync(token);
        var latest = await validator.FindRecentAsync(current, token);
        if (latest is null) return new(PasskeyStatus.Forbidden);
        var user = (await context.Users.FindAsync([latest.Session.AuthUserId], token))!;
        var result = await passkeys.PerformAttestationAsync(new PasskeyAttestationContext
        {
            HttpContext = http, CredentialJson = credentialJson, AttestationState = challenge.AttestationState
        });
        if (!result.Succeeded || result.UserEntity.Id != user.Id || expiresAt <= time.GetUtcNow()) return new(PasskeyStatus.Invalid);
        if ((await users.GetPasskeysAsync(user)).Count >= MaximumPasskeys) return new(PasskeyStatus.LimitReached);
        result.Passkey.Name = PasskeyNames.ForVerifiedRegistration(result.Passkey);
        if (!(await users.AddOrUpdatePasskeyAsync(user, result.Passkey)).Succeeded)
            throw new InvalidOperationException("パスキーを保存できません。");
        if (expiresAt <= time.GetUtcNow()) return new(PasskeyStatus.Invalid);
        if (await validator.FindRecentAsync(current, token) is null) return new(PasskeyStatus.Forbidden);
        await transaction.CommitAsync(token);
        logger.LogInformation("パスキーを追加しました。認証ID={AuthUserId} 日時={OccurredAtUtc} 結果=成功", user.Id, time.GetUtcNow());
        return new(PasskeyStatus.Succeeded);
    }

    /// <summary>SQLite書込トランザクション内で現在の本人の鍵を読み、表示名だけを変更する。</summary>
    public async Task<PasskeyRenameResult> RenameAsync(string id, string name, CurrentSession current, CancellationToken token)
    {
        var credentialId = DecodeId(id);
        if (credentialId is null) return PasskeyRenameResult.NotFound;
        await using var transaction = await context.Database.BeginTransactionAsync(token);
        var latest = await validator.FindRecentAsync(current, token);
        if (latest is null) return PasskeyRenameResult.AuthenticationChanged;
        var user = (await context.Users.FindAsync([latest.Session.AuthUserId], token))!;
        var key = (await users.GetPasskeysAsync(user)).SingleOrDefault(key => key.CredentialId.AsSpan().SequenceEqual(credentialId));
        if (key is null) return PasskeyRenameResult.NotFound;
        if (key.Name != name)
        {
            key.Name = name;
            // UserManagerの更新はアカウント全体も保存するため、名前変更では鍵ストアだけを使う。
            if (store is not IUserPasskeyStore<AuthUser> keyStore)
                throw new InvalidOperationException("パスキー保存先を確認できません。");
            await keyStore.AddOrUpdatePasskeyAsync(user, key, token);
            await context.SaveChangesAsync(token);
        }
        if (await validator.FindRecentAsync(current, token) is null) return PasskeyRenameResult.AuthenticationChanged;
        await transaction.CommitAsync(token);
        return PasskeyRenameResult.Renamed;
    }

    /// <summary>最後の鍵を残して本人の鍵を削除し、全セッションを同時に失効させる。</summary>
    public async Task<PasskeyRemovalResult> RemoveAsync(string id, CurrentSession current, CancellationToken token)
    {
        var credentialId = DecodeId(id);
        if (credentialId is null) return PasskeyRemovalResult.NotFound;
        await using var transaction = await context.Database.BeginTransactionAsync(token);
        var latest = await validator.FindRecentAsync(current, token);
        if (latest is null) return PasskeyRemovalResult.AuthenticationChanged;
        var user = (await context.Users.FindAsync([latest.Session.AuthUserId], token))!;
        var keys = await users.GetPasskeysAsync(user);
        if (!keys.Any(key => key.CredentialId.AsSpan().SequenceEqual(credentialId))) return PasskeyRemovalResult.NotFound;
        if (keys.Count <= 1) return PasskeyRemovalResult.LastPasskey;
        if (!(await users.RemovePasskeyAsync(user, credentialId)).Succeeded)
            throw new InvalidOperationException("パスキーを削除できません。");
        if (await validator.FindRecentAsync(current, token) is null) return PasskeyRemovalResult.AuthenticationChanged;
        await sessions.RevokeAllAsync(user.Id, time.GetUtcNow().UtcDateTime, token);
        await transaction.CommitAsync(token);
        logger.LogInformation("パスキーを削除し全セッションを失効しました。認証ID={AuthUserId} 日時={OccurredAtUtc} 結果=成功", user.Id, time.GetUtcNow());
        return PasskeyRemovalResult.Removed;
    }

    /// <summary>パスキー識別子を長さ制限付きで検証し、標準のbase64urlから復元する。</summary>
    private static byte[]? DecodeId(string id)
    {
        if (id.Length is 0 or > 1366 || id.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not '-' and not '_')) return null;
        try
        {
            var bytes = WebEncoders.Base64UrlDecode(id);
            return bytes.Length is > 0 and <= 1024 && WebEncoders.Base64UrlEncode(bytes) == id ? bytes : null;
        }
        catch (FormatException) { return null; }
    }

}
