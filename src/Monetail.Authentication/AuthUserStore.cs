using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace Monetail.Authentication;

/// <summary>標準Identityストアと同じDbContextで、鍵の保存行だけを数える。</summary>
internal sealed class AuthUserStore(AuthDbContext context, IdentityErrorDescriber errors)
    : UserStore<AuthUser, IdentityRole, AuthDbContext>(context, errors)
{
    internal Task<int> CountPasskeyRowsAsync(AuthUser user, CancellationToken token) =>
        Context.UserPasskeys.CountAsync(key => key.UserId == user.Id, token);

    internal Task<bool> HasPasskeyRowsAsync(AuthUser user, CancellationToken token) =>
        Context.UserPasskeys.AnyAsync(key => key.UserId == user.Id, token);
}
