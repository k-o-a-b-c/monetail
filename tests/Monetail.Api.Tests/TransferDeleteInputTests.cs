using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Xunit;
using static Monetail.Api.Tests.RecordApiTestData;

namespace Monetail.Api.Tests;

public sealed partial class TransferDeleteApiTests
{
    [Theory]
    [InlineData("revision", "")]
    [InlineData("revision", "?revision=")]
    [InlineData("revision", "?revision=invalid")]
    [InlineData("revision", "?revision=00000000-0000-0000-0000-000000000000")]
    [InlineData("revision", "?revision={valid}&Revision={valid}")]
    [InlineData("unexpected", "?unexpected=1")]
    public async Task TransferDeleteRejectsInvalidQuery(string field, string query)
    {
        await using var f = await RecordApiFixture.Create();
        var path = await CreateTransfer(f, TransferInput(f));
        var input = await TransferDeleteInput(f, path);
        var revision = input["revision"]!.GetValue<string>();
        query = query.Replace("{valid}", revision);
        if (field == "unexpected") query += "&revision=" + revision;
        using var request = new HttpRequestMessage(HttpMethod.Delete, path + query);
        request.Headers.TryAddWithoutValidation("Idempotency-Key", "\"" + input["requestId"]!.GetValue<string>() + "\"");
        var before = f.Snapshot();
        using var response = await f.Client.SendAsync(request);
        Assert.Equal(400, (int)response.StatusCode);
        var error = await response.Content.ReadFromJsonAsync<JsonObject>();
        Assert.NotNull(error?["errors"]?[field]);
        Assert.False(error!.ContainsKey("latest"));
        Assert.Equal(before, f.Snapshot());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not-quoted")]
    [InlineData("\"bad\"")]
    [InlineData("\"00000000-0000-0000-0000-000000000000\"")]
    [InlineData("\"00000000-0000-4000-8000-000000000001\", \"00000000-0000-4000-8000-000000000002\"")]
    public async Task TransferDeleteRejectsMissingOrInvalidIdempotencyKey(string? key)
    {
        await using var f = await RecordApiFixture.Create();
        var path = await CreateTransfer(f, TransferInput(f));
        var input = await TransferDeleteInput(f, path);
        using var request = new HttpRequestMessage(HttpMethod.Delete, path + "?revision=" + input["revision"]!.GetValue<string>());
        if (key is not null) request.Headers.TryAddWithoutValidation("Idempotency-Key", key);
        var before = f.Snapshot();
        using var response = await f.Client.SendAsync(request);
        Assert.Equal(400, (int)response.StatusCode);
        var error = await response.Content.ReadFromJsonAsync<JsonObject>();
        Assert.NotNull(error?["errors"]?["Idempotency-Key"]);
        Assert.False(error!.ContainsKey("latest"));
        Assert.Equal(before, f.Snapshot());
    }

    [Theory]
    [InlineData("ledger")] [InlineData("transfer")]
    public async Task TransferDeleteRejectsInvalidUrlIds(string kind)
    {
        await using var f = await RecordApiFixture.Create(); var path = await CreateTransfer(f, TransferInput(f)); var input = await TransferDeleteInput(f, path); var before = f.Snapshot();
        path = kind == "ledger" ? "/ledgers/bad/transfers/" + Guid.NewGuid() : TransferRoot(f) + "/bad";
        using var missing = await SendTransferDelete(f.Client, path, input);
        Assert.Equal(404, (int)missing.StatusCode);
        Assert.Empty(await missing.Content.ReadAsStringAsync());
        Assert.Equal(before, f.Snapshot());
    }
}
