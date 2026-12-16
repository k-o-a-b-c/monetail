using System.Net;

namespace Monetail.Authentication;

/// <summary>パスキー登録に使う固定オリジンと、信頼する配備設定を保持する。</summary>
public sealed class PasskeySettings
{
    /// <summary>ホストが招待リンクなどの作成に使う、検証済みの固定HTTPSオリジン。</summary>
    public Uri Origin { get; }

    internal string RpId { get; }
    internal string DataProtectionKeysPath { get; }
    internal IPAddress[] TrustedProxies { get; }

    private PasskeySettings(Uri origin, string rpId, string dataProtectionKeysPath, IPAddress[] trustedProxies)
    {
        Origin = origin;
        RpId = rpId;
        DataProtectionKeysPath = dataProtectionKeysPath;
        TrustedProxies = trustedProxies;
    }

    /// <summary>通常起動に必須の固定HTTPS設定を検証する。</summary>
    internal static PasskeySettings Read(IConfiguration configuration)
    {
        var section = configuration.GetSection("Passkeys");
        var origin = ReadOrigin(configuration);
        var rpId = section["RpId"];
        if (Uri.CheckHostName(rpId) != UriHostNameType.Dns ||
            !string.Equals(origin.IdnHost, rpId, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Passkeys:RpIdにはOriginと同じホスト名を指定してください。");
        var keys = section["DataProtectionKeysPath"];
        if (string.IsNullOrWhiteSpace(keys) || !Path.IsPathFullyQualified(keys))
            throw new InvalidOperationException("Passkeys:DataProtectionKeysPathにキー保存先の絶対パスを指定してください。");
        var proxies = new List<IPAddress>();
        foreach (var entry in section.GetSection("TrustedProxies").GetChildren())
        {
            if (!IPAddress.TryParse(entry.Value, out var address))
                throw new InvalidOperationException("Passkeys:TrustedProxiesにはプロキシのIPアドレスを指定してください。");
            proxies.Add(address);
        }
        return new PasskeySettings(origin, rpId!.ToLowerInvariant(), keys, proxies.ToArray());
    }

    /// <summary>URL発行CLIでも、他のWeb認証設定を要求せず固定HTTPS Originだけを検証する。</summary>
    public static Uri ReadOrigin(IConfiguration configuration)
    {
        if (!Uri.TryCreate(configuration["Passkeys:Origin"], UriKind.Absolute, out var origin) ||
            origin.Scheme != "https" || origin.AbsolutePath != "/" || Uri.CheckHostName(origin.IdnHost) != UriHostNameType.Dns ||
            origin.UserInfo.Length > 0 || origin.Query.Length > 0 || origin.Fragment.Length > 0)
            throw new InvalidOperationException("Passkeys:Originに固定HTTPSオリジンを指定してください。");
        return origin;
    }

    /// <summary>HTTP要求が設定したHTTPSオリジンへの要求か判定する。</summary>
    internal bool Matches(HttpRequest request) => request.IsHttps &&
        Uri.TryCreate($"https://{request.Host}", UriKind.Absolute, out var actual) &&
        string.Equals(actual.GetLeftPart(UriPartial.Authority), Origin.GetLeftPart(UriPartial.Authority),
            StringComparison.OrdinalIgnoreCase);
}
