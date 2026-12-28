using System.Data.Common;
using System.Diagnostics;
using System.Globalization;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Xunit;
using static Monetail.Api.Tests.AuthDatabaseFixture;
using static Monetail.Api.Tests.RecordApiTestData;

namespace Monetail.Api.Tests;

public sealed partial class RecordQueryPerformanceTests
{
    [Fact]
    public async Task EstimatesReadManyMethodsAndUnbasedHistoryWithoutPerMethodQueries()
    {
        await using var f = await RecordApiFixture.Create();
        var capture = new EstimateCommands();
        using var host = HistoryHost(f, capture);
        using var client = f.App.Client(host);
        client.DefaultRequestHeaders.Add("Cookie", f.App.SessionCookie);
        var uri = $"/ledgers/{D(f.Ledger)}/balances/estimates?date=2026-11-11";
        using var warmup = await client.GetAsync(uri);
        warmup.EnsureSuccessStatusCode();

        // 各支払方法に過去のレシートと翌日の入金を作る。偶数番だけに途中の基準残高がある。
        const int receipts = 2500, transfers = 750;
        const long receiptsTotal = (long)receipts * (receipts + 1) / 2 - 101L * receipts;
        const long transfersTotal = (long)transfers * (transfers + 1) / 2;
        var expected = new Dictionary<string, long>();
        void AddHistory(string payment, int index)
        {
            if (index % 2 == 0)
                f.App.Database.Execute($"""
                    INSERT INTO ledger_balances(ledger_id,id,date,payment_method_id,balance,revision,
                        created_by_auth_user_id,created_at_utc,updated_by_auth_user_id,updated_at_utc)
                    VALUES('{DbUuid(f.Ledger)}','{DbUuid(Guid.NewGuid())}','2026-11-10','{DbUuid(payment)}',100,
                        '{DbUuid(Guid.NewGuid())}','{f.App.UserId}','2026-11-10','{f.App.UserId}','2026-11-10');
                    """);
            SeedList(f, receipts, payment, at: "2026-11-09T12:00:00", start: index * receipts);
            SeedTransferList(f, transfers, f.OtherPayment, payment, at: "2026-11-11T12:00:00", start: index * transfers);
            expected[D(payment)] = (index % 2 == 0 ? 100L : -receiptsTotal) + transfersTotal;
            expected[D(f.OtherPayment)] = -(index + 1) * transfersTotal;
        }

        async Task<int> Measure()
        {
            capture.Reads.Clear();
            var before = GC.GetTotalAllocatedBytes(precise: true);
            var timer = Stopwatch.StartNew();
            using var response = await client.GetAsync(uri);
            response.EnsureSuccessStatusCode();
            var body = await response.Content.ReadAsByteArrayAsync();
            timer.Stop();
            var allocated = GC.GetTotalAllocatedBytes(precise: true) - before;
            var estimates = JsonNode.Parse(body)!["estimates"]!.AsArray();
            var amounts = estimates.ToDictionary(e => e!["paymentMethodId"]!.GetValue<string>(),
                e => e!["amount"]!.GetValue<string>());
            Assert.Equal(expected.Count, amounts.Count);
            Assert.All(expected, p => Assert.Equal(p.Value.ToString(CultureInfo.InvariantCulture), amounts[p.Key]));
            Assert.NotEmpty(capture.Reads);
            output.WriteLine($"Estimate GET: {amounts.Count} methods, {(amounts.Count - 1) * (receipts + transfers)} transactions; " +
                $"{capture.Reads.Count} business reads; {timer.Elapsed.TotalMilliseconds:F1} ms; {allocated:N0} managed bytes allocated; {body.Length} JSON bytes.");
            return capture.Reads.Count;
        }

        AddHistory(f.Payment, 0);
        var smallReads = await Measure();
        for (var i = 1; i <= 30; i++)
        {
            var payment = Guid.NewGuid();
            f.App.Database.Execute($"""
                INSERT INTO ledger_payment_methods(ledger_id,id,owner_person_id,name,display_order,has_valuation,revision)
                VALUES('{DbUuid(f.Ledger)}','{DbUuid(payment)}','{DbUuid(f.Owner)}','支払方法{i}',{i},0,'{DbUuid(Guid.NewGuid())}');
                """);
            AddHistory(D(payment), i);
        }
        Assert.Equal(smallReads, await Measure()); // SQL本数自体ではなく、2→32方法で増えないことを確認。

        using var connection = f.App.Database.OpenForeignKeyConnection();
        var plans = new List<string>();
        foreach (var (sql, parameters) in capture.Reads)
        {
            using var plan = connection.CreateCommand();
            plan.CommandText = "EXPLAIN QUERY PLAN " + sql;
            foreach (var (name, value) in parameters)
                plan.Parameters.AddWithValue(name, value);
            using var reader = plan.ExecuteReader();
            while (reader.Read())
                plans.Add(reader.GetString(3));
        }
        output.WriteLine(string.Join(" / ", plans));
        foreach (var table in new[] { "ledger_balances", "ledger_receipts", "ledger_transfers" })
            Assert.Contains(plans, line => line.Contains("SEARCH", StringComparison.Ordinal) &&
                line.Contains(table, StringComparison.OrdinalIgnoreCase) && line.Contains("ledger_id=?", StringComparison.Ordinal));
    }

    private sealed class EstimateCommands : DbCommandInterceptor
    {
        internal List<(string Sql, (string Name, object Value)[] Parameters)> Reads { get; } = [];

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("ledger_", StringComparison.OrdinalIgnoreCase))
                Reads.Add((command.CommandText, command.Parameters.Cast<DbParameter>()
                    .Select(p => (p.ParameterName, p.Value!)).ToArray()));
            return ValueTask.FromResult(result);
        }
    }
}
