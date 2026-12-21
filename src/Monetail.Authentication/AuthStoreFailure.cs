using Microsoft.AspNetCore.Identity;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Monetail.Authentication;

internal static class AuthStoreFailure
{
    private static readonly object RequestKey = new();

    // SQLiteが一時的な競合として再試行する主結果コードだけを503にする。
    private const int SqliteBusy = 5;
    private const int SqliteLocked = 6;

    internal static int StatusCode(Exception exception)
    {
        var sqlite = exception is DbUpdateException update ? update.InnerException as SqliteException : exception as SqliteException;
        return sqlite?.SqliteErrorCode is SqliteBusy or SqliteLocked
            ? StatusCodes.Status503ServiceUnavailable
            : StatusCodes.Status500InternalServerError;
    }

    internal static void MarkRequest(HttpContext http, Exception exception) => http.Items[RequestKey] = StatusCode(exception);

    internal static int? GetRequestStatus(HttpContext http) => http.Items.TryGetValue(RequestKey, out var value)
        ? (int?)value : null;

    // 取消とサーバーがすでにHTTP種別を定めた受信障害は認証障害に変換しない。
    internal static bool CanHandle(Exception exception) => exception is not (OperationCanceledException or BadHttpRequestException);

    internal static bool IsDatabaseFailure(Exception exception) => exception is SqliteException or DbUpdateException;

    internal static void RequireSuccess(this IdentityResult result, string message)
    {
        if (!result.Succeeded)
            throw new InvalidOperationException(message);
    }
}
