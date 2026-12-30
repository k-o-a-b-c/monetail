namespace Monetail.Windows.Authentication;

/// <summary>取得条件で容量を減らせるのは検索の成功本文だけ。</summary>
public enum ResponseSizeFailure { None, FixedResponse, SearchResult }

/// <summary>通信障害と不正な応答。保存済み認証の失効とは区別する。</summary>
public sealed class ApiConnectionException : Exception
{
    public ResponseSizeFailure SizeFailure { get; init; }

    public ApiConnectionException() : this(null) { }
    public ApiConnectionException(Exception? cause) : base("サーバーに接続できません。接続先と通信状態を確認してください。", cause) { }
}
