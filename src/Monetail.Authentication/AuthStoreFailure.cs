using Microsoft.AspNetCore.Identity;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Monetail.Authentication;

internal static class AuthStoreFailure
{
    internal static bool Is(Exception exception) =>
        exception is SqliteException or DbUpdateException or InvalidOperationException;

    internal static void RequireSuccess(this IdentityResult result, string message)
    {
        if (!result.Succeeded)
            throw new InvalidOperationException(message);
    }
}
