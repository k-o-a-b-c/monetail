using System.Diagnostics;
using System.Text.Json.Nodes;
using Xunit;
using static Monetail.Api.Tests.RecordApiTestData;

namespace Monetail.Api.Tests;

public sealed partial class RecordQueryPerformanceTests
{
    [Fact]
    public async Task TransferMonthReadsAllMatchingRowsWithTheExistingIndex()
    {
        await using var f = await RecordApiFixture.Create();
        SeedTransferList(f, 99600);
        var ids = SeedTransferList(f, 400, at: "2026-10-31T23:59:59", start: 99600);
        var capture = new TransferListCommandCapture();
        using var host = HistoryHost(f, capture);
        using var client = f.App.Client(host);
        await f.App.LoginAsync(client);

        var timer = Stopwatch.StartNew();
        using var response = await client.GetAsync(TransferRoot(f) + "?month=2026-10");
        response.EnsureSuccessStatusCode();
        Assert.Empty(response.Content.Headers.ContentEncoding);
        var body = await response.Content.ReadAsByteArrayAsync();
        timer.Stop();
        var page = JsonNode.Parse(body)!.AsObject();
        Keys(page, "transfers", "nextCursor");
        Assert.Equal(ids.Reverse().Select(D), page["transfers"]!.AsArray().Select(row => row!["transferId"]!.GetValue<string>()));
        Assert.Null(page["nextCursor"]);
        Assert.True(body.Length > 64 * 1024);
        Assert.NotNull(capture.Sql);
        Assert.DoesNotContain("LIMIT", capture.Sql, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("OFFSET", capture.Sql, StringComparison.OrdinalIgnoreCase);

        using var connection = f.App.Database.OpenForeignKeyConnection();
        using var plan = connection.CreateCommand();
        plan.CommandText = "EXPLAIN QUERY PLAN " + capture.Sql;
        foreach (var (name, value) in capture.Parameters)
            plan.Parameters.AddWithValue(name, value);
        using var reader = plan.ExecuteReader();
        var lines = new List<string>();
        while (reader.Read())
            lines.Add(reader.GetString(3));
        Assert.Contains(lines, line => line.Contains("SEARCH t USING INDEX ix_ledger_transfers_transaction", StringComparison.Ordinal));
        Assert.DoesNotContain(lines, line => line.Contains("TEMP B-TREE", StringComparison.Ordinal));
        output.WriteLine($"Transfer whole month (100000 rows): {ids.Length} rows; {body.Length} uncompressed JSON bytes; {timer.Elapsed.TotalMilliseconds:F1} ms; {string.Join(" / ", lines)}");
    }
}
