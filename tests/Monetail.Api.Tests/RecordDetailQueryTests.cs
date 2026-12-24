using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Xunit;
using static Monetail.Api.Tests.RecordApiTestData;

namespace Monetail.Api.Tests;

public sealed class RecordDetailQueryTests
{
    [Theory]
    [InlineData("receipts")]
    [InlineData("transfers")]
    public async Task DetailChecksMembershipAndQueryBeforeReadingTarget(string endpoint)
    {
        await using var f = await RecordApiFixture.Create();
        var ledgerRoot = $"/ledgers/{D(f.Ledger)}";
        var root = $"{ledgerRoot}/{endpoint}";
        var path = endpoint == "receipts"
            ? root + "/" + await f.CreateReceipt(f.Input())
            : await CreateTransfer(f, TransferInput(f));

        async Task Check(string url, int status, string? field = null)
        {
            using var response = await f.Client.GetAsync(url);
            var json = await response.Content.ReadFromJsonAsync<JsonObject>();

            Assert.Equal(status, (int)response.StatusCode);
            if (status == 404) NotFoundAssertions.AssertResponse(response, json);
            if (status == 400)
                Assert.Equal(field, InvalidInputAssertions.ReadField(json));
            else
                Assert.Equal(field, json?["field"]?.GetValue<string>());
        }

        await Check(path, 200);
        await Check(path + "?unexpected=1", 400, "unexpected");
        await Check(path + "?unexpected=1&unexpected=2", 400, "unexpected");

        var missing = root + "/" + Guid.NewGuid().ToString("D");
        await Check(missing, 404);
        await Check(missing + "?unexpected=1", 400, "unexpected");

        f.Role("Viewer");
        await Check(path, 200);
        var unknownLedger = $"/ledgers/{Guid.NewGuid():D}";
        await Check(path.Replace(ledgerRoot, unknownLedger, StringComparison.Ordinal) + "?unexpected=1", 404);
    }
}
