using System.Data;
using System.Net;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Monetail.Authentication;
using Monetail.Api.Persistence;
using Xunit;

namespace Monetail.Api.Tests;

/// <summary>新規DBの初期化・再実行・失敗時の再開と旧DBの不変を検証する。</summary>
public class AuthDatabaseTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task EmptyOrMissingFileIsPreparedWithoutPeopleAndCanBeReopened(bool missing)
    {
        using var db = new AuthDatabaseFixture(createFile: !missing);
        await db.InitializeAsync();
        await using var services = db.CreateServices();
        await using var scope = services.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<ApiDbContext>();
        Assert.Equal(context.Model.GetEntityTypes().Select(t => t.GetTableName()!).Distinct().Order(), db.Tables().Order());
        Assert.DoesNotContain(db.Tables(), t => t.StartsWith("__", StringComparison.Ordinal));
        Assert.Contains("AspNetUserPasskeys", db.Tables());
        Assert.Equal("wal", db.JournalMode());
        Assert.False(File.Exists(db.DatabasePath + ".initialize.lock"));
        Assert.Equal(4L, await context.Set<Monetail.Api.Features.Monetail.Taxes.TaxCategory>().LongCountAsync());
        Assert.Equal(1L, Convert.ToInt64(await context.Database.SqlQueryRaw<long>("SELECT COUNT(*) AS Value FROM OpenIddictApplications WHERE ClientId='monetail-windows'").SingleAsync()));
        Assert.DoesNotContain(context.Model.GetEntityTypes(), type => type.GetTableName() is "m_user" or "auth_user_links");
        Assert.DoesNotContain(context.Model.FindEntityType(typeof(AccountCreationRequest))!.GetProperties(), p => p.Name == "UserCode");
        var provision = scope.ServiceProvider.GetRequiredService<AdminProvisioningService>();
        var code = await provision.InitializeAdminAsync();
        Assert.NotNull(code);
        await db.InitializeAsync();
        Assert.Null(await provision.InitializeAdminAsync());
    }

    [Theory]
    [InlineData("windows")]
    [InlineData("other")]
    [InlineData("sqlite-lookalike")]
    [InlineData("conflict")]
    public async Task UnrelatedAndWindowsDatabasesAreRejectedWithoutChanges(string state)
    {
        using var db = new AuthDatabaseFixture(initializeWindowsDatabase: state == "windows");
        if (state == "other") db.Execute("CREATE TABLE other(value BLOB); INSERT INTO other VALUES(X'00FF')");
        if (state == "sqlite-lookalike") db.Execute("CREATE TABLE sqlitex(value TEXT); INSERT INTO sqlitex VALUES('keep')");
        if (state == "conflict") db.Execute("CREATE TABLE AspNetUsers(sentinel TEXT); INSERT INTO AspNetUsers VALUES('keep')");
        var tables = db.Tables();
        var before = db.Snapshot(tables);
        var beforeBytes = await File.ReadAllBytesAsync(db.DatabasePath);
        var directory = Path.GetDirectoryName(db.DatabasePath)!;
        var beforeFiles = Directory.GetFiles(directory).Order().ToArray();
        await Assert.ThrowsAsync<InvalidOperationException>(() => db.InitializeAsync());
        Assert.Equal(tables, db.Tables());
        Assert.Equal(before, db.Snapshot(tables));
        Assert.Equal(beforeBytes, await File.ReadAllBytesAsync(db.DatabasePath));
        Assert.Equal(beforeFiles, Directory.GetFiles(directory).Order());
    }

    [Theory]
    [InlineData("future")]
    [InlineData("missing-seed")]
    [InlineData("missing-column")]
    [InlineData("missing-index")]
    [InlineData("legacy-lock")]
    [InlineData("old-trigger")]
    [InlineData("extra-column")]
    public async Task LegacyManagementTablesAndDamagedSchemaAreRejectedWithoutRepair(string state)
    {
        using var db = new AuthDatabaseFixture();
        await db.InitializeAsync();
        db.Execute(state switch
        {
            "future" => "CREATE TABLE __MonetailMigrationsHistory(MigrationId TEXT, ProductVersion TEXT); INSERT INTO __MonetailMigrationsHistory VALUES('old','10')",
            "missing-seed" => "DELETE FROM tax_categories WHERE code='Standard'",
            "missing-column" => "ALTER TABLE AspNetUsers DROP COLUMN display_name",
            "missing-index" => "DROP INDEX UserNameIndex",
            "old-trigger" => "CREATE TRIGGER trg_tax_rate_history_overlap_insert BEFORE INSERT ON tax_rate_history BEGIN SELECT 1; END",
            "extra-column" => "ALTER TABLE ledger_categories ADD COLUMN is_enabled INTEGER",
            _ => "CREATE TABLE __EFMigrationsLock(Id INTEGER, Timestamp TEXT)"
        });
        var tables = db.Tables();
        var before = db.Snapshot(tables);
        await Assert.ThrowsAsync<InvalidOperationException>(() => db.InitializeAsync());
        Assert.Equal(before, db.Snapshot(tables));
    }

    [Fact]
    public async Task NewSchemaEnforcesAccountReferencesAndRequestUniqueness()
    {
        using var db = new AuthDatabaseFixture();
        await db.InitializeAsync();
        await using var services = db.CreateServices();
        var issued = (await services.GetRequiredService<AdminProvisioningService>().InitializeAdminAsync())!;
        using var connection = db.OpenForeignKeyConnection();
        Assert.Equal(4, Guid.ParseExact(issued.AuthUserId, "D").Version);
        Assert.Equal(issued.AuthUserId.ToUpperInvariant(), issued.AuthUserId);
        var request = AuthDatabaseFixture.DbUuid(Guid.NewGuid());
        var hash = $"X'{new string('A', 64)}'";
        var insert = $"INSERT INTO auth_account_creation_requests(request_id,request_hash,created_by_auth_user_id,auth_user_id,created_at_utc) VALUES('{request}',{hash},'{issued.AuthUserId}','{issued.AuthUserId}','2026-10-27')";
        foreach (var sql in new[]
        {
            insert.Replace($"'{request}'", "NULL"),
            insert.Replace(hash, "NULL"),
            insert.Replace(issued.AuthUserId, "missing"),
            "INSERT INTO auth_sessions(id_hash,auth_user_id,created_at_utc,expires_at_utc,verified_at_utc,revoked_at_utc) VALUES(NULL,'missing','2026-10-27','2026-11-01','2026-10-27',NULL)",
            $"DELETE FROM AspNetUsers WHERE Id='{issued.AuthUserId}'"
        }) Assert.Equal(19, Assert.Throws<SqliteException>(() => AuthDatabaseFixture.Execute(connection, sql)).SqliteErrorCode);
        AuthDatabaseFixture.Execute(connection, insert);
        Assert.Equal(19, Assert.Throws<SqliteException>(() => AuthDatabaseFixture.Execute(connection, insert)).SqliteErrorCode);
        Assert.Equal(19, Assert.Throws<SqliteException>(() => AuthDatabaseFixture.Execute(connection, insert.Replace(request, AuthDatabaseFixture.DbUuid(Guid.NewGuid())))).SqliteErrorCode);
    }

    [Fact]
    public async Task ReexecutionPreservesRegisteredAuthenticationDataAndLogin()
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var client = app.Client();
        await app.LoginAsync(client);
        var before = app.Database.Snapshot(app.Database.Tables());
        await app.Database.InitializeAsync();
        Assert.Equal(before, app.Database.Snapshot(app.Database.Tables()));
        using var me = await client.GetAsync("/auth/me");
        Assert.Equal(HttpStatusCode.OK, me.StatusCode);
    }

    [Fact]
    public async Task SchemaWithoutTheCreationHashIsRejectedWithoutChangingRows()
    {
        await using var app = await LoginTestApp.CreateAsync();
        var db = app.Database;
        db.Execute("ALTER TABLE auth_account_creation_requests DROP COLUMN request_hash");
        var before = db.Snapshot(db.Tables());
        await Assert.ThrowsAsync<InvalidOperationException>(() => db.InitializeAsync());
        await using var restarted = app.NewFactory();
        var error = Assert.Throws<InvalidOperationException>(() => restarted.CreateClient());
        Assert.Contains("DB構造", error.Message);
        Assert.Equal(before, db.Snapshot(db.Tables()));
    }

    [Fact]
    public async Task AuthenticationUtcDatesKeepKindTicksAndNullAfterReload()
    {
        await using var app = await LoginTestApp.CreateAsync();
        using var client = app.Client();
        await app.LoginAsync(client);

        await using var scope = app.Factory.Services.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<ApiDbContext>();
        var session = await context.Sessions.AsNoTracking().SingleAsync();
        Assert.Equal(DateTimeKind.Utc, session.CreatedAtUtc.Kind);
        Assert.Equal(DateTimeKind.Utc, session.ExpiresAtUtc.Kind);
        Assert.Equal(DateTimeKind.Utc, session.VerifiedAtUtc.Kind);
        Assert.Equal(app.Time.GetUtcNow().UtcTicks, session.CreatedAtUtc.Ticks);
        Assert.Null(session.RevokedAtUtc);

        var revocation = new DateTime(2026, 11, 20, 1, 2, 3, DateTimeKind.Utc).AddTicks(1234567);
        await context.Sessions.ExecuteUpdateAsync(update => update.SetProperty(row => row.RevokedAtUtc, revocation));
        var reloaded = await context.Sessions.SingleAsync();
        Assert.Equal(DateTimeKind.Utc, reloaded.RevokedAtUtc?.Kind);
        Assert.Equal(revocation.Ticks, reloaded.RevokedAtUtc?.Ticks);
        Assert.Equal("2026-11-20 01:02:03.1234567", app.Database.Scalar("SELECT revoked_at_utc FROM auth_sessions"));

        var enrollment = await context.EnrollmentCodes.SingleAsync();
        Assert.Equal(DateTimeKind.Utc, enrollment.CreatedAtUtc.Kind);
        Assert.Equal(DateTimeKind.Utc, enrollment.ExpiresAtUtc.Kind);
        Assert.Null(enrollment.ConsumedAtUtc);
        Assert.Null(enrollment.RevokedAtUtc);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ConcurrentInitializationCreatesOnlyOneAdministrator(bool createFile)
    {
        using var db = new AuthDatabaseFixture(createFile: createFile);
        using var start = new Barrier(4);
        var initializers = Enumerable.Range(0, start.ParticipantCount).Select(_ => Task.Factory.StartNew(async () =>
        {
            Assert.True(start.SignalAndWait(TimeSpan.FromSeconds(10)));
            await db.InitializeAsync();
        }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default).Unwrap()).ToArray();
        await Task.WhenAll(initializers);
        Assert.Equal("wal", db.JournalMode());
        Assert.Equal("ok", db.Scalar("PRAGMA integrity_check"));
        Assert.Null(db.Scalar("PRAGMA foreign_key_check"));
        await using var first = db.CreateServices();
        await using var second = db.CreateServices();
        var results = await Task.WhenAll(
            Task.Run(() => first.GetRequiredService<AdminProvisioningService>().InitializeAdminAsync()),
            Task.Run(() => second.GetRequiredService<AdminProvisioningService>().InitializeAdminAsync()));
        Assert.Single(results, code => code is not null);
    }

    [Fact]
    public async Task HeldSqliteWriteLockHonorsCancellationAndNextInitializationSucceeds()
    {
        using var db = new AuthDatabaseFixture();
        await using var services = db.CreateServices();
        await using var scope = services.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<ApiDbContext>();
        var settings = new SqliteConnectionStringBuilder(context.Database.GetConnectionString()) { DefaultTimeout = 1 };
        context.Database.SetConnectionString(settings.ToString());
        using (var connection = db.OpenForeignKeyConnection())
        using (var held = connection.BeginTransaction())
        using (var timeout = new CancellationTokenSource(TimeSpan.FromMilliseconds(150)))
        {
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                new DatabaseInitializer(context).InitializeAsync(timeout.Token));
            Assert.Equal(settings.ToString(), context.Database.GetConnectionString());
            Assert.Equal(ConnectionState.Closed, context.Database.GetDbConnection().State);
            Assert.Empty(db.Tables());
            Assert.Equal("delete", db.JournalMode());
        }

        await new DatabaseInitializer(context).InitializeAsync();
        Assert.Contains("AspNetUserPasskeys", db.Tables());
        Assert.Equal("wal", db.JournalMode());
    }

    [Fact]
    public async Task NormalPooledConnectionsResumeWithFullSyncAndForeignKeys()
    {
        using var db = new AuthDatabaseFixture(createFile: false);
        await using var services = db.CreateServices();
        await using var scope = services.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<ApiDbContext>();
        var settings = new SqliteConnectionStringBuilder(context.Database.GetConnectionString()) { Pooling = true };
        context.Database.SetConnectionString(settings.ToString());

        await new DatabaseInitializer(context).InitializeAsync();
        Assert.Equal(settings.ToString(), context.Database.GetConnectionString());
        for (var i = 0; i < 2; ++i)
        {
            await context.Database.OpenConnectionAsync();
            var connection = context.Database.GetDbConnection();
            await using var command = connection.CreateCommand();
            foreach (var (sql, value) in new (string, object)[]
            {
                ("journal_mode", "wal"), ("synchronous", 2L), ("foreign_keys", 1L), ("locking_mode", "normal")
            })
            {
                command.CommandText = $"PRAGMA {sql}";
                Assert.Equal(value, await command.ExecuteScalarAsync());
            }
            await context.Database.CloseConnectionAsync();
        }

        using var poolKey = new SqliteConnection(settings.ToString());
        SqliteConnection.ClearPool(poolKey);
    }

    [Fact]
    public async Task MissingParentIsNotCreatedByInitialization()
    {
        using var db = new AuthDatabaseFixture(createFile: false);
        var parent = Path.Combine(Path.GetDirectoryName(db.DatabasePath)!, "missing");
        var options = new DbContextOptionsBuilder<ApiDbContext>();
        ApiDbContext.Configure(options, $"Data Source={Path.Combine(parent, "api.db")}");
        await using var context = new ApiDbContext(options.Options);
        await Assert.ThrowsAsync<DirectoryNotFoundException>(() => new DatabaseInitializer(context).InitializeAsync());
        Assert.False(Directory.Exists(parent));
    }

    [Theory]
    [InlineData("exception")]
    [InlineData("invalid-schema")]
    [InlineData("cancel")]
    public async Task InitializationFailureRollsBackTablesAndSeedsAndCanRestart(string failure)
    {
        using var db = new AuthDatabaseFixture();
        using var cancellation = new CancellationTokenSource();
        var fault = new FailInitialization(failure, cancellation);
        var options = new DbContextOptionsBuilder<ApiDbContext>();
        ApiDbContext.Configure(options, db.ConnectionString);
        options.AddInterceptors(fault);
        await using (var context = new ApiDbContext(options.Options))
        {
            var initialize = () => new DatabaseInitializer(context).InitializeAsync(cancellation.Token);
            if (failure == "cancel")
                await Assert.ThrowsAnyAsync<OperationCanceledException>(initialize);
            else
                await Assert.ThrowsAsync<InvalidOperationException>(initialize);
            Assert.Equal(ConnectionState.Closed, context.Database.GetDbConnection().State);
            Assert.Equal(db.ConnectionString, context.Database.GetConnectionString());
        }
        Assert.True(fault.SeedWritten);
        Assert.Empty(db.Tables());
        // WALはDDLトランザクション外で設定する。空のDBはそのまま再初期化できる。
        Assert.Equal("wal", db.JournalMode());
        Assert.Equal(47L, db.Scalar("PRAGMA user_version"));
        await db.InitializeAsync();
        Assert.Contains("AspNetUserPasskeys", db.Tables());
    }

    [Fact]
    public async Task CurrentNonemptyDatabaseInDeleteModeIsValidatedWithoutConversion()
    {
        using var db = new AuthDatabaseFixture(createFile: false);
        await db.InitializeAsync();
        db.Execute("PRAGMA journal_mode=DELETE");
        Assert.Equal("delete", db.JournalMode());
        var original = await File.ReadAllBytesAsync(db.DatabasePath);

        await db.InitializeAsync();

        Assert.Equal("delete", db.JournalMode());
        Assert.Equal(original, await File.ReadAllBytesAsync(db.DatabasePath));
    }

    [Fact]
    public async Task NonSqliteFileIsRejectedByteForByteWithoutReplacement()
    {
        using var db = new AuthDatabaseFixture(createFile:false);
        byte[] original = [0,255,1,128,4,5]; await File.WriteAllBytesAsync(db.DatabasePath, original);
        await Assert.ThrowsAsync<SqliteException>(() => db.InitializeAsync());
        Assert.Equal(original,await File.ReadAllBytesAsync(db.DatabasePath));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task NormalStartupRejectsUnpreparedDatabaseWithoutCreatingOrMigrating(bool missing)
    {
        using var db = new AuthDatabaseFixture(createFile: !missing);
        await using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
            builder.UseApiTestSettings(db));
        if (missing)
            Assert.Throws<SqliteException>(() => factory.CreateClient());
        else
            Assert.Throws<InvalidOperationException>(() => factory.CreateClient());
        Assert.Equal(!missing, File.Exists(db.DatabasePath));
        if (!missing) Assert.Empty(db.Tables());
    }

    /// <summary>DDLと初期値の書込後、確定前に失敗または取消を注入する。</summary>
    private sealed class FailInitialization(string failure, CancellationTokenSource cancellation) : DbCommandInterceptor
    {
        public bool SeedWritten { get; private set; }

        public override async ValueTask<int> NonQueryExecutedAsync(System.Data.Common.DbCommand command,
            CommandExecutedEventData eventData, int result, CancellationToken cancellationToken = default)
        {
            if (SeedWritten || !command.CommandText.Contains("INSERT INTO \"tax_categories\"", StringComparison.Ordinal))
                return result;

            SeedWritten = true;
            Assert.NotNull(command.Transaction);
            Assert.False(new SqliteConnectionStringBuilder(command.Connection!.ConnectionString).Pooling);
            if (failure == "cancel")
                await cancellation.CancelAsync();
            else if (failure == "exception")
                throw new InvalidOperationException("synthetic initialization failure");
            else if (failure == "invalid-schema")
            {
                await using var mutation = command.Connection.CreateCommand();
                mutation.Transaction = command.Transaction;
                mutation.CommandText = "CREATE TABLE unexpected_table(value TEXT)";
                await mutation.ExecuteNonQueryAsync(cancellationToken);
            }
            return result;
        }
    }
}
