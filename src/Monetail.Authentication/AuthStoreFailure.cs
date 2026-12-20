using Microsoft.AspNetCore.Identity;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Monetail.Authentication;

internal static class AuthStoreFailure
{
    private static readonly object RequestKey = new();

    internal static void MarkRequest(HttpContext http) => http.Items[RequestKey] = true;

    internal static bool IsRequestMarked(HttpContext http) => http.Items.ContainsKey(RequestKey);

    internal static bool Is(Exception exception) =>
        IsDatabaseFailure(exception) || exception is InvalidOperationException;

    internal static bool IsDatabaseFailure(Exception? exception) =>
        exception is SqliteException or DbUpdateException;

    internal static void RequireSuccess(this IdentityResult result, string message)
    {
        if (!result.Succeeded)
            throw new InvalidOperationException(message);
    }
}
