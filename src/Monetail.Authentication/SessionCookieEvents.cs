using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Monetail.Authentication;

/// <summary>検証済みセッションとアカウント自身の表示名を、その要求だけに渡す。</summary>
public sealed record CurrentSession(AuthSession Session, string? DisplayName);

/// <summary>Cookieの要求ごとに、セッション・アカウントの利用可否・現在の権限を確認する。</summary>
internal sealed class SessionCookieEvents(SessionValidator validator, AuthApplication application,
    ILogger<SessionCookieEvents> logger) : CookieAuthenticationEvents
{

    internal static readonly object StoreFailureKey = new();

    /// <summary>暗号保護済みCookieに対応する最新のDB状態を確認し、無効なら拒否する。</summary>
    public override async Task ValidatePrincipal(CookieValidatePrincipalContext cookie)
    {
        try
        {
            var id = cookie.Principal?.FindFirstValue(ClaimTypes.NameIdentifier);
            var token = cookie.HttpContext.RequestAborted;
            var sessionId = cookie.Principal?.FindFirstValue(application.SessionClaim);
            var current = await validator.FindAsync(id, sessionId, token);
            if (current is null)
            {
                cookie.RejectPrincipal();
                return;
            }
            var principal = await validator.PrincipalAsync(current, sessionId!, application.CookieScheme, token);
            cookie.ReplacePrincipal(principal);
            cookie.ShouldRenew = false;
            cookie.HttpContext.Items[typeof(CurrentSession)] = current;
        }
        catch (Exception exception) when (exception is SqliteException or DbUpdateException or InvalidOperationException)
        {
            logger.LogWarning("セッションを確認できません。エラー種類={ErrorType}", exception.GetType().Name);
            cookie.RejectPrincipal();
            cookie.HttpContext.Items[StoreFailureKey] = true;
        }
    }

    /// <summary>未認証のAPI要求には、経路に対応するHTTP状態を画面転送なしで返す。</summary>
    public override Task RedirectToLogin(RedirectContext<CookieAuthenticationOptions> context)
    {
        if (context.HttpContext.GetEndpoint()?.Metadata.GetMetadata<BrowserOnly>() is not null)
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
        else
        {
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            context.Response.Headers.WWWAuthenticate = "Bearer";
        }
        return Task.CompletedTask;
    }

    /// <summary>権限不足のAPI要求には、画面転送をせず403を返す。</summary>
    public override Task RedirectToAccessDenied(RedirectContext<CookieAuthenticationOptions> context)
    {
        context.Response.StatusCode = 403;
        return Task.CompletedTask;
    }

    /// <summary>保護Cookieへ渡す認証IDと、推測できないセッション識別子だけを構成する。</summary>
    public static ClaimsPrincipal Principal(AuthApplication application, string userId, string sessionId) => new(new ClaimsIdentity(
        [new Claim(ClaimTypes.NameIdentifier, userId), new Claim(application.SessionClaim, sessionId)], application.CookieScheme));

    /// <summary>セッション識別子を検証し、DB照合用のハッシュへ変換する。</summary>
    public static byte[]? Hash(string? id) => id is { Length: 43 } &&
        id.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_')
            ? SHA256.HashData(Encoding.UTF8.GetBytes(id)) : null;
}
