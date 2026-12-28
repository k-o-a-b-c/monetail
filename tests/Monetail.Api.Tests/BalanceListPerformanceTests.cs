using System.Data.Common;
using System.Diagnostics;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Xunit;
using static Monetail.Api.Tests.RecordApiTestData;

namespace Monetail.Api.Tests;

public sealed partial class RecordQueryPerformanceTests
{
    [Fact]
    public async Task BalanceDatePagesUseBoundedQueriesOnOneHundredThousandRecords()
    {
        await using var f = await RecordApiFixture.Create();
        BalanceListTests.SeedDays(f, 50000, "1900-01-01");
        var capture = new BalanceQueries();
        using var host = HistoryHost(f, capture);
        using var client = f.App.Client(host);
        client.DefaultRequestHeaders.Add("Cookie", f.App.SessionCookie);
        string? cursor = null;
        foreach (var (query, expected, commands) in new[]
        {
            ("month=2024-02", 58, 1), ("date=2024-02-29", 2, 1),
            ("month=all", 200, 2), ("month=all&cursor=", 200, 2)
        })
        {
            capture.Reads.Clear();
            var timer = Stopwatch.StartNew();
            var page = await BalanceListTests.Page(f, query + (cursor ?? ""), client: client);
            timer.Stop();
            Assert.Equal(expected, page["balances"]!.AsArray().Count);
            Assert.Equal(commands, capture.Reads.Count); // 月・日付は1照会、全期間は日を選んで行を一括取得。
            var plans = new List<string>();
            foreach (var (sql, parameters) in capture.Reads)
            {
                Assert.DoesNotContain("OFFSET", sql, StringComparison.OrdinalIgnoreCase);
                using var connection = f.App.Database.OpenForeignKeyConnection();
                using var inspect = connection.CreateCommand();
                inspect.CommandText = "EXPLAIN QUERY PLAN " + sql;
                foreach (var (name, value) in parameters)
                    inspect.Parameters.AddWithValue(name, value);
                using var reader = inspect.ExecuteReader();
                while (reader.Read())
                    plans.Add(reader.GetString(3));
            }
            Assert.Contains(plans, plan => plan.Contains("SEARCH", StringComparison.Ordinal) &&
                plan.Contains("ledger_id=?", StringComparison.Ordinal));
            output.WriteLine($"Balance GET {query} (100,000 records): {expected} rows; {timer.Elapsed.TotalMilliseconds:F1} ms; {string.Join(" / ", plans)}");
            cursor = page["nextCursor"] is { } next ? Uri.EscapeDataString(next.GetValue<string>()) : null;
        }
    }

    private sealed class BalanceQueries : DbCommandInterceptor
    {
        internal List<(string Sql, (string Name, object Value)[] Parameters)> Reads { get; } = [];

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("FROM \"ledger_balances\"", StringComparison.Ordinal))
                Reads.Add((command.CommandText, command.Parameters.Cast<DbParameter>()
                    .Select(p => (p.ParameterName, p.Value!)).ToArray()));
            return ValueTask.FromResult(result);
        }
    }
}
