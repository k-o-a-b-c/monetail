using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Monetail.Api.Persistence;
using Xunit;
using static Monetail.Api.Tests.RecordApiTestData;
using static Monetail.Api.Tests.AuthDatabaseFixture;

namespace Monetail.Api.Tests;

public sealed partial class TransferUpdateApiTests
{
    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task TransferUpdateStaleRevisionOmitsLatestWithoutChangingData(bool unchanged)
    {
        await using var f = await RecordApiFixture.Create(); var path = await CreateTransfer(f, TransferInput(f)); var latest = await ReadTransfer(f.Client, path); var input = await TransferUpdateInput(f, path); input["revision"] = Guid.NewGuid().ToString("D"); if (!unchanged) input["amount"] = 9;
        var before = f.Snapshot(); var error = await TransferUpdateError(f, path, input, 409); RecordRevisionAssertions.Check(error);
        Assert.True(System.Text.Json.Nodes.JsonNode.DeepEquals(latest, await ReadTransfer(f.Client, path))); Assert.Equal(before, f.Snapshot());
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task TransferUpdateConcurrentRequestsHaveOneWinnerUnlessExactReplay(bool sameRequest)
    {
        await using var f = await RecordApiFixture.Create(); var path = await CreateTransfer(f, TransferInput(f)); var a = await TransferUpdateInput(f, path); a["amount"] = 2; var b = a.DeepClone().AsObject(); if (!sameRequest) { b["requestId"] = Guid.NewGuid().ToString("D"); b["amount"] = 3; }
        var responses = await Task.WhenAll(f.Client.PutBusinessAsync(path, a), f.Client.PutBusinessAsync(path, b));
        try { Assert.Equal(sameRequest ? new[] { 204, 204 } : [204, 409], responses.Select(r => (int)r.StatusCode).Order()); }
        finally { foreach (var response in responses) response.Dispose(); }
        Assert.Equal(1L, f.App.Database.Scalar("SELECT count(*) FROM operation_requests WHERE operation_type='transfer.update'")); Assert.Contains((await StoredTransfer(f)).Amount, new[] { 2, 3 });
    }

    [Theory]
    [InlineData("row")] [InlineData("record")] [InlineData("noop-record")]
    public async Task TransferUpdateFailureAtEitherWriteRollsBackEverything(string where)
    {
        await using var f = await RecordApiFixture.Create(); var path = await CreateTransfer(f, TransferInput(f)); var input = await TransferUpdateInput(f, path); if (where != "noop-record") input["amount"] = 2;
        f.App.Database.Execute(where == "row" ? "CREATE TRIGGER fail_transfer BEFORE UPDATE ON ledger_transfers BEGIN SELECT RAISE(ABORT,'synthetic_failure'); END" : "CREATE TRIGGER fail_transfer BEFORE INSERT ON operation_requests BEGIN SELECT RAISE(ABORT,'synthetic_failure'); END");
        var before = f.Snapshot();
        StoreProblemAssertions.AssertInternalError(await TransferUpdateError(f, path, input, 500));
        Assert.Equal(before, f.Snapshot());
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task TransferUpdateConditionallyChecksRevisionAtActualWrite(bool unchanged)
    {
        await using var f = await RecordApiFixture.Create(); var path = await CreateTransfer(f, TransferInput(f)); var input = await TransferUpdateInput(f, path); if (!unchanged) input["amount"] = 2;
        var mutation = new TransferUpdateWriteMutation(unchanged ? "INSERT INTO operation_requests" : "UPDATE \"ledger_transfers\"", "UPDATE ledger_transfers SET revision='" + DbUuid(Guid.NewGuid()) + "'");
        using var host = f.App.NewFactory().WithWebHostBuilder(builder => builder.ConfigureServices(services => services.AddDbContext<ApiDbContext>(options => options.AddInterceptors(mutation))));
        using var client = f.App.Client(host); await f.App.LoginAsync(client); await LoginTestApp.CsrfAsync(client); var before = f.Snapshot(); mutation.Armed = true;
        RecordRevisionAssertions.Check(await TransferUpdateError(f, path, input, 409, client)); Assert.False(mutation.Armed); Assert.Equal(before, f.Snapshot());
    }
}
