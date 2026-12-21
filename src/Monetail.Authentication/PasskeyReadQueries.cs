using System.Text.Json;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.WebUtilities;

namespace Monetail.Authentication;

/// <summary>一覧をIdentityから読み、既定ストアの件数判定では資格情報を復元しない。</summary>
internal sealed class PasskeyReadQueries(UserManager<AuthUser> users, IUserStore<AuthUser> store)
{
    // ホストの差替えには従来どおりUserManager経由で問い合わせる。
    private AuthUserStore? RowStore => users.GetType() == typeof(UserManager<AuthUser>) ? store as AuthUserStore : null;

    internal async Task<int> CountAsync(AuthUser user, CancellationToken token) => RowStore is { } rows
        ? await rows.CountPasskeyRowsAsync(user, token)
        : (await users.GetPasskeysAsync(user)).Count;

    internal async Task<bool> AnyAsync(AuthUser user, CancellationToken token) => RowStore is { } rows
        ? await rows.HasPasskeyRowsAsync(user, token)
        : (await users.GetPasskeysAsync(user)).Count != 0;

    internal async Task<PasskeySummary[]> ListAsync(AuthUser user, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        IList<UserPasskeyInfo> keys;
        try
        {
            keys = await users.GetPasskeysAsync(user);
        }
        catch (Exception exception) when (exception is JsonException or FormatException or OverflowException ||
            exception is ArgumentOutOfRangeException && RowStore is not null)
        {
            throw new InvalidOperationException("保存済みのパスキーを復元できません。", exception);
        }

        return keys.Select(Summarize).OrderBy(key => key.CreatedAtUtc)
            .ThenBy(key => key.Id, StringComparer.Ordinal).ToArray();
    }

    private static PasskeySummary Summarize(UserPasskeyInfo key)
    {
        if (key.CredentialId is not { Length: >= 1 and <= 1024 } || string.IsNullOrWhiteSpace(key.Name))
            throw new InvalidOperationException("保存済みのパスキー一覧情報が不正です。");
        return new PasskeySummary(WebEncoders.Base64UrlEncode(key.CredentialId), key.Name, key.CreatedAt.ToUniversalTime());
    }
}
