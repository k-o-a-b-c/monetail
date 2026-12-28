using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.Extensions.DependencyInjection;
using Monetail.Api.Features.Monetail.Ledgers;
using Monetail.Api.Features.Monetail.Operations;
using Monetail.Api.Features.Monetail.Receipts;
using Monetail.Api.Persistence;
using Xunit;
using static Monetail.Api.Tests.AuthDatabaseFixture;

namespace Monetail.Api.Tests;

public sealed class DatabaseSchemaTests
{
    [Fact]
    public async Task ReceiptSaveAndNoOpReplayUseStandardSqliteValues()
    {
        await using var fixture = await RecordApiFixture.Create();
        var db = fixture.App.Database;
        var input = fixture.Input();
        var id = await fixture.CreateReceipt(input);
        var detail = await fixture.Get(id);
        Assert.Equal("2026-11-10T12:34:56", detail["transactionAt"]!.GetValue<string>());
        Assert.Equal("Exclusive", detail["taxInclusionMode"]!.GetValue<string>());
        Assert.Equal("Floor", detail["taxRoundingMode"]!.GetValue<string>());
        Assert.Equal(DbUuid(id), db.Scalar("SELECT id FROM ledger_receipts"));
        Assert.Equal(DbUuid(fixture.Ledger), db.Scalar("SELECT ledger_id FROM ledger_receipts"));
        Assert.Equal(DbUuid(fixture.Payment), db.Scalar("SELECT payment_method_id FROM ledger_receipts"));
        Assert.Equal("2026-11-10 12:34:56", db.Scalar("SELECT transaction_at FROM ledger_receipts"));
        Assert.Equal("Exclusive:Floor", db.Scalar("SELECT tax_inclusion_mode || ':' || tax_rounding_mode FROM ledger_receipts"));
        Assert.Equal("text", db.Scalar("SELECT typeof(discount_rate) FROM ledger_receipt_details"));
        Assert.Equal("integer", db.Scalar("SELECT typeof(quantity) FROM ledger_receipt_details"));
        Assert.Equal("integer", db.Scalar("SELECT typeof(is_enabled) FROM AspNetUsers"));
        Assert.Equal("Admin", db.Scalar("SELECT role FROM ledger_members"));
        Assert.Equal("BLOB", db.Scalar("SELECT type FROM pragma_table_info('operation_requests') WHERE name='request_hash'"));

        var update = fixture.Update(detail);
        var before = fixture.BusinessSnapshot();
        await fixture.Call("PUT", update, 204, "/" + id);
        Assert.Equal(before, fixture.BusinessSnapshot());
        var after = fixture.Snapshot();
        await fixture.Call("PUT", update, 204, "/" + id);
        Assert.Equal(after, fixture.Snapshot());
        Assert.Equal(2L, db.Scalar("SELECT COUNT(*) FROM operation_requests WHERE operation_type IN ('receipt.create','receipt.update') AND typeof(request_hash)='blob' AND length(request_hash)=32"));
        Assert.Equal(DbUuid(update["requestId"]!.GetValue<string>()),
            db.Scalar("SELECT request_id FROM operation_requests WHERE operation_type='receipt.update'"));
        Assert.Equal(DbUuid(id), db.Scalar("SELECT result_id FROM operation_requests WHERE operation_type='receipt.update'"));
        Assert.Equal(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new[] { "家計簿" })),
            Assert.IsType<byte[]>(db.Scalar("SELECT request_hash FROM operation_requests WHERE operation_type='ledger.create'")));
        await using var scope = fixture.App.Factory.Services.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<ApiDbContext>();
        var receipt = await context.Set<LedgerReceipt>().SingleAsync();
        Assert.Equal(DateTimeKind.Unspecified, receipt.TransactionAt.Kind);
        Assert.Equal(DateTimeKind.Utc, receipt.CreatedAtUtc.Kind);
        Assert.Equal(DateTimeKind.Utc, receipt.UpdatedAtUtc.Kind);
        Assert.Equal(DateTimeKind.Utc, (await context.Set<Ledger>().Select(row => row.CreatedAtUtc).SingleAsync()).Kind);
        Assert.Equal(DateTimeKind.Utc, (await context.Set<LedgerMember>().Select(row => row.JoinedAtUtc).SingleAsync()).Kind);
        Assert.All(await context.Set<OperationRequest>().Select(row => row.CreatedAtUtc).ToArrayAsync(),
            timestamp => Assert.Equal(DateTimeKind.Utc, timestamp.Kind));
        Assert.Equal("ok", db.Scalar("PRAGMA integrity_check"));
        Assert.Null(db.Scalar("PRAGMA foreign_key_check"));
    }

    [Fact]
    public async Task EveryModelTableKeyIndexForeignKeyAndCheckIsCreatedAndSeedsWithoutCustomTriggers()
    {
        using var db = new AuthDatabaseFixture(); await db.InitializeAsync();
        await using var services = db.CreateServices(); await using var scope = services.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<ApiDbContext>();
        var tables = context.GetService<IDesignTimeModel>().Model.GetRelationalModel().Tables.ToArray();
        Assert.Equal(tables.Select(t => t.Name).Order(),db.Tables().Order());
        Assert.DoesNotContain(db.Tables(),t => t.StartsWith("__",StringComparison.Ordinal));
        foreach (var table in tables)
        {
            var name=table.Name.Replace("'","''");
            var ddl=(string)db.Scalar($"SELECT sql FROM sqlite_schema WHERE name='{name}' AND type='table'")!;
            foreach(var check in table.CheckConstraints) { Assert.Contains(Assert.IsType<string>(check.Name),ddl); Assert.Contains(Assert.IsType<string>(check.Sql),ddl); }
            foreach(var index in table.Indexes)
                Assert.Equal(index.IsUnique ? 1L : 0L,db.Scalar($"SELECT \"unique\" FROM pragma_index_list('{name}') WHERE name='{index.Name}'"));
            Assert.Equal((long)table.ForeignKeyConstraints.Sum(fk=>fk.Columns.Count),db.Scalar($"SELECT COUNT(*) FROM pragma_foreign_key_list('{name}')"));
            Assert.Equal((long)table.PrimaryKey!.Columns.Count,db.Scalar($"SELECT COUNT(*) FROM pragma_table_info('{name}') WHERE pk>0"));
        }
        Assert.Equal(0L, db.Scalar("SELECT COUNT(*) FROM sqlite_schema WHERE type='trigger'"));
        Assert.Equal("標準",db.Scalar("SELECT name FROM tax_categories WHERE code='Standard'"));
        Assert.Equal("食品軽減",db.Scalar("SELECT name FROM tax_categories WHERE code='ReducedFood'"));
        Assert.Equal("新聞軽減",db.Scalar("SELECT name FROM tax_categories WHERE code='ReducedNewspaper'"));
        Assert.Equal("非課税",db.Scalar("SELECT name FROM tax_categories WHERE code='Exempt'"));
        Assert.Equal(0L,db.Scalar("SELECT COUNT(*) FROM tax_rate_history"));
        Assert.Equal(0L,db.Scalar("SELECT COUNT(*) FROM AspNetUsers"));
        Assert.Equal(1L,db.Scalar("SELECT COUNT(*) FROM OpenIddictApplications WHERE ClientId='monetail-windows' AND ClientType='public'"));
        Assert.Contains("ft:pkce",(string)db.Scalar("SELECT Requirements FROM OpenIddictApplications")!);
    }

    [Theory]
    [InlineData("ledger_people")]
    [InlineData("ledger_categories")]
    [InlineData("ledger_payment_methods")]
    public async Task ExistingDatabaseWithDifferentNameCollationIsRejected(string table)
    {
        using var db = new AuthDatabaseFixture();
        await db.InitializeAsync();
        var query = $"SELECT sql FROM sqlite_schema WHERE type='table' AND name='{table}'";
        var sql = Assert.IsType<string>(db.Scalar(query));
        Assert.DoesNotContain("COLLATE", sql);
        Assert.Equal("BINARY", db.Scalar($"""
            SELECT idxcol.coll FROM pragma_index_list('{table}') AS ix
            JOIN pragma_index_xinfo(ix.name) AS idxcol WHERE idxcol.name='name'
            """));

        db.Execute($"""
            PRAGMA writable_schema=ON;
            UPDATE sqlite_schema SET sql=replace(sql, '"name" TEXT NOT NULL', '"name" TEXT COLLATE NOCASE NOT NULL')
                WHERE type='table' AND name='{table}';
            PRAGMA writable_schema=OFF;
            """);
        Assert.Equal(sql.Replace("\"name\" TEXT NOT NULL", "\"name\" TEXT COLLATE NOCASE NOT NULL", StringComparison.Ordinal), db.Scalar(query));
        var before = db.Snapshot(db.Tables());
        await Assert.ThrowsAsync<InvalidOperationException>(() => db.InitializeAsync());
        Assert.Equal(before, db.Snapshot(db.Tables()));
    }

    [Fact]
    public async Task LedgerInvitationHashesAreUniqueNonNullBlobsAndNoPlaintextColumnIsCreated()
    {
        using var db = new AuthDatabaseFixture();
        await db.InitializeAsync();
        Assert.Equal("BLOB:1", db.Scalar("""
            SELECT type || ':' || "notnull" FROM pragma_table_info('ledger_invitations') WHERE name='token_hash'
            """));
        Assert.Equal(0L, db.Scalar("SELECT COUNT(*) FROM pragma_table_info('ledger_invitations') WHERE name='token'"));
        Assert.Equal(1L, db.Scalar("""
            SELECT COUNT(*) FROM pragma_index_list('ledger_invitations') AS idx
            WHERE idx."unique"=1 AND (SELECT group_concat(name) FROM pragma_index_info(idx.name))='token_hash'
            """));
    }

    [Fact]
    public async Task ReinitializationRefusesForeignKeyDamageWithoutDeletingOrRepairingRows()
    {
        using var db=new AuthDatabaseFixture(); await db.InitializeAsync();
        db.Execute("INSERT INTO auth_account_admin_notes(auth_user_id,admin_note) VALUES('missing','維持する値')");
        var before=db.Snapshot(db.Tables());
        await Assert.ThrowsAsync<InvalidOperationException>(()=>db.InitializeAsync());
        Assert.Equal(before,db.Snapshot(db.Tables()));
    }

    [Fact]
    public async Task PreviousPhysicalNamesAreRefusedWithoutRenamingColumnsOrChangingRows()
    {
        await using var fixture = await RecordApiFixture.Create();
        var db = fixture.App.Database;
        db.Execute("""
            ALTER TABLE AspNetUsers RENAME COLUMN display_name TO DisplayName;
            ALTER TABLE auth_sessions RENAME COLUMN id_hash TO IdHash;
            ALTER TABLE ledger_categories RENAME COLUMN id TO category_id;
            """);
        var before = db.Snapshot(db.Tables());
        await Assert.ThrowsAsync<InvalidOperationException>(() => db.InitializeAsync());
        await using var restarted = fixture.App.NewFactory();
        var error = Assert.Throws<InvalidOperationException>(() => restarted.CreateClient());
        Assert.Contains("DB構造", error.Message);
        Assert.Equal(before, db.Snapshot(db.Tables()));
    }

    [Fact]
    public async Task PreviousCategorySchemaIsRefusedWithoutTransformingItsValues()
    {
        await using var app=await LoginTestApp.CreateAsync();
        app.Database.Execute("""
            ALTER TABLE ledger_categories RENAME COLUMN id TO category_id;
            DROP TABLE ledger_categories;
            CREATE TABLE ledger_categories(ledger_id TEXT,category_id TEXT,name TEXT,is_enabled INTEGER,display_order INTEGER,tax_category_code TEXT,income_expense TEXT,revision TEXT,PRIMARY KEY(ledger_id,category_id));
            INSERT INTO ledger_categories VALUES('old-ledger','old-category','保持する旧科目',0,7,'Standard','Expense','old-revision');
            CREATE TABLE __MonetailMigrationsHistory(MigrationId TEXT PRIMARY KEY,ProductVersion TEXT);
            INSERT INTO __MonetailMigrationsHistory VALUES('20261106204316_AddLedgerCategoriesAndTaxHistory','10.0.13');
            """);
        var before=app.Database.Snapshot(app.Database.Tables());
        await Assert.ThrowsAsync<InvalidOperationException>(()=>app.Database.InitializeAsync());
        Assert.Equal(before,app.Database.Snapshot(app.Database.Tables()));
        await using var restarted = app.NewFactory();
        var error = Assert.Throws<InvalidOperationException>(() => restarted.CreateClient());
        Assert.Contains("DB構造", error.Message);
        Assert.Equal(before,app.Database.Snapshot(app.Database.Tables()));
    }
}
