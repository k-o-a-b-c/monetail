namespace Monetail.Authentication;

/// <summary>標準パスキーログイン画面のHTTP配信を構成する。</summary>
public static class PasskeyLoginPage
{
    /// <summary>標準ログイン画面と画面専用スクリプトを登録する。</summary>
    public static void MapDefaultPasskeyLoginPage(this WebApplication app)
    {
        var group = app.MapGroup("/auth");
        group.MapGet("/login", (RegistrationSettings settings, AuthApplication application) => Results.Content(PasskeyWeb.ReadPage("Login.html", application)
            .Replace("<!--registration-entry-->", settings.Mode == RegistrationMode.Public
                ? "<p><a id=\"registration-link\" href=\"/auth/register\">新規登録</a></p>" : ""), "text/html; charset=utf-8")).AllowAnonymous();
        group.MapGet("/login.js", () => Results.Content(PasskeyWeb.ReadPage("Login.js"), "text/javascript; charset=utf-8")).AllowAnonymous();
    }
}
