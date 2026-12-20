using System.Security.Claims;
using Microsoft.Net.Http.Headers;
using static OpenIddict.Abstractions.OpenIddictConstants;

namespace Monetail.Authentication;

/// <summary>認証情報と画面をホストごとに識別する設定。</summary>
public sealed record AuthApplication(string Name, string Identifier, string DataProtectionName,
    string SessionClaim, string OAuthScope = "", string? AdditionalReturnPath = null)
{
    // OpenIddictが発行時に除外・設定する標準Claim。内部Claimは予約接頭辞で判定する。
    private static readonly HashSet<string> DesktopOAuthReservedClaims = new(StringComparer.OrdinalIgnoreCase)
    {
        Claims.Subject,
        Claims.JwtId,
        Claims.Issuer,
        Claims.Audience,
        Claims.ExpiresAt,
        Claims.IssuedAt,
        Claims.NotBefore,
        Claims.Confirmation,
        Claims.ClientId,
        Claims.Scope
    };

    internal string CookieScheme => Identifier + ".Session";
    internal string BearerScheme => Identifier + ".Desktop";
    internal string RequestScheme => Identifier + ".Request";
    internal string CookieName(string purpose) => $"__Host-{Identifier}.{purpose}";

    internal void ValidateForWeb(bool enableDesktopOAuth)
    {
        if (string.IsNullOrWhiteSpace(Identifier))
            throw new InvalidOperationException("AuthApplication.Identifierにはアプリの識別子を指定してください。");
        try
        {
            _ = new SetCookieHeaderValue(CookieName("Session"));
        }
        catch (ArgumentException exception)
        {
            throw new InvalidOperationException("AuthApplication.IdentifierにはCookie名に使える文字を指定してください。", exception);
        }

        if (string.IsNullOrWhiteSpace(DataProtectionName))
            throw new InvalidOperationException("AuthApplication.DataProtectionNameにはアプリ固有の名前を指定してください。");
        if (string.IsNullOrWhiteSpace(SessionClaim) ||
            string.Equals(SessionClaim, ClaimTypes.NameIdentifier, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(SessionClaim, ClaimTypes.Name, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(SessionClaim, ClaimTypes.Role, StringComparison.OrdinalIgnoreCase) ||
            (enableDesktopOAuth && (DesktopOAuthReservedClaims.Contains(SessionClaim) ||
                SessionClaim.StartsWith(Claims.Prefixes.Private, StringComparison.OrdinalIgnoreCase))))
            throw new InvalidOperationException("AuthApplication.SessionClaimには既存の認証Claimと区別できる名前を指定してください。");
        if (enableDesktopOAuth && string.IsNullOrWhiteSpace(OAuthScope))
            throw new InvalidOperationException("デスクトップOAuthを有効にするにはアプリのOAuthスコープを指定してください。");
    }

    public bool IsAuthenticatedBearer(HttpContext http) =>
        http.User.Identity is { IsAuthenticated: true } identity &&
        identity.AuthenticationType == BearerScheme && http.HasStoredCurrentSession();
}
