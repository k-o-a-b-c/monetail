using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Monetail.Authentication;

const int port = 7443;
var initialize = args is ["initialize"];
if (!initialize && args.Length > 0)
{
    Console.Error.WriteLine("使い方: dotnet run -- [initialize]");
    return 1;
}

var builder = WebApplication.CreateBuilder();
var data = Path.Combine(builder.Environment.ContentRootPath, ".local");
var connection = new SqliteConnectionStringBuilder
{
    DataSource = Path.Combine(data, "auth.db"),
    ForeignKeys = true,
    Mode = initialize ? SqliteOpenMode.ReadWriteCreate : SqliteOpenMode.ReadWrite
};

builder.Configuration["Passkeys:Origin"] = $"https://localhost:{port}";
builder.Configuration["Passkeys:RpId"] = "localhost";
builder.Configuration["Passkeys:DataProtectionKeysPath"] = Path.Combine(data, "keys");
builder.Configuration["Registration:Mode"] = "InvitationOnly";
builder.Services.AddDbContext<AuthDbContext, SampleAuthDbContext>(options => options.UseSqlite(connection.ToString()));
builder.Services.AddAuthenticationStores();

if (!initialize)
{
    if (!File.Exists(connection.DataSource))
    {
        Console.Error.WriteLine("先に dotnet run -- initialize を実行してください。");
        return 1;
    }

    var application = new AuthApplication("パスキー認証サンプル", "AuthSample", "AuthSample", "authsample:session");
    builder.Services.AddAuthenticationWeb(builder.Configuration, application, enableDesktopOAuth: false);
    builder.WebHost.ConfigureKestrel(options => options.ListenLocalhost(port, endpoint => endpoint.UseHttps()));
}

await using var app = builder.Build();
if (initialize)
{
    await InitializeAsync(app.Services, data);
    return 0;
}

app.MapAuthenticationWeb(additionalProtectedPaths: ["/sample"]);
app.MapDefaultPasskeyLoginPage();
app.MapGet("/sample/whoami", WhoAmI).RequireAuthorization();

await app.RunAsync();
return 0;

static async Task InitializeAsync(IServiceProvider services, string data)
{
    // サンプル専用の空DBを用意する。管理者の作成・招待はライブラリに任せる。
    Directory.CreateDirectory(data);
    await using var scope = services.CreateAsyncScope();
    var db = scope.ServiceProvider.GetRequiredService<AuthDbContext>();
    await db.Database.EnsureCreatedAsync();
    var provisioning = scope.ServiceProvider.GetRequiredService<AdminProvisioningService>();
    var invitation = await provisioning.InitializeAdminAsync();
    Console.WriteLine(invitation is null ? "初期管理者は作成済みです。" : invitation.EnrollmentUrl);
}

static IResult WhoAmI(HttpContext http)
{
    var current = http.GetCurrentSession();
    return Results.Ok(new
    {
        authUserId = AuthAccountId.ForApi(current.AuthUserId),
        displayName = current.DisplayName
    });
}

sealed class SampleAuthDbContext(DbContextOptions<SampleAuthDbContext> options) : AuthDbContext(options)
{
}
