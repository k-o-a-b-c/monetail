using System.Net;
using System.Net.Http.Json;
using Monetail.Api.Persistence;
using Xunit;
using static Monetail.Api.Tests.AuthDatabaseFixture;

namespace Monetail.Api.Tests;

public sealed partial class ReceiptWriteApiTests
{
    [Fact]
    public async Task CommonReadAndWriteLimitsIncludeReceiptEndpoints()
    {
        await using var f = await RecordApiFixture.Create(); var id = await f.CreateReceipt(f.Input());
        for (var i = 0; i < 120; i++) await f.Get(id);
        using var read = await f.Client.GetAsync($"/ledgers/{f.Ledger}/people"); Assert.Equal(HttpStatusCode.TooManyRequests, read.StatusCode);
        var created = 0;
        for (var i = 0; i < 14; i++)
        {
            using var write = await f.Client.PostBusinessAsync(f.Root, f.Input());
            if (write.StatusCode == HttpStatusCode.TooManyRequests) break;
            Assert.Equal(HttpStatusCode.Created, write.StatusCode); created++;
        }
        Assert.Equal(12, created); // 初期マスタ7操作＋最初のレシート1操作と同じ20回枠。
    }
}
