namespace Monetail.Windows.Authentication;

/// <summary>認証ホストに登録した公開クライアントと、ローカル保護領域の識別子。</summary>
public sealed record AuthenticationApplication(string ClientId, string ApiScope, string DisplayName, string DataProtectionId);
