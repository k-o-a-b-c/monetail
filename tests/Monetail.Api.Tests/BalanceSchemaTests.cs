using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Monetail.Api.Features.Monetail.Balances;
using Monetail.Api.Persistence;
using Xunit;

namespace Monetail.Api.Tests;

public sealed partial class ReceiptSchemaTests
{
    [Fact]
    public async Task BalanceModelCreatesOnlyTheTwelveSpecifiedColumnsAndRestrictsAllReferences()
    {
        using var db = new AuthDatabaseFixture(createFile: false);
        await db.InitializeAsync();
        var columns = TransferRows(db, "PRAGMA table_info(ledger_balances)");
        Assert.Equal(new[] { "balance", "created_at_utc", "created_by_auth_user_id", "date", "id", "ledger_id", "memo",
            "payment_method_id", "revision", "updated_at_utc", "updated_by_auth_user_id", "valuation_amount" },
            columns.Select(row => row[1]).Order(StringComparer.Ordinal));
        foreach (var column in columns)
        {
            Assert.Equal(column[1] is "balance" or "valuation_amount" ? "INTEGER" : "TEXT", column[2]);
            Assert.Equal(column[1] is "balance" or "valuation_amount" or "memo" ? "0" : "1", column[3]);
            Assert.Null(column[4]);
            Assert.Equal(column[1] switch { "ledger_id" => "1", "id" => "2", _ => "0" }, column[5]);
        }
        var keys = TransferRows(db, "PRAGMA foreign_key_list(ledger_balances)");
        Assert.Equal(4, keys.Select(row => row[0]).Distinct().Count());
        Assert.All(keys, row => Assert.Equal("RESTRICT", row[6]));
        Assert.Equal(new[] { "AspNetUsers:created_by_auth_user_id:Id", "AspNetUsers:updated_by_auth_user_id:Id",
            "ledger_payment_methods:ledger_id:ledger_id", "ledger_payment_methods:payment_method_id:id", "ledgers:ledger_id:id" },
            keys.Select(row => $"{row[2]}:{row[3]}:{row[4]}").Order(StringComparer.Ordinal));
        var index = Assert.Single(TransferRows(db, "PRAGMA index_list(ledger_balances)"), row => row[2] == "1" && row[3] != "pk");
        Assert.Equal(new[] { "ledger_id", "date", "payment_method_id" },
            TransferRows(db, $"PRAGMA index_info('{index[1]}')").Select(row => row[2]));

        await using var services = db.CreateServices();
        await using var scope = services.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<ApiDbContext>();
        Assert.True(context.Model.FindEntityType(typeof(LedgerBalance))!.FindProperty(nameof(LedgerBalance.Revision))!.IsConcurrencyToken);
        await DatabaseInitializer.ValidateStartupAsync(context);
    }

    [Fact]
    public async Task SqliteEnforcesBalanceAmountsScopeAndDateUniqueness()
    {
        using var db = new AuthDatabaseFixture();
        var seed = await SeedAsync(db);
        using var conn = db.OpenForeignKeyConnection();
        var id = Id();
        void Insert(string ledger, string key, string payment) => Execute(conn, """
            INSERT INTO ledger_balances(ledger_id,id,date,payment_method_id,balance,revision,created_by_auth_user_id,created_at_utc,updated_by_auth_user_id,updated_at_utc)
            VALUES ($ledger,$id,'2026-11-10',$payment,0,$revision,$user,'2026-11-10 01:00:00',$editor,'2026-11-10 01:00:00')
            """, ("$ledger", ledger), ("$id", key), ("$payment", payment), ("$revision", Id()), ("$user", seed.User), ("$editor", seed.Editor));
        Insert(seed.Ledger, id, seed.Payment);
        Insert(seed.OtherLedger, id, seed.Payment);
        Constraint(() => Insert(seed.Ledger, Id(), seed.Payment), 2067);
        Constraint(() => Insert(seed.Ledger, Id(), seed.OtherPayment), 787);
        Constraint(() => Execute(conn, "UPDATE ledger_balances SET balance=NULL"), 275);
        Constraint(() => Execute(conn, "UPDATE ledger_balances SET balance=0.5"), 275);
        Constraint(() => Execute(conn, "UPDATE ledger_balances SET valuation_amount='bad'"), 275);
        Constraint(() => Execute(conn, "DELETE FROM ledger_payment_methods WHERE id=$id", ("$id", seed.Payment)), 1811);
        Constraint(() => Execute(conn, "DELETE FROM AspNetUsers WHERE Id=$id", ("$id", seed.Editor)), 1811);
        Execute(conn, "UPDATE ledger_balances SET balance=NULL, valuation_amount=0");
        Assert.Equal(2L, db.Scalar("SELECT count(*) FROM ledger_balances WHERE balance IS NULL AND valuation_amount=0"));
        Execute(conn, "UPDATE ledger_balances SET balance=$min, valuation_amount=$max", ("$min", long.MinValue), ("$max", long.MaxValue));
        await using var services = db.CreateServices();
        await using var scope = services.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<ApiDbContext>();
        var row = await context.Set<LedgerBalance>().SingleAsync(b => b.LedgerId == Guid.Parse(seed.Ledger));
        Assert.Equal(long.MinValue, row.Balance);
        Assert.Equal(long.MaxValue, row.ValuationAmount);
        Assert.Equal(new DateOnly(2026, 11, 10), row.Date);
        Assert.Equal(DateTimeKind.Utc, row.CreatedAtUtc.Kind);
        Assert.Equal(DateTimeKind.Utc, row.UpdatedAtUtc.Kind);
    }

    [Theory]
    [InlineData("ledger_balances")]
    [InlineData("ledger_payment_memos")]
    public async Task DatabaseWithoutRequiredBusinessTableIsRejectedWithoutRepair(string table)
    {
        using var db = new AuthDatabaseFixture();
        await SeedAsync(db);
        db.Execute($"DROP TABLE {table}");
        var before = db.Snapshot();
        await Assert.ThrowsAsync<InvalidOperationException>(() => db.InitializeAsync());
        await using var services = db.CreateServices();
        await using var scope = services.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<ApiDbContext>();
        await Assert.ThrowsAsync<InvalidOperationException>(() => DatabaseInitializer.ValidateStartupAsync(context));
        Assert.Equal(before, db.Snapshot());
    }
}
