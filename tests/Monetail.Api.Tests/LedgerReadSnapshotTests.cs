using System.Data.Common;
using System.Net;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Monetail.Api.Persistence;
using Xunit;
using static Monetail.Api.Tests.AuthDatabaseFixture;

namespace Monetail.Api.Tests;

public sealed partial class CategoryApiTests
{
    [Theory]
    [InlineData("people")]
    [InlineData("payment-methods")]
    [InlineData("categories")]
    [InlineData("members")]
    [InlineData("invitations")]
    public async Task AdmittedLedgerReadCompletesAfterLogoutAndNextReadIsUnauthorized(string collection)
    {
        await using var f = await Fixture.Create();
        var path = $"/ledgers/{f.Ledger}/{collection}";
        var expected = await Send(f.Client, "GET", path);
        var probe = new LedgerReadProbe();
        await using var factory = probe.Observe(f.App);
        using var reader = probe.Reader(f.App, factory);

        // 受付済み、最初の所属SQLの直前。別のHTTP要求で実際にログアウトを完了させる。
        probe.BeforeRead = async sql =>
        {
            if (!sql.Contains("\"ledger_members\"", StringComparison.Ordinal)) return;
            probe.BeforeRead = null;
            using var logout = await f.Client.PostAsync("/auth/logout", null);
            Assert.Equal(HttpStatusCode.NoContent, logout.StatusCode);
        };
        var admitted = await Send(reader, "GET", path);
        Assert.Null(probe.BeforeRead);
        Assert.Equal(expected.GetRawText(), admitted.GetRawText());
        probe.AssertReads(collection == "members" ? 2 : 1); // 参加者一覧そのもののSELECTも1回。
        using var next = await reader.GetAsync(path);
        Assert.Equal(HttpStatusCode.Unauthorized, next.StatusCode);
    }

    [Fact]
    public async Task LedgerAndRecordReadsConsultSessionAndMembershipOnlyOncePerRequest()
    {
        await using var f = await RecordApiFixture.Create();
        var receipt = await f.CreateReceipt(f.Input());
        var transfer = await RecordApiTestData.CreateTransfer(f, RecordApiTestData.TransferInput(f));
        f.Role("Admin", f.Owner);
        var root = $"/ledgers/{f.Ledger}";
        var probe = new LedgerReadProbe();
        await using var factory = probe.Observe(f.App);
        using var reader = probe.Reader(f.App, factory);
        foreach (var path in new[]
        {
            "/ledgers", root,
            root + "/receipts?month=all", root + $"/receipts/{receipt}",
            root + "/receipts/suggestions?kind=shopName", root + "/receipts/autofill?shopName=shop",
            root + "/transfers?month=all", transfer,
            root + "/transfers/suggestions?q=transfer", root + "/transfers/autofill?name=transfer"
        })
        {
            probe.Commands.Clear();
            using var response = await reader.GetAsync(path);
            Assert.True(response.IsSuccessStatusCode, $"{path}: {response.StatusCode}");
            probe.AssertReads(1);
        }
    }

    [Theory]
    [InlineData("categories", 404)]
    [InlineData("members", 403)]
    public async Task RoleAndRowsUseOneSnapshotAndNextRequestUsesNewMembership(string collection, int nextStatus)
    {
        await using var f = await Fixture.Create();
        var otherAdmin = await f.App.AddAccountAsync();
        var id = DbUuid(f.Ledger);
        f.App.Database.Execute($"INSERT INTO ledger_members(ledger_id,auth_user_id,display_order,role,joined_at_utc,revision) VALUES('{id}','{otherAdmin.UserId}',0,'Admin','2026-01-01','{DbUuid(Guid.NewGuid())}')");
        await f.Category("旧名称");
        var path = $"/ledgers/{f.Ledger}/{collection}";
        var expected = await Send(f.Client, "GET", path);
        var probe = new LedgerReadProbe();
        await using var factory = probe.Observe(f.App);
        using var reader = probe.Reader(f.App, factory);
        Assert.Equal("unknown", InvalidInputAssertions.ReadField(await Send(reader, "GET", path + "?unknown=1", status: 400)));
        // 所属取得後、一覧取得の直前に、別接続の書込みをコミットする（待機時間に依存しない）。
        var target = collection == "members" ? "JOIN \"AspNetUsers\"" : "FROM \"ledger_categories\"";
        probe.BeforeRead = sql =>
        {
            if (!sql.Contains(target, StringComparison.Ordinal) ||
                collection == "members" && !sql.Contains("\"ledger_members\"", StringComparison.Ordinal)) return Task.CompletedTask;
            probe.BeforeRead = null;
            var membership = $"WHERE ledger_id='{id}' AND auth_user_id='{f.App.UserId}'";
            if (collection == "members")
                f.App.Database.Execute($"UPDATE ledger_members SET role='Viewer',revision='{DbUuid(Guid.NewGuid())}' {membership}");
            else
                f.App.Database.Execute($"BEGIN; DELETE FROM ledger_members {membership}; UPDATE ledger_categories SET name='新名称' WHERE ledger_id='{id}'; COMMIT");
            return Task.CompletedTask;
        };
        var admitted = await Send(reader, "GET", path);
        Assert.Null(probe.BeforeRead);
        Assert.Equal(expected.GetRawText(), admitted.GetRawText());
        // 不正クエリが付いても、非参加・非Adminの拒否が先。
        await Send(reader, "GET", path + "?unknown=1", status: nextStatus);
    }

    private sealed class LedgerReadProbe : DbCommandInterceptor
    {
        public readonly List<string> Commands = [];
        public Func<string, Task>? BeforeRead { get; set; }

        public WebApplicationFactory<Program> Observe(LoginTestApp app) =>
            app.Factory.WithWebHostBuilder(b => b.ConfigureServices(services =>
                services.AddDbContext<ApiDbContext>((_, options) => options.AddInterceptors(this))));

        public HttpClient Reader(LoginTestApp app, WebApplicationFactory<Program> factory)
        {
            var client = app.Client(factory);
            client.DefaultRequestHeaders.Add("Cookie", app.SessionCookie);
            Commands.Clear();
            return client;
        }

        public void AssertReads(int memberReads)
        {
            Assert.Single(Commands, sql => sql.Contains("\"auth_sessions\"", StringComparison.Ordinal));
            Assert.Equal(memberReads, Commands.Count(sql => sql.Contains("\"ledger_members\"", StringComparison.Ordinal)));
        }

        public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            Commands.Add(command.CommandText);
            if (BeforeRead is { } before) await before(command.CommandText);
            return result;
        }
    }
}
