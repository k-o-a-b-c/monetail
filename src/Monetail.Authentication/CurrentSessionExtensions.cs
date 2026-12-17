using System.Diagnostics.CodeAnalysis;

namespace Monetail.Authentication;

/// <summary>認証処理が現在のHTTP要求で検証したセッションを取得する。</summary>
public static class CurrentSessionExtensions
{
    private static readonly Type SessionKey = typeof(CurrentSession);

    /// <summary>認証を要求するエンドポイントで、検証済みセッションを取得する。</summary>
    /// <exception cref="InvalidOperationException">検証済みセッションが要求にない場合。</exception>
    public static CurrentSession GetCurrentSession(this HttpContext http) =>
        http.TryGetCurrentSession(out var current)
            ? current
            : throw new InvalidOperationException("要求に検証済みの認証セッションがありません。");

    /// <summary>認証済み・未認証の両方を扱う処理で、検証済みセッションの有無を確認する。</summary>
    public static bool TryGetCurrentSession(this HttpContext http, [NotNullWhen(true)] out CurrentSession? current)
    {
        current = http.Items.TryGetValue(SessionKey, out var value) ? value as CurrentSession : null;
        return current is not null;
    }

    internal static void SetCurrentSession(this HttpContext http, CurrentSession current) =>
        http.Items[SessionKey] = current;

    internal static bool HasStoredCurrentSession(this HttpContext http) =>
        http.Items.ContainsKey(SessionKey);
}
