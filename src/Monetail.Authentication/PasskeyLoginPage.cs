using System.Globalization;
using System.Text.Encodings.Web;
using Monetail.Authentication.Accounts;

namespace Monetail.Authentication;

/// <summary>標準パスキーログイン画面のHTTP配信を構成する。</summary>
public static class PasskeyLoginPage
{
    /// <summary>標準ログイン画面と画面専用スクリプトを登録する。</summary>
    public static void MapDefaultPasskeyLoginPage(this WebApplication app, string? signedInHome = null)
    {
        var group = app.MapGroup("/auth");
        group.MapGet("/login", (RegistrationSettings settings, AuthApplication application, LinkGenerator routes) =>
        {
            var adminPath = routes.GetPathByName(AdminAccountEndpoints.DefaultPageEndpointName, values: null);
            var html = PasskeyWeb.ReadPage("Login.html", application)
                .Replace("<!--signed-in-home-->", signedInHome is null ? "" :
                    $"<a id=\"signed-in-home\" hidden href=\"{HtmlEncoder.Default.Encode(signedInHome)}\">記録ホームへ</a>")
                .Replace("{{MaximumPasskeys}}", PasskeyManagementService.MaximumPasskeys.ToString(CultureInfo.InvariantCulture))
                .Replace("<!--registration-entry-->", settings.Mode == RegistrationMode.Public
                    ? "<p><a id=\"registration-link\" href=\"/auth/register\" hidden>新規登録</a></p>" : "")
                .Replace("<!--account-management-entry-->", adminPath is null ? "" :
                    $"<p><a id=\"account-management\" href=\"{HtmlEncoder.Default.Encode(adminPath)}\" hidden>アカウント管理</a></p>");
            return Results.Content(html, "text/html; charset=utf-8");
        }).AllowAnonymous();
        group.MapGet("/login.js", () => Results.Content(PasskeyWeb.ReadPage("Login.js"), "text/javascript; charset=utf-8")).AllowAnonymous();
    }
}
