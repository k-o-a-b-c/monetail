using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using Monetail.Windows.Client.Transport;
using Monetail.Windows.Authentication;

namespace Monetail.Windows.Presentation.Lists;

internal static class RecordReadError
{
    internal static ReadFailure ClassifyRequest(HttpStatusCode status, string? code) =>
        status == HttpStatusCode.BadRequest && code == "invalid_cursor" ? ReadFailure.InvalidCursor : ReadFailure.Failure;

    internal static ReadFailure Classify(Exception error) => error is ApiConnectionException or LedgerRequestException
        or AuthenticationRejectedException or AuthenticationContextChangedException or PeopleRequestException or PaymentMethodRequestException
        or CategoryRequestException or IOException or HttpRequestException or OperationCanceledException or UnauthorizedAccessException
        or CryptographicException or SocketException ? ReadFailure.Failure : ReadFailure.Unhandled;

    // 例外の生文言やURLは表示せず、一覧の既存の再試行の隣で理由だけを補う。
    internal static string Describe(Exception? error, HttpStatusCode? status) => error switch
    {
        null => "",
        ApiConnectionException { SizeFailure: ResponseSizeFailure.FixedResponse } => "取得データ量が上限を超えています。",
        ApiConnectionException { SizeFailure: ResponseSizeFailure.SearchResult } => "取得データ量が上限を超えています。検索条件を絞り込んでください。",
        _ when status == HttpStatusCode.NotFound => "この家計簿は開けません。参加状態を確認してください。",
        _ when status == HttpStatusCode.Forbidden => "この操作を行う権限がありません。",
        _ when status == HttpStatusCode.ServiceUnavailable => "サーバーが一時的に利用できません。",
        _ when status == HttpStatusCode.TooManyRequests => "操作回数の上限に達しました。しばらく待って再試行してください。",
        PeopleRequestException or PaymentMethodRequestException => "マスタ情報を取得できませんでした。参加状態と権限を確認してください。",
        ApiConnectionException { InnerException: OperationCanceledException } or OperationCanceledException =>
            "通信がタイムアウトしました。",
        ApiConnectionException { InnerException: HttpRequestException or IOException } or HttpRequestException or SocketException =>
            "サーバーと通信できませんでした。",
        AuthenticationRejectedException or AuthenticationContextChangedException => "ログイン状態を確認してください。",
        IOException or UnauthorizedAccessException or CryptographicException => "保存された接続情報を確認できませんでした。",
        _ => "サーバーから正常な応答を取得できませんでした。"
    };
}
