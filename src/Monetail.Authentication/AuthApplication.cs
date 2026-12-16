namespace Monetail.Authentication;

/// <summary>認証情報と画面をホストごとに識別する設定。</summary>
public sealed record AuthApplication(string Name, string Identifier, string DataProtectionName,
    string SessionClaim, string OAuthScope = "", string? AdditionalReturnPath = null)
{
    internal string CookieScheme => Identifier + ".Session";
    internal string BearerScheme => Identifier + ".Desktop";
    internal string RequestScheme => Identifier + ".Request";
    internal string CookieName(string purpose) => $"__Host-{Identifier}.{purpose}";

    public bool IsAuthenticatedBearer(HttpContext http) =>
        http.User.Identity is { IsAuthenticated: true } identity &&
        identity.AuthenticationType == BearerScheme && http.Items.ContainsKey(typeof(CurrentSession));
}
