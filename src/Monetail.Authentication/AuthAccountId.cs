namespace Monetail.Authentication;

/// <summary>Identityの文字列キーをSQLiteのUUID表記に揃える。</summary>
public static class AuthAccountId
{
    internal static string New() => ForStorage(Guid.NewGuid());

    public static string ForStorage(Guid id) => id.ToString("D").ToUpperInvariant();

    internal static bool IsStored(string id) =>
        Guid.TryParseExact(id, "D", out var value) && value.Version == 4 &&
        value.Variant is >= 8 and <= 11 && id == ForStorage(value);

    public static string ForApi(string id) => IsStored(id)
        ? id.ToLowerInvariant()
        : throw new InvalidOperationException("保存済みの認証IDが不正です。");
}
