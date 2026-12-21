using System.Text.Json;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace Monetail.Authentication;

/// <summary>標準Identityの保存処理を使い、鍵の存在と検証対象の保存異常を区別する。</summary>
internal sealed class AuthUserStore(AuthDbContext context, IdentityErrorDescriber errors)
    : UserStore<AuthUser, IdentityRole, AuthDbContext>(context, errors)
{
    public override Task<AuthUser?> FindByPasskeyIdAsync(byte[] credentialId, CancellationToken cancellationToken) =>
        ReadStoredAsync(base.FindByPasskeyIdAsync(credentialId, cancellationToken));

    public override async Task<UserPasskeyInfo?> FindPasskeyAsync(AuthUser user, byte[] credentialId, CancellationToken cancellationToken)
    {
        var passkey = await ReadStoredAsync(base.FindPasskeyAsync(user, credentialId, cancellationToken));
        // 検証対象の明白な欠損だけを判定し、公開鍵の形式と署名検証はIdentityに委ねる。
        if (passkey is not null && passkey.PublicKey is not { Length: > 0 })
            throw new StoredPasskeyFailure();
        return passkey;
    }

    private static async Task<T?> ReadStoredAsync<T>(Task<T?> read) where T : class
    {
        try
        {
            return await read;
        }
        catch (Exception exception) when (exception is JsonException or FormatException or OverflowException or
            ArgumentOutOfRangeException or InvalidOperationException)
        {
            // Identityが検証結果へ例外を包んでも、保存先での復元障害と分かるようにする。
            throw new StoredPasskeyFailure(exception);
        }
    }

    internal sealed class StoredPasskeyFailure(Exception? cause = null)
        : Exception("保存済みのパスキーを復元できません。", cause);

    internal Task<int> CountPasskeyRowsAsync(AuthUser user, CancellationToken token) =>
        Context.UserPasskeys.CountAsync(key => key.UserId == user.Id, token);

    internal Task<bool> HasPasskeyRowsAsync(AuthUser user, CancellationToken token) =>
        Context.UserPasskeys.AnyAsync(key => key.UserId == user.Id, token);
}
