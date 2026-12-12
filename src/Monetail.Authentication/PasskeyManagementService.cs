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
    IPasskeyHandler<AuthUser> passkeys, TimeProvider time,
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
    public async Task<(PasskeyResult Result, PasskeyAdditionChallenge? State)> BeginAsync(CurrentSession current, HttpContext http, CancellationToken token)
    {
        var user = await FindRecentUserAsync(current, token);
        if (user is null) return (new(PasskeyStatus.Forbidden), null);
        if ((await users.GetPasskeysAsync(user)).Count >= MaximumPasskeys) return (new(PasskeyStatus.LimitReached), null);
        var options = await passkeys.MakeCreationOptionsAsync(new PasskeyUserEntity
        {
            Id = user.Id, Name = user.DisplayName!, DisplayName = user.DisplayName!
        }, http);
        if (options.AttestationState is null) return (new(PasskeyStatus.Forbidden), null);
        return (new(PasskeyStatus.Succeeded, options.CreationOptionsJson),
            new PasskeyAdditionChallenge(user.Id, current.Session.IdHash, options.AttestationState));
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
        var user = await FindRecentUserAsync(current, token);
        if (user is null) return new(PasskeyStatus.Forbidden);
        var result = await passkeys.PerformAttestationAsync(new PasskeyAttestationContext
        {
            HttpContext = http, CredentialJson = credentialJson, AttestationState = challenge.AttestationState
        });
        if (!result.Succeeded || result.UserEntity.Id != user.Id || expiresAt <= time.GetUtcNow()) return new(PasskeyStatus.Invalid);
        if ((await users.GetPasskeysAsync(user)).Count >= MaximumPasskeys) return new(PasskeyStatus.LimitReached);
        result.Passkey.Name = PasskeyNames.ForVerifiedRegistration(result.Passkey);
        (await users.AddOrUpdatePasskeyAsync(user, result.Passkey)).RequireSuccess("パスキーを保存できません。");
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
        var user = await FindRecentUserAsync(current, token);
        if (user is null) return PasskeyRenameResult.AuthenticationChanged;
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
        var user = await FindRecentUserAsync(current, token);
        if (user is null) return PasskeyRemovalResult.AuthenticationChanged;
        var keys = await users.GetPasskeysAsync(user);
        if (!keys.Any(key => key.CredentialId.AsSpan().SequenceEqual(credentialId))) return PasskeyRemovalResult.NotFound;
        if (keys.Count <= 1) return PasskeyRemovalResult.LastPasskey;
        (await users.RemovePasskeyAsync(user, credentialId)).RequireSuccess("パスキーを削除できません。");
        if (await validator.FindRecentAsync(current, token) is null) return PasskeyRemovalResult.AuthenticationChanged;
        await sessions.RevokeAllAsync(user.Id, time.GetUtcNow().UtcDateTime, token);
        await transaction.CommitAsync(token);
        logger.LogInformation("パスキーを削除し全セッションを失効しました。認証ID={AuthUserId} 日時={OccurredAtUtc} 結果=成功", user.Id, time.GetUtcNow());
        return PasskeyRemovalResult.Removed;
    }

    // 認証の照合には追跡なしの値を使い、Identityの操作に必要なユーザーだけ取得する。
    private async Task<AuthUser?> FindRecentUserAsync(CurrentSession current, CancellationToken token) =>
        await validator.FindRecentAsync(current, token) is null
            ? null : await context.Users.FindAsync([current.Session.AuthUserId], token);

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
