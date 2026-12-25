using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Security.Cryptography;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Monetail.Authentication;
using Xunit;

namespace Monetail.Api.Tests;

/// <summary>実プロセスの管理コマンドで、明示指定・非待受・全失効・再発行を検証する。</summary>
public partial class AuthenticationCommandTests
{
    [Fact]
    public async Task InitializeDatabaseRunsWithoutWebSettingsAndDoesNotIssueCodes()
    {
        using var fixture = new AuthDatabaseFixture(createFile: false);
        var initialized = await RunAsync(fixture.ConnectionString, ["initialize-db"]);
        Assert.Equal(0, initialized.ExitCode);
        Assert.Contains("API用DBの初期設定・構造検証が完了しました。", initialized.Output);
        Assert.DoesNotContain("適用済み移行ID:", initialized.Output);
        Assert.DoesNotContain("登録コード:", initialized.Output);
        Assert.DoesNotContain("Now listening", initialized.Output);
        var first = await RunAsync(fixture.ConnectionString, ["initialize-admin"]);
        Assert.Equal(0, first.ExitCode);
        using var connection = fixture.OpenForeignKeyConnection();
        using var query = connection.CreateCommand();
        query.CommandText = "SELECT Id FROM AspNetUsers";
        var id = (string)query.ExecuteScalar()!;
        var repeated = await RunAsync(fixture.ConnectionString, ["initialize-admin"]);
        Assert.Equal(0, repeated.ExitCode);
        Assert.Contains(id, repeated.Output);
        Assert.DoesNotContain("登録コード:", repeated.Output);
        var before = fixture.Snapshot(fixture.Tables());
        var initializedAgain = await RunAsync(fixture.ConnectionString, ["initialize-db"]);
        Assert.Equal(0, initializedAgain.ExitCode);
        Assert.Equal(before,fixture.Snapshot(fixture.Tables()));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ConcurrentInitializerProcessesPrepareAnEmptyOrMissingDatabaseOnce(bool missing)
    {
        using var fixture = new AuthDatabaseFixture(createFile: !missing);
        var results = await Task.WhenAll(Enumerable.Range(0, 3)
            .Select(_ => RunAsync(fixture.ConnectionString, ["initialize-db"], origin: null)));
        Assert.All(results, result =>
        {
            Assert.True(result.ExitCode == 0, result.Output);
            Assert.Contains("API用DBの初期設定・構造検証が完了しました。", result.StandardOutput);
        });
        Assert.Equal("wal", fixture.JournalMode());
        Assert.Equal("ok", fixture.Scalar("PRAGMA integrity_check"));
        Assert.Null(fixture.Scalar("PRAGMA foreign_key_check"));
        Assert.Equal(4L, fixture.Scalar("SELECT COUNT(*) FROM tax_categories"));
        Assert.Equal(1L, fixture.Scalar("SELECT COUNT(*) FROM OpenIddictApplications"));
        Assert.Equal(0L, fixture.Scalar("SELECT COUNT(*) FROM AspNetUsers"));
        Assert.False(File.Exists(fixture.DatabasePath + ".initialize.lock"));
    }

    [Fact]
    public async Task InitializerProcessTimesOutBehindAnotherWriterAndCanBeRetried()
    {
        using var fixture = new AuthDatabaseFixture();
        var options = new SqliteConnectionStringBuilder(fixture.ConnectionString) { DefaultTimeout = 1 };
        using (var connection = fixture.OpenForeignKeyConnection())
        using (var transaction = connection.BeginTransaction())
        {
            var blocked = await RunAsync(options.ToString(), ["initialize-db"], origin: null);
            Assert.Equal(1, blocked.ExitCode);
            Assert.NotEmpty(blocked.StandardError);
            Assert.Empty(fixture.Tables());
            Assert.Equal("delete", fixture.JournalMode());
        }

        var retry = await RunAsync(options.ToString(), ["initialize-db"], origin: null);
        Assert.True(retry.ExitCode == 0, retry.Output);
        Assert.Equal("wal", fixture.JournalMode());
    }

    [Theory]
    [InlineData("unknown-command")]
    [InlineData("issue-enrollment-code")]
    public async Task UnknownCommandFailsWithoutStartingWebOrCreatingDatabase(string command)
    {
        using var fixture = new AuthDatabaseFixture(createFile: false);
        var result = await RunAsync(fixture.ConnectionString, [command]);
        Assert.Equal(1, result.ExitCode);
        Assert.False(File.Exists(fixture.DatabasePath));
        Assert.DoesNotContain("Now listening", result.Output);
    }

    [Theory]
    [InlineData("initialize-admin")]
    [InlineData("revoke-account")]
    [InlineData("reset-authentication")]
    public async Task AuthenticationCommandRejectsAnUnpreparedDatabaseWithoutWriting(string command)
    {
        using var fixture = new AuthDatabaseFixture();
        var before = fixture.Snapshot(fixture.Tables());
        string[] arguments = command switch
        {
            "revoke-account" => [command, "--account-id", "missing", "--emergency-recovery"],
            "reset-authentication" => [command, "--after-restore"],
            _ => [command]
        };
        var result = await RunAsync(fixture.ConnectionString, arguments);
        Assert.Equal(1, result.ExitCode);
        if (command == "initialize-admin") Assert.Empty(result.StandardOutput);
        Assert.DoesNotContain("#token=", result.Output);
        Assert.DoesNotContain("認証情報を全失効しました。", result.Output);
        Assert.Contains("initialize-db", result.StandardError);
        Assert.DoesNotContain("Now listening", result.Output);
        Assert.Equal(before, fixture.Snapshot(fixture.Tables()));
    }

    [Fact]
    public async Task PreviousPlaintextLedgerInvitationSchemaIsRefusedWithoutChangingTheFile()
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var client = app.Client();
        await app.LoginWithCsrfAsync(client);
        using var ledger = await client.PostBusinessAsync("/ledgers", new { requestId = Guid.NewGuid(), name = "テスト" });
        Assert.Equal(HttpStatusCode.Created, ledger.StatusCode);
        var ledgerId = (await ledger.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("ledgerId").GetGuid();
        var db = app.Database;
        // 対象列とその一意索引だけが旧形式の、他は正規なDBを合成する。
        var ddl = Assert.IsType<string>(db.Scalar("SELECT sql FROM sqlite_schema WHERE type='table' AND name='ledger_invitations'"));
        var indexes = Assert.IsType<string>(db.Scalar("SELECT group_concat(sql,';') FROM sqlite_schema WHERE type='index' AND tbl_name='ledger_invitations'"));
        Assert.Contains("\"token_hash\" BLOB NOT NULL", ddl);
        var id = AuthDatabaseFixture.DbUuid(Guid.NewGuid());
        db.Execute("DROP TABLE ledger_invitations;" + ddl.Replace("\"token_hash\" BLOB", "\"token\" TEXT", StringComparison.Ordinal) + ";" +
            indexes.Replace("token_hash", "token", StringComparison.Ordinal));
        db.Execute($"""
            INSERT INTO ledger_invitations(id,ledger_id,token,created_by_auth_user_id,created_at_utc,expires_at_utc)
                VALUES('{id}','{AuthDatabaseFixture.DbUuid(ledgerId)}','synthetic-old-invitation','{app.UserId}','2026-12-01','2026-12-08')
            """);
        db.Execute("PRAGMA wal_checkpoint(TRUNCATE)");
        var before = db.Snapshot();
        var file = await File.ReadAllBytesAsync(db.DatabasePath);

        await using var restarted = app.NewFactory();
        var error = Assert.Throws<InvalidOperationException>(() => restarted.CreateClient());
        Assert.Contains("DB構造", error.Message);
        Assert.Equal(before, db.Snapshot());
        Assert.Equal(file, await File.ReadAllBytesAsync(db.DatabasePath));

        var rejected = await RunAsync(db.ConnectionString, ["initialize-db"], origin: null);
        Assert.Equal(1, rejected.ExitCode);
        Assert.DoesNotContain("synthetic-old-invitation", rejected.Output);
        Assert.Contains("DB構造", rejected.StandardError);
        Assert.Equal(before, db.Snapshot());
        Assert.Equal(file, await File.ReadAllBytesAsync(db.DatabasePath));
    }

    [Fact]
    public async Task InitializerRejectsWindowsDatabaseWithoutChangingSavedTotalsOrAnyOtherData()
    {
        using var fixture = new AuthDatabaseFixture(initializeWindowsDatabase: true);
        var tables = fixture.Tables();
        var before = fixture.Snapshot(tables);
        var result = await RunAsync(fixture.ConnectionString, ["initialize-db"]);
        Assert.Equal(1, result.ExitCode);
        Assert.DoesNotContain("登録コード:", result.Output);
        Assert.Equal(tables, fixture.Tables());
        Assert.Equal(before, fixture.Snapshot(tables));
    }

    [Theory]
    [InlineData("CREATE TABLE unexpected_table(value TEXT); INSERT INTO unexpected_table VALUES('keep')")]
    [InlineData("CREATE INDEX unexpected_index ON AspNetUsers(display_name)")]
    [InlineData("CREATE TRIGGER unexpected_trigger AFTER INSERT ON AspNetUsers BEGIN SELECT 1; END")]
    public async Task InitializationStartupAndManagementCommandsRejectUnexpectedSchemaObjects(string sql)
    {
        await using var app = await LoginTestApp.CreateAsync();
        var database = app.Database;
        database.Execute(sql);
        var before = database.Snapshot(database.Tables());

        await using var restarted = app.NewFactory();
        var failure = Assert.Throws<InvalidOperationException>(() => restarted.CreateClient());
        Assert.Contains("DB構造", failure.Message);

        foreach (var args in new[]
        {
            new[] { "initialize-db" },
            ["initialize-admin"],
            ["sync-tax-rates", "--file", SyncFile(database, SyncRow()), "--apply"]
        })
        {
            var result = await RunAsync(database.ConnectionString, args);
            Assert.Equal(1, result.ExitCode);
            Assert.Contains("DB構造", result.StandardError);
            Assert.DoesNotContain("Now listening", result.Output);
            Assert.Equal(before, database.Snapshot(database.Tables()));
        }
    }

    [Theory]
    [InlineData("missing-target")]
    [InlineData("invalid-target")]
    [InlineData("missing-restore-intent")]
    [InlineData("mixed-scope")]
    [InlineData("duplicate-target")]
    [InlineData("wrong-emergency-position")]
    [InlineData("unexpected-restore-flag")]
    public async Task InvalidOperationOptionsFailWithoutChangingDatabase(string usage)
    {
        using var fixture = new AuthDatabaseFixture();
        await fixture.InitializeAsync();
        var arguments = usage switch
        {
            "missing-target" => new[] { "revoke-account" },
            "invalid-target" => ["revoke-account", "--account-id", "invalid"],
            "missing-restore-intent" => ["reset-authentication"],
            "mixed-scope" => ["reset-authentication", "--after-restore", "--account-id", "1"],
            "duplicate-target" => ["revoke-account", "--account-id", "1", "--account-id=other"],
            "wrong-emergency-position" => ["revoke-account", "--emergency-recovery", "--account-id", "1"],
            _ => ["revoke-account", "--account-id", "1", "--after-restore"]
        };
        var before = fixture.Snapshot(fixture.Tables());
        var result = await RunAsync(fixture.ConnectionString, arguments);
        Assert.Equal(1, result.ExitCode);
        Assert.Equal(before, fixture.Snapshot(fixture.Tables()));
        Assert.DoesNotContain("登録コード:", result.Output);
        Assert.DoesNotContain("Now listening", result.Output);
    }

    [Fact]
    public async Task InitializeAdminNeedsNoPeopleAndReexecutionDoesNotIssueAnotherCode()
    {
        using var fixture = new AuthDatabaseFixture();
        await fixture.InitializeAsync();
        var tables = fixture.Tables().Where(table => !table.StartsWith("AspNet") && !table.StartsWith("auth_")).ToArray();
        var before = fixture.Snapshot(tables);
        var created = await RunAsync(fixture.ConnectionString, ["initialize-admin"]);
        Assert.Equal(0, created.ExitCode);
        Assert.StartsWith(LoginTestApp.Origin + "/auth/enroll#token=", created.StandardOutput);
        Assert.Equal(1, created.Output.Split('\n').Count(line => line.StartsWith(LoginTestApp.Origin + "/auth/enroll#token=", StringComparison.Ordinal)));
        Assert.DoesNotContain("Now listening", created.Output);
        Assert.Equal(1L, fixture.Scalar("SELECT COUNT(*) FROM AspNetUsers WHERE is_enabled=0 AND display_name IS NULL"));
        Assert.Equal(before, fixture.Snapshot(tables));
        var all = fixture.Tables();
        var createdState = fixture.Snapshot(all);
        var repeated = await RunAsync(fixture.ConnectionString, ["initialize-admin"]);
        Assert.Equal(0, repeated.ExitCode);
        Assert.DoesNotContain("登録コード:", repeated.Output);
        Assert.Equal(createdState, fixture.Snapshot(all));
    }

    [Fact]
    public async Task RecoveryCommandProtectsLastAdminThenExplicitlyRevokesAndAllowsSeparateCodeIssuance()
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var client = app.Client();
        await app.LoginAsync(client);
        var before = app.Database.Snapshot(app.Database.Tables());
        var refused = await RunAsync(app.Database.ConnectionString, ["revoke-account", "--account-id", app.UserId]);
        Assert.Equal(1, refused.ExitCode);
        Assert.Equal(before, app.Database.Snapshot(app.Database.Tables()));
        var codeCount = app.Database.Scalar("SELECT COUNT(*) FROM auth_enrollment_codes");
        var revoked = await RunAsync(app.Database.ConnectionString, ["revoke-account", "--account-id", app.UserId.ToLowerInvariant(), "--emergency-recovery"]);
        Assert.Equal(0, revoked.ExitCode);
        Assert.DoesNotContain("登録コード:", revoked.Output);
        Assert.DoesNotContain("Now listening", revoked.Output);
        Assert.Equal(codeCount, app.Database.Scalar("SELECT COUNT(*) FROM auth_enrollment_codes"));
        Assert.Equal(0L, app.Database.Scalar("SELECT is_enabled FROM AspNetUsers"));
        Assert.Equal(0L, app.Database.Scalar("SELECT COUNT(*) FROM AspNetUserPasskeys"));
        using var me = await client.GetAsync("/auth/me");
        Assert.Equal(HttpStatusCode.Unauthorized, me.StatusCode);
        var issued = await RunAsync(app.Database.ConnectionString, ["issue-recovery-link", "--account-id", app.UserId.ToLowerInvariant()]);
        Assert.Equal(0, issued.ExitCode);
        Assert.Equal(1, issued.Output.Split('\n').Count(line => line.StartsWith(LoginTestApp.Origin + "/auth/recover#token=", StringComparison.Ordinal)));
        Assert.DoesNotContain("Now listening", issued.Output);
        Assert.Equal(0L, app.Database.Scalar("SELECT is_enabled FROM AspNetUsers"));
        Assert.Equal(1L, app.Database.Scalar("SELECT COUNT(*) FROM AspNetUserRoles"));
        var url = issued.StandardOutput.Trim();
        Assert.StartsWith(LoginTestApp.Origin + "/auth/recover#token=", url);
        var token = url.EnrollmentToken();
        Assert.Equal(32, Microsoft.AspNetCore.WebUtilities.WebEncoders.Base64UrlDecode(token).Length);
        Assert.DoesNotContain(token, issued.StandardError);
        Assert.Single(issued.StandardOutput.Split('\n', StringSplitOptions.RemoveEmptyEntries));
        await using (var scope = app.Factory.Services.CreateAsyncScope())
        {
            var database = scope.ServiceProvider.GetRequiredService<Monetail.Api.Persistence.ApiDbContext>();
            var link = await database.EnrollmentCodes.AsNoTracking().SingleAsync(row => row.Purpose == EnrollmentCode.RecoveryPurpose);
            Assert.Equal(TimeSpan.FromMinutes(10), link.ExpiresAtUtc - link.CreatedAtUtc);
        }
        using var recovered = app.Client();
        using var recoveryPage = await recovered.GetAsync(new Uri(url).AbsolutePath);
        Assert.Equal(HttpStatusCode.OK, recoveryPage.StatusCode);
        Assert.True(recoveryPage.Headers.CacheControl?.NoStore);
        var html = await recoveryPage.Content.ReadAsStringAsync();
        Assert.Contains("パスキーの再登録", html);
        Assert.DoesNotContain("id=\"display-name\"", html);
        await LoginTestApp.CsrfAsync(recovered);
        using var optionsResponse = await recovered.PostAsJsonAsync("/auth/enrollment/options", new { token });
        Assert.Equal(HttpStatusCode.OK, optionsResponse.StatusCode);
        var options = await optionsResponse.Content.ReadFromJsonAsync<JsonElement>();
        var key = RandomNumberGenerator.GetBytes(32);
        using var registered = await recovered.PostAsJsonAsync("/auth/enrollment/verify", new { credential = app.Attestation(options, key) });
        Assert.Equal(HttpStatusCode.NoContent, registered.StatusCode);
        Assert.Equal("同じ名前", app.Database.Scalar("SELECT display_name FROM AspNetUsers"));
        using var notSignedIn = await recovered.GetAsync("/auth/me");
        Assert.Equal(HttpStatusCode.Unauthorized, notSignedIn.StatusCode);
        options = await app.BeginAsync(recovered);
        using var signedIn = await app.VerifyAsync(recovered, app.AssertionFor(options, app.UserId, key));
        Assert.Equal(HttpStatusCode.NoContent, signedIn.StatusCode);
    }

    [Fact]
    public async Task RestoreCommandRevokesOnlyTheRestoredDatabase()
    {
        await using var app = await LoginTestApp.CreateAsync();
        await app.AddAccountAsync();
        using var client = app.Client();
        await app.LoginAsync(client);
        using var restored = new AuthDatabaseFixture(createFile: false);
        using (var source = app.Database.OpenForeignKeyConnection())
        using (var destination = restored.OpenForeignKeyConnection())
        {
            source.BackupDatabase(destination);
        }

        var sourceBefore = app.Database.Snapshot();
        var tables = restored.Tables().Where(table => table is not
            ("AspNetUsers" or "AspNetUserPasskeys" or "auth_sessions" or "auth_enrollment_codes")).ToArray();
        var before = restored.Snapshot(tables);
        const string activeSessions = "SELECT COUNT(*) FROM auth_sessions WHERE revoked_at_utc IS NULL";
        const string pendingInvitations = "SELECT COUNT(*) FROM auth_enrollment_codes WHERE consumed_at_utc IS NULL AND revoked_at_utc IS NULL";
        Assert.Equal(1L, restored.Scalar(activeSessions));
        Assert.Equal(1L, restored.Scalar(pendingInvitations));

        var result = await RunAsync(restored.ConnectionString, ["reset-authentication", "--after-restore"]);
        Assert.Equal(0, result.ExitCode);
        Assert.DoesNotContain("#token=", result.Output);
        Assert.DoesNotContain("Now listening", result.Output);
        Assert.Equal(0L, restored.Scalar("SELECT COUNT(*) FROM AspNetUsers WHERE is_enabled<>0"));
        Assert.Equal(0L, restored.Scalar("SELECT COUNT(*) FROM AspNetUserPasskeys"));
        Assert.Equal(0L, restored.Scalar(activeSessions));
        Assert.Equal(0L, restored.Scalar(pendingInvitations));
        Assert.Equal(before, restored.Snapshot(tables));
        Assert.Equal(sourceBefore, app.Database.Snapshot());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MissingDatabaseFailsWithoutCreatingFile(bool all)
    {
        using var fixture = new AuthDatabaseFixture(createFile: false);
        var result = await RunAsync(fixture.ConnectionString, all
            ? ["reset-authentication", "--after-restore"]
            : ["revoke-account", "--account-id", "1", "--emergency-recovery"]);
        Assert.Equal(1, result.ExitCode);
        Assert.False(File.Exists(fixture.DatabasePath));
        Assert.DoesNotContain("登録コード:", result.Output);
        Assert.DoesNotContain("Now listening", result.Output);
    }

    [Theory]
    [InlineData(false, "Data Source=:memory:")]
    [InlineData(true, "Data Source=:memory:")]
    [InlineData(false, "unsupported-key=synthetic-secret")]
    [InlineData(true, "unsupported-key=synthetic-secret")]
    [InlineData(false, "synthetic-secret")]
    [InlineData(true, "synthetic-secret")]
    public async Task InvalidDatabaseConfigurationFailsCleanlyWithoutStartingWeb(bool restore, string connectionString)
    {
        using var fixture = new AuthDatabaseFixture(createFile: false);
        var result = await RunAsync(connectionString, restore
            ? ["reset-authentication", "--after-restore"] : ["initialize-db"]);
        Assert.Equal(1, result.ExitCode);
        Assert.Contains("接続設定・構成ファイルを確認", result.Output);
        Assert.DoesNotContain("Unhandled exception", result.Output);
        Assert.DoesNotContain("synthetic-secret", result.Output);
        Assert.DoesNotContain("登録コード:", result.Output);
        Assert.DoesNotContain("Now listening", result.Output);
        Assert.False(File.Exists(fixture.DatabasePath));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("http://monetail.example.test")]
    [InlineData("https://monetail.example.test/path")]
    [InlineData("https://monetail.example.test#synthetic-secret")]
    public async Task LinkCommandsRequireFixedOriginAndNeverFallBackToCodes(string? origin)
    {
        using var fixture = new AuthDatabaseFixture();
        await fixture.InitializeAsync();
        var before = fixture.Snapshot(fixture.Tables());
        foreach (var args in new[] { new[] { "initialize-admin" }, ["issue-recovery-link", "--account-id", "unknown"] })
        {
            var result = await RunAsync(fixture.ConnectionString, args, origin);
            Assert.Equal(1, result.ExitCode);
            Assert.Equal("", result.StandardOutput);
            Assert.DoesNotContain("synthetic-secret", result.Output);
            Assert.Equal(before, fixture.Snapshot(fixture.Tables()));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RecoveryCommandRejectsUnregisteredAccountsWithoutChangingInvitation(bool initialAdmin)
    {
        using var fixture = new AuthDatabaseFixture();
        await fixture.InitializeAsync();
        await using var services = fixture.CreateServices();
        await using var scope = services.CreateAsyncScope();
        var provisioning = scope.ServiceProvider.GetRequiredService<AdminProvisioningService>();
        var invitation = (await provisioning.InitializeAdminAsync())!;
        if (!initialAdmin)
        {
            var users = scope.ServiceProvider.GetRequiredService<Microsoft.AspNetCore.Identity.UserManager<AuthUser>>();
            var user = (await users.FindByIdAsync(invitation.AuthUserId))!;
            Assert.True((await users.RemoveFromRoleAsync(user, "Admin")).Succeeded);
            invitation = await provisioning.IssueEnrollmentInvitationAsync(user.Id);
        }
        var before = fixture.Snapshot(fixture.Tables());
        var result = await RunAsync(fixture.ConnectionString, ["issue-recovery-link", "--account-id", invitation.AuthUserId]);
        Assert.Equal(1, result.ExitCode);
        Assert.Equal("", result.StandardOutput);
        Assert.DoesNotContain(invitation.Token(), result.Output);
        Assert.Equal(before, fixture.Snapshot(fixture.Tables()));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RecoveryCommandRejectsRegisteredAccountThatIsEnabledOrStillHasPasskeys(bool enabled)
    {
        await using var app = await LoginTestApp.CreateAsync();
        var target = await app.AddAccountAsync();
        app.Database.Execute(enabled
            ? $"DELETE FROM AspNetUserPasskeys WHERE UserId='{target.UserId}'"
            : $"UPDATE AspNetUsers SET is_enabled=0 WHERE Id='{target.UserId}'");
        var before = app.Database.Snapshot(app.Database.Tables());
        var result = await RunAsync(app.Database.ConnectionString, ["issue-recovery-link", "--account-id", target.UserId]);
        Assert.Equal(1, result.ExitCode);
        Assert.Equal("", result.StandardOutput);
        Assert.Equal(before, app.Database.Snapshot(app.Database.Tables()));
    }

    /// <summary>発行だけは固定Originを与え、他のWeb設定なしで管理コマンドを起動する。</summary>
    private static async Task<(int ExitCode, string Output, string StandardOutput, string StandardError)> RunAsync(string connectionString, string[] arguments, string? origin = LoginTestApp.Origin)
    {
        var start = new ProcessStartInfo(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet")
        {
            RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false
        };
        foreach (var argument in new[] { "exec", "--runtimeconfig", Path.Combine(AppContext.BaseDirectory, "Monetail.Api.Tests.runtimeconfig.json"),
            "--depsfile", Path.Combine(AppContext.BaseDirectory, "Monetail.Api.Tests.deps.json"), typeof(Program).Assembly.Location }.Concat(arguments))
            start.ArgumentList.Add(argument);
        start.Environment["ConnectionStrings__Monetail"] = connectionString;
        if (origin is not null) start.Environment["Passkeys__Origin"] = origin;
        else start.Environment.Remove("Passkeys__Origin");
        start.Environment["DesktopOAuth__SigningCertificatePath"] = "invalid-oauth-setting";
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        try { await process.WaitForExitAsync(timeout.Token); }
        catch { if (!process.HasExited) process.Kill(entireProcessTree: true); throw; }
        var stdout = await output;
        var stderr = await error;
        return (process.ExitCode, stdout + stderr, stdout, stderr);
    }
}
