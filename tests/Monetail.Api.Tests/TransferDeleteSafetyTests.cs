using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Monetail.Api.Persistence;
using Xunit;
using static Monetail.Api.Tests.RecordApiTestData;
using static Monetail.Api.Tests.AuthDatabaseFixture;

namespace Monetail.Api.Tests;

public sealed partial class TransferDeleteApiTests
{
    [Fact]
    public async Task TransferDeleteStaleRevisionOmitsLatestAndLeavesDatabaseUntouched()
    {
        await using var f = await RecordApiFixture.Create(); var path = await CreateTransfer(f, TransferInput(f)); var latest = await ReadTransfer(f.Client, path); var input = await TransferDeleteInput(f, path); input["revision"] = Guid.NewGuid().ToString("D"); var before = f.Snapshot();
        var error = await TransferDeleteError(f, path, input, 409); RecordRevisionAssertions.Check(error); Assert.True(JsonNode.DeepEquals(latest, await ReadTransfer(f.Client, path)));
         Assert.Equal(before, f.Snapshot());
    }

    [Theory]
    [InlineData("revision", 409)] [InlineData("removed", 404)]
    public async Task TransferDeleteMatchesRevisionAtActualDeleteAndRollsBackOnZeroAffectedRows(string kind, int status)
    {
        await using var f = await RecordApiFixture.Create(); var path = await CreateTransfer(f, TransferInput(f)); var input = await TransferDeleteInput(f, path);
        var mutation = new TransferUpdateWriteMutation("DELETE FROM \"ledger_transfers\"", kind == "revision" ? $"UPDATE ledger_transfers SET revision='{DbUuid(Guid.NewGuid())}'" : "DELETE FROM ledger_transfers");
        using var host = f.App.NewFactory().WithWebHostBuilder(builder => builder.ConfigureServices(services => services.AddDbContext<ApiDbContext>(options => options.AddInterceptors(mutation))));
        using var client = f.App.Client(host); await f.App.LoginAsync(client); await LoginTestApp.CsrfAsync(client); var before = f.Snapshot(); mutation.Armed = true;
        var error = await TransferDeleteError(f, path, input, status, client);
        if (kind == "revision")
            RecordRevisionAssertions.Check(error);
        else
            NotFoundAssertions.AssertBody(error);
        Assert.False(mutation.Armed);
        Assert.Equal(before, f.Snapshot());
    }

    [Theory]
    [InlineData("row")] [InlineData("record")]
    public async Task TransferDeleteFailureAtEitherWriteRollsBackDeleteAndSuccessRecord(string where)
    {
        await using var f = await RecordApiFixture.Create(); var path = await CreateTransfer(f, TransferInput(f)); var input = await TransferDeleteInput(f, path);
        f.App.Database.Execute(where == "row" ? "CREATE TRIGGER fail_transfer_delete BEFORE DELETE ON ledger_transfers BEGIN SELECT RAISE(ABORT,'synthetic_failure'); END" : "CREATE TRIGGER fail_transfer_delete BEFORE INSERT ON operation_requests BEGIN SELECT RAISE(ABORT,'synthetic_failure'); END"); var before = f.Snapshot();
        StoreProblemAssertions.AssertInternalError(await TransferDeleteError(f, path, input, 500));
        Assert.Equal(before, f.Snapshot());
    }
}
