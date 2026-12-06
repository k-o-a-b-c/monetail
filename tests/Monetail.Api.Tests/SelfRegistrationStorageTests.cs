using System.Net;
using Xunit;

namespace Monetail.Api.Tests;

public sealed class SelfRegistrationStorageTests
{
    [Fact]
    public async Task InitializationOmitsTheOldBudgetAndDoesNotModifyACurrentDatabase()
    {
        using var db = new AuthDatabaseFixture();
        await db.InitializeAsync();
        Assert.DoesNotContain("auth_self_registration_completions", db.Tables());
        Assert.Equal(0L, db.Scalar("SELECT COUNT(*) FROM sqlite_schema WHERE tbl_name='auth_self_registration_completions'"));
        var before = db.Snapshot(db.Tables());
        await db.InitializeAsync();
        Assert.Equal(before, db.Snapshot(db.Tables()));
    }

    [Fact]
    public async Task InitializationAndStartupRejectTheOldBudgetTableWithoutDeletingIt()
    {
        await using var app = await SelfRegistrationTestApp.CreateAsync();
        app.Database.Execute("""
            CREATE TABLE auth_self_registration_completions(id INTEGER PRIMARY KEY, completed_at_utc TEXT NOT NULL);
            INSERT INTO auth_self_registration_completions VALUES(1, '2026-11-01');
            """);
        var before = app.Database.Snapshot(app.Database.Tables());
        await Assert.ThrowsAsync<InvalidOperationException>(() => app.Database.InitializeAsync());
        await using var restarted = app.NewFactory();
        var error = Assert.Throws<InvalidOperationException>(() => restarted.CreateClient());
        Assert.Contains("DB構造", error.Message);
        Assert.Equal(before, app.Database.Snapshot(app.Database.Tables()));
    }

    [Fact]
    public async Task DeletingAnAccountStillCascadesToItsPasskey()
    {
        await using var app = await SelfRegistrationTestApp.CreateAsync();
        using var client = app.Client();
        var options = await SelfRegistrationTestApp.BeginAsync(client);
        using var registered = await SelfRegistrationTestApp.VerifyAsync(client, PasskeyEnrollmentTests.Credential(options));
        Assert.Equal(HttpStatusCode.NoContent, registered.StatusCode);
        using var connection = app.Database.OpenForeignKeyConnection();
        AuthDatabaseFixture.Execute(connection, "DELETE FROM AspNetUsers");
        Assert.Equal(0L, app.Database.Scalar("SELECT COUNT(*) FROM AspNetUserPasskeys"));
    }
}
