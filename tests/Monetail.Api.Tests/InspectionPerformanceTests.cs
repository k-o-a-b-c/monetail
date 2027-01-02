using System.Data.Common;
using System.Diagnostics;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Xunit;
using static Monetail.Api.Tests.AuthDatabaseFixture;
using static Monetail.Api.Tests.RecordApiTestData;

namespace Monetail.Api.Tests;

public sealed partial class RecordQueryPerformanceTests
{
    [Fact]
    public async Task InspectionsRemainPagedAndDoNotReadPerReceiptOrRegistrationDay()
    {
        await using var f = await RecordApiFixture.Create();
        var capture = new InspectionCommands();
        using var host = HistoryHost(f, capture);
        using var client = f.App.Client(host);
        client.DefaultRequestHeaders.Add("Cookie", f.App.SessionCookie);
        var root = $"/ledgers/{f.Ledger}/inspections/";
        foreach (var kind in new[] { "receipts", "balances" })
        {
            using var response = await client.GetAsync(root + kind);
            response.EnsureSuccessStatusCode();
        }

        async Task<int> Measure(string kind)
        {
            capture.Count = 0;
            var timer = Stopwatch.StartNew();
            using var response = await client.GetAsync(root + kind);
            response.EnsureSuccessStatusCode();
            var body = await response.Content.ReadAsByteArrayAsync();
            timer.Stop();
            var page = JsonNode.Parse(body)!;
            var rows = page["rows"]!.AsArray();
            Assert.Equal(100, rows.Count);
            Assert.NotNull(page["nextCursor"]);
            output.WriteLine($"Inspection GET {kind}: {rows.Count} rows; {capture.Count} business reads; " +
                $"{timer.Elapsed.TotalMilliseconds:F1} ms; {body.Length} JSON bytes.");
            return capture.Count;
        }

        void AddBalances(int count, int start)
        {
            f.App.Database.Execute($"""
                WITH RECURSIVE n(i) AS (SELECT {start} UNION ALL SELECT i+1 FROM n WHERE i<{start + count - 1})
                INSERT INTO ledger_balances(ledger_id,id,date,payment_method_id,balance,revision,
                    created_by_auth_user_id,created_at_utc,updated_by_auth_user_id,updated_at_utc)
                SELECT '{DbUuid(f.Ledger)}',printf('00000000-0000-0000-0000-%012X',i),date('2026-11-01','+'||i||' days'),
                    '{DbUuid(f.Payment)}',i,'{DbUuid(Guid.NewGuid())}','{f.App.UserId}','2026-01-01','{f.App.UserId}','2026-01-01'
                FROM n;
                """);
        }

        void AddReceiptDetails() => f.App.Database.Execute($"""
            INSERT INTO ledger_receipt_groups(ledger_id,id,receipt_id,category_id)
                SELECT r.ledger_id,r.id,r.id,'{DbUuid(f.Category)}' FROM ledger_receipts r
                WHERE NOT EXISTS(SELECT 1 FROM ledger_receipt_groups g WHERE g.ledger_id=r.ledger_id AND g.id=r.id);
            INSERT INTO ledger_receipt_details(ledger_id,id,group_id,display_order,name,unit_price,quantity,discount_amount,discount_rate,tax_rate,expense_type,occurrence_type)
                SELECT g.ledger_id,g.id,g.id,0,'品名',100,1,0,'0',NULL,'Variable','Irregular' FROM ledger_receipt_groups g
                WHERE NOT EXISTS(SELECT 1 FROM ledger_receipt_details d WHERE d.ledger_id=g.ledger_id AND d.id=g.id);
            INSERT INTO ledger_receipt_detail_people(ledger_id,detail_id,person_id)
                SELECT d.ledger_id,d.id,'{DbUuid(f.Owner)}' FROM ledger_receipt_details d
                WHERE NOT EXISTS(SELECT 1 FROM ledger_receipt_detail_people p WHERE p.ledger_id=d.ledger_id AND p.detail_id=d.id);
            """);

        SeedList(f, 1000, at: "2026-11-01T12:00:00");
        f.App.Database.Execute("UPDATE ledger_receipts SET is_provisional=1 WHERE id<='00000000-0000-0000-0000-000000000080'");
        AddReceiptDetails();
        AddBalances(150, 1);
        var receiptReads = await Measure("receipts");
        var balanceReads = await Measure("balances");
        SeedList(f, 99000, at: "2026-11-01T23:59:59", start: 1000);
        AddReceiptDetails();
        AddBalances(3000, 151);
        Assert.Equal(receiptReads, await Measure("receipts"));
        Assert.Equal(balanceReads, await Measure("balances"));

        Assert.NotNull(capture.ReceiptCommand);
        using var connection = f.App.Database.OpenForeignKeyConnection();
        using var plan = connection.CreateCommand();
        plan.CommandText = "EXPLAIN QUERY PLAN " + capture.ReceiptCommand;
        plan.Parameters.AddWithValue("@ledger", Guid.Parse(f.Ledger));
        var lines = new List<string>();
        using (var reader = plan.ExecuteReader())
            while (reader.Read())
                lines.Add(reader.GetString(3));
        output.WriteLine(string.Join(" / ", lines));
        Assert.Contains(lines, line => line.Contains("SEARCH g", StringComparison.Ordinal) && line.Contains("receipt_id=?", StringComparison.Ordinal));
        Assert.Contains(lines, line => line.Contains("SEARCH d", StringComparison.Ordinal) && line.Contains("group_id=?", StringComparison.Ordinal));
        Assert.DoesNotContain(lines, line => line.Contains("SEARCH d", StringComparison.Ordinal) && !line.Contains("group_id=?", StringComparison.Ordinal));
    }

    private sealed class InspectionCommands : DbCommandInterceptor
    {
        internal int Count { get; set; }
        internal string? ReceiptCommand { get; private set; }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("ledger_", StringComparison.OrdinalIgnoreCase))
                Count++;
            if (command.CommandText.Contains("HasUnassignedDetail", StringComparison.Ordinal))
                ReceiptCommand = command.CommandText;
            return ValueTask.FromResult(result);
        }
    }
}
