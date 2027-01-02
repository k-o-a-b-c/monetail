using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Monetail.Authentication;
using Monetail.Api.Pages;
using Monetail.Api.Features.Monetail.Ledgers;
using Monetail.Api.Features.Monetail.Taxes;
using Monetail.Api.Http;
using Monetail.Api.Persistence;

if (EF.IsDesignTime)
{
    // 標準のホスト検出にモデルを渡す。設定を読まず、ファイルDBにも接続しない。
    var designBuilder = Host.CreateEmptyApplicationBuilder(settings: null);
    designBuilder.Services.AddApiDatabaseStores(new SqliteConnectionStringBuilder
    {
        DataSource = ":memory:",
        Pooling = false
    });
    using var designHost = designBuilder.Build();
    return;
}

var command = args.FirstOrDefault();
if (command == "sync-tax-rates")
{
    Environment.ExitCode = await Monetail.Api.Features.Monetail.Taxes.TaxRateSyncCommand.RunAsync(args[1..]);
    return;
}
var isAuthCommand = command is "initialize-db" or "initialize-admin" or "issue-enrollment-invitation" or "issue-recovery-link" or
    "revoke-account" or "reset-authentication";
var isLinkCommand = command is "initialize-admin" or "issue-enrollment-invitation" or "issue-recovery-link";
var configurationArgs = isAuthCommand ? args[1..] : args;
string? authUserId = null;
// 緊急復旧を明示したときだけ、最後の管理者の通常停止保護を解除する。
var emergencyRecovery = false;
if (command is "issue-enrollment-invitation" or "issue-recovery-link" or "revoke-account")
{
    if (args.Length < 3 || args[1] != "--account-id" || string.IsNullOrWhiteSpace(args[2]) ||
        args[2].StartsWith("--", StringComparison.Ordinal))
    {
        Console.Error.WriteLine("アカウントIDを明示してください: issue-enrollment-invitation / issue-recovery-link / revoke-account --account-id ID");
        Environment.ExitCode = 1;
        return;
    }
    authUserId = args[2];
    configurationArgs = args[3..];
    if (command == "revoke-account" && configurationArgs.FirstOrDefault() == "--emergency-recovery")
    {
        emergencyRecovery = true;
        configurationArgs = configurationArgs[1..];
    }
}
if (command == "reset-authentication")
{
    if (args.Length < 2 || args[1] != "--after-restore")
    {
        Console.Error.WriteLine("復元後の全失効は、サービス停止後にreset-authentication --after-restoreを明示してください。");
        Environment.ExitCode = 1;
        return;
    }
    configurationArgs = args[2..];
}
if (isAuthCommand && configurationArgs.Any(argument =>
    new[] { "--account-id", "--emergency-recovery", "--after-restore" }.Any(option =>
        argument == option || argument.StartsWith(option + "=", StringComparison.Ordinal))))
{
    Console.Error.WriteLine("管理コマンドの操作オプションが重複しているか、指定位置が不正です。");
    Environment.ExitCode = 1;
    return;
}
if (command is not null && !isAuthCommand &&
    !command.StartsWith("--", StringComparison.Ordinal) && !command.Contains('='))
{
    Console.Error.WriteLine("不明な管理コマンドです。");
    Environment.ExitCode = 1;
    return;
}
WebApplication app;
string? connectionString;
// 管理コマンドは設定読込・DI構築の失敗も終了コード1で返す。
try
{
    var builder = WebApplication.CreateBuilder(configurationArgs);
    if (isLinkCommand)
    {
        _ = PasskeySettings.ReadOrigin(builder.Configuration);
        builder.Logging.AddConsole(options => options.LogToStandardErrorThreshold = LogLevel.Trace);
    }
    builder.Services.AddHealthChecks();
    connectionString = builder.Configuration.GetConnectionString("Monetail");
    if (!string.IsNullOrWhiteSpace(connectionString))
        builder.Services.AddApiDatabase(connectionString);
    if (!isAuthCommand)
    {
        var authApplication = new AuthApplication("Monetail", "Monetail", "Monetail.Api", "monetail:session",
            DesktopOAuthModel.Scope, "/ledger-invitation");
        builder.Services.AddAuthenticationWeb(builder.Configuration, authApplication);
        if (string.IsNullOrWhiteSpace(connectionString))
            throw new InvalidOperationException("パスキー登録にはConnectionStrings:Monetailを指定してください。");
        builder.Services.AddHostedService<DatabaseStartupValidation>();
        builder.Services.AddScoped<LedgerService>();
        builder.Services.AddScoped<LedgerManagementService>();
        builder.Services.AddLedgerRateLimits();
        builder.Services.AddApiBodyCoding();
    }

    app = builder.Build();
}
catch (Exception exception) when (isAuthCommand && exception is
    (ArgumentException or FormatException or InvalidOperationException or IOException or UnauthorizedAccessException or
        Microsoft.Data.Sqlite.SqliteException))
{
    Console.Error.WriteLine("管理コマンドを開始できません。接続設定・構成ファイルを確認してください。");
    Environment.ExitCode = 1;
    return;
}

if (isAuthCommand)
{
    if (string.IsNullOrWhiteSpace(connectionString))
    {
        Console.Error.WriteLine("ConnectionStrings:MonetailにSQLiteファイルを指定してください。");
        Environment.ExitCode = 1;
        await app.DisposeAsync();
        return;
    }
    try
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        await using var scope = app.Services.CreateAsyncScope();
        if (command != "initialize-db")
            await DatabaseInitializer.EnsureReadyAsync(scope.ServiceProvider.GetRequiredService<ApiDbContext>(), timeout.Token);
        if (authUserId is not null)
        {
            if (!Guid.TryParse(authUserId, out var accountId))
                throw new InvalidOperationException("指定したアカウントを確認できません。");
            authUserId = AuthAccountId.ForStorage(accountId);
        }
        if (command == "initialize-db")
        {
            await scope.ServiceProvider.GetRequiredService<DatabaseInitializer>().InitializeAsync(timeout.Token);
            Console.WriteLine("API用DBの初期設定・構造検証が完了しました。");
        }
        else if (command is "revoke-account" or "reset-authentication")
        {
            var revocation = scope.ServiceProvider.GetRequiredService<AuthenticationRevocationService>();
            if (command == "revoke-account")
                await revocation.RevokeAccountAsync(authUserId!, emergencyRecovery, timeout.Token);
            else
                await revocation.ResetAfterRestoreAsync(timeout.Token);
            Console.WriteLine("認証情報を全失効しました。登録リンクは発行していません。");
        }
        else
        {
            var provisioning = scope.ServiceProvider.GetRequiredService<AdminProvisioningService>();
            var issued = command == "initialize-admin"
                ? await provisioning.InitializeAdminAsync(timeout.Token)
                : command == "issue-recovery-link"
                    ? await provisioning.IssueRecoveryLinkAsync(authUserId!, timeout.Token)
                    : await provisioning.IssueEnrollmentInvitationAsync(authUserId!, timeout.Token);
            if (issued is null)
            {
                var manager = scope.ServiceProvider.GetRequiredService<Microsoft.AspNetCore.Identity.UserManager<AuthUser>>();
                foreach (var admin in await manager.GetUsersInRoleAsync("Admin"))
                    Console.Error.WriteLine($"管理者アカウントID: {admin.Id}");
                Console.Error.WriteLine("初期管理者は作成済みです。未登録の招待再発行はissue-enrollment-invitation、停止アカウントの緊急復旧はissue-recovery-linkを明示してください。");
            }
            else
            {
                Console.WriteLine(issued.EnrollmentUrl);
            }
        }
    }
    catch (Exception exception) when (exception is InvalidOperationException or IOException or UnauthorizedAccessException or
        Microsoft.Data.Sqlite.SqliteException or Microsoft.EntityFrameworkCore.DbUpdateException or OperationCanceledException)
    {
        app.Logger.LogWarning("管理コマンド失敗。操作={Command} 認証ID={AuthUserId} 日時={OccurredAtUtc} エラー種類={ErrorType}",
            command, authUserId, DateTimeOffset.UtcNow, exception.GetType().Name);
        Console.Error.WriteLine(exception is InvalidOperationException
            ? exception.Message : "認証DBの管理処理に失敗しました。接続設定・DBの状態を確認してください。");
        Environment.ExitCode = 1;
    }
    await app.DisposeAsync();
    return;
}
app.Logger.LogInformation("セッション期限の既定地域={TimeZone}", TimeZoneInfo.Local.Id);
app.MapAuthenticationWeb(additionalRequestBodyLimit: ApiBodyCoding.RequestBodyLimit,
    additionalProtectedPaths: ["/ledgers", "/tax-rates", "/ledger-invitations", "/ledger-invitation", "/ledger-invitation.js",
        "/records", "/receipts", "/business-http.js", "/receipt-new.js", "/receipt-form-fields.js",
        "/transfers", "/transfer-editor.js", "/transfer-form-fields.js"]);
app.MapDefaultPasskeyLoginPage(signedInHome: "/records");
app.UseApiBodyCoding();
app.MapBusinessPages();
app.MapLedgers();
app.MapTaxRates();
app.MapLedgerManagement();
app.MapHealthChecks("/health").AllowAnonymous();
app.Run();

/// <summary>統合テストからAPIの起動処理を参照する。</summary>
public partial class Program;
