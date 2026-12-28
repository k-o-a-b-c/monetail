using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Monetail.Api.Features.Monetail.PaymentMemos;
using Monetail.Api.Persistence;
using Xunit;

namespace Monetail.Api.Tests;

public sealed partial class ReceiptSchemaTests
{
    [Fact]
    public async Task PaymentMemoModelCreatesNineColumnsCompositeKeyAndFourRestrictedReferences()
    {
        using var db = new AuthDatabaseFixture(createFile: false);
        await db.InitializeAsync();
        var columns = TransferRows(db, "PRAGMA table_info(ledger_payment_memos)");
        Assert.Equal(new[] { "check_date", "created_at_utc", "created_by_auth_user_id", "ledger_id", "memo",
            "payment_method_id", "revision", "updated_at_utc", "updated_by_auth_user_id" },
            columns.Select(row => row[1]).Order(StringComparer.Ordinal));
        foreach (var column in columns)
        {
            Assert.Equal("TEXT", column[2]);
            Assert.Equal(column[1] is "check_date" or "memo" ? "0" : "1", column[3]);
            Assert.Null(column[4]);
            Assert.Equal(column[1] switch { "ledger_id" => "1", "payment_method_id" => "2", _ => "0" }, column[5]);
        }
        var keys = TransferRows(db, "PRAGMA foreign_key_list(ledger_payment_memos)");
        Assert.Equal(4, keys.Select(row => row[0]).Distinct().Count());
        Assert.All(keys, row => Assert.Equal("RESTRICT", row[6]));
        Assert.Equal(new[] { "AspNetUsers:created_by_auth_user_id:Id", "AspNetUsers:updated_by_auth_user_id:Id",
            "ledger_payment_methods:ledger_id:ledger_id", "ledger_payment_methods:payment_method_id:id", "ledgers:ledger_id:id" },
            keys.Select(row => $"{row[2]}:{row[3]}:{row[4]}").Order(StringComparer.Ordinal));

        await using var services = db.CreateServices();
        await using var scope = services.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<ApiDbContext>();
        Assert.True(context.Model.FindEntityType(typeof(LedgerPaymentMemo))!.FindProperty(nameof(LedgerPaymentMemo.Revision))!.IsConcurrencyToken);
        await DatabaseInitializer.ValidateStartupAsync(context);
    }

    [Fact]
    public async Task SqliteEnforcesPaymentMemoIdentityReferencesAndNonemptyValue()
    {
        using var db = new AuthDatabaseFixture();
        var seed = await SeedAsync(db);
        using var conn = db.OpenForeignKeyConnection();
        void Insert(string ledger, string payment) => Execute(conn, """
            INSERT INTO ledger_payment_memos(ledger_id,payment_method_id,check_date,revision,
                created_by_auth_user_id,created_at_utc,updated_by_auth_user_id,updated_at_utc)
            VALUES ($ledger,$payment,'9999-12-31',$revision,$user,'2026-01-01 00:00:00',$editor,'2026-01-02 00:00:00')
            """, ("$ledger", ledger), ("$payment", payment), ("$revision", Id()), ("$user", seed.User), ("$editor", seed.Editor));
        Insert(seed.Ledger, seed.Payment);
        Insert(seed.OtherLedger, seed.Payment);
        Constraint(() => Insert(seed.Ledger, seed.Payment), 1555);
        Constraint(() => Insert(seed.Ledger, seed.OtherPayment), 787);
        Constraint(() => Execute(conn, "UPDATE ledger_payment_memos SET check_date=NULL"), 275);
        Constraint(() => Execute(conn, "DELETE FROM ledger_payment_methods WHERE id=$id", ("$id", seed.Payment)), 1811);
        Constraint(() => Execute(conn, "DELETE FROM AspNetUsers WHERE Id=$id", ("$id", seed.Editor)), 1811);
        Execute(conn, "UPDATE ledger_payment_memos SET check_date=NULL, memo='確認済み' WHERE ledger_id=$id", ("$id", seed.OtherLedger));
        await using var services = db.CreateServices();
        await using var scope = services.CreateAsyncScope();
        var rows = await scope.ServiceProvider.GetRequiredService<ApiDbContext>().Set<LedgerPaymentMemo>().ToArrayAsync();
        Assert.Equal(DateOnly.MaxValue, Assert.Single(rows, m => m.LedgerId == Guid.Parse(seed.Ledger)).CheckDate);
        Assert.Equal("確認済み", Assert.Single(rows, m => m.CheckDate == null).Memo);
        Assert.All(rows, row =>
        {
            Assert.Equal(DateTimeKind.Utc, row.CreatedAtUtc.Kind);
            Assert.Equal(DateTimeKind.Utc, row.UpdatedAtUtc.Kind);
        });
    }
}
