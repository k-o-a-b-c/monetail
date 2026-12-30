using System.Net.Sockets;
using Monetail.Windows.Authentication;

namespace Monetail.Windows.Presentation.Lists;

internal static class RecordReadError
{
    // 例外の生文言やURLは表示せず、一覧の既存の再試行の隣で理由だけを補う。
    internal static string Describe(Exception? error) => error switch
    {
        null => "",
        ApiConnectionException { InnerException: OperationCanceledException } or OperationCanceledException =>
            "通信がタイムアウトしました。",
        ApiConnectionException { InnerException: HttpRequestException or IOException } or HttpRequestException or SocketException =>
            "サーバーと通信できませんでした。",
        AuthenticationRejectedException or AuthenticationContextChangedException => "ログイン状態を確認してください。",
        IOException or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException => "保存された接続情報を確認できませんでした。",
        _ => "サーバーから正常な応答を取得できませんでした。"
    };
}
