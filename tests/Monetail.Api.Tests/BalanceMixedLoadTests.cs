using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Xunit;

namespace Monetail.Api.Tests;

public sealed partial class RecordQueryPerformanceTests
{
    [Fact]
    public async Task ConcurrentMonthReadsObserveWholeBalanceBatchOnLargeLedger()
    {
        await using var f = await RecordApiFixture.Create();
        BalanceListTests.SeedDays(f, 50000, "1900-01-01");
        const string month = "month=2024-02";
        var path = $"/ledgers/{f.Ledger}/balances";
        var before = await BalanceListTests.Page(f, month);
        var changes = before["balances"]!.DeepClone().AsArray();
        Assert.Equal(58, changes.Count);
        foreach (var change in changes)
            change!["memo"] = "月末確認";

        using var patch = new HttpRequestMessage(HttpMethod.Patch, path)
        {
            Content = JsonContent.Create(new { balances = changes })
        };
        patch.Headers.TryAddWithoutValidation("Idempotency-Key", $"\"{Guid.NewGuid():D}\"");
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        async Task<(HttpStatusCode Status, byte[] Body, double Milliseconds)> Measure(HttpRequestMessage request)
        {
            using (request)
            {
                await start.Task;
                var time = Stopwatch.GetTimestamp();
                using var response = await f.Client.SendAsync(request);
                var body = await response.Content.ReadAsByteArrayAsync();
                return (response.StatusCode, body, Stopwatch.GetElapsedTime(time).TotalMilliseconds);
            }
        }

        // 同一家計簿の同じ月を3件読み、同時に月内全行を一括更新する。DBでの実行順は仮定しない。
        var writer = Measure(patch);
        var readers = Enumerable.Range(0, 3)
            .Select(_ => Measure(new HttpRequestMessage(HttpMethod.Get, $"{path}?{month}"))).ToArray();
        using var process = Process.GetCurrentProcess();
        var cpu = process.TotalProcessorTime;
        var allocated = GC.GetTotalAllocatedBytes(precise: true);
        var startTime = Stopwatch.GetTimestamp();
        start.SetResult();
        var observed = await Task.WhenAll(readers.Append(writer));
        var elapsed = Stopwatch.GetElapsedTime(startTime);
        var bytes = GC.GetTotalAllocatedBytes(precise: true) - allocated;
        process.Refresh();
        output.WriteLine($"Balance HTTP mix (100,000 rows; 3 month GETs + 1 PATCH of {changes.Count} rows): " +
            $"wall {elapsed.TotalMilliseconds:F1} ms; process CPU {(process.TotalProcessorTime - cpu).TotalMilliseconds:F1} ms; " +
            $"{bytes:N0} managed bytes allocated; process lifetime peak working set {process.PeakWorkingSet64:N0} bytes.");
        foreach (var result in observed)
            output.WriteLine($"HTTP {(int)result.Status}, {result.Body.Length} response bytes, {result.Milliseconds:F1} ms");

        Assert.Equal(HttpStatusCode.NoContent, observed[^1].Status);
        Assert.Empty(observed[^1].Body);
        var after = await BalanceListTests.Page(f, month);
        Assert.Equal(changes.Count, after["balances"]!.AsArray().Count);
        Assert.All(after["balances"]!.AsArray(), row => Assert.Equal("月末確認", row!["memo"]!.GetValue<string>()));
        foreach (var read in observed[..^1])
        {
            Assert.Equal(HttpStatusCode.OK, read.Status);
            var page = JsonNode.Parse(read.Body);
            Assert.True(JsonNode.DeepEquals(page, before) || JsonNode.DeepEquals(page, after),
                "月一覧は一括更新の前後のいずれかと一致し、両方の行を混在させない。");
        }
    }
}
